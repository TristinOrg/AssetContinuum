using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UniVRM10;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class Vrm10ExpressionTests
    {
        private GameObject root;
        private SkinnedMeshRenderer face,other;
        private Mesh mesh;
        private VRM10Object avatar;
        private VRM10Expression clip,custom;
        private Object[] previous;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.objects;
            root=new GameObject("Avatar");
            mesh=new Mesh { vertices=new[]{Vector3.zero,Vector3.right,Vector3.up}, triangles=new[]{0,1,2} };
            // The same mesh and leaf name appear twice. Neither the preset nor the clip name is the target.
            mesh.AddBlendShapeFrame("happy",100,new[]{Vector3.zero,.1f*Vector3.right,Vector3.zero},null,null);
            mesh.AddBlendShapeFrame("M_42",100,new[]{Vector3.zero,Vector3.zero,.2f*Vector3.up},null,null);
            SkinnedMeshRenderer Skin(string group)
            {
                var parent=new GameObject(group).transform;
                parent.SetParent(root.transform,false);
                var skin=new GameObject("Surface").AddComponent<SkinnedMeshRenderer>();
                skin.transform.SetParent(parent,false);
                skin.sharedMesh=mesh;
                // The VRM inspector enumerates material names during Undo.
                skin.sharedMaterials=Array.Empty<Material>();
                return skin;
            }
            other=Skin("Other");
            face=Skin("Detail");
            face.SetBlendShapeWeight(0,12);
            avatar=ScriptableObject.CreateInstance<VRM10Object>();
            clip=ScriptableObject.CreateInstance<VRM10Expression>();
            clip.name="Imported";
            clip.MorphTargetBindings=new[]{new MorphTargetBinding { RelativePath="Detail/Surface",Index=1,Weight=.5f }};
            avatar.Expression.Happy=clip;
            root.AddComponent<Vrm10Instance>().Vrm=avatar;
            Selection.activeGameObject=root;
        }

        [Test]
        public void SpringCentersAreScopedValidatedAndUndoable()
        {
            var instance=root.GetComponent<Vrm10Instance>();
            var chain=face.gameObject.AddComponent<VRM10SpringBoneJoint>();
            var spring=new Vrm10InstanceSpringBone.Spring("Front");
            spring.Joints.Add(chain);
            instance.SpringBone.Springs.Add(spring);
            Assert.Throws<ArgumentException>(()=>Vrm10SpringEdit.Anchor(instance,root.transform,
                face.transform,other.transform));
            Assert.IsNull(spring.Center);
            Undo.IncrementCurrentGroup();
            Assert.AreEqual(1,Vrm10SpringEdit.Anchor(instance,root.transform,face.transform));
            Assert.AreEqual(0,Vrm10SpringEdit.Anchor(instance,root.transform,face.transform));
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.IsNull(instance.SpringBone.Springs[0].Center);
        }

        [TearDown]
        public void TearDown()
        {
            Selection.objects=previous;
            foreach (var item in new Object[]{root,mesh,avatar,clip,custom})
                if (item) Object.DestroyImmediate(item);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TintRejectsExpressionDrivenColorAndUv(bool color)
        {
            var cloth=new Material(Shader.Find("Standard")) { name="Coat" };
            try
            {
                face.sharedMaterial=cloth;
                if (color) clip.MaterialColorBindings=new[]{new MaterialColorBinding { MaterialName="Coat" }};
                else clip.MaterialUVBindings=new[]{new MaterialUVBinding { MaterialName="Coat" }};
                const string edit="{'kind':'tint','renderer':'Detail/Surface','slot':0,'material':'Coat','color':'#334455'}";
                StringAssert.Contains("controls material",Assert.Throws<ArgumentException>(()=>
                    UnityModelAgent.Run(root,"{'mode':'character','action':'preview','edits':["+edit+"]}")).Message);
                Assert.AreSame(cloth,face.sharedMaterial);
            }
            finally { face.sharedMaterials=Array.Empty<Material>(); Object.DestroyImmediate(cloth); }
        }

        private const string Preview="{'mode':'character','action':'preview','edits':[{'kind':'expression','weights':{'preset:happy':0.6}}]}";
        private JObject Apply(JToken ticket)=>UnityModelAgent.Run(root,
            new JObject { ["mode"]="character", ["action"]="apply", ["ticket"]=ticket }.ToString());

        private void AssertOriginal()
        {
            Assert.IsNull(root.GetComponent<Vrm10ExpressionDefaults>());
            Assert.AreEqual(12,face.GetBlendShapeWeight(0));
            Assert.AreEqual(0,face.GetBlendShapeWeight(1));
            Assert.AreEqual(0,other.GetBlendShapeWeight(1));
        }

        [Test]
        public void PreviewResolvesMetadataAndUndoRestoresBothMorphAndDefaults()
        {
            var plan=UnityModelAgent.Run(root,Preview);
            var channel=plan["analysis"]["expressions"]["channels"][0];
            Assert.AreEqual("preset:happy",(string)channel["key"]);
            var binding=channel["bindings"][0];
            Assert.AreEqual("Detail/Surface",(string)binding["path"]);
            Assert.AreEqual(1,(int)binding["index"]);
            Assert.AreEqual("M_42",(string)binding["name"]);
            Assert.AreEqual(.5f,(float)binding["weight"]);
            Assert.AreEqual(.06f,(float)plan["verification"]["maxDisplacement"],1e-5f);
            AssertOriginal();

            Assert.IsTrue((bool)Apply(plan["ticket"])["applied"]);
            var entry=root.GetComponent<Vrm10ExpressionDefaults>().weights[0];
            Assert.AreEqual("preset:happy",entry.channel);
            Assert.AreEqual(.6f,entry.weight);
            Assert.AreEqual(30,face.GetBlendShapeWeight(1),1e-4f);
            Assert.AreEqual(12,face.GetBlendShapeWeight(0));
            Assert.AreEqual(0,other.GetBlendShapeWeight(1));
            Assert.AreSame(mesh,face.sharedMesh);
            Assert.AreEqual(.5f,clip.MorphTargetBindings[0].Weight);
            Undo.PerformUndo();
            AssertOriginal();
        }

        [Test]
        public void CustomAndPresetWithSameNameAccumulateAfterBinaryValidation()
        {
            custom=ScriptableObject.CreateInstance<VRM10Expression>();
            custom.name="happy";
            custom.IsBinary=true;
            var binding=clip.MorphTargetBindings[0];
            binding.Weight=.25f;
            custom.MorphTargetBindings=new[]{binding};
            avatar.Expression.CustomClips.Add(custom);
            var plan=UnityModelAgent.Run(root,Preview.Replace("0.6","0.6,'custom:happy':0.7"));
            Assert.AreEqual(.11f,(float)plan["verification"]["maxDisplacement"],1e-5f);
            AssertOriginal();
        }

        [Test]
        public void ChangingOnlyClipMetadataExpiresThePreview()
        {
            var plan=UnityModelAgent.Run(root,Preview);
            clip.MorphTargetBindings[0].Weight=.25f;
            var ex=Assert.Throws<InvalidOperationException>(()=>Apply(plan["ticket"]));
            StringAssert.Contains("shape.character.changed",ex.Message);
            AssertOriginal();
        }

        private void AddBlink()
        {
            custom=ScriptableObject.CreateInstance<VRM10Expression>();
            custom.name="Eyelids";
            custom.MorphTargetBindings=new[]{new MorphTargetBinding { RelativePath="Other/Surface",Index=0,Weight=1 }};
            avatar.Expression.Blink=custom;
        }

        private JObject Edit(string table) => UnityModelAgent.Run(root,
            "{'mode':'character','action':'edit','edits':[{'kind':'expression','weights':{"+table+"}}]}");

        [Test]
        public void LaterEditsPreserveExistingInputsAndExposeAttenuation()
        {
            AddBlink();
            clip.OverrideBlink=UniGLTF.Extensions.VRMC_vrm.ExpressionOverrideType.blend;
            Edit("'preset:happy':0.6");
            var result=Edit("'preset:blink':0.5");
            Assert.AreEqual(.2f,(float)result["changes"][0]["actualWeights"]["preset:blink"],1e-5f);
            Assert.AreEqual(30,face.GetBlendShapeWeight(1),1e-4f);
            Assert.AreEqual(20,other.GetBlendShapeWeight(0),1e-4f);
            Assert.AreEqual(2,root.GetComponent<Vrm10ExpressionDefaults>().weights.Length);
            Edit("'preset:happy':0");
            Assert.AreEqual(0,face.GetBlendShapeWeight(1));
            Assert.AreEqual(50,other.GetBlendShapeWeight(0));
            Assert.AreEqual(1,root.GetComponent<Vrm10ExpressionDefaults>().weights.Length);
            Undo.PerformUndo();
            Assert.AreEqual(20,other.GetBlendShapeWeight(0),1e-4f);
            Assert.AreEqual(2,root.GetComponent<Vrm10ExpressionDefaults>().weights.Length);
        }

        [Test]
        public void FullyBlockedExpressionRejectsCombinedRequest()
        {
            AddBlink();
            clip.OverrideBlink=UniGLTF.Extensions.VRMC_vrm.ExpressionOverrideType.block;
            var ex=Assert.Throws<ArgumentException>(()=>Edit("'preset:happy':0.6,'preset:blink':1"));
            StringAssert.Contains("preset:blink",ex.Message);
            AssertOriginal();
        }

        [Test]
        public void UnrequestedRawOverridesAreNeverSilentlyErased()
        {
            AddBlink();
            other.SetBlendShapeWeight(0,42);
            Assert.Throws<ArgumentException>(()=>Edit("'preset:happy':0.6"));
            Assert.AreEqual(42,other.GetBlendShapeWeight(0));
            AssertOriginal();
        }

        [Test]
        public void AChildOrWardrobeCannotBypassTheAnimationOwner()
        {
            const string raw="{'mode':'character','action':'edit','edits':[{'kind':'blendShape','name':'M_42','weight':22}]}";
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(face.gameObject,raw));
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,raw.Replace("blendShape","wardrobe")));
            AssertOriginal();
            UnityModelAgent.Run(other.gameObject,raw);
            Assert.AreEqual(22,other.GetBlendShapeWeight(1));
        }

        [Test]
        public void EditingAnotherInputCannotSilentlyResetHandAdjustedDefaults()
        {
            AddBlink();
            Edit("'preset:happy':0.6");
            face.SetBlendShapeWeight(1,42);
            Assert.Throws<ArgumentException>(()=>Edit("'preset:blink':0.5"));
            Assert.AreEqual(42,face.GetBlendShapeWeight(1));
            Assert.AreEqual(0,other.GetBlendShapeWeight(0));
        }

        [Test]
        public void EmptyRequestDoesNotResetPreviousExpression()
        {
            Edit("'preset:happy':0.6");
            Assert.Throws<ArgumentException>(()=>Edit(""));
            Assert.AreEqual(30,face.GetBlendShapeWeight(1),1e-4f);
        }

        [TestCase("duplicate")]
        [TestCase("index")]
        [TestCase("path")]
        [TestCase("empty")]
        [TestCase("unknown")]
        [TestCase("range")]
        public void RejectsBadBindingsAndInputsBeforeEditing(string fault)
        {
            string request=Preview.Replace("preview","edit");
            switch (fault)
            {
                case "duplicate": clip.MorphTargetBindings=new[]{clip.MorphTargetBindings[0],clip.MorphTargetBindings[0]}; break;
                case "index": clip.MorphTargetBindings[0].Index=9; break;
                case "path": clip.MorphTargetBindings[0].RelativePath="Missing/Surface"; break;
                case "empty": clip.MorphTargetBindings=Array.Empty<MorphTargetBinding>(); break;
                case "unknown": request=request.Replace("preset:happy","custom:missing"); break;
                case "range": request=request.Replace("0.6","1.1"); break;
            }
            var ex=Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,request));
            StringAssert.Contains("shape.character.expression",ex.Message);
            AssertOriginal();
        }
    }
}
