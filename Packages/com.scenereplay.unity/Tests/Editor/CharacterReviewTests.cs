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
    }
}
