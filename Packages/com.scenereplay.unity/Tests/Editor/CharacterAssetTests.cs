using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterAssetTests
    {
        private GameObject instance;
        private Object[] previous;
        private string sourceFolder,variantFolder;

        [SetUp]
        public void SetUp() => previous=Selection.objects;

        [TearDown]
        public void TearDown()
        {
            if (instance!=null) Object.DestroyImmediate(instance);
            Selection.objects=previous;
            if (!string.IsNullOrEmpty(variantFolder)) AssetDatabase.DeleteAsset(variantFolder);
            if (!string.IsNullOrEmpty(sourceFolder)) AssetDatabase.DeleteAsset(sourceFolder);
            variantFolder=sourceFolder=null;
        }

        [Test]
        public void BindPoseDetailsAreOptInWithoutBypassingSkinAudit()
        {
            using var sample=new SkinnedSample();
            var summary=UnityModelAgent.Run(sample.Root,"{}")["analysis"]["skin"];
            var full=UnityModelAgent.Run(sample.Root,"{'mode':'character','includeBindings':true}")["analysis"]["skin"];
            Assert.IsTrue((bool)summary["valid"]);
            Assert.IsFalse((bool)summary["bindingsIncluded"]);
            Assert.IsTrue((bool)full["bindingsIncluded"]);
            Assert.IsNull(summary["skins"][0]["bones"]);
            Assert.AreEqual(16,full["skins"][0]["bones"][0]["bindPose"].Count());
            Assert.IsTrue(JToken.DeepEquals(summary["skins"][0]["weights"],full["skins"][0]["weights"]));
            var bones=sample.Skin.bones;
            bones[0]=null;
            sample.Skin.bones=bones;
            Assert.IsFalse((bool)UnityModelAgent.Run(sample.Root,"{}")["analysis"]["skin"]["valid"]);
        }

        [TestCase("design")]
        [TestCase("create")]
        public void GenerationActionsAreRejectedWithoutSideEffects(string action)
        {
            using var sample=new SkinnedSample();
            var folders=AssetDatabase.GetSubFolders("Assets");
            int before=SceneManager.GetActiveScene().rootCount;
            var command="{'mode':'character','action':'"+action+"'}";
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(null,command));
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(sample.Root,command));
            Assert.AreEqual(before,SceneManager.GetActiveScene().rootCount);
            CollectionAssert.AreEquivalent(folders,AssetDatabase.GetSubFolders("Assets"));
            CollectionAssert.AreEqual(previous,Selection.objects);
        }

        [Test]
        public void TransientMeshCannotBeSavedAsABrokenPrefab()
        {
            using var sample=new SkinnedSample();
            var folders=AssetDatabase.GetSubFolders("Assets");
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(sample.Root,"{'mode':'character','action':'save'}"));
            CollectionAssert.AreEquivalent(folders,AssetDatabase.GetSubFolders("Assets"));
            Assert.IsFalse(EditorUtility.IsPersistent(sample.Mesh));
            Assert.AreSame(sample.Mesh,sample.Skin.sharedMesh);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SaveDoesNotSilentlyDropRendererOverrides(bool accessory)
        {
            using var sample=new SkinnedSample();
            Renderer renderer=sample.Skin;
            if (accessory)
            {
                var badge=GameObject.CreatePrimitive(PrimitiveType.Cube);
                badge.name="Badge";
                badge.transform.SetParent(sample.Root.transform,false);
                badge.SetActive(false);
                renderer=badge.GetComponent<MeshRenderer>();
            }
            var block=new MaterialPropertyBlock();
            block.SetColor("_Color",Color.magenta);
            if (accessory) renderer.SetPropertyBlock(block);
            else
            {
                renderer.sharedMaterials=new Material[1];
                renderer.SetPropertyBlock(block,0);
            }
            var folders=AssetDatabase.GetSubFolders("Assets");
            var error=Assert.Throws<ArgumentException>(()=>
                UnityModelAgent.Run(sample.Root,"{'mode':'character','action':'save'}"));
            StringAssert.Contains("shape.character.propertyBlock",error.Message);
            if (accessory) StringAssert.Contains("Badge",error.Message);
            Assert.IsTrue(renderer.HasPropertyBlock());
            CollectionAssert.AreEquivalent(folders,AssetDatabase.GetSubFolders("Assets"));
        }

        [TestCase("physics material")]
        [TestCase("additional vertex streams")]
        [TestCase("material")]
        [TestCase("mesh")]
        public void HiddenAttachmentRequiresPersistentReferences(string field)
        {
            using var sample=new SkinnedSample();
            var badge=GameObject.CreatePrimitive(PrimitiveType.Cube);
            badge.name="Badge";
            badge.transform.SetParent(sample.Root.transform,false);
            badge.SetActive(false);
            var filter=badge.GetComponent<MeshFilter>();
            var renderer=badge.GetComponent<MeshRenderer>();
            Object temporary=null;
            try
            {
                if (field=="material") temporary=renderer.sharedMaterial=new Material(renderer.sharedMaterial);
                else if (field=="mesh") temporary=filter.sharedMesh=Object.Instantiate(filter.sharedMesh);
                else if (field=="additional vertex streams")
                    temporary=renderer.additionalVertexStreams=Object.Instantiate(filter.sharedMesh);
                else
                {
#if UNITY_6000_0_OR_NEWER
                    temporary=badge.GetComponent<Collider>().sharedMaterial=new PhysicsMaterial("Grip");
#else
                    temporary=badge.GetComponent<Collider>().sharedMaterial=new PhysicMaterial("Grip");
#endif
                }
                var error=Assert.Throws<ArgumentException>(()=>
                    UnityModelAgent.Run(sample.Root,"{'mode':'character','action':'save'}"));
                StringAssert.Contains("shape.character.attachment",error.Message);
                StringAssert.Contains(field+" on Badge",error.Message);
            }
            finally { if (temporary) Object.DestroyImmediate(temporary); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RejectsExternalLinksOnInactiveAccessories(bool joint)
        {
            using var sample=new SkinnedSample();
            var badge=new GameObject("Badge");
            badge.transform.SetParent(sample.Root.transform,false);
            badge.SetActive(false);
            var outside=new GameObject("SceneOnly");
            try
            {
                if (joint) badge.AddComponent<FixedJoint>().connectedBody=outside.AddComponent<Rigidbody>();
                else badge.AddComponent<UnityEngine.Animations.ParentConstraint>().AddSource(
                    new UnityEngine.Animations.ConstraintSource { sourceTransform=outside.transform,weight=1 });
                var error=Assert.Throws<ArgumentException>(()=>
                    UnityModelAgent.Run(sample.Root,"{'mode':'character','action':'save'}"));
                StringAssert.Contains("shape.prefab.external",error.Message);
                StringAssert.Contains("Badge",error.Message);
                StringAssert.Contains("SceneOnly",error.Message);
            }
            finally { Object.DestroyImmediate(outside); }
        }

        [Test]
        public void MissingControllerCannotBeMistakenForAnEmptySlot()
        {
            using var sample=new SkinnedSample();
            sourceFolder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","MissingController"));
            AssetDatabase.CreateAsset(sample.Mesh,sourceFolder+"/Weighted.asset");
            var controllerPath=sourceFolder+"/Original.controller";
            var controller=UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(controllerPath);
            sample.Root.AddComponent<Animator>().runtimeAnimatorController=controller;
            var path=sourceFolder+"/Original.prefab";
            PrefabUtility.SaveAsPrefabAsset(sample.Root,path);
            Assert.IsTrue(AssetDatabase.DeleteAsset(controllerPath));
            AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
            instance=(GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            var error=Assert.Throws<ArgumentException>(()=>
                UnityModelAgent.Run(instance,"{'mode':'character','action':'save'}"));
            StringAssert.Contains("shape.prefab.missing",error.Message);
            StringAssert.Contains("m_Controller",error.Message);
        }

        [Test]
        public void EditAndSaveVariantPreservesSourceAndReloadsMorph()
        {
            using var sample=new SkinnedSample();
            sourceFolder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","SkinFixture"));
            Assert.IsNotEmpty(sourceFolder);
            AssetDatabase.CreateAsset(sample.Mesh,sourceFolder+"/Weighted.asset");
            var source=PrefabUtility.SaveAsPrefabAsset(sample.Root,sourceFolder+"/Original.prefab");
            var edit=UnityModelAgent.Run(source,"{'mode':'character','action':'edit','edits':[{'kind':'blendShape','name':'Smile','weight':65}]}");
            instance=Selection.activeGameObject;
            Assert.IsTrue((bool)edit["asset"]);
            Assert.AreEqual(1,(int)edit["verification"]["movedVertices"]);
            Assert.AreEqual(.013f,(float)edit["verification"]["maxDisplacement"],1e-5f);
            var response=UnityModelAgent.Run(instance,"{'mode':'character','action':'save'}");
            string path=(string)response["prefab"];
            variantFolder=Path.GetDirectoryName(path).Replace((char)92,'/');
            Assert.AreNotEqual(sourceFolder,variantFolder);
            AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
            var saved=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var skin=saved.GetComponent<SkinnedMeshRenderer>();
            Assert.AreSame(sample.Mesh,skin.sharedMesh);
            Assert.AreEqual(65,skin.GetBlendShapeWeight(0));
            Assert.AreEqual(0,source.GetComponent<SkinnedMeshRenderer>().GetBlendShapeWeight(0));
            var analysis=UnityModelAgent.Run(saved,"{}")["analysis"];
            Assert.IsTrue((bool)analysis["skin"]["valid"]);
            Assert.IsTrue((bool)analysis["rig"]["valid"]);
            Assert.IsFalse((bool)analysis["rig"]["complete"]);
        }
    }
}
