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
        [TestCase("disabled")]
        [TestCase("rootMotion")]
        [TestCase("culling")]
        [TestCase("updateMode")]
        [TestCase("hidden")]
        [TestCase("inactive")]
        [TestCase("shadows")]
        [TestCase("receive")]
        [TestCase("layer")]
        [TestCase("bounds")]
        [TestCase("quality")]
        [TestCase("offscreen")]
        [TestCase("preserved")]
        [TestCase("expression")]
        [TestCase("controller")]
        public void BodyReductionPreservesSiblingFace(string fault)
        {
            using var sample=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","BodyReduction"));
            Assert.IsNotEmpty(folder);
            GameObject instance=null;
            try
            {
                var body=sample.Skin;
                var face=new GameObject("Face").AddComponent<SkinnedMeshRenderer>();
                face.transform.SetParent(sample.Root.transform,false);
                face.sharedMesh=Object.Instantiate(sample.Mesh);
                face.bones=body.bones;
                face.rootBone=body.rootBone;
                face.SetBlendShapeWeight(0,35);
                sample.Mesh.ClearBlendShapes();
                AssetDatabase.CreateAsset(face.sharedMesh,folder+"/Face.asset");
                AssetDatabase.CreateAsset(sample.Mesh,folder+"/Body.asset");
                var clip=new AnimationClip();
                AssetDatabase.CreateAsset(clip,folder+"/Talk.anim");
                AnimationUtility.SetEditorCurve(clip,EditorCurveBinding.FloatCurve("Face",typeof(SkinnedMeshRenderer),
                    "blendShape.Smile"),AnimationCurve.Linear(0,10,1,40));
                sample.Root.AddComponent<Animator>().runtimeAnimatorController=
                    UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Talk.controller",clip);
                var source=PrefabUtility.SaveAsPrefabAsset(sample.Root,folder+"/Source.prefab");
                instance=(GameObject)PrefabUtility.InstantiatePrefab(source);
                var copy=Object.Instantiate(sample.Mesh);
                copy.triangles=new[]{0,1,2};
                AssetDatabase.CreateAsset(copy,folder+"/Reduced.asset");
                var target=instance.GetComponent<SkinnedMeshRenderer>();
                target.sharedMesh=copy;
                var sibling=instance.transform.Find("Face").GetComponent<SkinnedMeshRenderer>();
                var animator=instance.GetComponent<Animator>();
                if (fault=="disabled") animator.enabled=false;
                if (fault=="rootMotion") animator.applyRootMotion=!animator.applyRootMotion;
                if (fault=="culling") animator.cullingMode=AnimatorCullingMode.CullCompletely;
                if (fault=="updateMode") animator.updateMode=AnimatorUpdateMode.UnscaledTime;
                if (fault=="hidden") sibling.enabled=false;
                if (fault=="inactive") sibling.gameObject.SetActive(false);
                if (fault=="shadows") sibling.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
                if (fault=="receive") sibling.receiveShadows=!sibling.receiveShadows;
                if (fault=="layer") sibling.gameObject.layer=2;
                if (fault=="bounds") sibling.localBounds=new Bounds(Vector3.up*300,Vector3.one);
                if (fault=="quality") target.quality=SkinQuality.Bone1;
                if (fault=="offscreen") sibling.updateWhenOffscreen=!sibling.updateWhenOffscreen;
                if (fault=="expression") sibling.SetBlendShapeWeight(0,0);
                if (fault=="controller") animator.runtimeAnimatorController=null;
                foreach (var item in new Object[]{target,sibling,sibling.gameObject,animator})
                    PrefabUtility.RecordPrefabInstancePropertyModifications(item);
                var saved=PrefabUtility.SaveAsPrefabAsset(instance,folder+"/Variant.prefab");
                void Check()=>UnityReducedSkin.VerifyBindings(source,saved,source.GetComponent<SkinnedMeshRenderer>());
                if (fault!="preserved")
                {
                    Assert.Throws<InvalidOperationException>(Check);
                    return;
                }
                Check();
                Object.DestroyImmediate(instance);
                instance=(GameObject)PrefabUtility.InstantiatePrefab(saved);
                animator=instance.GetComponent<Animator>();
                animator.Rebind();
                animator.Update(0);
                animator.Update(.5f);
                Assert.AreEqual(25,instance.transform.Find("Face").GetComponent<SkinnedMeshRenderer>().GetBlendShapeWeight(0),.01);
            }
            finally
            {
                if (instance) Object.DestroyImmediate(instance);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [TestCase("driven")]
        [TestCase("otherPath")]
        [TestCase("lost")]
        [TestCase("retained")]
        [TestCase("valid")]
        [TestCase("pose")]
        [TestCase("bind")]
        [TestCase("uv")]
        [TestCase("uv1")]
        [TestCase("uv7")]
        [TestCase("dimension")]
        [TestCase("bone")]
        public void VerifyVariant(string fault)
        {
            using var sample=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","ReducedSkinFixture"));
            Assert.IsNotEmpty(folder);
            GameObject instance=null;
            try
            {
                bool driven=fault=="driven" || fault=="otherPath";
                if (driven)
                {
                    var clip=new AnimationClip();
                    AssetDatabase.CreateAsset(clip,folder+"/Talk.anim");
                    var binding=EditorCurveBinding.FloatCurve(fault=="driven"?"":"Other",typeof(SkinnedMeshRenderer),"blendShape.Smile");
                    AnimationUtility.SetEditorCurve(clip,binding,AnimationCurve.Linear(0,0,1,100));
                    sample.Root.AddComponent<Animator>().runtimeAnimatorController=
                        UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Face.controller",clip);
                }
                else if (fault!="lost" && fault!="retained") sample.Mesh.ClearBlendShapes();
                sample.Mesh.uv=new Vector2[6];
                sample.Mesh.uv2=new Vector2[6];
                sample.Mesh.SetUVs(7,new Vector4[6]);
                AssetDatabase.CreateAsset(sample.Mesh,folder+"/Original.asset");
                var source=PrefabUtility.SaveAsPrefabAsset(sample.Root,folder+"/Source.prefab");
                instance=(GameObject)PrefabUtility.InstantiatePrefab(source);
                var skin=instance.GetComponent<SkinnedMeshRenderer>();
                var copy=Object.Instantiate(sample.Mesh);
                if (driven || fault=="lost") copy.ClearBlendShapes();
                copy.triangles=new[]{0,1,2};
                if (fault=="uv") copy.uv=null;
                if (fault=="uv1") copy.uv2=null;
                if (fault=="uv7") copy.uv8=null;
                if (fault=="dimension") copy.uv8=new Vector2[6];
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
                else
                {
                    var failure=Assert.Throws<InvalidOperationException>(Check);
                    if (driven) Assert.AreEqual(fault=="driven",failure.Message.Contains("Smile bound by Face/Talk"),failure.Message);
                    if (fault=="lost") StringAssert.Contains("Missing 1 blend shape(s), first: Smile",failure.Message);
                    if (fault=="retained") StringAssert.Contains("unverified morph",failure.Message);
                    if (fault=="uv1") StringAssert.Contains("Missing UV1",failure.Message);
                    if (fault=="uv7") StringAssert.Contains("Missing UV7",failure.Message);
                    if (fault=="dimension") StringAssert.Contains("UV7 dimension",failure.Message);
                }
            }
            finally
            {
                if (instance) Object.DestroyImmediate(instance);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
