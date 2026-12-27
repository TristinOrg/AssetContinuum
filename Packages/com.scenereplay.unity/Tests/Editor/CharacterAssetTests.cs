using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterAssetTests
    {
        private readonly List<string> folders=new();
        private GameObject instance;
        private Object[] previous;

        [SetUp]
        public void SetUp() => previous=Selection.objects;

        [TearDown]
        public void TearDown()
        {
            if (instance!=null) Object.DestroyImmediate(instance);
            Selection.objects=previous;
            foreach (string folder in folders.AsEnumerable().Reverse())
                AssetDatabase.DeleteAsset(folder);
            folders.Clear();
        }

        private string Save(string action)
        {
            var result=UnityModelAgent.Run(instance,"{'mode':'character','action':'"+action+"'}");
            if (action=="create") instance=Selection.activeGameObject;
            string path=(string)result["prefab"];
            folders.Add(Path.GetDirectoryName(path).Replace((char)92,'/'));
            return path;
        }

        [TestCase("uniform")]
        [TestCase("track")]
        public void PresetPersistsFaceAndReplayableOptions(string preset)
        {
            var result=UnityModelAgent.Run(null,"{'mode':'character','action':'create','options':{'preset':'"+
                preset+"','height':1.77,'skinColor':'#FFD5AF','controls':{'face':{'eyeDepth':0.5}}}}");
            instance=Selection.activeGameObject;
            string path=(string)result["prefab"];
            folders.Add(Path.GetDirectoryName(path).Replace((char)92,'/'));
            AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.True(prefab.GetComponent<Animator>().avatar.isHuman);
            var face=prefab.transform.Find("Face").GetComponent<SkinnedMeshRenderer>();
            Assert.AreEqual("SceneReplay/Character study",face.sharedMaterial.shader.name);
            Assert.AreEqual(3,face.sharedMesh.blendShapeCount);
            Assert.AreEqual(face.sharedMesh.vertexCount,face.sharedMesh.colors32.Length);
            var recipe=AssetDatabase.LoadAllAssetsAtPath((string)result["designAsset"])
                .OfType<TextAsset>().Single(a=>a.name=="CharacterDesign");
            var options=JObject.Parse(recipe.text);
            Assert.AreEqual(preset,(string)options["preset"]);
            Assert.AreEqual("#FFD5AF",(string)options["skinColor"]);
            Assert.AreEqual(1.77f,(float)options["height"]);
            Assert.AreEqual(1f,(float)options["build"]);
            Assert.AreEqual(.5f,(float)options["controls"]["face"]["eyeDepth"]);
            Assert.NotNull(options["controls"]["body"]["waistWidth"]);
            var copy=UnityCharacterBuilder.Create(options);
            try
            {
                var twin=copy.transform.Find("Face").GetComponent<SkinnedMeshRenderer>();
                CollectionAssert.AreEqual(face.sharedMesh.colors32,twin.sharedMesh.colors32);
                Assert.Less(Vector3.Distance(face.sharedMesh.bounds.size,twin.sharedMesh.bounds.size),.0001f);
            }
            finally { UnityCharacterBuilder.Dispose(copy); }
        }

        [Test]
        public void BindPoseDetailsAreOptInWithoutBypassingSkinAudit()
        {
            Save("create");
            var summary=UnityModelAgent.Run(instance,"{}")["analysis"]["skin"];
            var full=UnityModelAgent.Run(instance,"{'mode':'character','includeBindings':true}")["analysis"]["skin"];
            Assert.IsFalse((bool)summary["bindingsIncluded"]);
            Assert.IsTrue((bool)full["bindingsIncluded"]);
            Assert.IsNull(summary["skins"][0]["bones"]);
            Assert.AreEqual(16,full["skins"][0]["bones"][0]["bindPose"].Count());
            Assert.IsTrue(JToken.DeepEquals(summary["skins"][0]["weights"],full["skins"][0]["weights"]));
            Assert.Less(summary.ToString().Length*2,full.ToString().Length);
            var skin=instance.GetComponentInChildren<SkinnedMeshRenderer>();
            var bones=skin.bones;
            bones[0]=null;
            skin.bones=bones;
            Assert.IsFalse((bool)UnityModelAgent.Run(instance,"{}")["analysis"]["skin"]["valid"]);
        }

        [Test]
        public void DesignLeavesNoSceneObjectOrAsset()
        {
            static int RendererCount()
            {
#if UNITY_6000_7_OR_NEWER
                return Object.FindObjectsByType<SkinnedMeshRenderer>().Length;
#else
                return Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsSortMode.None).Length;
#endif
            }

            int before=RendererCount();
            var result=UnityModelAgent.Run(null,"{'mode':'character','action':'design','review':true,'options':{'height':1.65}}");
            Assert.IsFalse((bool)result["applied"]);
            Assert.IsNull(result["prefab"]);
            Assert.IsNotEmpty((string)result["review"]["imageBase64"]);
            Assert.AreEqual(before,RendererCount());
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(null,
                "{'mode':'character','action':'create','path':'Assets/existing.prefab'}"));
        }

        [Test]
        public void CreateEditAndSaveVariantPreserveOriginalAndReloadedMorph()
        {
            string original=Save("create");
            var skin=instance.GetComponentsInChildren<SkinnedMeshRenderer>().Single(s=>s.name=="Mouth");
            Assert.IsTrue(EditorUtility.IsPersistent(skin.sharedMesh));
            Assert.IsTrue(EditorUtility.IsPersistent(instance.GetComponent<Animator>().avatar));
            UnityModelAgent.Run(instance,"{'mode':'character','action':'edit','edits':[{'kind':'blendShape','name':'Smile','weight':65}]}");
            string variant=Save("save");
            Assert.AreNotEqual(original,variant);
            var saved=AssetDatabase.LoadAssetAtPath<GameObject>(variant);
            var source=AssetDatabase.LoadAssetAtPath<GameObject>(original);
            float Smile(GameObject root)=>root.GetComponentsInChildren<SkinnedMeshRenderer>()
                .Single(s=>s.name=="Mouth").GetBlendShapeWeight(0);
            Assert.AreEqual(65,Smile(saved));
            Assert.AreEqual(0,Smile(source));
            var analysis=UnityModelAgent.Run(saved,"{}")["analysis"];
            Assert.IsTrue((bool)analysis["skin"]["valid"]);
            Assert.IsTrue((bool)analysis["rig"]["complete"]);
            Assert.IsTrue((bool)analysis["rig"]["valid"]);
        }
    }
}
