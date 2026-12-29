using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Exchange rest positions only. Unity remains the owner of all other channels.</summary>
    internal static class UnityMeshRoundtrip
    {
        private sealed class Target
        {
            internal readonly GameObject Root;
            internal readonly int Index;
            internal readonly Renderer Renderer;
            internal readonly Mesh Mesh;
            internal readonly string Stamp;

            internal Target(GameObject root,int index)
            {
                UnityModelEdit.RequireScene(root);
                if (!PrefabUtility.IsOutermostPrefabInstanceRoot(root) ||
                    PrefabUtility.GetPrefabInstanceStatus(root)!=PrefabInstanceStatus.Connected ||
                    PrefabUtility.HasPrefabInstanceAnyOverrides(root,false))
                    throw Error("select a connected outermost Prefab instance without overrides.");
                Root=root;
                Index=index;
                Renderer=root.GetComponentsInChildren<Renderer>(true).ElementAtOrDefault(index);
                Mesh=Renderer switch
                {
                    SkinnedMeshRenderer skin => skin.sharedMesh,
                    MeshRenderer mr => mr.GetComponent<MeshFilter>()?.sharedMesh,
                    _ => null
                };
                if (!Mesh || !EditorUtility.IsPersistent(Mesh) || !Mesh.isReadable ||
                    Mesh.vertexCount is <1 or >100000 || Mesh.subMeshCount is <1 or >256)
                    throw Error("choose a readable asset mesh with 1–100000 vertices and 1–256 slots.");
                if (Renderer.GetComponents<Renderer>().Length!=1 ||
                    Enumerable.Range(0,Mesh.subMeshCount).Any(s=>Mesh.GetTopology(s)!=MeshTopology.Triangles) ||
                    Enumerable.Range(0,Mesh.subMeshCount).Sum(s=>(long)Mesh.GetIndexCount(s))>1200000)
                    throw Error("expected a single renderer on its node and at most 400000 triangles.");
                if (Renderer is SkinnedMeshRenderer && !(bool)UnityCharacterSkin.Analyze(root,false)["valid"])
                    throw Error("invalid skin or bone outside the Prefab.");
                Stamp=index+"."+Hash128.Compute(index+"."+UnitySelectionStamp.Capture(root));
            }

            internal JObject Export()
            {
                var slots=new JArray();
                for (int s=0;s<Mesh.subMeshCount;s++) slots.Add(new JArray(Mesh.GetTriangles(s)));
                return new JObject { ["stamp"]=Stamp, ["mesh"]=Mesh.name, ["renderer"]=Index,
                    ["path"]=AnimationUtility.CalculateTransformPath(Renderer.transform,Root.transform),
                    ["positions"]=new JArray(Mesh.vertices.Select(v=>new JArray(v.x,v.y,v.z))),
                    ["submeshes"]=slots };
            }

            internal JObject Preview(JObject request)
            {
                if (request["positions"] is not JArray rows || rows.Count!=Mesh.vertexCount ||
                    request["submeshes"] is not JArray slots || slots.Count!=Mesh.subMeshCount)
                    throw Error("vertex or submesh count changed.");
                float limit=UnityMeshEdit.Number(request["maxDisplacement"],float.Epsilon,float.MaxValue);
                var before=Mesh.vertices;
                var after=new Vector3[before.Length];
                int changed=0;
                float peak=0;
                for (int i=0;i<after.Length;i++)
                {
                    if (rows[i] is not JArray xyz || xyz.Count!=3) throw Error("expected XYZ per vertex.");
                    after[i]=new Vector3(Coordinate(xyz[0]),Coordinate(xyz[1]),Coordinate(xyz[2]));
                    if (after[i].Equals(before[i])) continue;
                    float d=Vector3.Distance(before[i],after[i]);
                    if (!float.IsFinite(d) || d>limit) throw Error($"vertex {i} exceeds maxDisplacement.");
                    peak=Mathf.Max(peak,d);
                    changed++;
                }
                var touched=new JArray();
                for (int s=0;s<slots.Count;s++)
                {
                    var indices=Mesh.GetTriangles(s);
                    if (slots[s] is not JArray supplied || supplied.Count!=indices.Length ||
                        indices.Where((id,k)=>supplied[k].Type!=JTokenType.Integer || (long)supplied[k]!=id).Any())
                        throw Error($"triangle indices, order or winding changed in slot {s}.");
                    if (indices.Any(i=>!before[i].Equals(after[i]))) touched.Add(s);
                }
                if (changed==0) throw Error("no positions changed.");
                return new JObject { ["accepted"]=true, ["applied"]=false, ["mesh"]=Mesh.name,
                    ["renderer"]=Index, ["changed"]=changed, ["affectedSlots"]=touched,
                    ["peakDisplacement"]=peak };
            }

            private static float Coordinate(JToken v)=>UnityMeshEdit.Number(v,-float.MaxValue,float.MaxValue);
        }

        private static ArgumentException Error(string reason)=>new("shape.roundtrip: "+reason);

        internal static JObject Run(GameObject root,JObject request)
        {
            if ((string)request["action"]=="export")
            {
                UnityMeshEdit.Fields(request,"mode","action","renderer");
                if (request["renderer"]?.Type!=JTokenType.Integer || (int)request["renderer"]<0)
                    throw Error("supply a zero-based renderer index.");
                return new Target(root,(int)request["renderer"]).Export();
            }
            if ((string)request["action"]!="preview") throw Error("expected export or preview.");
            UnityMeshEdit.Fields(request,"mode","action","stamp","positions","submeshes","maxDisplacement");
            if (request["stamp"]?.Type!=JTokenType.String || !int.TryParse(((string)request["stamp"]).Split('.')[0],out int index) || index<0)
                throw Error("missing source stamp.");
            var target=new Target(root,index);
            if (target.Stamp!=(string)request["stamp"]) throw Error("stale source, export again.");
            return target.Preview(request);
        }
    }
}
