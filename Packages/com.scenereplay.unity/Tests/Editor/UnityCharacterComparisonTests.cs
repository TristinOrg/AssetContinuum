using System;
using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityCharacterComparisonTests
    {
        [TestCase("../Assets/a.prefab")]
        [TestCase("Assets/../outside.prefab")]
        [TestCase("Assets/missing.prefab")]
        public void InvalidCandidateCannotFallBackToSelection(string path)
        {
            using var sample=new SkinnedSample();
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(sample.Root,
                "{'mode':'character','action':'compare','candidate':'"+path+"'}"));
        }

        [Test]
        public void ReopenedComparisonChecksUnmodifiedControlAndNeverRelaxesLimits()
        {
            var root=GameObject.CreatePrimitive(PrimitiveType.Cube);
            string path=UnityEditor.AssetDatabase.GenerateUniqueAssetPath("Assets/AtlasCompare.prefab");
            try
            {
                UnityEditor.PrefabUtility.SaveAsPrefabAsset(root,path);
                Newtonsoft.Json.Linq.JObject Compare(string limits)=>UnityModelAgent.Run(root,
                    "{'mode':'character','action':'compare','candidate':'"+path+"','viewLimits':"+limits+"}");
                Assert.Throws<ArgumentException>(()=>Compare("{}"));
                if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) return;
                var identical=Compare("{'front':{}}");
                Assert.AreEqual("pixel-center",(string)identical["sampling"]);
                Assert.IsTrue((bool)identical["controlStable"]);
                Assert.IsTrue((bool)identical["verified"]);
                root.transform.localScale=Vector3.one*2;
                var smaller=Compare("{'front':{}}");
                Assert.IsTrue((bool)smaller["controlStable"]);
                Assert.IsFalse((bool)smaller["passed"]);
                Assert.IsFalse((bool)smaller["verified"]);
                Assert.Greater((int)smaller["metrics"][0]["outside"],0);
            }
            finally { Object.DestroyImmediate(root); UnityEditor.AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void LightRigIsSharedByBothRowsAndControlWithoutChangingTheScene()
        {
            var root=GameObject.CreatePrimitive(PrimitiveType.Sphere);
            string path=UnityEditor.AssetDatabase.GenerateUniqueAssetPath("Assets/LitCompare.prefab");
            int scenes=EditorSceneManager.previewSceneCount;
            try
            {
                UnityEditor.PrefabUtility.SaveAsPrefabAsset(root,path);
                Newtonsoft.Json.Linq.JObject Render(string light)=>UnityModelAgent.Run(root,
                    "{'mode':'character','action':'compare','candidate':'"+path+"','includeImage':true,"+
                    "'viewLimits':{'front':{}},'lighting':"+light+"}");
                Assert.Throws<ArgumentException>(()=>Render("'unknown'"));
                Assert.Throws<ArgumentException>(()=>Render("false"));
                if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) return;
                var images=new System.Collections.Generic.HashSet<string>();
                foreach (var rig in new[]{"studio","warm","cool"})
                {
                    var report=Render("'"+rig+"'");
                    Assert.AreEqual(rig,(string)report["lighting"]);
                    Assert.IsTrue((bool)report["verified"]);
                    Assert.IsTrue(images.Add((string)report["imageBase64"]));
                }
                Assert.AreEqual(scenes,EditorSceneManager.previewSceneCount);
            }
            finally { Object.DestroyImmediate(root); UnityEditor.AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void DetectsUnlitShadersOnPreparedActorsEvenWhenTheImageBudgetPasses()
        {
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            var a=GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var b=Object.Instantiate(a);
            var unlit=new Material(Shader.Find("Unlit/Color"));
            var limits=Newtonsoft.Json.Linq.JObject.Parse("{'front':{},'back':{}}");
            try
            {
                var lit=UnityCharacterComparison.CompareGuarded(a,b,limits,"warm",requireLightResponse:true);
                Assert.IsTrue((bool)lit["lightResponsive"]);
                Assert.IsTrue((bool)lit["verified"]);
                Assert.AreEqual("cool",(string)lit["probeLighting"]);
                a.GetComponent<Renderer>().sharedMaterial=b.GetComponent<Renderer>().sharedMaterial=unlit;
                var flat=UnityCharacterComparison.CompareGuarded(a,b,limits,"cool",requireLightResponse:true);
                Assert.IsTrue((bool)flat["passed"]);
                Assert.IsTrue((bool)flat["controlStable"]);
                Assert.IsFalse((bool)flat["verified"]);
                Assert.IsFalse((bool)flat["lightResponsive"]);
                Assert.AreEqual(0,(int)flat["metrics"][0]["baselineLightPixels"]);
                Assert.AreEqual(0,(int)flat["metrics"][0]["candidateLightPixels"]);
                Assert.Throws<ArgumentException>(()=>UnityCharacterComparison.CompareGuarded(a,b,null));
                Assert.Throws<ArgumentException>(()=>UnityCharacterComparison.CompareGuarded(a,b,limits,"moon"));
            }
            finally { Object.DestroyImmediate(a); Object.DestroyImmediate(b); Object.DestroyImmediate(unlit); }
        }

        [Test]
        public void ShaderStatesNeedTwoRealResponsesAndKeepSourceOverridesAndGlobals()
        {
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            var a=GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var b=Object.Instantiate(a);
            var material=new Material(Shader.Find("Standard"));
            var limits=Newtonsoft.Json.Linq.JObject.Parse("{'front':{},'back':{}}");
            float global=Shader.GetGlobalFloat("_Metallic");
            try
            {
                var block=new MaterialPropertyBlock();
                block.SetColor("_Color",Color.red);
                block.SetFloat("_Metallic",.25f);
                var left=a.GetComponent<Renderer>();
                var right=b.GetComponent<Renderer>();
                left.sharedMaterial=right.sharedMaterial=material;
                left.SetPropertyBlock(block);
                right.SetPropertyBlock(block,0);
                var report=UnityCharacterComparison.CompareShaderStates(a,b,limits,"_Metallic",0,1);
                Assert.IsTrue((bool)report["verified"]);
                Assert.IsTrue((bool)report["shaderResponsive"]);
                Assert.IsNull(report["lightResponsive"]);
                Assert.IsTrue((bool)report["alternate"]["passed"]);
                Assert.Greater((int)report["metrics"][0]["candidateResponsePixels"],0);
                Assert.AreEqual(0,(int)report["alternate"]["controlMetrics"][0]["changedPixels"]);
                Assert.AreEqual(global,Shader.GetGlobalFloat("_Metallic"));
                Assert.AreEqual(0,material.GetFloat("_Metallic"));
                left.GetPropertyBlock(block);
                Assert.AreEqual(.25f,block.GetFloat("_Metallic"));
                right.GetPropertyBlock(block,0);
                Assert.AreEqual(.25f,block.GetFloat("_Metallic"));
                Assert.AreEqual(Color.red,block.GetColor("_Color"));
                var ignored=UnityCharacterComparison.CompareShaderStates(a,b,limits,"_UnusedParameter",0,1);
                Assert.IsTrue((bool)ignored["passed"]);
                Assert.IsFalse((bool)ignored["shaderResponsive"]);
                Assert.IsFalse((bool)ignored["verified"]);
                Assert.Throws<ArgumentException>(()=>UnityCharacterComparison.CompareShaderStates(a,b,limits,"_Scale",1,1));
                Assert.Throws<ArgumentException>(()=>UnityCharacterComparison.CompareShaderStates(a,b,limits,"_Scale",0,float.NaN));
                Assert.Throws<ArgumentException>(()=>UnityCharacterComparison.CompareShaderStates(a,b,limits,"",0,1));
            }
            finally { Object.DestroyImmediate(a); Object.DestroyImmediate(b); Object.DestroyImmediate(material); }
        }

        [Test]
        public void AlternateStateCanExposeAChangeHiddenByTheFirstState()
        {
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            var a=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var b=Object.Instantiate(a);
            var material=new Material(Shader.Find("SceneReplay/Character study"));
            var left=Object.Instantiate(a.GetComponent<MeshFilter>().sharedMesh);
            a.GetComponent<MeshFilter>().sharedMesh=left;
            var right=Object.Instantiate(b.GetComponent<MeshFilter>().sharedMesh);
            b.GetComponent<MeshFilter>().sharedMesh=right;
            try
            {
                left.colors=Enumerable.Repeat(Color.red,left.vertexCount).ToArray();
                right.colors=Enumerable.Repeat(Color.blue,right.vertexCount).ToArray();
                a.GetComponent<Renderer>().sharedMaterial=b.GetComponent<Renderer>().sharedMaterial=material;
                var limits=Newtonsoft.Json.Linq.JObject.Parse("{'front':{}}");
                var report=UnityCharacterComparison.CompareShaderStates(a,b,limits,"_Detail",0,1);
                Assert.IsTrue((bool)report["controlStable"]);
                Assert.IsTrue((bool)report["shaderResponsive"]);
                Assert.IsTrue((bool)report["passed"]);
                Assert.IsFalse((bool)report["alternate"]["passed"]);
                Assert.Greater((int)report["alternate"]["metrics"][0]["outside"],0);
                Assert.IsFalse((bool)report["verified"]);
            }
            finally
            {
                Object.DestroyImmediate(a); Object.DestroyImmediate(b); Object.DestroyImmediate(material);
                Object.DestroyImmediate(left); Object.DestroyImmediate(right);
            }
        }

        [Test]
        public void LocalFacingAxisRotatesBothRowsAndControlTogether()
        {
            var a=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var b=Object.Instantiate(a);
            try
            {
                var budgets=Newtonsoft.Json.Linq.JObject.Parse("{'front':{},'yaw90':{}}");
                Assert.Throws<ArgumentException>(()=>UnityCharacterComparison.CompareGuarded(a,b,budgets,frontAxis:"+y"));
                if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) return;
                a.transform.rotation=Quaternion.Euler(0,36,0);
                b.transform.localScale=new Vector3(.5f,1,1);
                var z=UnityCharacterComparison.CompareGuarded(a,b,budgets,frontAxis:"+z");
                var x=UnityCharacterComparison.CompareGuarded(a,b,budgets,frontAxis:"+x");
                Assert.IsTrue((bool)x["controlStable"]);
                Assert.AreEqual("+x",(string)x["frontAxis"]);
                Assert.Greater((int)z["metrics"][0]["changedPixels"],(int)z["metrics"][1]["changedPixels"]);
                Assert.Greater((int)x["metrics"][1]["changedPixels"],(int)x["metrics"][0]["changedPixels"]);
            }
            finally { Object.DestroyImmediate(a); Object.DestroyImmediate(b); }
        }

        [Test]
        public void PoseSamplesBothCopiesWithoutWritingTheSourceAndRejectsUnboundTracks()
        {
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            var root=new GameObject("Actor",typeof(Animator));
            var arm=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            arm.SetParent(root.transform,false);
            var body=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            body.name="Body";
            body.SetParent(root.transform,false);
            body.localScale=Vector3.one*1.5f;
            string path=UnityEditor.AssetDatabase.GenerateUniqueAssetPath("Assets/PoseCompare.prefab");
            string motion=UnityEditor.AssetDatabase.GenerateUniqueAssetPath("Assets/Reach.anim");
            int scenes=EditorSceneManager.previewSceneCount;
            try
            {
                var clip=new AnimationClip();
                UnityEditor.AssetDatabase.CreateAsset(clip,motion);
                void Curve(string target)=>UnityEditor.AnimationUtility.SetEditorCurve(clip,
                    UnityEditor.EditorCurveBinding.FloatCurve(target,typeof(Transform),"m_LocalPosition.x"),
                    AnimationCurve.Linear(0,0,1,2));
                Curve("Cube");
                UnityEditor.PrefabUtility.SaveAsPrefabAsset(root,path);
                Newtonsoft.Json.Linq.JObject Compare(string value)=>UnityModelAgent.Run(root,
                    "{'mode':'character','action':'compare','candidate':'"+path+"','lighting':'warm',"+
                    "'viewLimits':{'front':{}},'pose':{'clip':{'path':'"+motion+"'},'seconds':"+value+"}}");
                Assert.Throws<ArgumentException>(()=>Compare("1.1"));
                var first=Compare("0");
                var last=Compare("1");
                Assert.IsTrue((bool)last["verified"]);
                Assert.Greater((float)last["span"],(float)first["span"]+1);
                Assert.AreEqual(Vector3.zero,arm.localPosition);
                Curve("Ghost");
                StringAssert.Contains("missing Transform",Assert.Throws<ArgumentException>(()=>Compare("0")).Message);
                Assert.AreEqual(scenes,EditorSceneManager.previewSceneCount);
            }
            finally
            {
                Object.DestroyImmediate(root);
                UnityEditor.AssetDatabase.DeleteAsset(path);
                UnityEditor.AssetDatabase.DeleteAsset(motion);
            }
        }

        [Test]
        public void ExcludesShadowProxiesAndRejectsUnresolvedDisplayGeometry()
        {
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            var a=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var b=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var shell=GameObject.CreatePrimitive(PrimitiveType.Cube);
            shell.transform.SetParent(b.transform,false);
            shell.transform.localScale=Vector3.one*2;
            var proxy=shell.GetComponent<MeshRenderer>();
            var visible=b.GetComponent<MeshRenderer>();
            try
            {
                proxy.shadowCastingMode=ShadowCastingMode.ShadowsOnly;
                var same=UnityCharacterComparison.Compare(a,b);
                Assert.IsTrue(same["metrics"].All(m=>(int)m["changedPixels"]==0));
                var lod=b.AddComponent<LODGroup>();
                lod.SetLODs(new[]{new LOD(.6f,new Renderer[]{visible}),new LOD(.1f,new Renderer[]{proxy})});
                StringAssert.Contains("unresolvedLOD",Assert.Throws<InvalidOperationException>(()=>
                    UnityCharacterComparison.Compare(a,b)).Message);
                lod.enabled=false;
                visible.additionalVertexStreams=b.GetComponent<MeshFilter>().sharedMesh;
                StringAssert.Contains("additionalVertexStreams",Assert.Throws<InvalidOperationException>(()=>
                    UnityCharacterComparison.Compare(a,b)).Message);
            }
            finally { Object.DestroyImmediate(a); Object.DestroyImmediate(b); }
        }

        [Test]
        public void SharedFrameKeepsPlacementOutAndShowsScaleAndColorChanges()
        {
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            var a=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var b=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var mat=new Material(Shader.Find("Unlit/Color")) {color=Color.red};
            var other=new Material(mat) {color=Color.blue};
            var tex=new Texture2D(2,2);
            int scenes=EditorSceneManager.previewSceneCount;
            try
            {
                a.GetComponent<Renderer>().sharedMaterial=b.GetComponent<Renderer>().sharedMaterial=mat;
                b.transform.SetPositionAndRotation(new Vector3(3,4,5),Quaternion.Euler(0,90,0));
                var same=UnityCharacterComparison.Compare(a,b);
                Assert.IsNull(same["imageBase64"]);
                Assert.AreEqual(4,same["metrics"].Count());
                Assert.IsTrue(same["metrics"].All(m=>(int)m["changedPixels"]==0));
                b.transform.localScale=Vector3.one*.8f;
                var scaled=UnityCharacterComparison.Compare(a,b);
                Assert.IsTrue(scaled["metrics"].All(m=>(int)m["changedPixels"]>0));
                b.GetComponent<Renderer>().sharedMaterial=other;
                var diff=UnityCharacterComparison.Compare(a,b,includeImage:true);
                Assert.IsTrue(diff["metrics"].All(m=>(double)m["meanAbsoluteRgb"]>.1));
                Assert.IsTrue(tex.LoadImage(Convert.FromBase64String((string)diff["imageBase64"])));
                Assert.AreEqual(2048,tex.width);
                Assert.AreEqual(1536,tex.height);
                Assert.Greater(tex.GetPixel(256,1280).r,.9f);
                Assert.Greater(tex.GetPixel(256,768).b,.9f);
                Assert.Greater(tex.GetPixel(256,256).g,.9f);
                Assert.AreEqual(new Vector3(3,4,5),b.transform.position);
                b.GetComponent<Renderer>().enabled=false;
                Assert.Throws<InvalidOperationException>(()=>UnityCharacterComparison.Compare(a,b));
                Assert.AreEqual(scenes,EditorSceneManager.previewSceneCount);
            }
            finally
            {
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
                Object.DestroyImmediate(mat);
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(tex);
            }
        }
    }
}
