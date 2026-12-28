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
    internal static class UnityCharacterContacts
    {
        private static ArgumentException Invalid(string message)=>new("shape.character.contacts: "+message);

        internal static JObject Check(GameObject root,JToken contacts,Transform[] joints,Pose[] samples)
        {
            if (contacts is not JArray pair || pair.Count!=2 ||
                pair.Any(p=>p.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)p)) ||
                (string)pair[0]==(string)pair[1])
                throw Invalid("supply two distinct skinned renderer paths.");
            var skins=root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            SkinnedMeshRenderer Resolve(string path)
            {
                var matches=skins.Where(s=>(s.transform==root.transform ? "." :
                    AnimationUtility.CalculateTransformPath(s.transform,root.transform))==path).ToArray();
                if (matches.Length!=1 || !matches[0].sharedMesh)
                    throw Invalid("missing or ambiguous skinned surface: "+path);
                return matches[0];
            }
            var first=Resolve((string)pair[0]);
            var second=Resolve((string)pair[1]);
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
                var a=Bake(first,map);
                var b=Bake(second,map);
                var tree=new Node(b,0,b.Length);
                int budget=2000000,tests=0;
                var report=new JObject { ["paths"]=pair.DeepClone(),["intersects"]=false };
                foreach (var face in a)
                {
                    int hit=tree.Find(face,b,ref budget,ref tests);
                    if (hit<0) continue;
                    report["intersects"]=true;
                    report["firstTriangle"]=face.index;
                    report["secondTriangle"]=hit;
                    break;
                }
                report["pairsTested"]=tests;
                return report;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        private static Face[] Bake(SkinnedMeshRenderer source,Dictionary<Transform,Transform> map)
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
                var faces=new List<Face>(triangles.Length/3);
                for(int i=0;i<triangles.Length;i+=3)
                {
                    var face=new Face(i/3,vertices[triangles[i]],vertices[triangles[i+1]],vertices[triangles[i+2]]);
                    if (face.normal.sqrMagnitude>0) faces.Add(face);
                }
                if (faces.Count==0) throw Invalid("no usable triangles.");
                return faces.ToArray();
            }
            finally { Object.DestroyImmediate(baked); }
        }

        // Split the second surface by the widest axis. A budget failure never reports a clear sample.
        private sealed class Node
        {
            private readonly Bounds box;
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

            internal int Find(in Face face,Face[] faces,ref int budget,ref int tests)
            {
                if (--budget<0) throw Invalid("surface pair search exceeded its budget.");
                if (!box.Intersects(face.box)) return -1;
                if (left!=null)
                {
                    int hit=left.Find(face,faces,ref budget,ref tests);
                    return hit>=0 ? hit : right.Find(face,faces,ref budget,ref tests);
                }
                for(int i=start;i<end;i++)
                {
                    if (!faces[i].box.Intersects(face.box)) continue;
                    if (++tests>200000) throw Invalid("too many overlapping triangle pairs.");
                    if (face.Intersects(faces[i])) return faces[i].index;
                }
                return -1;
            }
        }

        private readonly struct Face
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

            private bool Separated(Vector3 axis,in Face other)
            {
                float length=axis.magnitude;
                if (length==0) return false;
                axis/=length;
                float y=Vector3.Dot(axis,b-a),z=Vector3.Dot(axis,c-a);
                float u=Vector3.Dot(axis,other.a-a),v=Vector3.Dot(axis,other.b-a),w=Vector3.Dot(axis,other.c-a);
                return Mathf.Max(0,Mathf.Max(y,z))+.000001f<Mathf.Min(u,Mathf.Min(v,w)) ||
                    Mathf.Max(u,Mathf.Max(v,w))+.000001f<Mathf.Min(0,Mathf.Min(y,z));
            }

            internal bool Intersects(in Face other)
            {
                if (Separated(normal,other) || Separated(other.normal,other)) return false;
                for(int i=0;i<3;i++)
                {
                    // In-plane edge normals are essential when both faces share a plane.
                    var edge=Edge(i);
                    if (Separated(Vector3.Cross(normal,edge),other) ||
                        Separated(Vector3.Cross(other.normal,other.Edge(i)),other)) return false;
                    for(int j=0;j<3;j++)
                        if (Separated(Vector3.Cross(edge,other.Edge(j)),other)) return false;
                }
                return true;
            }
        }
    }
}
