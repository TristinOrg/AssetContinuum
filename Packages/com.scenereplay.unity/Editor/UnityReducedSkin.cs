using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Read-only binding check for one reduced skin on a linked prefab asset.
    /// Passing does not establish visual quality or animation fidelity.</summary>
    public static class UnityReducedSkin
    {
        public static void VerifyBindings(GameObject source,GameObject variant,SkinnedMeshRenderer original)
        {
            if (!source || !variant || !original || !EditorUtility.IsPersistent(variant) ||
                PrefabUtility.GetCorrespondingObjectFromSource(variant)!=source)
                throw new ArgumentException("Select the source asset and its direct linked variant.");
            var index=Array.IndexOf(source.GetComponentsInChildren<SkinnedMeshRenderer>(true),original);
            var skins=variant.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (index<0 || index>=skins.Length) throw new ArgumentException("Missing source skin.");
            var before=original.sharedMesh;
            var after=skins[index].sharedMesh;
            if (before && after && before!=after && (before.blendShapeCount!=0 || after.blendShapeCount!=0))
            {
                var missing=Enumerable.Range(0,before.blendShapeCount).Select(before.GetBlendShapeName)
                    .Where(name=>after.GetBlendShapeIndex(name)<0).ToArray();
                if (missing.Length>0)
                {
                    var binding=UnityCharacterMotion.BlendBindings(original,missing).FirstOrDefault();
                    var risk=binding.channel==null ? "" : $" {binding.channel} bound by {binding.controller}/{binding.clip}.";
                    throw new InvalidOperationException($"Missing {missing.Length} blend shape(s), first: {missing[0]} on {original.name}."+risk);
                }
                throw new InvalidOperationException($"Cannot approve unverified morph data on {original.name}. Keep the original mesh.");
            }
            if (!before || !after || before==after ||
                !EditorUtility.IsPersistent(after) || after.vertexCount==0 ||
                before.subMeshCount!=after.subMeshCount || before.bindposes.Length==0 ||
                !before.bindposes.SequenceEqual(after.bindposes))
                throw new InvalidOperationException("Expected an independent mesh with original bind poses and slots, without morphs.");
            UnityPrefabBindings.Compare(source,variant,original);
            for (int i=0;i<before.subMeshCount;i++)
                if (after.GetTopology(i)!=MeshTopology.Triangles || before.GetTopology(i)!=MeshTopology.Triangles ||
                    (before.GetIndexCount(i)==0)!=(after.GetIndexCount(i)==0))
                    throw new InvalidOperationException("Changed material region "+i);
            // Unity UV channels can contain up to four shader inputs per vertex.
            for (int channel=0;channel<8;channel++)
            {
                var attribute=UnityEngine.Rendering.VertexAttribute.TexCoord0+channel;
                if (!before.HasVertexAttribute(attribute)) continue;
                if (!after.HasVertexAttribute(attribute))
                    throw new InvalidOperationException($"Missing UV{channel}.");
                if (before.GetVertexAttributeDimension(attribute)!=after.GetVertexAttributeDimension(attribute))
                    throw new InvalidOperationException($"Changed UV{channel} dimension.");
            }
            if (!(bool)UnityCharacterSkin.Analyze(variant,false)["valid"])
                throw new InvalidOperationException("Invalid skin weights or bindings.");
        }
    }
}
