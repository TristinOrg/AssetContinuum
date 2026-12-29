using System;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Exchange rest positions only. Unity remains the owner of all other channels.</summary>
    internal static class UnityMeshRoundtrip
    {
        private static Target pending;

        private sealed class Target
        {
            internal readonly GameObject Root;
            internal readonly int Index;
            internal readonly Renderer Renderer;
            internal readonly Mesh Mesh;
            internal readonly string Stamp;
            internal string Ticket;
            internal Vector3[] Positions;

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
                Mesh=Original(Renderer);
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

            private static string Encode<T>(T[] items) where T:unmanaged =>
                Convert.ToBase64String(MemoryMarshal.AsBytes(items.AsSpan()));

            internal JObject Export(bool compact)
            {
                var slots=new JArray();
                for (int s=0;s<Mesh.subMeshCount;s++)
                {
                    var triangles=Mesh.GetTriangles(s);
                    slots.Add(compact ? new JValue(Encode(triangles)) : new JArray(triangles));
                }
                var points=Mesh.vertices;
                return new JObject { ["stamp"]=Stamp, ["mesh"]=Mesh.name, ["renderer"]=Index,
                    ["path"]=AnimationUtility.CalculateTransformPath(Renderer.transform,Root.transform),
                    ["compact"]=compact, ["positions"]=compact ? new JValue(Encode(points)) :
                        new JArray(points.Select(v=>new JArray(v.x,v.y,v.z))), ["submeshes"]=slots };
            }

            private Vector3[] ReadPositions(JToken input,bool compact)
            {
                int count=Mesh.vertexCount;
                if (compact)
                {
                    // Each XYZ triplet occupies 12 bytes and exactly 16 Base64 characters.
                    if (input?.Type!=JTokenType.String || ((string)input).Length!=count*16)
                        throw Error("invalid compact position count.");
                    byte[] bytes;
                    try { bytes=Convert.FromBase64String((string)input); }
                    catch (FormatException) { throw Error("invalid compact position data."); }
                    if (bytes.Length!=count*12) throw Error("truncated compact position data.");
                    return MemoryMarshal.Cast<byte,Vector3>(bytes.AsSpan()).ToArray();
                }
                if (input is not JArray rows || rows.Count!=count) throw Error("vertex count changed.");
                var points=new Vector3[count];
                for (int i=0;i<count;i++)
                {
                    if (rows[i] is not JArray xyz || xyz.Count!=3) throw Error("expected XYZ per vertex.");
                    points[i]=new Vector3(Coordinate(xyz[0]),Coordinate(xyz[1]),Coordinate(xyz[2]));
                }
                return points;
            }

            internal JObject Preview(JObject request,bool compact)
            {
                if (request["submeshes"] is not JArray slots || slots.Count!=Mesh.subMeshCount)
                    throw Error("submesh count changed.");
                float limit=UnityMeshEdit.Number(request["maxDisplacement"],float.Epsilon,float.MaxValue);
                var before=Mesh.vertices;
                var after=ReadPositions(request["positions"],compact);
                int changed=0;
                float peak=0;
                for (int i=0;i<after.Length;i++)
                {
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
                    if (compact ? slots[s].Type!=JTokenType.String || (string)slots[s]!=Encode(indices) :
                        slots[s] is not JArray supplied || supplied.Count!=indices.Length ||
                        indices.Where((id,k)=>supplied[k].Type!=JTokenType.Integer || (long)supplied[k]!=id).Any())
                        throw Error($"triangle indices, order or winding changed in slot {s}.");
                    if (indices.Any(i=>!before[i].Equals(after[i]))) touched.Add(s);
                }
                if (changed==0) throw Error("no positions changed.");
                Ticket=Guid.NewGuid().ToString("N");
                Positions=after;
                pending=this;
                return new JObject { ["ticket"]=Ticket, ["accepted"]=true, ["applied"]=false, ["mesh"]=Mesh.name,
                    ["renderer"]=Index, ["changed"]=changed, ["affectedSlots"]=touched,
                    ["peakDisplacement"]=peak };
            }

            private static float Coordinate(JToken v)=>UnityMeshEdit.Number(v,-float.MaxValue,float.MaxValue);
        }

        // Saving always starts from the linked asset, never from an unreviewed scene override.
        private static JObject Save(Target target,Vector3[] positions)
        {
            var source=PrefabUtility.GetCorrespondingObjectFromSource(target.Root);
            if (!source || EditorUtility.IsDirty(source)) throw Error("save the source Prefab first.");
            string folder=null;
            bool complete=false;
            Mesh copy=null;
            var scene=EditorSceneManager.NewPreviewScene();
            try
            {
                var instance=(GameObject)PrefabUtility.InstantiatePrefab(source,scene);
                UnityPrefabBindings.Verify(target.Root,instance);
                var renderer=instance.GetComponentsInChildren<Renderer>(true)[target.Index];
                if (Original(renderer)!=target.Mesh) throw Error("renderer no longer matches its Prefab.");
                var binding=UnitySelectionStamp.SkinContent(target.Mesh);
                copy=UnityEngine.Object.Instantiate(target.Mesh);
                copy.name=target.Mesh.name;
                copy.vertices=positions;
                copy.RecalculateBounds();
                // A postprocessor can change the just-created mesh in place without
                // changing the object reference, vertex positions or channel counts.
                var geometry=UnitySelectionStamp.MeshContent(copy);

                var guid=AssetDatabase.CreateFolder("Assets","SceneReplayRoundtrip");
                if (string.IsNullOrEmpty(guid)) throw Error("failed to create output folder.");
                folder=AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(folder)) throw Error("failed to resolve output folder.");
                string meshPath=folder+"/Mesh.asset", path=folder+"/Variant.prefab";
                AssetDatabase.CreateAsset(copy,meshPath);
                if (AssetDatabase.LoadAssetAtPath<Mesh>(meshPath)!=copy) throw Error("failed to persist mesh.");
                if (renderer is SkinnedMeshRenderer skin)
                {
                    // localBounds follows the root bone. Preserve the imported animation envelope,
                    // allow the positional delta to rotate, and include the new rest geometry.
                    var bounds=skin.localBounds;
                    var space=skin.rootBone ? skin.rootBone.worldToLocalMatrix*skin.transform.localToWorldMatrix : Matrix4x4.identity;
                    var original=target.Mesh.vertices;
                    float radius=0;
                    for (int i=0;i<positions.Length;i++)
                        radius=Mathf.Max(radius,space.MultiplyVector(positions[i]-original[i]).magnitude);
                    bounds.Expand(2*radius);
                    foreach (var point in positions) bounds.Encapsulate(space.MultiplyPoint3x4(point));
                    skin.sharedMesh=copy;
                    skin.localBounds=bounds;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(skin);
                }
                else
                {
                    var filter=renderer.GetComponent<MeshFilter>();
                    filter.sharedMesh=copy;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                }

                var prefab=PrefabUtility.SaveAsPrefabAsset(instance,path,out bool ok);
                if (!ok || !prefab || PrefabUtility.GetCorrespondingObjectFromSource(prefab)!=source ||
                    Original(prefab.GetComponentsInChildren<Renderer>(true)[target.Index])!=copy ||
                    !copy.vertices.SequenceEqual(positions))
                    throw Error("saved variant did not preserve source link or mesh.");
                if (UnitySelectionStamp.MeshContent(copy)!=geometry || UnitySelectionStamp.SkinContent(copy)!=binding)
                    throw Error("mesh streams or skin data changed while saving.");
                UnityPrefabBindings.Verify(instance,prefab);
                if (renderer is SkinnedMeshRenderer && !(bool)UnityCharacterSkin.Analyze(prefab,false)["valid"])
                    throw Error("saved variant has invalid skin data.");
                complete=true;
                return new JObject { ["applied"]=true, ["prefab"]=path, ["mesh"]=meshPath };
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                if (copy && !EditorUtility.IsPersistent(copy)) UnityEngine.Object.DestroyImmediate(copy);
                if (!complete && !string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
            }
        }

        private static Mesh Original(Renderer renderer)=>renderer switch
        {
            SkinnedMeshRenderer skin => skin.sharedMesh,
            MeshRenderer mr => mr.GetComponent<MeshFilter>()?.sharedMesh,
            _ => null
        };

        private static ArgumentException Error(string reason)=>new("shape.roundtrip: "+reason);

        internal static JObject Run(GameObject root,JObject request)
        {
            var plan=pending;
            pending=null;
            if ((string)request["action"]=="save")
            {
                UnityMeshEdit.Fields(request,"mode","action","ticket");
                if (plan==null || plan.Root!=root || request["ticket"]?.Type!=JTokenType.String ||
                    plan.Ticket!=(string)request["ticket"] || new Target(root,plan.Index).Stamp!=plan.Stamp)
                    throw Error("stale preview, export again.");
                return Save(plan,plan.Positions);
            }
            if (request["compact"]!=null && request["compact"].Type!=JTokenType.Boolean)
                throw Error("compact must be a boolean.");
            bool compact=(bool?)request["compact"]??false;
            if (compact && !BitConverter.IsLittleEndian) throw Error("compact requires little endian.");
            if ((string)request["action"]=="export")
            {
                UnityMeshEdit.Fields(request,"mode","action","renderer","compact");
                if (request["renderer"]?.Type!=JTokenType.Integer || (int)request["renderer"]<0)
                    throw Error("supply a zero-based renderer index.");
                return new Target(root,(int)request["renderer"]).Export(compact);
            }
            if ((string)request["action"]!="preview") throw Error("expected export, preview or save.");
            UnityMeshEdit.Fields(request,"mode","action","stamp","positions","submeshes","maxDisplacement","compact");
            if (request["stamp"]?.Type!=JTokenType.String || !int.TryParse(((string)request["stamp"]).Split('.')[0],out int index) || index<0)
                throw Error("missing source stamp.");
            var target=new Target(root,index);
            if (target.Stamp!=(string)request["stamp"]) throw Error("stale source, export again.");
            return target.Preview(request,compact);
        }
    }
}
