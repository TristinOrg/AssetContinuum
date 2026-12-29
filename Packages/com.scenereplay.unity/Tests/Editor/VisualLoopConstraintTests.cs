using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class VisualLoopConstraintTests
    {
        private GameObject root;
        private Transform left,right;
        private JObject request;

        [SetUp]
        public void Begin()
        {
            root=new GameObject("Assembly");
            Transform Add(float x)
            {
                var t=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
                t.SetParent(root.transform,false);
                t.localPosition=x*Vector3.right;
                return t;
            }
            left=Add(-1);
            right=Add(1);
            root.AddComponent<UnityShapeModel>().BindNative(new Dictionary<Transform,string>{
                [root.transform]="machine",[left]="a",[right]="b"
            });
            var target=UnityVisualReference.Run(root,new JObject { ["action"]="capture" });
            request=new JObject { ["mode"]="visualLoop",["scope"]="parts",["holdout"]="iso",
                ["maxRounds"]=2,["passes"]=1,["maxTrials"]=2,["minIoU"]=1,["reference"]=target["reference"],
                ["checks"]=JArray.Parse("[{'nodeId':'a','axis':'x','length':1},{'nodeId':'b','preserve':true}]") };
            left.localScale=new Vector3(0.8f,1,1);
        }

        [TearDown] public void End()=>Object.DestroyImmediate(root);
        private JObject Preview()=>UnityModelAgent.Run(root,request.ToString());

        [Test]
        public void PerfectSilhouettesDoNotDescribeFailedSizeChecksAsMatched()
        {
            left.localScale=Vector3.one;
            request["checks"][0]["length"]=1.2f;
            var plan=Preview();
            Assert.IsTrue((bool)plan["metMinimum"]);
            Assert.AreEqual("pixel match only",(string)plan["stop"]);
            Assert.AreEqual("geometry checks failed",(string)plan["reason"]);
            Assert.IsFalse((bool)plan["ready"]);
            Assert.IsNull(plan["ticket"]);
        }

        [Test]
        public void IncompatibleReferenceCannotAuthorizePartialScaleCorrection()
        {
            var other=GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var filter=right.GetComponent<MeshFilter>();
            var original=filter.sharedMesh;
            try
            {
                left.localScale=Vector3.one;
                filter.sharedMesh=other.GetComponent<MeshFilter>().sharedMesh;
                request["reference"]=UnityVisualReference.Run(root,new JObject { ["action"]="capture" })["reference"];
            }
            finally
            {
                filter.sharedMesh=original;
                Object.DestroyImmediate(other);
            }
            left.localScale=.8f*Vector3.one;
            right.localScale=1.2f*Vector3.one;
            request.Remove("checks");
            request["minIoU"]=.95;
            request["maxRounds"]=3;
            request["passes"]=2;
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=Preview();
            Assert.IsTrue((bool)plan["improved"]);
            Assert.IsFalse((bool)plan["ready"]);
            Assert.IsNull(plan["ticket"]);
            Assert.Less((float)plan["holdout"]["allViewsMinIoU"],.95f);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [TestCase(.8f,1.2f)]
        [TestCase(.87f,1.13f)]
        public void OverlappingPartsRecoverUniformScaleWithoutUsingHoldout(float small,float large)
        {
            left.localScale=Vector3.one;
            left.localPosition=-.275f*Vector3.right;
            right.localPosition=new Vector3(.275f,.32f,.28f);
            request["reference"]=UnityVisualReference.Run(root,new JObject { ["action"]="capture" })["reference"];
            request["maxRounds"]=3;
            request["passes"]=2;
            CheckUniformErrors(small,large);
        }

        [Test]
        public void IsolatedUniformErrorsUseTrainingAreasAndValidateAnIndependentView()=>CheckUniformErrors();

        private void CheckUniformErrors(float small=.8f,float large=1.2f)
        {
            left.localScale=Vector3.one*small;
            right.localScale=Vector3.one*large;
            request.Remove("checks");
            request["minIoU"]=.95;
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=Preview();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Assert.IsTrue((bool)plan["ready"],plan.ToString());
            Assert.IsNull(plan["after"]["views"]["iso"]);
            Assert.GreaterOrEqual((float)plan["holdout"]["allViewsMinIoU"],.95f);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.Less((left.localScale-Vector3.one).magnitude,.05f);
            Assert.Less((right.localScale-Vector3.one).magnitude,.05f);
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TwoInstancesRestoreBothScaleStatesInOneUndo(bool recorded)
        {
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","LoopInstances"));
            Assert.IsNotEmpty(folder);
            try
            {
                left.localScale=Vector3.one;
                left.gameObject.AddComponent<Animator>();
                var source=PrefabUtility.SaveAsPrefabAsset(left.gameObject,folder+"/Part.prefab");
                Object.DestroyImmediate(root);
                root=new GameObject("Pair");
                Transform Add(float x)
                {
                    var part=((GameObject)PrefabUtility.InstantiatePrefab(source)).transform;
                    part.SetParent(root.transform,false);
                    part.localPosition=Vector3.right*x;
                    return part;
                }
                left=Add(-1);
                right=Add(1);
                UnityNativeBinding.Bind(root);
                request["reference"]=UnityVisualReference.Run(root,new JObject { ["action"]="capture" })["reference"];
                left.localScale=.8f*Vector3.one;
                right.localScale=1.2f*Vector3.one;
                if (recorded)
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(left);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(right);
                }
                CheckUniformErrors();
                var animator=left.GetComponent<Animator>();
                var controller=UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(folder+"/Live.controller");
                animator.runtimeAnimatorController=controller;
                var renderer=left.GetComponent<Renderer>();
                var collider=left.GetComponent<Collider>();
                var filter=left.GetComponent<MeshFilter>();
                renderer.enabled=false;
                collider.enabled=false;
                filter.sharedMesh=null;
                var stamp=UnitySelectionStamp.Capture(root);
                JObject Vec(Vector3 v)=>new JObject { ["x"]=v.x,["y"]=v.y,["z"]=v.z };
                JObject Restore(Transform part)
                {
                    Assert.IsTrue(root.GetComponent<UnityShapeModel>().TryGetNodeId(part,out var id));
                    return new JObject { ["kind"]="updateNode",["nodeId"]=id,
                        ["update"]=new JObject { ["transform"]=new JObject {
                            ["position"]=Vec(part.localPosition),["eulerAngles"]=Vec(part.localEulerAngles),
                            ["scale"]=Vec(Vector3.one) } } };
                }
                var patch=new JObject { ["schema"]="scenereplay.patch/1.0",
                    ["operations"]=new JArray(Restore(left),Restore(right)) };
                var ticket=JObject.Parse(UnityEditPreview.Preview(root,patch.ToString()));
                Assert.AreEqual(2,(int)ticket["prefabEffects"]["instanceCount"]);
                Assert.IsTrue((bool)ticket["prefabEffects"]["undoMayRestartPlayback"]);
                Assert.IsTrue((bool)ticket["prefabEffects"]["pendingOverridesMayBeRecorded"]);
                UnityEditPreview.Apply(root,(string)ticket["ticket"]);
                Assert.AreEqual(Vector3.one,left.localScale);
                Assert.AreEqual(Vector3.one,right.localScale);
                Undo.PerformUndo();
                Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
                Assert.IsFalse(renderer.enabled);
                Assert.IsFalse(collider.enabled);
                Assert.IsNull(filter.sharedMesh);
                Assert.AreSame(controller,animator.runtimeAnimatorController);
                Undo.PerformRedo();
                Assert.AreSame(controller,animator.runtimeAnimatorController);
                Assert.IsFalse(renderer.enabled);
                Assert.IsFalse(collider.enabled);
                Assert.IsNull(filter.sharedMesh);
                Assert.AreEqual(Vector3.one,left.localScale);
                Undo.PerformUndo();
                Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
                Assert.AreSame(source,PrefabUtility.GetCorrespondingObjectFromSource(left.gameObject));
                Assert.AreSame(source,PrefabUtility.GetCorrespondingObjectFromSource(right.gameObject));
            }
            finally
            {
                Object.DestroyImmediate(root);
                root=null;
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void PreviewPreservesUnrecordedPrefabScale()
        {
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","LoopPose"));
            Assert.IsNotEmpty(folder);
            try
            {
                left.localScale=Vector3.one;
                var source=PrefabUtility.SaveAsPrefabAsset(root,folder+"/Assembly.prefab");
                Object.DestroyImmediate(root);
                root=(GameObject)PrefabUtility.InstantiatePrefab(source);
                left=root.transform.GetChild(0);
                left.name="Live alias";
                var renderer=left.GetComponent<Renderer>();
                var collider=left.GetComponent<Collider>();
                var filter=left.GetComponent<MeshFilter>();
                var temporaryMesh=Object.Instantiate(filter.sharedMesh);
                var temporaryMaterial=new Material(renderer.sharedMaterial);
                try
                {
                    filter.sharedMesh=temporaryMesh;
                    renderer.sharedMaterial=temporaryMaterial;
                    renderer.receiveShadows=false;
                    collider.enabled=false;
                    left.localScale=new Vector3(.8f,1,1);
                    var before=UnitySelectionStamp.Capture(root);
                    var overrides=PrefabUtility.GetPropertyModifications(root)?.Length??0;
                    var plan=Preview();
                    Assert.IsTrue((bool)plan["ready"],(string)plan["reason"]);
                    Assert.AreEqual(before,UnitySelectionStamp.Capture(root));
                    Assert.AreEqual(overrides,PrefabUtility.GetPropertyModifications(root)?.Length??0);
                    Assert.AreSame(temporaryMesh,filter.sharedMesh);
                    Assert.AreSame(temporaryMaterial,renderer.sharedMaterial);
                    Assert.IsFalse(renderer.receiveShadows);
                    Assert.IsFalse(collider.enabled);
                    UnityEditPreview.Apply(root,(string)plan["ticket"]);
                    Assert.AreEqual("Live alias",left.name);
                    Undo.PerformUndo();
                    Assert.AreEqual("Live alias",left.name);
                    Assert.AreEqual(.8f,left.localScale.x,.0001f);
                    Assert.AreEqual(before,UnitySelectionStamp.Capture(root));
                }
                finally
                {
                    Object.DestroyImmediate(temporaryMesh);
                    Object.DestroyImmediate(temporaryMaterial);
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                root=null;
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void IndependentViewAndMeasurementsMustBothPassAndReplayExactly()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=Preview();
            Assert.True((bool)plan["ready"],(string)plan["reason"]);
            Assert.True((bool)plan["validation"]["passed"]);
            Assert.True((bool)plan["holdout"]["passed"]);
            Assert.IsNull(plan["after"]["views"]["iso"]);
            Assert.AreEqual(0f,(float)plan["residual"]["worstViewError"]);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            plan["validation"]["results"][0]["actual"]=33;
            plan["rounds"][0]["validation"]["passed"]=false;
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(Vector3.one,left.localScale);
            Assert.AreEqual(Vector3.one,right.localScale);
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void PerfectSilhouetteCannotOverrideWorldLengthOrProtection()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            request["checks"][0]["length"]=1.5;
            request["checks"][1]["nodeId"]="a";
            var plan=Preview();
            Assert.True((bool)plan["holdout"]["passed"]);
            Assert.False((bool)plan["ready"]);
            Assert.IsNull(plan["ticket"]);
            Assert.AreEqual("geometry checks failed",(string)plan["reason"]);
            Assert.AreEqual(2,(int)plan["residual"]["failedChecks"]);
            var rows=plan["validation"]["results"];
            Assert.AreEqual(0.5f,(float)rows[0]["error"],1e-5f);
            Assert.AreEqual("Protected subtree changed.",(string)rows[1]["reason"]);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void RetainsOnlyTheBestLegalPrefixWhenLaterCorrectionTouchesProtectedGeometry()
        {
            right.localScale=new Vector3(1,0.8f,1);
            var stamp=UnitySelectionStamp.Capture(root);
            request.Remove("checks");
            request["maxRounds"]=1;
            var first=Preview();
            Assert.IsNull(first["ticket"]);
            Assert.Greater((float)first["residual"]["minIoUShortfall"],0);
            string focus=(string)first["rounds"][0]["selected"]["focus"];
            request["checks"]=new JArray(new JObject { ["nodeId"]=focus=="a"?"b":"a",["preserve"]=true });
            request["minIoU"]=0.5f;
            request["maxRounds"]=2;
            var plan=Preview();
            Assert.True((bool)plan["ready"],(string)plan["reason"]);
            Assert.AreEqual(1,(int)plan["acceptedRounds"]);
            Assert.False((bool)plan["rounds"][1]["validation"]["passed"]);
            Assert.False((bool)plan["rounds"][1]["accepted"]);
            Assert.True(JToken.DeepEquals(first["after"],plan["after"]));
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(focus=="a"?1f:0.8f,left.localScale.x);
            Assert.AreEqual(focus=="b"?1f:0.8f,right.localScale.y);
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void RealWriteDivergenceInvalidatesThePreviewEvenWithinLengthTolerance()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=Preview();
            bool changed=false;
            UndoPropertyModification[] Interfere(UndoPropertyModification[] entries)
            {
                if (!changed && entries.Any(e=>e.currentValue.target==left))
                {
                    changed=true;
                    left.localScale+=Vector3.right*0.00005f;
                }
                return entries;
            }
            Undo.postprocessModifications+=Interfere;
            try
            {
                var error=Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
                StringAssert.Contains("shape.loop.checks",error.Message);
            }
            finally { Undo.postprocessModifications-=Interfere; }
            Assert.True(changed);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void EmptyChecksAreInvalidAndNoVisualProgressCannotGrantApproval()
        {
            request["checks"]=new JArray();
            Assert.Throws<ArgumentException>(()=>Preview());
            request["checks"]=JArray.Parse("[{'nodeId':'b','preserve':true}]");
            request["scope"]="geometry";
            var plan=Preview();
            Assert.IsNull(plan["ticket"]);
            Assert.True((bool)plan["validation"]["passed"]);
            Assert.Greater((float)plan["residual"]["worstViewError"],0f);
            Assert.AreEqual(0.8f,left.localScale.x);
        }
    }
}
