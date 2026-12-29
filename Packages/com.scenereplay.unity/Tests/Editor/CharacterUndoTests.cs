using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterUndoTests
    {
        [TestCase("wrapper")]
        [TestCase("nested")]
        [TestCase("preview")]
        [TestCase("edit")]
        [TestCase("limit")]
        public void PrefabRollbackPreservesUnrecordedBoneRotations(string scenario)
        {
            var previous=Selection.objects;
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","PoseFixture"));
            Assert.IsNotEmpty(folder);
            GameObject instance=null;
            try
            {
                using var sample=new SkinnedSample();
                var peer=new GameObject("Sibling").transform;
                peer.SetParent(sample.Hips,false);
                peer.localPosition=Vector3.left;
                sample.Skin.bones=new[] { sample.Hips,sample.Head,peer };
                sample.Mesh.bindposes=new[] { sample.Hips.worldToLocalMatrix,sample.Head.worldToLocalMatrix,peer.worldToLocalMatrix };
                var weights=sample.Mesh.boneWeights;
                weights[0].boneIndex0=2;
                sample.Mesh.boneWeights=weights;
                AssetDatabase.CreateAsset(sample.Mesh,folder+"/Skin.asset");
                sample.Root.AddComponent<Animator>();
                var prop=GameObject.CreatePrimitive(PrimitiveType.Cube);
                prop.name="Watch";
                prop.transform.SetParent(sample.Root.transform,false);
                var asset=PrefabUtility.SaveAsPrefabAsset(sample.Root,folder+"/Actor.prefab");
                instance=(GameObject)PrefabUtility.InstantiatePrefab(asset);
                Selection.activeGameObject=instance;
                var head=instance.transform.Find("Hips/Head");
                var sibling=instance.transform.Find("Hips/Sibling");
                var animator=instance.GetComponent<Animator>();
                var controller=UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(folder+"/Live.controller");
                animator.runtimeAnimatorController=controller;
                animator.enabled=false;
                animator.applyRootMotion=true;
                animator.updateMode=AnimatorUpdateMode.UnscaledTime;
                animator.cullingMode=AnimatorCullingMode.CullCompletely;
                // A previous script posed both bones without recording prefab overrides.
                var before=head.localRotation=Quaternion.Euler(8,7,-13);
                var other=sibling.localRotation=Quaternion.Euler(3,7,-1);
                var watch=instance.transform.Find("Watch");
                watch.gameObject.SetActive(false);
                watch.gameObject.layer=2;
                watch.GetComponent<MeshRenderer>().enabled=false;
                watch.GetComponent<Collider>().enabled=false;
                watch.GetComponent<MeshFilter>().sharedMesh=null;
                var skin=instance.GetComponent<SkinnedMeshRenderer>();
                bool receive=skin.receiveShadows=!skin.receiveShadows;
                bool offscreen=skin.updateWhenOffscreen=!skin.updateWhenOffscreen;
                skin.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;
                void Check(Quaternion expected)
                {
                    Assert.IsFalse(watch.gameObject.activeSelf);
                    Assert.AreEqual(2,watch.gameObject.layer);
                    Assert.IsFalse(watch.GetComponent<MeshRenderer>().enabled);
                    Assert.IsFalse(watch.GetComponent<Collider>().enabled);
                    Assert.IsNull(watch.GetComponent<MeshFilter>().sharedMesh);
                    Assert.AreEqual(receive,skin.receiveShadows);
                    Assert.AreEqual(offscreen,skin.updateWhenOffscreen);
                    Assert.AreEqual(UnityEngine.Rendering.ShadowCastingMode.TwoSided,skin.shadowCastingMode);
                    Assert.AreSame(controller,animator.runtimeAnimatorController);
                    Assert.IsFalse(animator.enabled);
                    Assert.IsTrue(animator.applyRootMotion);
                    Assert.AreEqual(AnimatorUpdateMode.UnscaledTime,animator.updateMode);
                    Assert.AreEqual(AnimatorCullingMode.CullCompletely,animator.cullingMode);
                    Assert.Less(Quaternion.Angle(expected,head.localRotation),.08f,"head");
                    Assert.Less(Quaternion.Angle(other,sibling.localRotation),.08f,"sibling");
                    Assert.AreEqual(Quaternion.identity,asset.transform.Find("Hips/Head").localRotation);
                    Assert.AreEqual(Quaternion.identity,asset.transform.Find("Hips/Sibling").localRotation);
                }

                skin.SetBlendShapeWeight(0,35);
                string[] Overrides()=>System.Array.ConvertAll(PrefabUtility.GetPropertyModifications(instance),
                    m=>$"{m.target}.{m.propertyPath}={m.value} {m.objectReference}");
                var initial=Overrides();
                var request=JObject.Parse("{'mode':'character','action':'edit','edits':[{'kind':'pose','bone':'Head','euler':[0,0,17]}]}");
                if (scenario=="wrapper")
                {
                    var parent=new GameObject("Container");
                    try
                    {
                        instance.transform.SetParent(parent.transform,false);
                        request["action"]="preview";
                        UnityModelAgent.Run(parent,request.ToString());
                    }
                    finally
                    {
                        instance.transform.SetParent(null,false);
                        Object.DestroyImmediate(parent);
                    }
                }
                else if (scenario=="nested")
                {
                    var ex=Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(instance.transform.Find("Hips").gameObject,request.ToString()));
                    StringAssert.Contains("shape.character.scope",ex.Message);
                }
                else if (scenario=="limit")
                {
                    request["maxDisplacement"]=0.0001f;
                    var ex=Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(instance,request.ToString()));
                    StringAssert.Contains("shape.character.displacement",ex.Message);
                }
                else
                {
                    request["action"]=scenario;
                    var result=UnityModelAgent.Run(instance,request.ToString());
                    Assert.Greater((int)result["verification"]["movedVertices"],0);
                    if (scenario=="edit")
                    {
                        Check(before*Quaternion.Euler(0,0,17));
                        Undo.PerformUndo();
                    }
                }
                Check(before);
                Assert.AreEqual(35,skin.GetBlendShapeWeight(0));
                if (scenario!="edit") CollectionAssert.AreEquivalent(initial,Overrides());
            }
            finally
            {
                Selection.objects=previous;
                if (instance!=null) Object.DestroyImmediate(instance);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
