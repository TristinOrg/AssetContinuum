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
    // Armed synchronously for a test mesh with a unique morph marker during a single save.
    internal sealed class RoundtripTestImport : AssetPostprocessor
    {
        internal static Action<Mesh> OnMesh;
        internal static string ExpectedName;

        private static void OnPostprocessAllAssets(string[] imported,string[] deleted,string[] moved,string[] from)
        {
            if (OnMesh==null) return;
            foreach (string path in imported)
            {
                if (!path.StartsWith("Assets/SceneReplayRoundtrip",StringComparison.Ordinal) ||
                    !path.EndsWith("/Mesh.asset",StringComparison.Ordinal)) continue;
                var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (!mesh || mesh.GetBlendShapeIndex(ExpectedName)<0) continue;
                var inject=OnMesh;
                OnMesh=null;
                inject(mesh);
                EditorUtility.SetDirty(mesh);
                return;
            }
        }
    }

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
            mesh.AddBlendShapeFrame("Marker"+Guid.NewGuid().ToString("N"),100,new Vector3[6],null,null);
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

        private JObject SaveRequest()=>new() { ["mode"]="roundtrip", ["action"]="save", ["ticket"]=Run(request)["ticket"] };

        [Test]
        public void PrivateMeshOnlyChangesPositionsAndOneVariantBinding()
        {
            var ticket=SaveRequest();
            var result=Run(ticket);
            var path=(string)result["prefab"];
            output=Path.GetDirectoryName(path).Replace('\\','/');
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.AreSame(source,PrefabUtility.GetCorrespondingObjectFromSource(prefab));
            var original=source.GetComponent<SkinnedMeshRenderer>();
            var saved=prefab.GetComponent<SkinnedMeshRenderer>();
            var edited=saved.sharedMesh;
            Assert.AreNotSame(mesh,edited);
            Assert.AreSame(edited,AssetDatabase.LoadAssetAtPath<Mesh>((string)result["mesh"]));
            Assert.AreSame(mesh,instance.GetComponent<SkinnedMeshRenderer>().sharedMesh);
            Assert.AreSame(mesh,original.sharedMesh);
            Assert.IsFalse(PrefabUtility.HasPrefabInstanceAnyOverrides(instance,false));
            Assert.AreEqual(.1f,mesh.vertices[4].x);
            var expected=mesh.vertices;
            expected[4].x=.15f;
            CollectionAssert.AreEqual(expected,edited.vertices);
            CollectionAssert.AreEqual(mesh.uv,edited.uv);
            CollectionAssert.AreEqual(mesh.normals,edited.normals);
            CollectionAssert.AreEqual(mesh.bindposes,edited.bindposes);
            CollectionAssert.AreEqual(mesh.boneWeights,edited.boneWeights);
            CollectionAssert.AreEqual(original.sharedMaterials,saved.sharedMaterials);
            CollectionAssert.AreEqual(original.bones.Select(b=>b.name),saved.bones.Select(b=>b.name));
            Assert.AreEqual("Smile",edited.GetBlendShapeName(0));
            Assert.AreEqual(25,saved.GetBlendShapeWeight(0));
            var delta=new Vector3[6];
            edited.GetBlendShapeFrameVertices(0,0,delta,null,null);
            Assert.AreEqual(.02f,delta[3].y);
            Assert.Throws<ArgumentException>(()=>Run(ticket));
        }

        [Test]
        public void LongerSkinExpandsRootLocalCullingBoundsWithoutShrinkingOldCoverage()
        {
            request["positions"][5][1]=2.5f;
            request["maxDisplacement"]=.8f;
            var result=Run(SaveRequest());
            var path=(string)result["prefab"];
            output=Path.GetDirectoryName(path).Replace('\\','/');
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var skin=prefab.GetComponent<SkinnedMeshRenderer>();
            var old=source.GetComponent<SkinnedMeshRenderer>().localBounds;
            var bounds=skin.localBounds;
            var space=skin.rootBone.worldToLocalMatrix*skin.transform.localToWorldMatrix;
            var tip=space.MultiplyPoint3x4(skin.sharedMesh.vertices[5]);
            Assert.IsFalse(old.Contains(tip));
            Assert.IsTrue(bounds.Contains(tip));
            Assert.IsTrue(bounds.Contains(old.max));
            Assert.IsTrue(bounds.Contains(old.min));
            Assert.GreaterOrEqual(bounds.extents.x,old.extents.x+.749f);
        }

        [Test]
        public void UnrecordedSlotChangesCannotBeDiscardedBySavingFromSource()
        {
            instance.GetComponent<SkinnedMeshRenderer>().sharedMaterials=
                instance.GetComponent<SkinnedMeshRenderer>().sharedMaterials.Reverse().ToArray();
            if (PrefabUtility.HasPrefabInstanceAnyOverrides(instance,false))
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(instance,"{'mode':'roundtrip','action':'export','renderer':0}"));
            else
            {
                var data=UnityModelAgent.Run(instance,"{'mode':'roundtrip','action':'export','renderer':0}");
                request["stamp"]=data["stamp"];
                var ticket=SaveRequest();
                var folders=AssetDatabase.GetSubFolders("Assets");
                StringAssert.Contains("material slots",Assert.Throws<InvalidOperationException>(()=>Run(ticket)).Message);
                CollectionAssert.AreEquivalent(folders,AssetDatabase.GetSubFolders("Assets"));
            }
        }

        [TestCase("swap")]
        [TestCase("move")]
        [TestCase("override")]
        [TestCase("reimport")]
        [TestCase("ticket")]
        public void StaleSaveCannotWriteOrBeRetried(string change)
        {
            var ticket=SaveRequest();
            var folders=AssetDatabase.GetSubFolders("Assets");
            var skin=instance.GetComponent<SkinnedMeshRenderer>();
            switch (change)
            {
                case "swap": skin.bones=skin.bones.Reverse().ToArray(); break;
                case "move": instance.transform.position=Vector3.left; break;
                case "override": skin.sharedMaterials=skin.sharedMaterials.Reverse().ToArray(); break;
                case "reimport": AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(mesh),ImportAssetOptions.ForceUpdate); break;
                case "ticket": ticket["ticket"]="wrong"; break;
            }
            Assert.Throws<ArgumentException>(()=>Run(ticket));
            Assert.Throws<ArgumentException>(()=>Run(ticket));
            CollectionAssert.AreEquivalent(folders,AssetDatabase.GetSubFolders("Assets"));
        }

        [TestCase("valid")]
        [TestCase("nonfinite")]
        [TestCase("truncated")]
        [TestCase("malformed")]
        [TestCase("slot")]
        [TestCase("range")]
        public void CompactPositionsUseTheSameChecks(string change)
        {
            var data=UnityModelAgent.Run(instance,"{'mode':'roundtrip','action':'export','renderer':0,'compact':true}");
            Assert.IsTrue((bool)data["compact"]);
            var positions=Convert.FromBase64String((string)data["positions"]);
            Assert.AreEqual(6*12,positions.Length);
            Assert.AreEqual(.1f,BitConverter.ToSingle(positions,4*12));
            Assert.AreEqual("AwAAAAQAAAAFAAAA",(string)data["submeshes"][1]);
            float value=change=="nonfinite" ? float.NaN : .15f;
            BitConverter.GetBytes(value).CopyTo(positions,4*12);
            request["compact"]=true;
            request["positions"]=Convert.ToBase64String(positions);
            request["submeshes"]=data["submeshes"];
            switch (change)
            {
                case "valid":
                    var result=Run(request);
                    Assert.AreEqual(1,(int)result["changed"]);
                    Assert.AreEqual(.05f,(float)result["peakDisplacement"],1e-6f);
                    CollectionAssert.AreEqual(new[]{1},result["affectedSlots"].Values<int>());
                    return;
                case "truncated": request["positions"]=Convert.ToBase64String(positions,0,positions.Length-1); break;
                case "malformed": request["positions"]=new string('!',positions.Length/3*4); break;
                case "slot": request["submeshes"][0]=request["submeshes"][1]; break;
                case "range": request["maxDisplacement"]=.01; break;
            }
            Assert.Throws<ArgumentException>(()=>Run(request));
        }

        [TestCase("binding")]
        [TestCase("uv")]
        [TestCase("morph")]
        [TestCase("weights")]
        public void ImportChangesWithIdenticalCountsRollBackTheOutput(string channel)
        {
            var ticket=SaveRequest();
            var folders=AssetDatabase.GetSubFolders("Assets");
            var before=UnitySelectionStamp.Capture(instance);
            RoundtripTestImport.ExpectedName=mesh.GetBlendShapeName(1);
            RoundtripTestImport.OnMesh=copy=>
            {
                output=Path.GetDirectoryName(AssetDatabase.GetAssetPath(copy)).Replace('\\','/');
                if (channel=="binding")
                {
                    var poses=copy.bindposes;
                    poses[0].m03+=.01f;
                    copy.bindposes=poses;
                }
                else if (channel=="uv")
                {
                    var uv=copy.uv;
                    uv[0].x+=.01f;
                    copy.uv=uv;
                }
                else if (channel=="morph")
                {
                    copy.ClearBlendShapes();
                    copy.AddBlendShapeFrame("Smile",100,new Vector3[6],null,null);
                    copy.AddBlendShapeFrame(RoundtripTestImport.ExpectedName,100,new Vector3[6],null,null);
                }
                else
                {
                    var weights=copy.boneWeights;
                    weights[0].boneIndex0=1;
                    copy.boneWeights=weights;
                }
            };
            try
            {
                var failure=Assert.Throws<ArgumentException>(()=>
                {
                    var saved=Run(ticket);
                    output=Path.GetDirectoryName((string)saved["prefab"]).Replace('\\','/');
                });
                StringAssert.Contains("mesh streams or skin",failure.Message);
                Assert.IsNotEmpty(output);
                Assert.IsFalse(AssetDatabase.IsValidFolder(output));
                CollectionAssert.AreEquivalent(folders,AssetDatabase.GetSubFolders("Assets"));
                Assert.AreEqual(before,UnitySelectionStamp.Capture(instance));
            }
            finally
            {
                RoundtripTestImport.OnMesh=null;
                RoundtripTestImport.ExpectedName=null;
            }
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
