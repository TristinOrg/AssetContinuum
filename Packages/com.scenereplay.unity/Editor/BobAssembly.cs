using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    internal sealed class BobAssembly : IDisposable
    {
        internal readonly GameObject Root;
        internal readonly JObject Revision;
        internal readonly Dictionary<string,MeshFilter> Parts=new();
        readonly List<Object> temporary=new();
        readonly HashSet<string> changed=new();
        internal readonly JArray Changes=new();

        internal static string Fingerprint(Mesh mesh)
        {
            if (!mesh || !mesh.isReadable || mesh.blendShapeCount!=0 || mesh.bindposeCount!=0 ||
                mesh.GetVertexAttributes().Any(a=>a.attribute is not (UnityEngine.Rendering.VertexAttribute.Position
                    or UnityEngine.Rendering.VertexAttribute.Normal or UnityEngine.Rendering.VertexAttribute.Color)))
                throw new InvalidOperationException("Unsupported mesh attributes. Preserve the original.");
            using var stream=new MemoryStream();
            using var writer=new BinaryWriter(stream);
            void V(Vector3 p) { writer.Write(p.x);writer.Write(p.y);writer.Write(p.z); }
            V(mesh.bounds.center); V(mesh.bounds.size);
            writer.Write(mesh.vertexCount);
            foreach (var p in mesh.vertices) V(p);
            foreach (var n in mesh.normals) V(n);
            foreach (var c in mesh.colors32) {writer.Write(c.r);writer.Write(c.g);writer.Write(c.b);writer.Write(c.a);}
            for (int i=0;i<mesh.subMeshCount;i++)
            {
                writer.Write((int)mesh.GetTopology(i));
                writer.Write(mesh.GetIndexCount(i));
                foreach (var index in mesh.GetIndices(i)) writer.Write(index);
            }
            return BobCli.Hash(stream.ToArray());
        }

        internal static string Guard(GeneratedModelBinding binding,JObject previous)
        {
            if (!binding) return "new";
            var root=binding.gameObject;
            UnityModelEdit.RequireScene(root);
            if (root.transform.childCount!=binding.parts.Length || PrefabUtility.IsPartOfPrefabInstance(root) || root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length!=0 ||
                root.GetComponentsInChildren<Animator>(true).Length!=0 || root.GetComponentsInChildren<Collider>(true).Length!=0 ||
                root.GetComponentsInChildren<MeshFilter>(true).Length!=binding.parts.Length ||
                root.GetComponentsInChildren<Renderer>(true).Length!=binding.parts.Length ||
                binding.parts.Length!=((JObject)previous["meshes"]).Count)
                throw new InvalidOperationException("Only isolated rigid generated scene assemblies can be updated.");
            var state=new JArray(binding.revision,root.GetInstanceID(),root.scene.handle,UnitySelectionStamp.Capture(root));
            foreach (var f in binding.parts)
            {
                if (!f || f.transform.childCount!=0 || !f.transform.IsChildOf(root.transform) || !f.gameObject.activeInHierarchy ||
                    f.transform.localPosition!=Vector3.zero || f.transform.localRotation!=Quaternion.identity ||
                    f.transform.localScale!=Vector3.one || f.transform.parent!=root.transform ||
                    Fingerprint(f.sharedMesh)!=(string)previous["meshes"][f.name])
                    throw new InvalidOperationException("Assembly geometry, hierarchy or IDs changed.");
                var r=f.GetComponent<MeshRenderer>();
                if (!r || !r.enabled || r.additionalVertexStreams || r.sharedMaterials.Length!=f.sharedMesh.subMeshCount)
                    throw new InvalidOperationException("Renderer or material slots changed.");
                state.Add(f.GetInstanceID()); state.Add(f.sharedMesh.GetInstanceID());
                foreach (var m in r.sharedMaterials) state.Add(m ? m.GetInstanceID():0);
            }
            return BobCli.Hash(state.ToString(Formatting.None));
        }

        internal BobAssembly(BobGeometry geometry,JObject revision,JObject previous,HashSet<string> allowed)
        {
            Revision=revision;
            var meshes=new JObject();
            var slots=new JObject();
            Revision["meshes"]=meshes;
            Revision["slots"]=slots;
            Revision["objects"]=geometry.Stamps;
            Revision["colors"]=geometry.Palette;
            Revision["signedVolumes"]=geometry.Volumes;
            Revision["triangles"]=geometry.Triangles;
            var old=previous?["objects"] as JObject;
            if (old!=null && old.Properties().Any(p=>geometry.Stamps[p.Name]==null))
                throw new InvalidOperationException("Removing or renaming existing elements requires manual review.");
            foreach (var p in geometry.Stamps.Properties())
            {
                if ((string)old?[p.Name]==(string)p.Value) continue;
                if (old!=null && !allowed.Contains(p.Name)) throw new InvalidOperationException("Protected element changed: "+p.Name);
            }
            Root=new GameObject((string)revision["source"]) {hideFlags=HideFlags.HideAndDontSave};
            temporary.Add(Root);
            try
            {
                var shader=Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard");
                if (!shader) throw new InvalidOperationException("Missing rigid preview shader.");
                var paints=new Dictionary<string,Material>();
                Material Paint(string rgb)
                {
                    if (paints.TryGetValue(rgb,out var m)) return m;
                    ColorUtility.TryParseHtmlString("#"+rgb,out var color);
                    m=new Material(shader) { name="RGB "+rgb,color=color };
                    temporary.Add(m);
                    paints.Add(rgb,m);
                    return m;
                }
                foreach (string id in geometry.Ids)
                {
                    var palette=new JArray(geometry.Slots(id));
                    if (previous?["slots"]?[id]!=null && !JToken.DeepEquals(previous["slots"][id],palette))
                        throw new InvalidOperationException("Material binding changed: "+id);
                    slots[id]=palette;
                    var child=new GameObject(id);
                    child.transform.SetParent(Root.transform,false);
                    var f=child.AddComponent<MeshFilter>();
                    Parts.Add(id,f);
                    var mesh=geometry.Build(id);
                    temporary.Add(mesh);
                    f.sharedMesh=mesh;
                    meshes[id]=Fingerprint(mesh);
                    child.AddComponent<MeshRenderer>().sharedMaterials=palette.Values<string>().Select(Paint).ToArray();
                }
            }
            catch { Dispose(); throw; }
        }

        internal void Rebase(JObject previous)
        {
            changed.Clear();
            Changes.Clear();
            foreach (var p in ((JObject)Revision["objects"]).Properties())
                if ((string)previous?["objects"]?[p.Name]!=(string)p.Value)
                {
                    changed.Add(BobGeometry.Part(p.Name));
                    Changes.Add(p.Name);
                }
        }

        internal GameObject Apply(GeneratedModelBinding binding)
        {
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Apply generated rigid assembly");
            try
            {
                if (!binding)
                {
                    var root=new GameObject(Root.name);
                    Undo.RegisterCreatedObjectUndo(root,"Create assembly");
                    binding=Undo.AddComponent<GeneratedModelBinding>(root);
                    binding.parts=Array.Empty<MeshFilter>();
                }
                var map=binding.parts.ToDictionary(f=>f.name);
                foreach (var id in changed)
                {
                    var src=Parts[id];
                    if (!map.TryGetValue(id,out var f))
                    {
                        var child=new GameObject(id);
                        Undo.RegisterCreatedObjectUndo(child,"Add part");
                        Undo.SetTransformParent(child.transform,binding.transform,"Attach part");
                        child.transform.localPosition=Vector3.zero;
                        child.transform.localRotation=Quaternion.identity;
                        child.transform.localScale=Vector3.one;
                        f=Undo.AddComponent<MeshFilter>(child);
                        map.Add(id,f);
                        var renderer=Undo.AddComponent<MeshRenderer>(child);
                        renderer.sharedMaterials=src.GetComponent<MeshRenderer>().sharedMaterials.Select(m=>{
                            var material=Object.Instantiate(m);
                            Undo.RegisterCreatedObjectUndo(material,"Create paint");
                            return material;
                        }).ToArray();
                    }
                    var mesh=Object.Instantiate(src.sharedMesh);
                    mesh.name=id;
                    Undo.RegisterCreatedObjectUndo(mesh,"Create geometry");
                    Undo.RegisterCompleteObjectUndo(f,"Replace part geometry");
                    f.sharedMesh=mesh;
                }
                Undo.RegisterCompleteObjectUndo(binding,"Store generation revision");
                binding.parts=Parts.Keys.Select(id=>map[id]).ToArray();
                binding.revision=Revision.ToString(Formatting.None);
                Guard(binding,Revision);
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
                return binding.gameObject;
            }
            catch { Undo.RevertAllDownToGroup(group);throw; }
        }

        public void Dispose()
        {
            foreach (var item in temporary) if (item) Object.DestroyImmediate(item);
            temporary.Clear();
        }
    }
}
