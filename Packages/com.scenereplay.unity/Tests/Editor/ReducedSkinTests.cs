using System;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class ReducedSkinTests
    {
        [TestCase("valid")]
        [TestCase("pose")]
        [TestCase("bind")]
        [TestCase("uv")]
        [TestCase("bone")]
        public void VerifyVariant(string fault)
        {
            using var sample=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","ReducedSkinFixture"));
            Assert.IsNotEmpty(folder);
            GameObject instance=null;
            try
            {
                sample.Mesh.ClearBlendShapes();
                sample.Mesh.uv=new Vector2[6];
                AssetDatabase.CreateAsset(sample.Mesh,folder+"/Original.asset");
                var source=PrefabUtility.SaveAsPrefabAsset(sample.Root,folder+"/Source.prefab");
                instance=(GameObject)PrefabUtility.InstantiatePrefab(source);
                var skin=instance.GetComponent<SkinnedMeshRenderer>();
                var copy=Object.Instantiate(sample.Mesh);
                copy.triangles=new[]{0,1,2};
                if (fault=="uv") copy.uv=null;
                if (fault=="bind") copy.bindposes=new[]{Matrix4x4.identity,Matrix4x4.identity};
                if (fault=="bone") skin.bones=new[]{skin.bones[1],skin.bones[0]};
                if (fault=="pose")
                {
                    skin.rootBone.localPosition+=Vector3.up;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(skin.rootBone);
                }
                AssetDatabase.CreateAsset(copy,folder+"/Copy.asset");
                skin.sharedMesh=copy;
                PrefabUtility.RecordPrefabInstancePropertyModifications(skin);
                var saved=PrefabUtility.SaveAsPrefabAsset(instance,folder+"/Variant.prefab");
                void Check()=>UnityReducedSkin.VerifyBindings(source,saved,source.GetComponent<SkinnedMeshRenderer>());
                if (fault=="valid") Check();
                else Assert.Throws<InvalidOperationException>(Check);
            }
            finally
            {
                if (instance) Object.DestroyImmediate(instance);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
