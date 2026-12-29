using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    // Evidence for a sampled line of sight, independent of colliders and camera state.
    internal sealed class UnitySceneSight
    {
        private readonly Vector3 eye;
        private readonly Dictionary<Transform,Body> bodies=new();
        private readonly Dictionary<Transform,(Vector3 point,int tests)> evidence=new();
        private int remaining=8000000;

        private sealed class Body
        {
            internal Bounds Box;
            internal Bounds LocalBox;
            internal Matrix4x4 Frame;
            internal readonly List<Face> Faces=new();
            private const int BlockSize=32;
            private readonly List<Bounds> blocks=new();

            internal void Add(Vector3 a,Vector3 b,Vector3 c)
            {
                if (Faces.Count%BlockSize==0) blocks.Add(new Bounds(a,Vector3.zero));
                var box=blocks[blocks.Count-1];
                box.Encapsulate(a);
                box.Encapsulate(b);
                box.Encapsulate(c);
                blocks[blocks.Count-1]=box;
                Faces.Add(new Face(a,b,c));
            }

            internal float Hit(Vector3 eye,Vector3 segment,bool any,ref int remaining)
            {
                float best=float.PositiveInfinity;
                var ray=new Ray(eye,segment);
                float length=segment.magnitude;
                for (int i=0;i<blocks.Count;i++)
                {
                    if (blocks.Count>4 && length>1e-5f)
                    {
                        if (--remaining<0) throw Limit();
                        var box=blocks[i];
                        // Bounds only discard distant blocks. Keep boundary and planar hits.
                        float pad=1e-5f+1e-6f*(length+box.center.magnitude);
                        box.Expand(pad*2);
                        if (!box.Contains(eye) && (!box.IntersectRay(ray,out float entry) ||
                            entry>length*1.00001f+pad)) continue;
                    }
                    int end=Math.Min(Faces.Count,(i+1)*BlockSize);
                    for (int j=i*BlockSize;j<end;j++)
                    {
                        if (--remaining<0) throw Limit();
                        best=Mathf.Min(best,Faces[j].Hit(eye,segment));
                        if (any && best<=1) return best;
                    }
                }
                return best;
            }
        }

        private readonly struct Face
        {
            private readonly Vector3 a,ab,ac;
            internal Face(Vector3 a,Vector3 b,Vector3 c)
            {
                this.a=a;
                ab=b-a;
                ac=c-a;
            }
            internal Vector3 Center=>a+(ab+ac)/3;

            // Two-sided Möller-Trumbore. Distance is a fraction of the segment.
            internal float Hit(Vector3 start,Vector3 segment)
            {
                var p=Vector3.Cross(segment,ac);
                float det=Vector3.Dot(ab,p);
                if (det==0) return float.PositiveInfinity;
                var t=start-a;
                float u=Vector3.Dot(t,p)/det;
                if (u < -1e-6f || u > 1.000001f) return float.PositiveInfinity;
                var q=Vector3.Cross(t,ab);
                float v=Vector3.Dot(segment,q)/det;
                if (v < -1e-6f || u+v > 1.000001f) return float.PositiveInfinity;
                float hit=Vector3.Dot(ac,q)/det;
                return hit>0 ? hit : float.PositiveInfinity;
            }
        }

        private static ArgumentException Limit()=>new(
            "shape.scene.sightLimit: narrow the root or selection (4096 meshes, 1000000 vertices, 500000 faces, 8000000 ray tests).");

        internal UnitySceneSight(GameObject root,Vector3 eye,ref Hash128 revision,
            Dictionary<Transform,Vector3> offsets=null)
        {
            this.eye=eye;
            revision.Append("visibleFrom");
            revision.Append(ref eye);
            int vertices=1000000,faces=500000,slots=16384;
            // Include blockers outside the name/role/spatial filters in both the test and revision.
            foreach (var node in UnitySceneFleet.Traverse(root))
            {
                if (!UnitySceneFleet.Surface(node,out _)) continue;
                var mesh=node.GetComponent<MeshFilter>().sharedMesh;
                if (bodies.Count>=4096 || (vertices-=mesh.vertexCount)<0 || (slots-=mesh.subMeshCount)<0)
                    throw Limit();
                var body=new Body();
                bodies.Add(node,body);
                UnitySessionId.Append(ref revision,node);
                var matrix=node.localToWorldMatrix;
                if (offsets!=null && offsets.TryGetValue(node,out var delta))
                {
                    matrix.m03+=delta.x;
                    matrix.m13+=delta.y;
                    matrix.m23+=delta.z;
                }
                body.Frame=matrix;
                revision.Append(ref matrix);
                revision.Append(mesh.vertexCount);
                revision.Append(mesh.subMeshCount);
                using var snapshot=MeshUtility.AcquireReadOnlyMeshData(mesh);
                var data=snapshot[0];
                using var points=new NativeArray<Vector3>(mesh.vertexCount,Allocator.Temp);
                data.GetVertices(points);
                revision.Append(points);
                var world=new Vector3[points.Length];
                for (int i=0;i<world.Length;i++)
                {
                    var pos=world[i]=matrix.MultiplyPoint3x4(points[i]);
                    if (!float.IsFinite(pos.sqrMagnitude))
                        throw new ArgumentException("shape.scene.sight: non-finite geometry.");
                    if (i==0) body.Box=new Bounds(pos,Vector3.zero);
                    else body.Box.Encapsulate(pos);
                    if (i==0) body.LocalBox=new Bounds(points[i],Vector3.zero);
                    else body.LocalBox.Encapsulate(points[i]);
                }
                for (int i=0;i<mesh.subMeshCount;i++)
                {
                    var sub=data.GetSubMesh(i);
                    if (sub.topology!=MeshTopology.Triangles)
                        throw new ArgumentException("shape.scene.sight: select meshes with triangle submeshes only.");
                    if (sub.indexCount%3!=0 || (faces-=sub.indexCount/3)<0) throw Limit();
                    revision.Append(sub.indexCount);
                    if (sub.indexCount==0) continue;
                    using var indices=new NativeArray<int>(sub.indexCount,Allocator.Temp);
                    data.GetIndices(indices,i,true);
                    revision.Append(indices);
                    for (int j=0;j<indices.Length;j+=3)
                    {
                        var a=world[indices[j]];
                        var b=world[indices[j+1]];
                        var c=world[indices[j+2]];
                        if (Vector3.Cross(b-a,c-a).sqrMagnitude>0)
                            body.Add(a,b,c);
                    }
                }
            }
        }

        internal bool Visible(Transform node,List<Transform> members)
        {
            if (members==null) return Visible(node);
            foreach (var surface in members)
            {
                if (!Visible(surface)) continue;
                evidence[node]=evidence[surface];
                return true;
            }
            return false;
        }

        // Sample real triangle centers near the projected silhouette, not empty
        // corners of a complex mesh. This only aims rays, never declares a hit.
        private Vector3[] Outline(Body target)
        {
            var forward=(target.Box.center-eye).normalized;
            var right=Vector3.Cross(Mathf.Abs(forward.y)<.9f ? Vector3.up : Vector3.right,forward).normalized;
            var up=Vector3.Cross(forward,right);
            var points=new Vector3[8];
            var scores=new float[8];
            for (int i=0;i<scores.Length;i++) scores[i]=float.NegativeInfinity;
            foreach (var face in target.Faces)
            {
                var point=face.Center;
                var delta=point-eye;
                float depth=Vector3.Dot(delta,forward);
                if (depth<=0) continue;
                float x=Vector3.Dot(delta,right)/depth, y=Vector3.Dot(delta,up)/depth;
                for (int i=0;i<8;i++)
                {
                    float value=(i/2) switch { 0=>x, 1=>y, 2=>x+y, _=>x-y };
                    if ((i&1)!=0) value=-value;
                    if (value<=scores[i]) continue;
                    scores[i]=value;
                    points[i]=point;
                }
            }
            return float.IsNegativeInfinity(scores[0]) ? null : points;
        }

        private bool Visible(Transform node)
        {
            if (!bodies.TryGetValue(node,out var target)) return false;
            int count=Math.Min(5,target.Faces.Count);
            // On small meshes a narrow blocker may hide every sampled face center.
            // Box corners only aim rays. A real surface hit is still required.
            Vector3[] outline=null;
            int attempts=count>0 ? count+8 : 0;
            for (int i=0;i<attempts;i++)
            {
                int k=i-count;
                var direction=new Vector3((k&1)==0?-1:1,(k&2)==0?-1:1,(k&4)==0?-1:1);
                if (k==0 && target.Faces.Count>128)
                {
                    outline=Outline(target);
                    if (outline==null) return false;
                }
                var sample=k<0 ? target.Faces[(2*i+1)*target.Faces.Count/(2*count)].Center :
                    outline!=null ? outline[k] :
                    target.Frame.MultiplyPoint3x4(target.LocalBox.center+
                        Vector3.Scale(target.LocalBox.extents,direction)*.95f);
                var segment=sample-eye;
                if (segment.sqrMagnitude==0) continue;
                float first=target.Hit(eye,segment,false,ref remaining);
                if (first>1.00001f) continue;
                var point=eye+segment*first;
                if (Blocked(target,point-eye)) continue;
                evidence.Add(node,(point,i+1));
                return true;
            }
            return false;
        }

        private bool Blocked(Body target,Vector3 segment)
        {
            var line=new Bounds(eye,Vector3.zero);
            line.Encapsulate(eye+segment);
            foreach (var other in bodies.Values)
            {
                if (--remaining<0) throw Limit();
                if (other==target || !line.Intersects(other.Box)) continue;
                if (other.Hit(eye,segment,true,ref remaining)<=1) return true;
            }
            return false;
        }

        internal void Describe(Transform node,JObject row)
        {
            var hit=evidence[node];
            row["sightPoint"]=UnityMeshRegions.Vec(hit.point);
            row["sightTests"]=hit.tests;
        }
    }
}
