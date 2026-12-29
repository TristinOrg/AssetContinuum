using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityCharacterLayersTests
    {
        private static JObject Pick(string path,int slot=0)=>new JObject { ["path"]=path,["submesh"]=slot };
        private static JObject Pair(params JObject[] parts)=>new JObject {
            ["baselineHair"]=new JArray(parts),["candidateHair"]=new JArray(parts) };

        private static void AddHead(SkinnedSample sample,Material mat)
        {
            // The shared skin fixture is planar. Supply a head visible from both profile views.
            var head=GameObject.CreatePrimitive(PrimitiveType.Sphere);
            head.transform.SetParent(sample.Head,false);
            head.transform.localScale=Vector3.one*.24f;
            head.transform.localPosition=Vector3.back*.11f;
            head.GetComponent<Renderer>().sharedMaterial=mat;
        }

        [Test]
        public void RejectsOneSidedDuplicateAndMalformedSelectors()
        {
            using var sample=new SkinnedSample();
            void Reject(JObject q)=>Assert.Throws<ArgumentException>(()=>
                UnityCharacterComparison.Appearance(sample.Root,sample.Root,q));
            Reject(Pair(Pick("."),Pick(".")));
            Reject(Pair(Pick(".",-1)));
            Reject(new JObject { ["baselineHair"]=new JArray(Pick(".")) });
            Reject(new JObject { ["hair"]="all" });
            var conflict=Pair(Pick("."));
            conflict["baselineEyes"]=Pick(".");
            Reject(conflict);
            foreach (var pair in new[]{new JArray("a"),new JArray("a","a"),new JArray("a",4)})
            {
                var anchor=Pick(".");
                anchor["blinkPair"]=pair;
                Reject(new JObject { ["baselineEyes"]=anchor });
            }
        }

        [Test]
        public void LateralControlsRequireDistinctLandmarksAndKeepNeutralRegistration()
        {
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            using var sample=new SkinnedSample();
            var body=new Material(Shader.Find("Unlit/Color")) { color=Color.blue };
            try
            {
                sample.Skin.sharedMaterial=body;
                AddHead(sample,body);
                var torso=GameObject.CreatePrimitive(PrimitiveType.Cube);
                torso.transform.SetParent(sample.Hips,false);
                torso.transform.localScale=new Vector3(.25f,1,.13f);
                torso.GetComponent<Renderer>().sharedMaterial=body;
                var mesh=sample.Mesh;
                mesh.vertices=new[]{ new Vector3(-.04f,1.62f,.04f),new Vector3(-.03f,1.62f,.04f),
                    new Vector3(-.035f,1.63f,.04f),new Vector3(.03f,1.62f,.04f),
                    new Vector3(.04f,1.62f,.04f),new Vector3(.035f,1.63f,.04f) };
                mesh.RecalculateBounds();
                void Add(string name,params int[] indices)
                {
                    var delta=new Vector3[6];
                    foreach (int i in indices) delta[i]=Vector3.down*.01f;
                    mesh.AddBlendShapeFrame(name,100,delta,null,null);
                }
                Add("first",0,1,2);
                Add("second",3,4,5);
                Add("mixed",0,3,4,5);
                sample.Skin.SetBlendShapeWeight(mesh.GetBlendShapeIndex("first"),75);
                var eye=Pick(".");
                eye["blinkPair"]=new JArray("second","first");
                var q=new JObject { ["baselineEyes"]=eye,["candidateEyes"]=eye };
                JObject Compare()=>UnityCharacterComparison.Appearance(sample.Root,sample.Root,q);
                var layers=Compare()["layers"];
                Assert.AreEqual("lateralMorphs",(string)layers["eyeCalibration"][0]);
                Assert.IsTrue((bool)layers["face"]["available"]);
                Assert.AreEqual(75,sample.Skin.GetBlendShapeWeight(mesh.GetBlendShapeIndex("first")));
                q["candidateEyes"]["blinkPair"]=new JArray("first","mixed");
                Assert.Throws<ArgumentException>(()=>Compare());

                // Pivots 2 cm apart, visible patches 7 cm apart. Changing the morph
                // weight must not move the automatically registered sampling windows.
                Transform Joint(string name,float x)
                {
                    var t=new GameObject(name).transform;
                    t.SetParent(sample.Head,false);
                    t.localPosition=Vector3.right*x;
                    return t;
                }
                var bones=new[]{Joint("LeftEye",-.01f),Joint("RightEye",.01f)};
                sample.Skin.bones=bones;
                mesh.bindposes=bones.Select(b=>b.worldToLocalMatrix).ToArray();
                q.RemoveAll();
                var auto=Compare()["layers"];
                Assert.AreEqual("headEnvelope",(string)auto["hair"]["signal"]);
                Assert.AreEqual(4,auto["hair"]["views"].Count());
                Assert.AreEqual("eyeSkin",(string)auto["eyeCalibration"][0]);
                sample.Skin.SetBlendShapeWeight(mesh.GetBlendShapeIndex("first"),0);
                var neutral=Compare()["layers"];
                JToken Centers(JToken result)=>result["face"]["regions"]["leftEye"]["centersPixelsBottomLeft"];
                for (int row=0;row<2;row++)
                for (int dim=0;dim<2;dim++)
                    Assert.AreEqual((float)Centers(auto)[row][dim],(float)Centers(neutral)[row][dim],.05f);
            }
            finally { Object.DestroyImmediate(body); }
        }

        [Test]
        public void MaterialPassHonorsCutoutAndNeverChangesTheSource()
        {
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            using var sample=new SkinnedSample();
            var body=new Material(Shader.Find("Unlit/Color")) {color=Color.blue};
            var mat=new Material(Shader.Find("Unlit/Transparent Cutout"));
            var tex=new Texture2D(2,2,TextureFormat.RGBA32,false);
            int count=EditorSceneManager.previewSceneCount;
            try
            {
                sample.Skin.sharedMaterial=body;
                AddHead(sample,body);
                var card=GameObject.CreatePrimitive(PrimitiveType.Cube);
                card.name="Patch";
                card.transform.SetParent(sample.Root.transform,false);
                card.transform.localPosition=new Vector3(0,1.625f,.16f);
                card.transform.localScale=Vector3.one*.12f;
                mat.mainTexture=tex;
                card.GetComponent<Renderer>().sharedMaterial=mat;
                int Pixels(Color color)
                {
                    tex.SetPixels(Enumerable.Repeat(color,4).ToArray());
                    tex.Apply();
                    var r=UnityCharacterComparison.Appearance(sample.Root,sample.Root,Pair(Pick("Patch")));
                    Assert.IsNull(r["imageBase64"]);
                    Assert.IsTrue((bool)r["layers"]["materialPass"]);
                    return (int)r["layers"]["affectedPixels"][0][0];
                }
                Assert.AreEqual(0,Pixels(Color.clear));
                Assert.Greater(Pixels(Color.red),100);
                Assert.AreSame(mat,card.GetComponent<Renderer>().sharedMaterial);
                Assert.IsTrue(card.GetComponent<Renderer>().enabled);
                Assert.Throws<ArgumentException>(()=>UnityCharacterComparison.Appearance(sample.Root,sample.Root,Pair(Pick("Patch",4))));
                Assert.AreEqual(count,EditorSceneManager.previewSceneCount);
            }
            finally { Object.DestroyImmediate(mat); Object.DestroyImmediate(tex); Object.DestroyImmediate(body); }
        }

        [Test]
        public void APartialSubmeshMaskNeverEditsTheSourceIndexBuffer()
        {
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            using var sample=new SkinnedSample();
            var mat=new Material(Shader.Find("Unlit/Color")) {color=Color.red};
            var blue=new Material(Shader.Find("Unlit/Color")) {color=Color.blue};
            try
            {
                AddHead(sample,blue);
                sample.Mesh.subMeshCount=2;
                sample.Mesh.SetTriangles(new[]{0,1,2},0);
                sample.Mesh.SetTriangles(new[]{3,4,5},1);
                sample.Skin.sharedMaterials=new[]{mat,mat};
                var r=UnityCharacterComparison.Appearance(sample.Root,sample.Root,Pair(Pick(".",1)),true);
                Assert.IsNotEmpty((string)r["layers"]["revealedImageBase64"]);
                Assert.AreEqual("selectedHairRgbDifference",(string)r["layers"]["hair"]["signal"]);
                Assert.IsFalse((bool)r["layers"]["hair"]["available"]);
                Assert.Greater((int)r["layers"]["affectedPixels"][0][0],100);
                CollectionAssert.AreEqual(new[]{3,4,5},sample.Mesh.GetTriangles(1));
                Assert.AreSame(sample.Mesh,sample.Skin.sharedMesh);
            }
            finally { Object.DestroyImmediate(mat); Object.DestroyImmediate(blue); }
        }
    }
}
