using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Pose=SceneReplay.Unity.Editor.UnityCharacterMotion.Pose;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    // Surface contact is conservative: touching counts. No solid containment or cloth simulation.
    public static class UnityCharacterContacts
    {
        private static ArgumentException Invalid(string message)=>new("shape.character.contacts: "+message);

        /// <summary>Call after pose evaluation. Orthographic observer at frame +Z.
        /// Counts distinct indexed samples, not pixels. Contact includes touching.</summary>
        public static JObject MeasureFrame(SkinnedMeshRenderer target,int slot,
            SkinnedMeshRenderer blocker,int blockerSlot,Transform frame,bool coverage=true)
            =>MeasureFrame(target,slot,blocker,blockerSlot,frame,coverage,null,null);

        // Reuse the posed, frame-relative positions for motion probes without a second bake.
        internal static JObject MeasureFrame(SkinnedMeshRenderer target,int slot,
            SkinnedMeshRenderer blocker,int blockerSlot,Transform frame,bool coverage,
            int[] tipIds,Vector3[] tipPositions)
        {
            if (!target || !blocker || !frame || !target.sharedMesh || !blocker.sharedMesh ||
                slot<0 || slot>=target.sharedMesh.subMeshCount || blockerSlot<0 ||
                blockerSlot>=blocker.sharedMesh.subMeshCount || target==blocker && slot==blockerSlot)
                throw Invalid("select two distinct surfaces and an observation frame.");
            (Vector3[] vertices,int[] triangles,Transform[] owners) Read(SkinnedMeshRenderer skin,int part)
            {
                var mesh=skin.sharedMesh;
                if (mesh.GetTopology(part)!=MeshTopology.Triangles || mesh.GetIndexCount(part)>300000 ||
                    mesh.vertexCount>300000) throw Invalid("expected a bounded triangle surface.");
                var points=UnityCharacterGeometry.Positions(skin,mesh);
                var rotation=Quaternion.Inverse(frame.rotation);
                var origin=frame.position;
                for (int i=0;i<points.Length;i++) points[i]=rotation*(points[i]-origin);
                return (points,mesh.GetTriangles(part),null);
            }
            var left=Read(target,slot);
            var right=Read(blocker,blockerSlot);
            if (tipIds!=null)
                for (int i=0;i<tipIds.Length;i++)
                {
                    if ((uint)tipIds[i]>=right.vertices.Length) throw Invalid("tip no longer on blocker mesh.");
                    tipPositions[i]=right.vertices[tipIds[i]];
                }
            var a=Select(new Region(),left);
            var b=Select(new Region(),right);
            // A small target (e.g. eyes) can only touch a fraction of a large blocker.
            // Partition in place. Keep the entire array for projected coverage below:
            // even triangles far in front of the target may hide it.
            var zone=a[0].box;
            for (int i=1;i<a.Length;i++) zone.Encapsulate(a[i].box);
            int possible=0;
            for (int i=0;i<b.Length;i++)
                if (zone.Intersects(b[i].box))
                {
                    (b[possible],b[i])=(b[i],b[possible]);
                    possible++;
                }
            var search=new Search();
            if (possible!=0)
            {
                var tree=new Node(b,0,possible);
                foreach (var f in a) if (tree.Find(f,b,search)) break;
            }
            if (!coverage) return new JObject { ["intersects"]=search.first>=0,["pairsTested"]=search.tests };
            var ids=left.triangles.Distinct().ToArray();
            if (ids.Length>4096 || (long)ids.Length*b.Length>30000000)
                throw Invalid("use a smaller target region.");
            var covered=new HashSet<int>();
            var bounds=new Bounds(left.vertices[ids[0]],Vector3.zero);
            foreach (var i in ids) bounds.Encapsulate(left.vertices[i]);
            foreach (var face in b)
            {
                var lo=face.box.min;
                var hi=face.box.max;
                if (lo.x>bounds.max.x || hi.x<bounds.min.x || lo.y>bounds.max.y ||
                    hi.y<bounds.min.y || hi.z<=bounds.min.z) continue;
                foreach (var i in ids)
                {
                    var p=left.vertices[i];
                    if (p.x>=lo.x && p.x<=hi.x && p.y>=lo.y && p.y<=hi.y &&
                        p.z<hi.z && face.InFront(p)) covered.Add(i);
                }
            }
            JObject Side(bool positive)
            {
                var group=ids.Where(i=>(left.vertices[i].x>=0)==positive).ToArray();
                return new JObject { ["samples"]=group.Length,["covered"]=group.Count(covered.Contains) };
            }
            return new JObject { ["intersects"]=search.first>=0,["samples"]=ids.Length,
                ["covered"]=covered.Count,["negativeX"]=Side(false),["positiveX"]=Side(true) };
        }

        private sealed class Region
        {
            internal SkinnedMeshRenderer skin;
            internal int? submesh;
            internal HashSet<Transform> bones;
        }

        internal static JObject Check(GameObject root,JToken contacts,Transform[] joints,Pose[] samples,bool measureGrowth)
        {
            if (contacts is not JArray pair || pair.Count!=2)
                throw Invalid("supply two skinned surfaces.");
            var skins=root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            Dictionary<HumanBodyBones,Transform> rig=null;
            Region Resolve(JToken selector)
            {
                var obj=selector as JObject;
                var pathToken=obj==null ? selector : obj["path"];
                if (pathToken?.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)pathToken))
                    throw Invalid("expected a renderer path.");
                string path=(string)pathToken;
                var matches=skins.Where(s=>(s.transform==root.transform ? "." :
                    AnimationUtility.CalculateTransformPath(s.transform,root.transform))==path).ToArray();
                if (matches.Length!=1 || !matches[0].sharedMesh)
                    throw Invalid("missing or ambiguous skinned surface: "+path);
                var region=new Region { skin=matches[0] };
                if (obj==null) return region;
                if (obj.Count!=2) throw Invalid("use path and exactly one of bones or submesh.");
                if (obj["submesh"] is JToken slot)
                {
                    if (slot.Type!=JTokenType.Integer || (double)slot<0 ||
                        (double)slot>=region.skin.sharedMesh.subMeshCount) throw Invalid("invalid submesh index.");
                    region.submesh=(int)slot;
                }
                else
                {
                    if (obj["bones"] is not JArray names || names.Count<1 || names.Count>(int)HumanBodyBones.LastBone)
                        throw Invalid("expected named HumanBodyBones roles.");
                    rig??=UnityCharacterRig.Resolve(root);
                    var bound=region.skin.bones.ToHashSet();
                    region.bones=new HashSet<Transform>();
                    foreach (var name in names)
                        if (name.Type!=JTokenType.String || !Enum.TryParse((string)name,out HumanBodyBones role) ||
                            role.ToString()!=(string)name || !rig.TryGetValue(role,out var bone) ||
                            !bound.Contains(bone) || !region.bones.Add(bone))
                            throw Invalid("expected distinct roles bound to the selected skin.");
                }
                return region;
            }
            var first=Resolve(pair[0]);
            var second=Resolve(pair[1]);
            bool shared=first.skin==second.skin;
            if (shared && !(first.submesh.HasValue && second.submesh.HasValue && first.submesh!=second.submesh) &&
                !(first.bones!=null && second.bones!=null && !first.bones.Overlaps(second.bones)))
                throw Invalid("on one renderer choose two different submeshes or two disjoint sets of bones.");
            var scene=EditorSceneManager.NewPreviewScene();
            try
            {
                var map=UnityCharacterSkeleton.Copy(root.transform,scene);
                for (int i=0;i<joints.Length;i++)
                {
                    var t=map[joints[i]];
                    t.localPosition=samples[i].position;
                    t.localRotation=samples[i].rotation;
                    t.localScale=samples[i].scale;
                }
                // Compare inside the character frame, independent of its placement in a large scene.
                var origin=map[root.transform];
                origin.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                origin.localScale=Vector3.one;
                var left=Bake(first.skin,map,first.bones!=null);
                var right=shared ? left : Bake(second.skin,map,second.bones!=null);
                var a=Select(first,left);
                var b=Select(second,right);
                var tree=new Node(b,0,b.Length);
                var search=new Search { measure=measureGrowth };
                foreach (var face in a)
                    if (tree.Find(face,b,search)) break;
                var report=new JObject { ["paths"]=pair.DeepClone(),["triangles"]=new JArray(a.Length,b.Length),
                    ["intersects"]=search.first>=0,["pairsTested"]=search.tests };
                if (search.first>=0)
                {
                    report["firstTriangle"]=search.first;
                    report["secondTriangle"]=search.second;
                }
                if (measureGrowth)
                {
                    report["peakSeparation"]=search.peak;
                    if (search.peak>0) report["peakTriangles"]=new JArray(search.peakFirst,search.peakSecond);
                }
                return report;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        // Do not use the legacy four-influence view. Equally weighted joints have no unique owner.
        internal static Transform[] Owners(Mesh mesh,Transform[] bones)
        {
            var counts=mesh.GetBonesPerVertex();
            var weights=mesh.GetAllBoneWeights();
            if (counts.Length!=mesh.vertexCount) throw Invalid("missing bone weights.");
            var owners=new Transform[mesh.vertexCount];
            int cursor=0;
            for (int i=0;i<owners.Length;i++)
            {
                float max=0;
                for (int j=0;j<counts[i];j++)
                {
                    var entry=weights[cursor++];
                    if ((uint)entry.boneIndex>=bones.Length || !float.IsFinite(entry.weight))
                        throw Invalid("invalid bone influence.");
                    if (entry.weight<max) continue;
                    owners[i]=entry.weight==max ? null : bones[entry.boneIndex];
                    max=entry.weight;
                }
            }
            return owners;
        }

        private static Face[] Select(Region region,(Vector3[] vertices,int[] triangles,Transform[] owners) surface)
        {
            var (vertices,triangles,owners)=surface;
            int start=0,end=triangles.Length;
            if (region.submesh is int slot)
            {
                var mesh=region.skin.sharedMesh;
                for (int i=0;i<slot;i++) start+=(int)mesh.GetIndexCount(i);
                end=start+(int)mesh.GetIndexCount(slot);
            }
            var faces=new List<Face>((end-start)/3);
            for (int i=start;i<end;i+=3)
            {
                int a=triangles[i],b=triangles[i+1],c=triangles[i+2];
                if (owners!=null && !(region.bones.Contains(owners[a]) && region.bones.Contains(owners[b]) &&
                    region.bones.Contains(owners[c]))) continue;
                var face=new Face(i/3,vertices[a],vertices[b],vertices[c]);
                if (face.normal.sqrMagnitude>0) faces.Add(face);
            }
            if (faces.Count==0) throw Invalid("no usable triangles in selected region.");
            return faces.ToArray();
        }

        private static (Vector3[] vertices,int[] triangles,Transform[] owners) Bake(
            SkinnedMeshRenderer source,Dictionary<Transform,Transform> map,bool partition)
        {
            var mesh=source.sharedMesh;
            long indices=0;
            for(int i=0;i<mesh.subMeshCount;i++)
            {
                if (mesh.GetTopology(i)!=MeshTopology.Triangles) throw Invalid("only triangle surfaces are supported.");
                indices+=mesh.GetIndexCount(i);
            }
            if (mesh.vertexCount>300000 || indices>300000)
                throw Invalid("limit each surface to 300000 vertices and 100000 triangles.");
            var copy=map[source.transform].gameObject.AddComponent<SkinnedMeshRenderer>();
            copy.enabled=false;
            copy.sharedMesh=mesh;
            copy.bones=source.bones.Select(b=>map[b]).ToArray();
            copy.rootBone=source.rootBone ? map[source.rootBone] : null;
            copy.quality=source.quality;
            for(int i=0;i<mesh.blendShapeCount;i++) copy.SetBlendShapeWeight(i,source.GetBlendShapeWeight(i));
            var baked=new Mesh();
            try
            {
                copy.BakeMesh(baked,false);
                var vertices=baked.vertices;
                var matrix=copy.transform.localToWorldMatrix;
                for(int i=0;i<vertices.Length;i++)
                {
                    vertices[i]=matrix.MultiplyPoint3x4(vertices[i]);
                    if (!float.IsFinite(vertices[i].sqrMagnitude)) throw Invalid("non-finite sampled vertex.");
                }
                var triangles=baked.triangles;
                if (triangles.Length!=indices) throw Invalid("baking changed the triangle count.");
                return (vertices,triangles,partition ? Owners(mesh,source.bones) : null);
            }
            finally { Object.DestroyImmediate(baked); }
        }

        internal sealed class Search
        {
            internal int budget=2000000,tests,first=-1,second,peakFirst,peakSecond;
            internal int maxTests=200000;
            // Optional whole-body scan. A zero-gap touch must not mask a later crossing.
            internal bool body,near,crossing;
            internal int seamTouches,nearTouches;
            internal int[] firstIndices,secondIndices;
            internal Vector3[] firstRest,secondRest;
            internal bool measure;
            internal float peak;

            internal bool Boundary(in Face a,in Face b)
            {
                int shared=0;
                for (int i=0;i<3;i++)
                    for (int j=0;j<3;j++)
                    {
                        int x=firstIndices[3*a.index+i],y=secondIndices[3*b.index+j];
                        // UV/hard-normal seams can split an index. Both the source points
                        // and the posed points must agree, not just two animated positions.
                        if ((firstRest[x]-secondRest[y]).sqrMagnitude>1e-12f ||
                            (a.Corner(i)-b.Corner(j)).sqrMagnitude>1e-12f) continue;
                        shared++;
                        break;
                    }
                // An independent layer may simply be a coincident copy. Keep that contact.
                return shared==2 || shared==1 && firstRest==secondRest;
            }
        }

        // Split the second surface by the widest axis. A budget failure never reports a clear sample.
        internal sealed class Node
        {
            private Bounds box;
            private readonly int start,end;
            private readonly Node left,right;

            internal Node(Face[] faces,int start,int end)
            {
                this.start=start;
                this.end=end;
                var bounds=faces[start].box;
                for(int i=start+1;i<end;i++) bounds.Encapsulate(faces[i].box);
                box=bounds;
                if (end-start<=8) return;
                var size=box.size;
                int axis=size.x>size.y ? 0 : 1;
                if (size.z>size[axis]) axis=2;
                Array.Sort(faces,start,end-start,Comparer<Face>.Create((a,b)=>
                    a.box.center[axis].CompareTo(b.box.center[axis])));
                int middle=(start+end)/2;
                left=new Node(faces,start,middle);
                right=new Node(faces,middle,end);
            }

            // The face array retains its sorted order between poses. Refit leaves first
            // so even large bone rotations cannot invalidate the broad phase.
            internal void Refit(Face[] faces)
            {
                if (left==null)
                {
                    box=faces[start].box;
                    for (int i=start+1;i<end;i++) box.Encapsulate(faces[i].box);
                    return;
                }
                left.Refit(faces);
                right.Refit(faces);
                box=left.box;
                box.Encapsulate(right.box);
            }

            internal bool FindPair(Node other,Face[] a,Face[] b,Search search)
            {
                if (--search.budget<0) throw Invalid("surface pair search exceeded its budget.");
                if (!box.Intersects(other.box)) return false;
                if (left==null)
                {
                    for (int i=start;i<end;i++)
                        if (a[i].normal.sqrMagnitude>0 && other.Find(a[i],b,search)) return true;
                    return false;
                }
                if (other.left!=null && other.end-other.start>end-start)
                    return FindPair(other.left,a,b,search) || FindPair(other.right,a,b,search);
                return left.FindPair(other,a,b,search) || right.FindPair(other,a,b,search);
            }

            // Return true only when a first-hit query can stop. Measuring the peak needs both branches.
            internal bool Find(in Face face,Face[] faces,Search search)
            {
                if (--search.budget<0) throw Invalid("surface pair search exceeded its budget.");
                if (!box.Intersects(face.box)) return false;
                if (left!=null) return left.Find(face,faces,search) || right.Find(face,faces,search);
                for(int i=start;i<end;i++)
                {
                    if (!faces[i].box.Intersects(face.box)) continue;
                    if (faces[i].normal.sqrMagnitude==0) continue;
                    if (++search.tests>search.maxTests) throw Invalid("too many overlapping triangle pairs.");
                    if (!face.Intersects(faces[i],out float distance)) continue;
                    if (search.body)
                    {
                        if (distance>0)
                        {
                            search.crossing=true;
                            search.first=face.index;
                            search.second=faces[i].index;
                            return true;
                        }
                        if (search.Boundary(face,faces[i])) { search.seamTouches++; continue; }
                        if (search.near) { search.nearTouches++; continue; }
                    }
                    if (search.first<0)
                    {
                        search.first=face.index;
                        search.second=faces[i].index;
                    }
                    if (search.body) continue;
                    if (!search.measure) return true;
                    if (!float.IsFinite(distance)) throw Invalid("invalid triangle separation.");
                    if (distance<=search.peak) continue;
                    search.peak=distance;
                    search.peakFirst=face.index;
                    search.peakSecond=faces[i].index;
                }
                return false;
            }
        }

        internal readonly struct Face
        {
            internal readonly int index;
            internal readonly Bounds box;
            internal readonly Vector3 normal;
            private readonly Vector3 a,b,c;

            internal Face(int index,Vector3 a,Vector3 b,Vector3 c)
            {
                this.index=index;
                this.a=a;
                this.b=b;
                this.c=c;
                normal=Vector3.Cross(b-a,c-a);
                var bounds=new Bounds(a,Vector3.zero);
                bounds.Encapsulate(b);
                bounds.Encapsulate(c);
                bounds.Expand(.000002f);
                box=bounds;
            }

            private Vector3 Edge(int i)=>i==0 ? b-a : i==1 ? c-b : a-c;
            internal Vector3 Corner(int i)=>i==0 ? a : i==1 ? b : c;

            internal bool InFront(Vector3 p)
            {
                var u=b-a; var v=c-a; var q=p-a;
                float det=u.x*v.y-u.y*v.x;
                if (det==0) return false;
                float x=(q.x*v.y-q.y*v.x)/det;
                float y=(q.y*u.x-q.x*u.y)/det;
                return x>=0 && y>=0 && x+y<=1 && x*u.z+y*v.z>q.z;
            }

            private bool Separated(Vector3 axis,in Face other,ref float distance)
            {
                float length=axis.magnitude;
                if (length==0) return false;
                axis/=length;
                float y=Vector3.Dot(axis,b-a),z=Vector3.Dot(axis,c-a);
                float u=Vector3.Dot(axis,other.a-a),v=Vector3.Dot(axis,other.b-a),w=Vector3.Dot(axis,other.c-a);
                // Translation along this unit axis to separate the two triangles. An interval
                // contained by another must travel to an endpoint, not just its own width.
                const float tolerance=.000001f;
                float maxA=Mathf.Max(0,Mathf.Max(y,z)),minA=Mathf.Min(0,Mathf.Min(y,z));
                float maxB=Mathf.Max(u,Mathf.Max(v,w)),minB=Mathf.Min(u,Mathf.Min(v,w));
                if (maxA+tolerance<minB || maxB+tolerance<minA) return true;
                float gap=Mathf.Min(maxA-minB,maxB-minA);
                if (!float.IsFinite(gap)) throw Invalid("invalid triangle projection.");
                distance=Mathf.Min(distance,gap<=tolerance ? 0 : gap);
                return false;
            }

            // A local pair measurement only. Coplanar/touching faces require zero separation.
            internal bool Intersects(in Face other,out float distance)
            {
                distance=float.PositiveInfinity;
                if (Separated(normal,other,ref distance) || Separated(other.normal,other,ref distance)) return false;
                for(int i=0;i<3;i++)
                {
                    // In-plane edge normals are essential when both faces share a plane.
                    var edge=Edge(i);
                    if (Separated(Vector3.Cross(normal,edge),other,ref distance) ||
                        Separated(Vector3.Cross(other.normal,other.Edge(i)),other,ref distance)) return false;
                    for(int j=0;j<3;j++)
                        if (Separated(Vector3.Cross(edge,other.Edge(j)),other,ref distance)) return false;
                }
                return true;
            }
        }
    }
}
