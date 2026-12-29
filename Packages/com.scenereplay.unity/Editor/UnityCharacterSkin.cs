using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Inspect live blend weights and immutable mesh skinning data without baking a pose.</summary>
    public static class UnityCharacterSkin
    {
        /// <summary>Estimate the chin on a dedicated face mesh, then verify coverage.
        /// Supply eye height and cheek half-width in head bind coordinates.</summary>
        public static (int slot,float chinY) MeasureFaceSurface(SkinnedMeshRenderer skin,Transform head,
            float eyeY,float halfWidth)
        {
            if (!skin || !head || !skin.sharedMesh || !skin.sharedMesh.isReadable ||
                !float.IsFinite(eyeY) || !float.IsFinite(halfWidth) || halfWidth<=0)
                throw new ArgumentException("shape.skin.face: invalid landmarks or mesh.");
            var mesh=skin.sharedMesh;
            int index=Array.IndexOf(skin.bones,head);
            if (index<0 || index>=mesh.bindposes.Length || mesh.vertexCount>1000000)
                throw new ArgumentException("shape.skin.face: invalid binding.");
            var bind=mesh.bindposes[index];
            float chin=float.PositiveInfinity;
            foreach (var v in mesh.vertices)
            {
                var p=bind.MultiplyPoint3x4(v);
                if (Mathf.Abs(p.x)<=.2f*halfWidth && p.z>.65f*halfWidth)
                    chin=Math.Min(chin,p.y);
            }
            float proportion=(eyeY-chin)/halfWidth;
            if (!float.IsFinite(proportion) || proportion<.75f || proportion>2.25f)
                throw new ArgumentException("shape.skin.face: check chin on a dedicated facial mesh.");
            return (ResolveFaceSlot(skin,head,eyeY,chin,halfWidth),chin);
        }

        /// <summary>Resolve a separate face surface by bilateral cheek and central chin coverage.
        /// Fails closed when the supplied landmarks match zero or multiple submeshes.</summary>
        public static int ResolveFaceSlot(SkinnedMeshRenderer skin,Transform head,float eyeY,float chinY,float halfWidth)
        {
            float h=eyeY-chinY;
            if (!skin || !head || !skin.sharedMesh || !skin.sharedMesh.isReadable ||
                !float.IsFinite(h) || h<=0 || !float.IsFinite(halfWidth) || halfWidth<=0)
                throw new ArgumentException("shape.skin.face: invalid mesh or landmarks.");
            var m=skin.sharedMesh;
            var bones=skin.bones;
            int bone=Array.IndexOf(bones,head);
            if (bone<0 || Array.LastIndexOf(bones,head)!=bone || bones.Length!=m.bindposes.Length ||
                m.vertexCount>1000000)
                throw new ArgumentException("shape.skin.face: expected one bound head.");
            var bind=m.bindposes[bone];
            var points=m.vertices;
            int candidate=-1;
            for (int slot=0;slot<m.subMeshCount;slot++)
            {
                int chin=0,left=0,right=0;
                foreach (var i in new HashSet<int>(m.GetIndices(slot)))
                {
                    var p=bind.MultiplyPoint3x4(points[i]);
                    float t=(p.y-chinY)/h,x=p.x/halfWidth;
                    if (p.z<h*.35f) continue;
                    if (Mathf.Abs(t)<.1f && Mathf.Abs(x)<.28f) chin++;
                    if (t<.35f || t>.75f || Mathf.Abs(x)>1.15f) continue;
                    if (x<-.55f) left++;
                    if (x>.55f) right++;
                }
                if (chin<3 || left<3 || right<3) continue;
                if (candidate>=0) throw new ArgumentException("shape.skin.face: multiple matching surfaces.");
                candidate=slot;
            }
            if (candidate<0) throw new ArgumentException("shape.skin.face: no matching surface.");
            return candidate;
        }

        /// <summary>Y-up, Z-forward head bind space. Positive cheek/jaw inset narrows the
        /// silhouette; positive chin drop lengthens it. Blend shape deltas remain additive.</summary>
        public static Mesh FaceContourCopy(SkinnedMeshRenderer skin,Transform head,int faceSlot,
            float eyeY,float chinY,float halfWidth,float cheekInset,float jawInset,float chinDrop)
        {
            float h=eyeY-chinY;
            if (!skin || !head || !skin.sharedMesh || !float.IsFinite(h) || h<=0 ||
                !float.IsFinite(halfWidth) || halfWidth<=0 || !float.IsFinite(cheekInset+jawInset+chinDrop) ||
                Mathf.Abs(cheekInset)>.18f*halfWidth || Mathf.Abs(jawInset)>.18f*halfWidth ||
                Mathf.Abs(chinDrop)>.12f*h)
                throw new ArgumentException("shape.skin.face: check landmarks and offsets.");
            var mesh=skin.sharedMesh;
            if (faceSlot<0 || faceSlot>=mesh.subMeshCount || !mesh.isReadable || mesh.vertexCount>1000000)
                throw new ArgumentException("shape.skin.face: expected a readable face surface.");
            var allowed=new HashSet<int>(mesh.GetIndices(faceSlot));
            for (int i=0;i<mesh.subMeshCount;i++)
                if (i!=faceSlot) allowed.ExceptWith(mesh.GetIndices(i));
            float Ramp(float a,float b,float x)=>Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,x));
            Vector3 Field(Vector3 p)
            {
                float t=(p.y-chinY)/h,x=Mathf.Abs(p.x)/halfWidth;
                float front=Ramp(.05f,.42f,p.z/h);
                float cheek=Ramp(.26f,.56f,t)*Ramp(.8f,.56f,t)*Ramp(.44f,.82f,x);
                float jaw=Ramp(.02f,.26f,t)*Ramp(.54f,.26f,t)*Ramp(.32f,.62f,x);
                float chin=Ramp(.27f,0,t)*Ramp(.72f,.22f,x);
                return front*new Vector3(-Mathf.Sign(p.x)*(cheekInset*cheek+jawInset*jaw),-chinDrop*chin,0);
            }
            return OffsetCore(skin,head,Field,Mathf.Max(h,halfWidth)*.4f,allowed);
        }

        /// <summary>Return a caller-owned copy. The offset field receives bind-space positions
        /// relative to the selected joint, in joint coordinates. Authored shading is preserved.</summary>
        public static Mesh OffsetCopy(SkinnedMeshRenderer skin,Transform anchor,
            Func<Vector3,Vector3> offset,float maxDistance)=>OffsetCore(skin,anchor,offset,maxDistance,null);

        private static Mesh OffsetCore(SkinnedMeshRenderer skin,Transform anchor,
            Func<Vector3,Vector3> offset,float maxDistance,HashSet<int> allowed)
        {
            if (!skin || !anchor || !skin.sharedMesh || offset==null || !float.IsFinite(maxDistance) || maxDistance<=0)
                throw new ArgumentException("shape.skin.offset: specify mesh, joint, field and displacement budget.");
            var source=skin.sharedMesh;
            if (!source.isReadable || (allowed==null && source.blendShapeCount!=0) || source.vertexCount>1000000)
                throw new ArgumentException("shape.skin.offset: require readable unshaped mesh up to 1M vertices.");
            var bones=skin.bones;
            int index=Array.IndexOf(bones,anchor);
            if (index<0 || Array.LastIndexOf(bones,anchor)!=index || source.bindposes.Length!=bones.Length)
                throw new ArgumentException("shape.skin.offset: expected a unique bound anchor.");
            var bind=source.bindposes[index];
            if (!float.IsFinite(bind.determinant) || bind.determinant==0)
                throw new ArgumentException("shape.skin.offset: invalid bind matrix.");
            var inverse=bind.inverse;
            var points=source.vertices;
            bool moved=false;
            for (int i=0;i<points.Length;i++)
            {
                if (allowed!=null && !allowed.Contains(i)) continue;
                var delta=offset(bind.MultiplyPoint3x4(points[i]));
                if (!float.IsFinite(delta.sqrMagnitude) || delta.magnitude>maxDistance)
                    throw new ArgumentException("shape.skin.offset: displacement outside budget.");
                var next=points[i]+inverse.MultiplyVector(delta);
                if (!float.IsFinite(next.sqrMagnitude))
                    throw new ArgumentException("shape.skin.offset: invalid vertex.");
                moved|=next!=points[i];
                points[i]=next;
            }
            if (!moved) throw new ArgumentException("shape.skin.offset: no affected vertices.");
            var copy=UnityEngine.Object.Instantiate(source);
            try
            {
                copy.vertices=points;
                copy.RecalculateBounds();
                return copy;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(copy);
                throw;
            }
        }

        /// <summary>Separate hanging locks on a private short-hair copy. Match split surfaces
        /// by coincident vertices below the crown, without welding the actual mesh.</summary>
        public static Mesh LayeredHairCopy(SkinnedMeshRenderer skin,Transform head,float span,
            float stagger,float sweep,float depth)
        {
            if (!float.IsFinite(span) || span<=0 || !float.IsFinite(stagger+sweep+depth) ||
                new Vector3(stagger,sweep,depth).magnitude>.2f*span)
                throw new ArgumentException("shape.skin.layers: displacement budget exceeds 20% of head height.");
            if (!skin || !skin.sharedMesh || !head || !skin.sharedMesh.isReadable ||
                skin.sharedMesh.vertexCount>1000000 || skin.sharedMesh.blendShapeCount!=0)
                throw new ArgumentException("shape.skin.layers: supply a readable hair mesh without morphs.");
            var source=skin.sharedMesh;
            int bone=Array.IndexOf(skin.bones,head);
            if (bone<0 || bone>=source.bindposes.Length)
                throw new ArgumentException("shape.skin.layers: missing head binding.");
            var bind=source.bindposes[bone];
            var vertices=source.vertices;
            var parents=new int[vertices.Length];
            int Find(int a)
            {
                while (parents[a]!=a) { parents[a]=parents[parents[a]]; a=parents[a]; }
                return a;
            }
            var seams=new Dictionary<Vector3,int>();
            for (int i=0;i<vertices.Length;i++)
            {
                parents[i]=i;
                vertices[i]=bind.MultiplyPoint3x4(vertices[i]);
                if (vertices[i].y>=span*.58f) continue;
                if (seams.TryGetValue(vertices[i],out int other)) parents[i]=other;
                else seams.Add(vertices[i],i);
            }
            for (int slot=0;slot<source.subMeshCount;slot++)
                if (source.GetTopology(slot)!=MeshTopology.Triangles)
                    throw new ArgumentException("shape.skin.layers: triangle surfaces required.");
            var triangles=source.triangles;
            for (int i=0;i<triangles.Length;i+=3)
            {
                int root=Find(triangles[i]);
                parents[Find(triangles[i+1])]=root;
                parents[Find(triangles[i+2])]=root;
            }
            var tips=new Dictionary<int,Vector3>();
            for (int i=0;i<vertices.Length;i++)
            {
                int root=Find(i);
                var p=vertices[i];
                if (!tips.TryGetValue(root,out var tip) || p.y<tip.y ||
                    (p.y==tip.y && (p.x<tip.x || p.x==tip.x && p.z<tip.z))) tips[root]=p;
            }
            var shifts=new Dictionary<Vector3,Vector3>();
            for (int i=0;i<vertices.Length;i++)
            {
                var p=vertices[i];
                var tip=tips[Find(i)]/span;
                float falloff=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.58f,tip.y,p.y/span));
                float front=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.02f,.26f,tip.z));
                front*=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.28f,.14f,Mathf.Abs(tip.x)));
                float phase=tip.x*48+tip.z*28+tip.y*17;
                float layer=.5f+.5f*Mathf.Sin(phase);
                shifts[p]=front*falloff*new Vector3(sweep*Mathf.Cos(phase),stagger*layer,depth*layer);
            }
            return OffsetCopy(skin,head,p=>shifts[p],span*.21f);
        }

        /// <summary>Short layered hair in a Y-up, Z-forward head bind frame. Supply the
        /// chin-to-crown span and signed distances in joint units. Returns a private mesh.</summary>
        public static Mesh ShortHairCopy(SkinnedMeshRenderer skin,Transform head,float span,
            float sideTrim,float sideFlare,float crownVolume,float napeLength,
            Vector3 fringeShift,float fringeVariation,float budget)
        {
            if (!float.IsFinite(span) || span<=0 || !float.IsFinite(budget) || budget>span*.4f)
                throw new ArgumentException("shape.skin.hair: invalid head span or budget.");
            float Ramp(float start,float end,float value)=>
                Mathf.SmoothStep(0,1,Mathf.InverseLerp(start,end,value));
            return OffsetCopy(skin,head,p=>
            {
                var q=p/span;
                float x=Mathf.Abs(q.x),y=q.y,z=q.z;
                float side=Ramp(.12f,.248f,x)*Ramp(.46f,-.088f,y)*Ramp(-.156f,.06f,z);
                float temple=Ramp(.196f,.28f,x)*Ramp(.28f,-.104f,y)*
                    Ramp(-.28f,-.112f,z)*Ramp(.1f,0,z);
                float back=Ramp(-.072f,-.22f,z)*Ramp(.324f,-.1f,y);
                float crown=Ramp(.376f,.6f,y)*Ramp(.772f,.58f,y)*Ramp(.192f,.36f,x);
                float fringe=Ramp(.208f,.336f,z)*Ramp(.624f,.14f,y);
                float lift=sideTrim*(side+.41f*temple)-napeLength*back;
                float flare=sideFlare*side*(.43f+.57f*Ramp(.24f,-.04f,y))+crownVolume*crown;
                float variation=fringeVariation*Mathf.Sin(35*q.x+6*y);
                return new Vector3(flare*Mathf.Sign(q.x),lift,0)+fringe*(fringeShift+Vector3.up*variation);
            },budget);
        }

        private sealed class Budget
        {
            internal int Bones=32768, Shapes=8192, Frames=65536, Vertices=4000000, Influences=16000000;

            internal static void Spend(ref int remaining,int count)
            {
                if (count<0 || count>remaining)
                    throw new ArgumentException("shape.skin.limit: narrow the selection to a smaller character.");
                remaining-=count;
            }
        }

        public static JObject Analyze(GameObject root,bool includeBindings=true)
        {
            if (root==null) throw new ArgumentNullException(nameof(root));
            var renderers=root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (renderers.Length>512) throw new ArgumentException("shape.skin.limit: too many skinned renderers.");
            var budget=new Budget();
            var skins=new JArray();
            bool valid=true;
            foreach (var renderer in renderers)
            {
                var row=Describe(renderer.transform,root.transform);
                var issues=new JArray();
                var shapes=new JArray();
                var bones=new JArray();
                var materials=new JArray();
                var colors=new JArray();
                foreach (var material in renderer.sharedMaterials)
                {
                    materials.Add(material==null ? JValue.CreateNull() : new JValue(material.name));
                    colors.Add(new JValue(UnitySurfaceStyle.Albedo(material)));
                }
                row["materials"]=materials;
                row["baseColors"]=colors;
                row["issues"]=issues;
                row["blendShapes"]=shapes;
                if (includeBindings) row["bones"]=bones;
                var mesh=renderer.sharedMesh;
                if (mesh==null) issues.Add("missing mesh");
                else
                {
                    row["mesh"]=mesh.name;
                    row["vertices"]=mesh.vertexCount;
                    row["readable"]=mesh.isReadable;
                    if (mesh.vertexCount==0) issues.Add("empty mesh");
                    Budget.Spend(ref budget.Vertices,mesh.vertexCount);
                    InspectShapes(renderer,mesh,shapes,issues,budget);
                    var rootBone=renderer.rootBone;
                    if (rootBone!=null)
                    {
                        if (!rootBone.IsChildOf(root.transform)) issues.Add("root bone outside selection");
                        else row["rootBone"]=Describe(rootBone,root.transform);
                    }
                    try
                    {
                        var targets=renderer.bones;
                        // GetBindposes and the two weight views borrow mesh storage. No allocator owns a copy.
                        var poses=mesh.GetBindposes();
                        int count=Math.Max(targets.Length,poses.Length);
                        Budget.Spend(ref budget.Bones,count);
                        row["boneCount"]=targets.Length;
                        row["bindPoseCount"]=poses.Length;
                        if (targets.Length!=poses.Length) issues.Add("bone and bind pose counts differ");
                        for (int i=0;i<count;i++)
                        {
                            var target=i<targets.Length ? targets[i] : null;
                            bool inside=target!=null && target.IsChildOf(root.transform);
                            JObject bone=null;
                            if (includeBindings)
                            {
                                bone=inside ? Describe(target,root.transform) : new JObject();
                                bone["index"]=i;
                                bones.Add(bone);
                            }
                            if (target==null) issues.Add("missing bone "+i);
                            else if (!inside) issues.Add("bone outside selection "+i);
                            if (i<poses.Length)
                            {
                                var pose=poses[i];
                                if (includeBindings)
                                {
                                    var values=new JArray();
                                    for (int r=0;r<4;r++)
                                        for (int c=0;c<4;c++)
                                            values.Add(Number(pose[r,c]));
                                    bone["bindPose"]=values;
                                }
                                if (!float.IsFinite(pose.determinant) || pose.determinant==0 ||
                                    Mathf.Abs(pose.m30)+Mathf.Abs(pose.m31)+Mathf.Abs(pose.m32)+Mathf.Abs(pose.m33-1)>1e-5f)
                                    issues.Add("invalid bind pose "+i);
                            }
                        }
                        row["weights"]=InspectWeights(mesh,targets.Length,count>0,issues,budget);
                        if (count==0 && shapes.Count==0) issues.Add("no skin or blend shape channels");
                    }
                    catch (Exception ex) when (ex is UnityException || ex is InvalidOperationException)
                    {
                        issues.Add("cannot read mesh skin data: "+ex.Message);
                    }
                }
                row["valid"]=issues.Count==0;
                valid &= issues.Count==0;
                skins.Add(row);
            }
            return new JObject { ["valid"]=valid, ["skins"]=skins, ["bindingsIncluded"]=includeBindings };
        }

        private static JObject Describe(Transform t,Transform root) => new() {
            ["id"]=UnitySessionId.Selector(t), ["name"]=t.name,
            ["path"]=AnimationUtility.CalculateTransformPath(t,root)
        };

        private static JToken Number(float n) => float.IsFinite(n) ? new JValue(n) : JValue.CreateNull();

        private static void InspectShapes(SkinnedMeshRenderer renderer,Mesh mesh,JArray shapes,JArray issues,Budget budget)
        {
            Budget.Spend(ref budget.Shapes,mesh.blendShapeCount);
            var names=new HashSet<string>(StringComparer.Ordinal);
            for (int i=0;i<mesh.blendShapeCount;i++)
            {
                string name=mesh.GetBlendShapeName(i);
                float weight=renderer.GetBlendShapeWeight(i);
                int count=mesh.GetBlendShapeFrameCount(i);
                Budget.Spend(ref budget.Frames,count);
                var frames=new JArray();
                // Neutral (zero) is available even if the mesh has only a single 100% frame.
                float min=0, max=0, previous=float.NegativeInfinity;
                bool valid=!string.IsNullOrWhiteSpace(name) && names.Add(name) && count>0 && float.IsFinite(weight);
                for (int j=0;j<count;j++)
                {
                    float value=mesh.GetBlendShapeFrameWeight(i,j);
                    frames.Add(Number(value));
                    if (!float.IsFinite(value) || value<=previous) valid=false;
                    else
                    {
                        min=Math.Min(min,value);
                        max=Math.Max(max,value);
                    }
                    previous=value;
                }
                if (!valid) issues.Add("invalid or ambiguous blend shape "+i);
                shapes.Add(new JObject { ["index"]=i, ["name"]=name, ["weight"]=Number(weight),
                    ["min"]=min, ["max"]=max, ["frameWeights"]=frames, ["extrapolated"]=weight<min || weight>max });
            }
        }

        private static JObject InspectWeights(Mesh mesh,int boneCount,bool bound,JArray issues,Budget budget)
        {
            // Mesh.boneWeights truncates to four influences and can hide corrupt tail indices.
            var counts=mesh.GetBonesPerVertex();
            var weights=mesh.GetAllBoneWeights();
            Budget.Spend(ref budget.Influences,weights.Length);
            int cursor=0, max=0, overFour=0, unweighted=0, badSums=0, badIndices=0, badValues=0, duplicates=0;
            double error=0;
            var visited=new int[boneCount];
            bool required=bound || weights.Length!=0;
            bool layout=counts.Length==mesh.vertexCount || (!required && counts.Length==0);
            for (int i=0;layout && i<counts.Length;i++)
            {
                int count=counts[i];
                if (count>weights.Length-cursor) { layout=false; break; }
                if (count==0)
                {
                    if (required) unweighted++;
                    continue;
                }
                max=Math.Max(max,count);
                if (count>4) overFour++;
                double sum=0;
                for (int j=0;j<count;j++)
                {
                    var influence=weights[cursor++];
                    int index=influence.boneIndex;
                    if (index<0 || index>=boneCount) badIndices++;
                    else if (visited[index]==i+1) duplicates++;
                    else visited[index]=i+1;
                    if (!float.IsFinite(influence.weight) || influence.weight<=0 || influence.weight>1) badValues++;
                    else sum+=influence.weight;
                }
                double deviation=Math.Abs(1-sum);
                error=Math.Max(error,deviation);
                // Allow one unit of 16-bit normalized quantization per influence.
                if (deviation>Math.Max(0.0001,count/65535.0)) badSums++;
            }
            if (!layout || cursor!=weights.Length) issues.Add("weight counts do not match vertices or influences");
            if (unweighted>0) issues.Add("unweighted vertices");
            if (badIndices>0) issues.Add("bone index outside palette");
            if (badValues>0) issues.Add("invalid influence weight");
            if (badSums>0) issues.Add("unnormalized vertex weights");
            if (duplicates>0) issues.Add("duplicate bone influences");
            return new JObject {
                ["influences"]=weights.Length, ["maxInfluences"]=max, ["overFourVertices"]=overFour,
                ["unweightedVertices"]=unweighted, ["invalidIndices"]=badIndices, ["invalidWeights"]=badValues,
                ["duplicateInfluences"]=duplicates, ["unnormalizedVertices"]=badSums, ["maxSumError"]=error
            };
        }
    }
}
