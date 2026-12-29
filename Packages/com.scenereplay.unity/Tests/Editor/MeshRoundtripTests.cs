using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class MeshRoundtripTests
    {
        private string folder,output;
        private GameObject instance,source;
        private Mesh mesh;
        private JObject request;

        private JObject Run(JObject input)=>UnityModelAgent.Run(instance,input.ToString(Formatting.None));

        [SetUp]
        public void SetUp()
        {
            using var sample=new SkinnedSample();
            folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","RoundtripTest"));
            Assert.IsNotEmpty(folder);
            mesh=sample.Mesh;
            mesh.subMeshCount=2;
            mesh.SetTriangles(new[]{0,1,2},0);
            mesh.SetTriangles(new[]{3,4,5},1);
            mesh.uv=Enumerable.Range(0,6).Select(i=>Vector2.one*i).ToArray();
            mesh.RecalculateNormals();
            AssetDatabase.CreateAsset(mesh,folder+"/Skin.asset");
            var materials=new[]{new Material(Shader.Find("Standard")),new Material(Shader.Find("Standard"))};
            for (int i=0;i<materials.Length;i++) AssetDatabase.CreateAsset(materials[i],folder+"/"+i+".mat");
            sample.Skin.sharedMaterials=materials;
            sample.Skin.SetBlendShapeWeight(0,25);
            source=PrefabUtility.SaveAsPrefabAsset(sample.Root,folder+"/Base.prefab");
            sample.Dispose();
            instance=(GameObject)PrefabUtility.InstantiatePrefab(source);
            var data=UnityModelAgent.Run(instance,"{'mode':'roundtrip','action':'export','renderer':0}");
            request=new JObject { ["mode"]="roundtrip", ["action"]="preview", ["stamp"]=data["stamp"],
                ["positions"]=data["positions"], ["submeshes"]=data["submeshes"], ["maxDisplacement"]=.1f };
            request["positions"][4][0]=.15f;
        }

        [TearDown]
        public void TearDown()
        {
            if (instance) Object.DestroyImmediate(instance);
            if (!string.IsNullOrEmpty(output)) AssetDatabase.DeleteAsset(output);
            if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
            output=folder=null;
        }

        [Test]
        public void ReportsChangedSlotWithoutWritingToSelectionOrProject()
        {
            var folders=AssetDatabase.GetSubFolders("Assets");
            var result=Run(request);
            Assert.IsFalse((bool)result["applied"]);
            Assert.AreEqual(1,(int)result["changed"]);
            Assert.AreEqual(.05f,(float)result["peakDisplacement"],1e-6f);
            CollectionAssert.AreEqual(new[]{1},result["affectedSlots"].Values<int>());
            Assert.AreSame(mesh,instance.GetComponent<SkinnedMeshRenderer>().sharedMesh);
            CollectionAssert.AreEquivalent(folders,AssetDatabase.GetSubFolders("Assets"));
        }

        [TestCase("winding")]
        [TestCase("slot")]
        [TestCase("stale")]
        [TestCase("nonfinite")]
        [TestCase("extra")]
        [TestCase("count")]
        [TestCase("range")]
        [TestCase("noop")]
        public void RejectsInvalidOrStaleResults(string fault)
        {
            switch (fault)
            {
                case "winding": request["submeshes"][0]=new JArray(0,2,1); break;
                case "slot": request["submeshes"]=new JArray(request["submeshes"].Reverse()); break;
                case "stale": instance.transform.position=Vector3.right; break;
                case "nonfinite": request["positions"][0][0]=float.NaN; break;
                case "extra": request["materials"]=new JArray(); break;
                case "count": request["positions"][0].Remove(); break;
                case "range": request["maxDisplacement"]=.01; break;
                case "noop": request["positions"][4][0]=.1f; break;
            }
            var error=Assert.Throws<ArgumentException>(()=>Run(request));
            if (fault!="stale") StringAssert.DoesNotContain("stale",error.Message);
            Assert.AreSame(mesh,instance.GetComponent<SkinnedMeshRenderer>().sharedMesh);
        }
    }
}
