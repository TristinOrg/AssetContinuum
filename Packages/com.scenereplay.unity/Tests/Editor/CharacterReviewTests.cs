using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterReviewTests
    {
        [Test]
        public void ViewLimitsCountTopLeftPixelsAndProtectTheEntireOppositeView()
        {
            // Two 8x8 views, RGB comparison rows plus heat map, stored bottom-up.
            var sheet=new Texture2D(16,24,TextureFormat.RGB24,false);
            try
            {
                var data=new Color32[16*24];
                var views=new JArray("front","back");
                var limits=JObject.Parse("{'front':{'rect':[3,1,2,2],'minChanged':1},'back':{}}");
                JObject Measure()=>UnityCharacterComparison.Measure(sheet,data,views,1,false,limits);
                Assert.IsFalse((bool)Measure()["passed"]);
                data[(8+6)*16+3]=new Color32(8,0,0,255);
                data[(8+6)*16+5]=new Color32(7,0,0,255);
                Assert.IsTrue((bool)Measure()["passed"]);
                data[(8+6)*16+5]=new Color32(8,0,0,255);
                Assert.AreEqual(1,(int)Measure()["metrics"][0]["outside"]);
                Assert.IsFalse((bool)Measure()["passed"]);
                limits["front"]["maxOutside"]=1;
                Assert.IsTrue((bool)Measure()["passed"]);
                data[8*16+8]=new Color32(0,255,0,255);
                Assert.IsFalse((bool)Measure()["passed"]);
                limits["side"]=new JObject();
                Assert.Throws<ArgumentException>(()=>Measure());
            }
            finally { Object.DestroyImmediate(sheet); }
        }

        [Test]
        public void BooleanReviewKeepsTheFourGeometryViewsAndUnknownModesAreRejected()
        {
            using var sample=new SkinnedSample();
            var result=UnityModelAgent.Run(sample.Root,"{'mode':'character','review':true}");
            Assert.AreEqual(4,result["review"]["views"].Count());
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(sample.Root,"{'mode':'character','review':'unknown'}"));
        }

        [Test]
        public void UnframedPortraitCannotLeaveAChangedExpression()
        {
            using var sample=new SkinnedSample();
            sample.Head.name="Unmapped";
            const string request="{'mode':'character','action':'edit','review':'portrait',"+
                "'edits':[{'kind':'blendShape','name':'Smile','weight':80}]}";
            StringAssert.Contains("portrait",Assert.Throws<InvalidOperationException>(()=>
                UnityModelAgent.Run(sample.Root,request)).Message);
            Assert.AreEqual(0,sample.Skin.GetBlendShapeWeight(0));
        }

        [TestCase("full")]
        [TestCase("portrait")]
        public void MaterialPreviewShowsSecondSlotOnGpuOrExplainsHeadlessLimit(string view)
        {
            using var sample=new SkinnedSample();
            sample.Mesh.subMeshCount=2;
            sample.Mesh.SetTriangles(new[]{0,1,2},0);
            sample.Mesh.SetTriangles(new[]{3,4,5},1);
            sample.Root.transform.SetPositionAndRotation(new Vector3(23,-4,17),Quaternion.Euler(8,59,12));
            sample.Root.transform.localScale=Vector3.one*3;
            var original=new Material(Shader.Find("Unlit/Color")) { name="Cloth",color=Color.blue };
            var tex=new Texture2D(2,2);
            var rt=RenderTexture.active;
            bool asyncShaders=ShaderUtil.allowAsyncCompilation;
            int previews=EditorSceneManager.previewSceneCount;
            try
            {
                sample.Skin.sharedMaterials=new[]{original,original};
                string request="{'mode':'character','action':'preview','compact':true,'review':'"+view+
                    "','edits':[{'kind':'tint','renderer':'.','slot':1,'material':'Cloth','color':'#00FF00'}]}";
                if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null)
                    StringAssert.Contains("graphics device",Assert.Throws<InvalidOperationException>(()=>
                        UnityModelAgent.Run(sample.Root,request)).Message);
                else
                {
                    var image=UnityModelAgent.Run(sample.Root,request)["review"];
                    Assert.AreEqual("material",(string)image["renderer"]);
                    Assert.AreEqual(view,(string)image["views"][0]);
                    Assert.IsTrue(tex.LoadImage(Convert.FromBase64String((string)image["imageBase64"])));
                    Assert.AreEqual((int)image["width"],tex.width);
                    Assert.Greater(tex.GetPixels32().Count(c=>c.g>200 && c.r<55 && c.b<55),200);
                }
                CollectionAssert.AreEqual(new[]{original,original},sample.Skin.sharedMaterials);
                Assert.AreEqual(previews,EditorSceneManager.previewSceneCount);
                Assert.AreSame(rt,RenderTexture.active);
                Assert.AreEqual(asyncShaders,ShaderUtil.allowAsyncCompilation);
            }
            finally { Object.DestroyImmediate(original); Object.DestroyImmediate(tex); }
        }

        [Test]
        public void TurnaroundUsesTheCharacterAxesAndFramesDepthWithoutMovingLiveObjects()
        {
            using var sample=new SkinnedSample();
            var root=sample.Root.transform;
            root.SetPositionAndRotation(new Vector3(17,3,-9),Quaternion.Euler(12,58,7));
            root.localScale=Vector3.one*1.7f;
            sample.Skin.enabled=false;
            var front=new Material(Shader.Find("Unlit/Color")) { color=Color.blue };
            var rear=new Material(front) { color=Color.green };
            var tex=new Texture2D(2,2);
            int scenes=EditorSceneManager.previewSceneCount;
            void Marker(float z,Material material)
            {
                var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.SetParent(root,false);
                cube.transform.localPosition=Vector3.forward*z;
                cube.GetComponent<MeshRenderer>().sharedMaterial=material;
            }
            try
            {
                if (SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null)
                {
                    // The flat skin has nonempty front geometry but no side silhouette.
                    sample.Skin.enabled=true;
                    sample.Skin.sharedMaterial=front;
                    root.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                    StringAssert.Contains("empty material view",Assert.Throws<InvalidOperationException>(()=>View()).Message);
                    root.SetPositionAndRotation(new Vector3(17,3,-9),Quaternion.Euler(12,58,7));
                    sample.Skin.enabled=false;
                }
                Marker(2,front);
                Marker(-2,rear);
                var stamp=UnitySelectionStamp.Capture(sample.Root);
                JObject View()=>UnityModelAgent.Run(sample.Root,"{'mode':'character','review':'turnaround'}");
                if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null)
                    StringAssert.Contains("graphics device",Assert.Throws<InvalidOperationException>(()=>View()).Message);
                else
                {
                    var image=View()["review"];
                    CollectionAssert.AreEqual(new[]{"front","yaw90","back","yaw270"},image["views"].Values<string>());
                    Assert.IsTrue(tex.LoadImage(Convert.FromBase64String((string)image["imageBase64"])));
                    Assert.AreEqual(2048,tex.width);
                    Assert.AreEqual(512,tex.height);
                    bool Blue(int pane,int x)
                    {
                        var c=tex.GetPixel(pane*512+x,256);
                        Assert.Less(c.r,.15f);
                        Assert.Greater(Mathf.Max(c.b,c.g),.8f);
                        return c.b>c.g;
                    }
                    Assert.IsTrue(Blue(0,256));
                    Assert.IsFalse(Blue(2,256));
                    Assert.AreNotEqual(Blue(1,65),Blue(1,447));
                    Assert.AreEqual(Blue(1,65),Blue(3,447));
                    Assert.AreEqual(Blue(1,447),Blue(3,65));
                }
                Assert.AreEqual(stamp,UnitySelectionStamp.Capture(sample.Root));
                Assert.AreEqual(scenes,EditorSceneManager.previewSceneCount);
            }
            finally { Object.DestroyImmediate(front); Object.DestroyImmediate(rear); Object.DestroyImmediate(tex); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void MotionReviewComparesTheSameFrameWithOriginalMaterials(bool controlsHead)
        {
            using var sample=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","MotionImage"));
            Assert.IsNotEmpty(folder);
            var body=new Material(Shader.Find("Unlit/Color")) { color=Color.blue };
            var head=new Material(Shader.Find("Unlit/Color")) { color=Color.green };
            var tex=new Texture2D(2,2);
            try
            {
                sample.Mesh.subMeshCount=2;
                sample.Mesh.SetTriangles(new[]{0,1,2},0);
                sample.Mesh.SetTriangles(new[]{3,4,5},1);
                sample.Skin.sharedMaterials=new[]{body,head};
                var clip=new AnimationClip { name="Reach" };
                AssetDatabase.CreateAsset(clip,folder+"/Reach.anim");
                string path=controlsHead ? "Hips/Head" : "Hips";
                void Curve(string property,float start,float end)=>AnimationUtility.SetEditorCurve(clip,
                    EditorCurveBinding.FloatCurve(path,typeof(Transform),property),AnimationCurve.Linear(0,start,1,end));
                // headRatio changes both scale and the head's vertical anchor.
                foreach (char axis in "xyz") Curve("m_LocalScale."+axis,1,1.2f);
                float y=(controlsHead ? sample.Head : sample.Hips).localPosition.y;
                Curve("m_LocalPosition.y",y,y+.04f);
                var controller=UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPathWithClip(
                    folder+"/Reach.controller",clip);
                var animator=sample.Root.AddComponent<Animator>();
                animator.runtimeAnimatorController=controller;
                var position=sample.Head.localPosition;
                int scenes=EditorSceneManager.previewSceneCount;
                var rt=RenderTexture.active;
                bool asyncShaders=ShaderUtil.allowAsyncCompilation;
                const string request="{'mode':'character','action':'preview','edits':[{'kind':'headRatio','heads':5}],"+
                    "'motionCheck':{'clip':'Reach','seconds':0.5,'requireRetained':true,'review':true}}";
                if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null)
                    StringAssert.Contains("graphics device",Assert.Throws<InvalidOperationException>(()=>
                        UnityModelAgent.Run(sample.Root,request)).Message);
                else
                {
                    var result=UnityModelAgent.Run(sample.Root,request);
                    var motion=result["motionCheck"];
                    Assert.AreEqual(!controlsHead,(bool)motion["retained"]);
                    Assert.AreEqual(controlsHead,result["ticket"]==null);
                    Assert.IsTrue(tex.LoadImage(Convert.FromBase64String((string)motion["review"]["imageBase64"])));
                    Assert.AreEqual(1024,tex.width);
                    Assert.AreEqual(512,tex.height);
                    var pixels=tex.GetPixels32();
                    bool Green(Color32 c)=>c.g>200 && c.b<55 && c.r<55;
                    int left=0,right=0,changed=0;
                    for (int row=0;row<512;row++)
                    for (int x=0;x<512;x++)
                    {
                        int i=row*1024+x;
                        var a=pixels[i];
                        var b=pixels[i+512];
                        if (Green(a)) left++;
                        if (Green(b)) right++;
                        if (a.r!=b.r || a.g!=b.g || a.b!=b.b) changed++;
                    }
                    Assert.Greater(left,200,"Missing head material");
                    Assert.Greater(pixels.Count(c=>c.b>200 && c.r<55 && c.g<55),1000,"Missing body material");
                    if (controlsHead) Assert.LessOrEqual(changed,16,"Overwritten edit still visible");
                    else Assert.Greater(right,left*1.5f,"Retained head enlargement missing from right panel");
                }
                Assert.AreEqual(position,sample.Head.localPosition);
                Assert.AreEqual(Vector3.one,sample.Head.localScale);
                Assert.AreEqual(Vector3.up,sample.Hips.localPosition);
                Assert.AreEqual(Vector3.one,sample.Hips.localScale);
                Assert.AreSame(controller,animator.runtimeAnimatorController);
                CollectionAssert.AreEqual(new[]{body,head},sample.Skin.sharedMaterials);
                Assert.AreEqual(scenes,EditorSceneManager.previewSceneCount);
                Assert.AreSame(rt,RenderTexture.active);
                Assert.AreEqual(asyncShaders,ShaderUtil.allowAsyncCompilation);
            }
            finally
            {
                Object.DestroyImmediate(tex);
                Object.DestroyImmediate(head);
                Object.DestroyImmediate(body);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
