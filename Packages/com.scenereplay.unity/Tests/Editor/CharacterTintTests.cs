using System;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterTintTests
    {
        private SkinnedSample sample;
        private Material cloth;
        private GameObject instance;
        private Object[] previous;
        private string sourceFolder,variantFolder;
        private static readonly Color Original=new(1,1,1,.25f);

        [SetUp]
        public void SetUp()
        {
            previous=Selection.objects;
            sample=new SkinnedSample();
            sample.Mesh.subMeshCount=2;
            sample.Mesh.SetTriangles(new[]{0,1,2},0);
            sample.Mesh.SetTriangles(new[]{3,4,5},1);
            cloth=new Material(Shader.Find("Standard")) { name="Cloth",color=Original };
            sample.Skin.sharedMaterials=new[]{cloth,cloth};
            Selection.activeGameObject=sample.Root;
        }

        [Test]
        public void LocateUsesWeightsEvenIfNamesLieAndReturnsAllMatchingSlots()
        {
            var image=new Texture2D(16,16);
            try
            {
                sample.Mesh.uv=new Vector2[6];
                cloth.name="boots";
                cloth.mainTexture=image;
                JObject Locate(string region)=>UnityModelAgent.Run(sample.Root,
                    new JObject { ["mode"]="character",["action"]="locate",["region"]=region }.ToString());
                var stamp=UnitySelectionStamp.Capture(sample.Root);
                Assert.AreEqual(1,(int)Locate("head")["candidates"][0]["slot"]);
                Assert.AreEqual(0,(int)Locate("torso")["candidates"][0]["slot"]);
                Assert.AreEqual("none",(string)Locate("feet")["status"]);
                Assert.Throws<ArgumentException>(()=>Locate("boots"));
                Assert.AreEqual(stamp,UnitySelectionStamp.Capture(sample.Root));
                sample.Mesh.SetTriangles(new[]{3,4,5},0);
                Assert.AreEqual("ambiguous",(string)Locate("head")["status"]);
                sample.Mesh.SetTriangles(new[]{0,1,2,3,4,5},0);
                var focused=UnityModelAgent.Run(sample.Root,"{'mode':'character','action':'locate','region':'head','minFraction':0.9}");
                Assert.AreEqual(2,(int)focused["unfilteredCount"]);
                Assert.AreEqual("single",(string)focused["status"]);
                Assert.AreEqual(1,(int)focused["candidates"][0]["slot"]);
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(sample.Root,
                    "{'mode':'character','action':'locate','region':'head','minFraction':1.1}"));
                sample.Mesh.SetTriangles(new[]{0,1,5},0);
                Assert.AreEqual("single",(string)Locate("head")["status"]);
                var block=new MaterialPropertyBlock();
                block.SetColor("_Color",Color.red);
                sample.Skin.SetPropertyBlock(block);
                Assert.AreEqual("none",(string)Locate("head")["status"]);
            }
            finally { cloth.mainTexture=null; Object.DestroyImmediate(image); }
        }

        [Test]
        public void AtlasProtectsOtherBonesAcrossRepeatedTilesAndRejectsChangedUv()
        {
            var image=new Texture2D(32,32,TextureFormat.RGBA32,false);
            int group=Undo.GetCurrentGroup();
            try
            {
                image.wrapMode=TextureWrapMode.Repeat;
                var pixels=new Color32[1024];
                Array.Fill(pixels,new Color32(255,255,255,255));
                image.SetPixels32(pixels); image.Apply();
                cloth.mainTexture=image;
                sample.Mesh.subMeshCount=1;
                sample.Mesh.triangles=new[]{0,1,2,3,4,5};
                sample.Skin.sharedMaterials=new[]{cloth};
                var uv=new[]{new Vector2(.25f,.25f),new Vector2(.5f,.25f),new Vector2(.25f,.5f),
                    new Vector2(-1,0),new Vector2(0,0),new Vector2(-1,1)};
                sample.Mesh.uv=uv;
                var q=TextureRequest(); q["slot"]=0; q.Remove("rect"); q["region"]="head"; q["includeImage"]=true;
                var info=UnityModelAgent.Run(sample.Root,q.ToString());
                Assert.IsNotEmpty((string)info["maskBase64"]);
                Assert.Greater((int)info["region"]["overlapTexels"],0);
                var edit=Tint(0,"#000000"); edit.Remove("color");
                edit["patch"]=new JObject { ["digest"]=info["digest"],["multiply"]="#00FFFF",
                    ["region"]="head",["maskDigest"]=info["region"]["maskDigest"],
                    ["rect"]=info["region"]["rect"],["maxPixels"]=1024 };
                uv[5].y=.75f; sample.Mesh.uv=uv;
                Assert.Throws<InvalidOperationException>(()=>Run(sample.Root,"preview",edit));
                uv[5].y=1; sample.Mesh.uv=uv;
                Run(sample.Root,"edit",edit);
                var actual=((Texture2D)sample.Skin.sharedMaterial.mainTexture).GetPixels32();
                Assert.AreEqual(0,actual[3*32+3].r);
                Assert.AreEqual(255,actual[9*32+9].r);
                Assert.AreEqual(255,actual[29*32+29].r);
                Assert.AreEqual(255,actual[0].r);
                Undo.PerformUndo();
                Assert.AreSame(image,sample.Skin.sharedMaterial.mainTexture);
                image.wrapMode=TextureWrapMode.Clamp;
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(sample.Root,q.ToString()));
            }
            finally
            {
                Undo.RevertAllDownToGroup(group);
                sample.Skin.sharedMaterials=new[]{cloth,cloth};
                cloth.mainTexture=null;
                Object.DestroyImmediate(image);
            }
        }

        [Test]
        public void LinkedMetalAndEmissionUseTheSameMaskAndPreserveUnselectedChannels()
        {
            int group=Undo.GetCurrentGroup();
            var baseMap=new Texture2D(2,2,TextureFormat.RGBA32,false);
            var data=new Texture2D(2,2,TextureFormat.RGBA32,false,true);
            try
            {
                var origin=new Color32(130,99,51,173);
                var packed=new[]{origin,origin,origin,origin};
                data.SetPixels32(packed); data.Apply();
                baseMap.SetPixels(new[]{Color.white,Color.clear,Color.white,Color.white}); baseMap.Apply();
                cloth.mainTexture=baseMap;
                cloth.SetTexture("_EmissionMap",baseMap);
                cloth.SetTexture("_MetallicGlossMap",data);
                cloth.SetTexture("_OcclusionMap",data);
                var q=TextureRequest();
                q["linked"]=new JArray("_MetallicGlossMap","_EmissionMap");
                var info=UnityModelAgent.Run(sample.Root,q.ToString());
                Assert.IsFalse((bool)info["linked"]["_MetallicGlossMap"]["sRGB"]);
                var metal=new JObject { ["property"]="_MetallicGlossMap",["channel"]="a",["factor"]=.5,
                    ["digest"]=info["linked"]["_MetallicGlossMap"]["digest"] };
                var edit=Tint(1,"#000000"); edit.Remove("color");
                edit["patch"]=new JObject { ["rect"]=info["rect"],["digest"]=info["digest"],
                    ["multiply"]="#AA77FF",["maxPixels"]=1,["linked"]=new JArray(metal,
                        new JObject { ["property"]="_EmissionMap",["digest"]=info["digest"] }) };
                var ticket=Run(sample.Root,"preview",edit)["ticket"];
                AssertShared();
                data.SetPixel(1,1,Color.white); data.Apply();
                Assert.Throws<InvalidOperationException>(()=>Apply(ticket));
                AssertShared();
                data.SetPixels32(packed); data.Apply();
                var change=Apply(Run(sample.Root,"preview",edit)["ticket"]);
                var variant=sample.Skin.sharedMaterials[1];
                var copy=(Texture2D)variant.GetTexture("_MetallicGlossMap");
                Assert.AreSame(variant.mainTexture,variant.GetTexture("_EmissionMap"));
                Assert.AreSame(data,variant.GetTexture("_OcclusionMap"));
                Assert.AreEqual(1,(int)change["changes"][0]["patch"]["linked"]["_MetallicGlossMap"]["changedPixels"]);
                Assert.IsFalse(copy.isDataSRGB);
                CollectionAssert.AreEqual(new[]{new Color32(130,99,51,87),origin,origin,origin},copy.GetPixels32());
                CollectionAssert.AreEqual(packed,data.GetPixels32());
                Undo.PerformUndo();
                AssertShared();
                Assert.IsFalse(copy);
                cloth.SetTextureOffset("_MetallicGlossMap",Vector2.one);
                Assert.Throws<ArgumentException>(()=>Run(sample.Root,"preview",edit));
                cloth.SetTextureOffset("_MetallicGlossMap",Vector2.zero);
                metal["channel"]="b";
                Assert.Throws<ArgumentException>(()=>Run(sample.Root,"preview",edit));
                q["linked"]=new JArray("_BumpMap");
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(sample.Root,q.ToString()));
                AssertShared();
            }
            finally
            {
                Undo.RevertAllDownToGroup(group);
                Object.DestroyImmediate(baseMap); Object.DestroyImmediate(data);
            }
        }

        [Test]
        public void SmallerCompanionProtectsPartialFootprintsAndRejectsMismatchedAspect()
        {
            int group=Undo.GetCurrentGroup();
            var image=new Texture2D(4,4,TextureFormat.RGBA32,false);
            var packed=new Texture2D(2,2,TextureFormat.RGBA32,false,true);
            var wide=new Texture2D(2,1,TextureFormat.RGBA32,false,true);
            try
            {
                var white=new Color[16];
                Array.Fill(white,Color.white);
                image.SetPixels(white); image.Apply();
                packed.SetPixels(new[]{Color.white,Color.white,Color.white,Color.white}); packed.Apply();
                cloth.mainTexture=image;
                cloth.SetTexture("_OcclusionMap",packed);
                var inspect=TextureRequest();
                inspect["linked"]=new JArray("_OcclusionMap");
                var data=UnityModelAgent.Run(sample.Root,inspect.ToString());
                var edit=Tint(1,"#FF0000"); edit.Remove("color");
                edit["patch"]=new JObject { ["digest"]=data["digest"],["multiply"]="#FF0000",
                    ["rect"]=new JArray(1,2,3,2),["maxPixels"]=6,
                    ["linked"]=new JArray(new JObject { ["property"]="_OcclusionMap",["factor"]=0,
                        ["channel"]="g",["digest"]=data["linked"]["_OcclusionMap"]["digest"] }) };
                var change=Run(sample.Root,"edit",edit)["changes"][0]["patch"]["linked"]["_OcclusionMap"];
                Assert.AreEqual(2,(int)change["texelScale"]);
                Assert.AreEqual(1,(int)change["skippedPartial"]);
                var result=(Texture2D)sample.Skin.sharedMaterials[1].GetTexture("_OcclusionMap");
                CollectionAssert.AreEqual(new[]{Color.white,Color.white,Color.white,Color.magenta},result.GetPixels());
                Undo.PerformUndo();
                Assert.AreSame(packed,cloth.GetTexture("_OcclusionMap"));
                edit["patch"]["rect"]=new JArray(1,1,2,2);
                Assert.Throws<ArgumentException>(()=>Run(sample.Root,"preview",edit));
                cloth.SetTexture("_OcclusionMap",wide);
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(sample.Root,inspect.ToString()));
            }
            finally
            {
                Undo.RevertAllDownToGroup(group);
                Object.DestroyImmediate(image); Object.DestroyImmediate(packed); Object.DestroyImmediate(wide);
            }
        }

        private JObject TextureRequest()=>new JObject { ["mode"]="character", ["action"]="texture",
            ["renderer"]=".", ["slot"]=1, ["material"]="Cloth", ["rect"]=new JArray(0,0,2,1) };

        [Test]
        public void AtlasPatchPreservesAlphaHiddenTexelsAndSiblingSlotAndRejectsStaleInputs()
        {
            var tex=new Texture2D(4,2,TextureFormat.RGBA32,false);
            var data=new Color32[] { new(120,90,60,63),new(120,90,60,0),new(121,88,60,255),new(120,90,60,255),
                new(255,255,255,255),new(120,90,60,255),new(120,90,60,255),new(120,90,60,255) };
            int group=Undo.GetCurrentGroup();
            Texture2D image=null;
            try
            {
                tex.SetPixels32(data); tex.Apply();
                cloth.mainTexture=tex;
                cloth.mainTextureOffset=new Vector2(.25f,.1f);
                var digest=UnityModelAgent.Run(sample.Root,TextureRequest().ToString())["digest"];
                var patch=new JObject { ["rect"]=new JArray(0,0,3,1),["multiply"]="#FF0080",
                    ["digest"]=digest,["maxPixels"]=1,["near"]="#785A3C",["tolerance"]=2 };
                var edit=Tint(1,"#001122");
                edit.Remove("color");
                edit["patch"]=patch;
                Assert.Throws<ArgumentException>(()=>Run(sample.Root,"preview",edit));
                patch["includeZeroAlpha"]=true;
                patch["maxPixels"]=3;
                Assert.AreEqual(3,(int)Run(sample.Root,"preview",edit)["changes"][0]["patch"]["changedPixels"]);
                patch.Remove("includeZeroAlpha");
                patch["maxPixels"]=2;
                var pending=Run(sample.Root,"preview",edit);
                AssertShared();
                Assert.AreEqual(2,(int)pending["changes"][0]["patch"]["changedPixels"]);
                tex.SetPixel(3,1,Color.clear); tex.Apply();
                Assert.Throws<InvalidOperationException>(()=>Apply(pending["ticket"]));
                Assert.Throws<InvalidOperationException>(()=>Run(sample.Root,"preview",edit));
                tex.SetPixels32(data); tex.Apply();
                Apply(Run(sample.Root,"preview",edit)["ticket"]);
                var result=sample.Skin.sharedMaterials[1];
                image=(Texture2D)result.mainTexture;
                Assert.AreSame(cloth,sample.Skin.sharedMaterials[0]);
                Assert.AreNotSame(tex,image);
                Assert.AreEqual(cloth.mainTextureOffset,result.mainTextureOffset);
                CollectionAssert.AreEqual(data,tex.GetPixels32());
                data[0]=new Color32(120,0,30,63);
                data[2]=new Color32(121,0,30,255);
                CollectionAssert.AreEqual(data,image.GetPixels32());
                Undo.PerformUndo();
                AssertShared();
                Assert.IsFalse(image);
            }
            finally
            {
                Undo.RevertAllDownToGroup(group);
                if (image) Object.DestroyImmediate(image);
                cloth.mainTexture=null;
                Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void TextureInspectionBindsToTheWholeAtlasAndReadsBottomUpWithoutWriting()
        {
            var tex=new Texture2D(2,2,TextureFormat.RGBA32,false);
            try
            {
                cloth.mainTexture=tex;
                tex.SetPixels(new[]{Color.red,Color.clear,Color.blue,Color.green});
                tex.Apply();
                string stamp=UnitySelectionStamp.Capture(sample.Root);
                var request=TextureRequest();
                request["includeImage"]=true;
                request["includeBindings"]=true;
                var report=UnityModelAgent.Run(sample.Root,request.ToString());
                Assert.AreEqual(2,((JArray)report["bindings"]).Count);
                Assert.AreEqual(0,(int)report["bindings"][0]["slot"]);
                Assert.AreEqual(1,(int)report["bindings"][1]["slot"]);
                Assert.IsFalse((bool)report["bindingsTruncated"]);
                Assert.AreEqual(1,(int)report["nonzeroAlphaTexels"]);
                Assert.AreEqual(255,(int)report["meanRgbNonzeroAlpha"][0]);
                Assert.IsNotEmpty((string)report["imageBase64"]);
                Assert.AreEqual(stamp,UnitySelectionStamp.Capture(sample.Root));
                tex.SetPixel(0,1,Color.white);
                tex.Apply();
                Assert.AreNotEqual((string)report["digest"],(string)UnityModelAgent.Run(sample.Root,request.ToString())["digest"]);
                request["rect"]=new JArray(1,0,2,2);
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(sample.Root,request.ToString()));
            }
            finally { cloth.mainTexture=null; Object.DestroyImmediate(tex); }
        }

        [Test]
        public void InspectPersistentAlbedoPreservesSignatureAndReleasesTemporaryMaterials()
        {
            sourceFolder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","AlbedoRead"));
            var asset=new Material(cloth) { name="Cloth" };
            AssetDatabase.CreateAsset(asset,sourceFolder+"/Cloth.mat");
            sample.Skin.sharedMaterials=new[]{asset,asset};
            var stamp=UnitySelectionStamp.Capture(sample.Root);
            var dirty=EditorUtility.IsDirty(asset);
            var count=Resources.FindObjectsOfTypeAll<Material>().Length;
            for (int i=0;i<3;i++)
                UnityModelAgent.Run(sample.Root,"{'mode':'character','action':'analyze'}");
            Run(sample.Root,"preview",Tint(1,"#CC8833"));
            Assert.Throws<ArgumentException>(()=>Run(sample.Root,"preview",Tint(1,"not-a-color")));
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(sample.Root));
            Assert.AreEqual(dirty,EditorUtility.IsDirty(asset));
            Assert.AreEqual(count,Resources.FindObjectsOfTypeAll<Material>().Length);
        }

        [TearDown]
        public void TearDown()
        {
            Selection.objects=previous;
            foreach (var root in new[]{instance,sample.Root})
            {
                if (!root || EditorUtility.IsPersistent(root)) continue;
                foreach (var material in root.GetComponent<SkinnedMeshRenderer>().sharedMaterials)
                    if (material && material!=cloth && !EditorUtility.IsPersistent(material))
                        Object.DestroyImmediate(material);
            }
            if (instance && !EditorUtility.IsPersistent(instance)) Object.DestroyImmediate(instance);
            sample.Dispose();
            if (cloth && !EditorUtility.IsPersistent(cloth)) Object.DestroyImmediate(cloth);
            if (variantFolder?.StartsWith("Assets/SceneReplayCharacter",StringComparison.Ordinal)==true)
                AssetDatabase.DeleteAsset(variantFolder);
            if (!string.IsNullOrEmpty(sourceFolder)) AssetDatabase.DeleteAsset(sourceFolder);
            variantFolder=sourceFolder=null;
        }

        [Test]
        public void MissingShadePropertyDoesNotApplyBaseColor()
        {
            var edit=Tint(0,"#303454");
            edit["shadeColor"]="#4859A0";
            StringAssert.Contains("_ShadeColor",Assert.Throws<ArgumentException>(()=>
                Run(sample.Root,"edit",edit)).Message);
            Assert.AreSame(cloth,sample.Skin.sharedMaterials[0]);
            Assert.AreEqual(Original,cloth.color);
        }

        [TestCase("rimStrength",.4)]
        [TestCase("shadingShift",-.2)]
        [TestCase("toonStrength",1.5)]
        public void ToonControlsRejectUnsupportedOrInvalidBeforeWrite(string key,double value)
        {
            var edit=Tint(0,"#303454");
            edit[key]=value;
            Assert.Throws<ArgumentException>(()=>Run(sample.Root,"edit",edit));
            Assert.AreSame(cloth,sample.Skin.sharedMaterials[0]);
            Assert.AreEqual(Original,cloth.color);
        }

        [Test]
        public void IrisCopyPreservesAlphaSourceAndUnselectedAtlasRegions()
        {
            var src=new Texture2D(32,16,TextureFormat.RGBA32,false);
            var rect=new Rect(0,0,.5f,1);
            var bg=new Color32(150,100,50,127);
            src.SetPixels32(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Repeat(bg,512)));
            src.Apply();
            var copy=UnitySurfaceStyle.IrisCopy(src,new[]{rect},Color.blue,Vector2.up*.3f,1);
            try
            {
                Assert.AreEqual(bg,src.GetPixels32()[264]);
                Assert.AreEqual(bg,copy.GetPixels32()[280]);
                Assert.AreNotEqual(bg,copy.GetPixels32()[264]);
                Assert.AreEqual(127,copy.GetPixels32()[264].a);
                Assert.Throws<ArgumentException>(()=>UnitySurfaceStyle.IrisCopy(src,new[]{rect,rect},Color.blue,Vector2.zero,1));
            }
            finally { Object.DestroyImmediate(src); Object.DestroyImmediate(copy); }
        }

        private static JObject Tint(int slot,string color) => new()
        {
            ["kind"]="tint", ["renderer"]=".", ["slot"]=slot, ["material"]="Cloth", ["color"]=color
        };

        private static JObject Run(GameObject root,string action,params JObject[] edits) =>
            UnityModelAgent.Run(root,new JObject
            {
                ["mode"]="character", ["action"]=action, ["edits"]=new JArray(edits)
            }.ToString());

        private JObject Apply(JToken ticket) => UnityModelAgent.Run(sample.Root,
            new JObject { ["mode"]="character", ["action"]="apply", ["ticket"]=ticket }.ToString());

        private void AssertShared()
        {
            CollectionAssert.AreEqual(new[]{cloth,cloth},sample.Skin.sharedMaterials);
            Assert.AreEqual(Original,cloth.color);
        }

        [Test]
        public void PreviewAndUndoLeaveTheSharedSourceAndOtherSlotAlone()
        {
            var preview=Run(sample.Root,"preview",Tint(1,"#00FF00"));
            AssertShared();
            Assert.AreEqual("#FFFFFF",(string)preview["analysis"]["skin"]["skins"][0]["baseColors"][1]);
            Assert.AreEqual("#00FF00",(string)preview["after"]["skin"]["skins"][0]["baseColors"][1]);
            Assert.AreEqual(0,(int)preview["verification"]["movedVertices"]);
            Assert.IsTrue((bool)Apply(preview["ticket"])["applied"]);
            var slots=sample.Skin.sharedMaterials;
            Assert.AreSame(cloth,slots[0]);
            Assert.AreNotSame(cloth,slots[1]);
            Assert.AreEqual(new Color(0,1,0,.25f),slots[1].color);
            Assert.AreEqual(Original,cloth.color);
            Undo.PerformUndo();
            AssertShared();
        }

        [Test]
        public void ChangedAccessoryVertexStreamInvalidatesTintApproval()
        {
            var badge=GameObject.CreatePrimitive(PrimitiveType.Cube);
            badge.transform.SetParent(sample.Root.transform,false);
            var mesh=Object.Instantiate(badge.GetComponent<MeshFilter>().sharedMesh);
            try
            {
                var renderer=badge.GetComponent<MeshRenderer>();
                var colors=new Color[mesh.vertexCount];
                mesh.colors=colors;
                renderer.additionalVertexStreams=mesh;
                var preview=Run(sample.Root,"preview",Tint(1,"#00FF00"));
                Assert.AreSame(mesh,renderer.additionalVertexStreams);
                colors[0]=Color.red;
                mesh.colors=colors;
                Assert.Throws<InvalidOperationException>(()=>Apply(preview["ticket"]));
                AssertShared();
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [TestCase("cast")]
        [TestCase("receive")]
        [TestCase("mask")]
        [TestCase("anchor")]
        [TestCase("offscreen")]
        public void ChangedRenderSettingsInvalidateTintApproval(string field)
        {
            var preview=Run(sample.Root,"preview",Tint(1,"#00FF00"));
            var skin=sample.Skin;
            switch (field)
            {
                case "cast": skin.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly; break;
                case "receive": skin.receiveShadows=!skin.receiveShadows; break;
                case "mask": skin.renderingLayerMask^=2; break;
                case "anchor": skin.probeAnchor=sample.Head; break;
                case "offscreen": skin.updateWhenOffscreen=!skin.updateWhenOffscreen; break;
            }
            Assert.Throws<InvalidOperationException>(()=>Apply(preview["ticket"]));
            AssertShared();
        }

        [Test]
        public void AChangedSourceColorInvalidatesThePreview()
        {
            var preview=Run(sample.Root,"preview",Tint(1,"#00FF00"));
            cloth.color=Color.blue;
            Assert.Throws<InvalidOperationException>(()=>Apply(preview["ticket"]));
            CollectionAssert.AreEqual(new[]{cloth,cloth},sample.Skin.sharedMaterials);
            Assert.AreEqual(Color.blue,cloth.color);
        }

        [TestCase("material","Wrong")]
        [TestCase("renderer","Missing/Coat")]
        [TestCase("color","#FF000080")]
        public void BadSecondEditLeavesBothSlotsUntouched(string field,string value)
        {
            var invalid=Tint(1,"#00FF00");
            invalid[field]=value;
            Assert.Throws<ArgumentException>(()=>Run(sample.Root,"edit",Tint(0,"#FF0000"),invalid));
            AssertShared();
        }

        [Test]
        public void PropertyBlocksAndDuplicateWritesAreRejected()
        {
            Assert.Throws<ArgumentException>(()=>Run(sample.Root,"preview",Tint(1,"#00FF00"),Tint(1,"#FF0000")));
            var block=new MaterialPropertyBlock();
            block.SetColor("_Color",Color.red);
            sample.Skin.SetPropertyBlock(block,1);
            Assert.Throws<ArgumentException>(()=>Run(sample.Root,"edit",Tint(1,"#00FF00")));
            AssertShared();
        }

        [Test]
        public void MixedEditKeepsGeometryVerificationAndSingleUndo()
        {
            var smile=new JObject { ["kind"]="blendShape",["name"]="Smile",["weight"]=50 };
            var result=Run(sample.Root,"edit",Tint(1,"#00FF00"),smile);
            Assert.AreEqual(1,(int)result["verification"]["movedVertices"]);
            Assert.AreEqual(50,sample.Skin.GetBlendShapeWeight(0));
            Assert.AreEqual(new Color(0,1,0,.25f),sample.Skin.sharedMaterials[1].color);
            Undo.PerformUndo();
            AssertShared();
            Assert.AreEqual(0,sample.Skin.GetBlendShapeWeight(0));
        }

        [Test]
        public void PatchedAtlasIsSavedPrivatelyAndTamperingBlocksSave()
        {
            sourceFolder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","PatchFixture"));
            AssetDatabase.CreateAsset(sample.Mesh,sourceFolder+"/Weighted.asset");
            var source=new Texture2D(2,2,TextureFormat.RGBA32,false);
            source.SetPixels(new[]{Color.red,Color.green,Color.blue,Color.white}); source.Apply();
            AssetDatabase.CreateAsset(source,sourceFolder+"/Atlas.asset");
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source,out string guid,out long fileId));
            cloth.mainTexture=source;
            AssetDatabase.CreateAsset(cloth,sourceFolder+"/Cloth.mat");
            var prefab=PrefabUtility.SaveAsPrefabAsset(sample.Root,sourceFolder+"/Original.prefab");
            var data=UnityModelAgent.Run(prefab,TextureRequest().ToString());
            var edit=Tint(1,"#FFFFFF");
            edit.Remove("color");
            edit["patch"]=new JObject { ["multiply"]="#80FFFF",["rect"]=data["rect"],
                ["maxPixels"]=1,["digest"]=data["digest"] };
            Run(prefab,"edit",edit);
            instance=Selection.activeGameObject;
            var image=(Texture2D)instance.GetComponent<SkinnedMeshRenderer>().sharedMaterials[1].mainTexture;
            try
            {
                var saved=UnityModelAgent.Run(instance,"{'mode':'character','action':'save'}");
                string path=(string)saved["prefab"];
                variantFolder=Path.GetDirectoryName(path).Replace((char)92,'/');
                AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceUpdate);
                var mats=AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<SkinnedMeshRenderer>().sharedMaterials;
                // Reimport can recreate wrappers. Compare the serialized asset reference.
                Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mats[0].mainTexture,out string other,out long id));
                Assert.AreEqual(guid,other);
                Assert.AreEqual(fileId,id);
                Assert.AreNotSame(image,mats[1].mainTexture);
                Assert.AreEqual((string)saved["materialAsset"],AssetDatabase.GetAssetPath(mats[1].mainTexture));
                CollectionAssert.AreEqual(image.GetPixels32(),((Texture2D)mats[1].mainTexture).GetPixels32());
                Assert.AreEqual(Color.red,((Texture2D)mats[0].mainTexture).GetPixel(0,0));
                image.SetPixel(0,0,Color.white); image.Apply();
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(instance,"{'mode':'character','action':'save'}"));
            }
            finally { Object.DestroyImmediate(image); }
        }

        [Test]
        public void TwoSlotVariantReloadsWithIndependentColorsAndOriginalTexture()
        {
            sourceFolder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","TintFixture"));
            Assert.IsNotEmpty(sourceFolder);
            AssetDatabase.CreateAsset(sample.Mesh,sourceFolder+"/Weighted.asset");
            var texture=new Texture2D(2,2);
            AssetDatabase.CreateAsset(texture,sourceFolder+"/Cloth.asset");
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture,out string guid,out long fileId));
            cloth.mainTexture=texture;
            AssetDatabase.CreateAsset(cloth,sourceFolder+"/Cloth.mat");
            var source=PrefabUtility.SaveAsPrefabAsset(sample.Root,sourceFolder+"/Original.prefab");
            Run(source,"edit",Tint(0,"#FF0000"),Tint(1,"#00FF00"));
            instance=Selection.activeGameObject;
            var renderer=instance.GetComponent<SkinnedMeshRenderer>();
            var live=renderer.sharedMaterials;
            var receive=renderer.receiveShadows=!renderer.receiveShadows;
            var saved=UnityModelAgent.Run(instance,"{'mode':'character','action':'save'}");
            string path=(string)saved["prefab"];
            variantFolder=Path.GetDirectoryName(path).Replace((char)92,'/');
            StringAssert.StartsWith("Assets/SceneReplayCharacter",variantFolder);
            AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.AreSame(source,PrefabUtility.GetCorrespondingObjectFromSource(prefab));
            Assert.AreEqual(AssetDatabase.GetAssetPath(source),(string)saved["prefabEffects"]["source"]);
            Assert.IsTrue((bool)saved["prefabEffects"]["overridesChanged"]);
            Assert.AreEqual(receive,renderer.receiveShadows);
            Assert.AreEqual(receive,prefab.GetComponent<SkinnedMeshRenderer>().receiveShadows);
            var slots=prefab.GetComponent<SkinnedMeshRenderer>().sharedMaterials;
            CollectionAssert.AreEqual(live,instance.GetComponent<SkinnedMeshRenderer>().sharedMaterials);
            Assert.AreEqual(new Color(1,0,0,.25f),slots[0].color);
            Assert.AreEqual(new Color(0,1,0,.25f),slots[1].color);
            foreach (var slot in slots)
            {
                Assert.IsTrue(EditorUtility.IsPersistent(slot));
                Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(slot.mainTexture,out string actualGuid,out long actualId));
                Assert.AreEqual(guid,actualGuid);
                Assert.AreEqual(fileId,actualId);
                Assert.AreEqual("Cloth",slot.name);
            }
            CollectionAssert.AreEqual(new[]{cloth,cloth},source.GetComponent<SkinnedMeshRenderer>().sharedMaterials);
            AssertShared();
        }
    }
}
