using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Bone=UnityEngine.HumanBodyBones;

namespace SceneReplay.Unity.Editor
{
    // Use the actual material pass, including texture cutouts, depth and alpha blending.
    // Render again with just the nominated triangles removed from disposable proxies.
    internal sealed class UnityCharacterLayers
    {
        private readonly HashSet<(string path,int slot)>[] slots;
        private readonly List<Action> suppress=new();
        private readonly Vector2[,] left=new Vector2[2,4],right=new Vector2[2,4];
        private readonly Vector3?[,] eyes=new Vector3?[2,2];
        private readonly string[] eyeSource={"missing","missing"};
        private readonly (string path,int slot)?[] anchors=new (string,int)?[2];
        private readonly string[][] blink=new string[2][];
        private readonly JObject[] selectors=new JObject[2];
        internal bool HasLayers=>slots[0].Count!=0;

        internal UnityCharacterLayers(JObject request)
        {
            slots=new[]{Read(0,"baseline"),Read(1,"candidate")};
            if (HasLayers!=(slots[1].Count!=0)) throw Error("specify both hair sets or neither.");

            HashSet<(string,int)> Read(int row,string name)
            {
                var keys=new HashSet<(string,int)>();
                if (request[name+"Hair"] is JToken token)
                {
                    if (token is not JArray items || items.Count is <1 or >32) throw Error("expected 1..32 hair surfaces.");
                    foreach (var item in items)
                        if (!keys.Add(Key(item))) throw Error("duplicate hair surface.");
                }
                if (request[name+"Eyes"] is JToken selected)
                {
                    if (selected is JObject patch && patch["blinkPair"]!=null)
                    {
                        if (patch["blinkPair"] is not JArray channels || channels.Count!=2 ||
                            channels.Any(c=>c.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)c)) ||
                            (string)channels[0]==(string)channels[1])
                            throw Error("blinkPair requires two distinct lateral morph channels.");
                        blink[row]=channels.Values<string>().ToArray();
                        var part=(JObject)patch.DeepClone();
                        part.Remove("blinkPair");
                        selected=part;
                    }
                    anchors[row]=Key(selected);
                    if (keys.Contains(anchors[row].Value)) throw Error("the eye surface must be separate from hair.");
                }
                selectors[row]=new JObject { ["hair"]=request[name+"Hair"]?.DeepClone(),["eyes"]=request[name+"Eyes"]?.DeepClone() };
                return keys;
            }
        }

        private static ArgumentException Error(string reason)=>new("shape.character.appearance: "+reason);

        private static (string,int) Key(JToken token)
        {
            if (token is not JObject item || item.Count!=2 || item["path"]?.Type!=JTokenType.String ||
                string.IsNullOrWhiteSpace((string)item["path"]) || item["submesh"]?.Type!=JTokenType.Integer ||
                (double)item["submesh"]<0 || (double)item["submesh"]>65535)
                throw Error("use {path,submesh} from character surfaces.");
            return ((string)item["path"],(int)item["submesh"]);
        }

        internal void Bind(int row,GameObject subject)
        {
            var rig=UnityCharacterRig.Resolve(subject);
            if (anchors[row]==null && rig.TryGetValue(Bone.LeftEye,out var a) && rig.TryGetValue(Bone.RightEye,out var b))
            {
                eyes[row,0]=a.position;
                eyes[row,1]=b.position;
                eyeSource[row]="bones";
                CalibrateEyeSkins(row,subject,a,b);
            }
            var paths=subject.GetComponentsInChildren<Renderer>(true)
                .Select(r=>Path(subject,r)).ToLookup(p=>p);
            foreach (var key in slots[row].Select(s=>s.path).Concat(anchors[row].HasValue ?
                new[]{anchors[row].Value.path} : Array.Empty<string>()))
                if (paths[key].Count()!=1) throw Error("missing or ambiguous renderer "+key);
        }

        private static string Path(GameObject root,Renderer source)=>source.transform==root.transform ? "." :
            AnimationUtility.CalculateTransformPath(source.transform,root.transform);

        // Eye pivots are rotation centres, sometimes far behind and medial to the
        // irises. Use neutral, directly bound geometry so a blink cannot shift the ROI.
        private void CalibrateEyeSkins(int row,GameObject root,Transform leftEye,Transform rightEye)
        {
            var groups=new Bounds[2];
            var count=new int[2];
            var axis=(leftEye.position-rightEye.position).normalized;
            int remaining=1000000;
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                var mesh=skin.sharedMesh;
                if (!mesh || !mesh.isReadable || !UnityReviewRender.VisibleSurface(skin)) continue;
                if ((remaining-=mesh.vertexCount)<0) return;
                var bones=skin.bones;
                if (!bones.Contains(leftEye) && !bones.Contains(rightEye)) continue;
                var poses=mesh.bindposes;
                var counts=mesh.GetBonesPerVertex();
                var weights=mesh.GetAllBoneWeights();
                if (counts.Length!=mesh.vertexCount || poses.Length!=bones.Length) return;
                var rest=mesh.vertices;
                int cursor=0;
                for (int v=0;v<rest.Length;v++)
                for (int k=0;k<counts[v];k++)
                {
                    var w=weights[cursor++];
                    if (w.weight<.99f) continue;
                    if ((uint)w.boneIndex>=bones.Length) return;
                    var bone=bones[w.boneIndex];
                    int side=bone==leftEye ? 0 : bone==rightEye ? 1 : -1;
                    if (side<0) continue;
                    var p=bone.TransformPoint(poses[w.boneIndex].MultiplyPoint3x4(rest[v]));
                    if (!float.IsFinite(p.sqrMagnitude)) return;
                    if (count[side]++==0) groups[side]=new Bounds(p,Vector3.zero);
                    else groups[side].Encapsulate(p);
                }
            }
            var difference=groups[0].center-groups[1].center;
            float span=Vector3.Dot(difference,axis);
            if (count.Min()<3 || !(span>1e-5f) || span<.9f*difference.magnitude ||
                groups.Any(g=>g.size.magnitude>=span || g.size.magnitude<span*.02f)) return;
            eyes[row,0]=groups[0].center;
            eyes[row,1]=groups[1].center;
            eyeSource[row]="eyeSkin";
        }

        internal void Register(int row,GameObject subject,Renderer source,MeshRenderer proxy,Mesh mesh)
        {
            string path=Path(subject,source);
            int[] parts=slots[row].Where(key=>key.path==path).Select(key=>key.slot).ToArray();
            bool anchor=anchors[row]?.path==path;
            if (parts.Length==0 && !anchor) return;
            if (source.sharedMaterials.Length!=mesh.subMeshCount || !mesh.isReadable)
                throw Error("expected a readable mesh with one material per submesh on "+path);
            void Check(int slot)
            {
                if (slot>=mesh.subMeshCount || mesh.GetTopology(slot)!=MeshTopology.Triangles || mesh.GetIndexCount(slot)==0)
                    throw Error("missing or non-triangle submesh on "+path);
            }
            foreach (var part in parts) Check(part);
            if (anchor)
            {
                int slot=anchors[row].Value.slot;
                Check(slot);
                EyeCenters(row,subject,source,mesh,slot);
            }
            if (parts.Length==0) return;
            // Never clear a submesh of a shared source. Even the static surface case uses a private copy.
            suppress.Add(()=>
            {
                if (parts.Length==mesh.subMeshCount) { proxy.enabled=false; return; }
                var copy=UnityEngine.Object.Instantiate(mesh);
                hidden.Add(copy);
                foreach (var part in parts)
                    copy.SetSubMesh(part,new SubMeshDescriptor(0,0),MeshUpdateFlags.DontRecalculateBounds);
                proxy.GetComponent<MeshFilter>().sharedMesh=copy;
            });
            found[row]+=parts.Length;
        }

        private readonly List<Mesh> hidden=new();
        private readonly int[] found=new int[2];

        private void EyeCenters(int row,GameObject root,Renderer source,Mesh mesh,int submesh)
        {
            // Explicit iris pair only. A single patch or continuous face is not an eye calibration.
            var points=mesh.vertices;
            var indices=mesh.GetTriangles(submesh);
            var rig=UnityCharacterRig.Resolve(root);
            if (!rig.TryGetValue(Bone.Head,out var head)) throw Error("eye calibration requires a mapped head.");
            Vector3 axis=rig.TryGetValue(Bone.LeftUpperArm,out var l) && rig.TryGetValue(Bone.RightUpperArm,out var r)
                ? (l.position-r.position).normalized : -root.transform.right;
            if (blink[row]!=null)
            {
                MorphCenters(row,source as SkinnedMeshRenderer,indices,head,axis);
                return;
            }
            var groups=new Bounds[2];
            int[] count=new int[2];
            foreach (int index in indices.Distinct())
            {
                var p=source.transform.TransformPoint(points[index]);
                int side=Vector3.Dot(p-head.position,axis)>0 ? 0 : 1;
                if (count[side]++==0) groups[side]=new Bounds(p,Vector3.zero);
                else groups[side].Encapsulate(p);
            }
            var separation=Vector3.Dot(groups[0].center-groups[1].center,axis);
            if (count.Min()<3 || !(separation>1e-5f) || groups.Any(g=>g.size.magnitude>separation*1.3f))
                throw Error("choose a distinct pair of small eye patches.");
            for (int i=0;i<indices.Length;i+=3)
            {
                bool Side(int k)=>Vector3.Dot(source.transform.TransformPoint(points[k])-head.position,axis)>0;
                if (Side(indices[i])!=Side(indices[i+1]) || Side(indices[i])!=Side(indices[i+2]))
                    throw Error("eye surface crosses the midline.");
            }
            eyes[row,0]=groups[0].center;
            eyes[row,1]=groups[1].center;
            eyeSource[row]="explicitSurface";
        }

        // Some exports merge eyes and mouth into one material and lack eye joints.
        // Only use explicitly identified lateral controls. Reconstruct their neutral
        // footprint on the current bones so blinking cannot move the measuring window.
        private void MorphCenters(int row,SkinnedMeshRenderer skin,int[] indices,Transform head,Vector3 axis)
        {
            if (!skin || !skin.sharedMesh || !skin.sharedMesh.isReadable)
                throw Error("blinkPair requires a readable skinned mesh.");
            var mesh=skin.sharedMesh;
            var bones=skin.bones;
            var poses=mesh.bindposes;
            var rest=mesh.vertices;
            var used=indices.ToHashSet();
            var counts=mesh.GetBonesPerVertex();
            var weights=mesh.GetAllBoneWeights();
            if (counts.Length!=rest.Length || poses.Length!=bones.Length)
                throw Error("missing neutral skin binding.");
            int cursor=0;
            for (int v=0;v<rest.Length;v++)
            {
                if (!used.Contains(v)) { cursor+=counts[v]; continue; }
                var p=Vector3.zero;
                float sum=0;
                for (int k=0;k<counts[v];k++)
                {
                    var w=weights[cursor++];
                    if (w.boneIndex<0 || w.boneIndex>=bones.Length || !bones[w.boneIndex])
                        throw Error("invalid neutral skin binding.");
                    p+=bones[w.boneIndex].TransformPoint(poses[w.boneIndex].MultiplyPoint3x4(rest[v]))*w.weight;
                    sum+=w.weight;
                }
                if (!float.IsFinite(p.sqrMagnitude) || !(sum>.99f && sum<1.01f)) throw Error("invalid neutral skin weights.");
                rest[v]=p/sum;
            }
            var delta=new Vector3[rest.Length];
            var patches=new Bounds[2];
            var landmarks=new HashSet<int>();
            foreach (string name in blink[row])
            {
                int shape=mesh.GetBlendShapeIndex(name);
                if (shape<0 || mesh.GetBlendShapeFrameCount(shape)==0) throw Error("missing blinkPair channel "+name);
                mesh.GetBlendShapeFrameVertices(shape,mesh.GetBlendShapeFrameCount(shape)-1,delta,null,null);
                float peak=used.Max(i=>delta[i].sqrMagnitude);
                if (!float.IsFinite(peak) || peak<=0) throw Error("no measurable morph on this submesh.");
                var ids=used.Where(i=>delta[i].sqrMagnitude>=.0004f*peak).ToArray();
                if (ids.Length<3) throw Error("insufficient eye landmarks.");
                var bounds=new Bounds(rest[ids[0]],Vector3.zero);
                foreach (int i in ids) bounds.Encapsulate(rest[i]);
                int side=Vector3.Dot(bounds.center-head.position,axis)>0 ? 0 : 1;
                if (ids.Any(i=>!landmarks.Add(i)) ||
                    ids.Count(i=>Vector3.Dot(rest[i]-head.position,axis)*(side==0 ? 1 : -1)>0)<.9f*ids.Length)
                    throw Error("blinkPair channels overlap or cross the midline.");
                if (eyes[row,side].HasValue) throw Error("the two channels must affect opposite sides.");
                patches[side]=bounds;
                eyes[row,side]=bounds.center;
            }
            float span=Vector3.Dot(patches[0].center-patches[1].center,axis);
            if (!(span>1e-5f) || patches.Any(p=>p.size.magnitude>1.3f*span))
                throw Error("the two channels do not isolate the eye patches.");
            eyeSource[row]="lateralMorphs";
        }

        internal void Project(int row,int pane,Transform group,Camera camera,int size)
        {
            Vector2 Point(int side)
            {
                if (eyes[row,side] is not Vector3 p) return Vector2.zero;
                var v=camera.WorldToViewportPoint(group.TransformPoint(p));
                return v.z>0 ? new Vector2(v.x,v.y)*size : Vector2.zero;
            }
            left[row,pane]=Point(0);
            right[row,pane]=Point(1);
        }

        internal void CheckBindings()
        {
            for (int row=0;row<2;row++)
                if (found[row]!=slots[row].Count || anchors[row].HasValue && !eyes[row,0].HasValue)
                    throw Error("a requested surface is hidden or unavailable.");
        }

        internal void Hide()
        {
            foreach (var hide in suppress) hide();
        }

        internal void Release()
        {
            foreach (var copy in hidden) if (copy) UnityEngine.Object.DestroyImmediate(copy);
        }

        internal JObject Describe(Texture2D sheet,Color32[] full,Color32[] clear,JArray views,bool image)
        {
            int size=sheet.height/3;
            var result=new JObject { ["baseline"]=selectors[0],["candidate"]=selectors[1],
                ["eyeCalibration"]=new JArray(eyeSource),["materialPass"]=clear!=null };
            result["face"]=UnityCharacterAppearance.Measure(full,size,views,left,right,clear);
            result["hair"]=UnityCharacterHairAppearance.Measure(full,size,views,left,right,clear);
            if (clear!=null)
            {
                int stride=size*sheet.width;
                var counts=new JArray();
                for (int row=0;row<2;row++)
                {
                    var perView=new JArray();
                    for (int pane=0;pane<views.Count;pane++)
                    {
                        int count=0;
                        for (int y=0;y<size;y++)
                        for (int x=0;x<size;x++)
                        {
                            int i=(2-row)*stride+y*sheet.width+pane*size+x;
                            var a=full[i];
                            var b=clear[i];
                            if (Math.Max(Math.Abs(a.r-b.r),Math.Max(Math.Abs(a.g-b.g),Math.Abs(a.b-b.b)))>=8) count++;
                        }
                        perView.Add(count);
                    }
                    counts.Add(perView);
                }
                result["affectedPixels"]=counts;
                if (image)
                {
                    result["revealedImageBase64"]=UnityCharacterComparison.Measure(sheet,clear,views,0,true)["imageBase64"];
                }
            }
            return result;
        }
    }
}
