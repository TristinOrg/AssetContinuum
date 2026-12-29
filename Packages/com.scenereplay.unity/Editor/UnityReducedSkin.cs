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
            if (!before || !after || before==after || before.blendShapeCount!=0 || after.blendShapeCount!=0 ||
                !EditorUtility.IsPersistent(after) || after.vertexCount==0 ||
                before.subMeshCount!=after.subMeshCount || before.bindposes.Length==0 ||
                !before.bindposes.SequenceEqual(after.bindposes))
                throw new InvalidOperationException("Expected an independent mesh with original bind poses and slots, without morphs.");
            UnityPrefabBindings.Compare(source,variant,original);
            for (int i=0;i<before.subMeshCount;i++)
                if (after.GetTopology(i)!=MeshTopology.Triangles || before.GetTopology(i)!=MeshTopology.Triangles ||
                    (before.GetIndexCount(i)==0)!=(after.GetIndexCount(i)==0))
                    throw new InvalidOperationException("Changed material region "+i);
            if (before.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0) &&
                !after.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0))
                throw new InvalidOperationException("Missing UV0.");
            if (!(bool)UnityCharacterSkin.Analyze(variant,false)["valid"])
                throw new InvalidOperationException("Invalid skin weights or bindings.");
        }
    }
}
