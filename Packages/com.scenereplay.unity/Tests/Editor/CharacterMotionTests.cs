using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterMotionTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void LateLayerCurveExpiresPreview(bool dense)
        {
            using var actor=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","ExpressionTicket"));
            Assert.IsNotEmpty(folder);
            var owner=actor.Root;
            try
            {
                var clip=new AnimationClip();
                AssetDatabase.CreateAsset(clip,folder+"/Drive.anim");
                var path=AnimationUtility.CalculateTransformPath(actor.Skin.transform,owner.transform);
                var channel=EditorCurveBinding.FloatCurve(path,typeof(SkinnedMeshRenderer),"blendShape.Smile");
                AnimationUtility.SetEditorCurve(clip,channel,AnimationCurve.Linear(0,10,1,40));
                var controller=
                    AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Drive.controller",clip);
                controller.AddLayer("Face");
                var layers=controller.layers;
                layers[1].defaultWeight=1;
                controller.layers=layers;
                for (int i=0;i<64;i++)
                {
                    var filler=new AnimationClip { name="A"+i };
                    if (dense) AnimationUtility.SetEditorCurve(filler,channel,AnimationCurve.Linear(0,1,1,2));
                    AssetDatabase.AddObjectToAsset(filler,controller);
                    controller.AddMotion(filler);
                }
                controller.layers[0].stateMachine.RemoveState(controller.layers[0].stateMachine.states[0].state);
                controller.AddMotion(clip,1);
                var animator=owner.AddComponent<Animator>();
                animator.runtimeAnimatorController=controller;
                Assert.AreEqual(65,controller.animationClips.Distinct().Count());
                animator.Rebind();
                animator.Update(0);
                Assert.AreEqual(10,actor.Skin.GetBlendShapeWeight(0),0.01);
                JToken Preview()=>UnityModelAgent.Run(actor.Root,"{'mode':'character','action':'preview',"+
                    "'edits':[{'kind':'blendShape','name':'Smile','weight':65}]}");
                void Apply(JToken ticket)=>UnityModelAgent.Run(actor.Root,
                    "{'mode':'character','action':'apply','ticket':'"+ticket+"'}");
                var old=Preview();
                var change=old["changes"][0];
                Assert.AreEqual(dense?64:1,change["controllerCurves"].Count());
                Assert.AreEqual(dense,change["controllerCurvesTruncated"]!=null);
                if (!dense) Assert.AreEqual(clip.name,(string)change["controllerCurves"][0]["clip"]);
                AnimationUtility.SetEditorCurve(clip,channel,AnimationCurve.Linear(0,20,1,50));
                StringAssert.Contains("shape.character.changed",Assert.Throws<InvalidOperationException>(()=>Apply(old["ticket"])).Message);
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [TestCase(false,false)]
        [TestCase(true,false)]
        [TestCase(false,true)]
        [TestCase(true,true)]
        public void UnsavedExpressionCurvesExpirePreview(bool parent,bool added)
        {
            using var actor=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","ExpressionTicket"));
            Assert.IsNotEmpty(folder);
            var owner=parent ? new GameObject("Owner") : actor.Root;
            try
            {
                if (parent) actor.Root.transform.SetParent(owner.transform,false);
                var clip=new AnimationClip();
                AssetDatabase.CreateAsset(clip,folder+"/Drive.anim");
                var path=AnimationUtility.CalculateTransformPath(actor.Skin.transform,owner.transform);
                var channel=EditorCurveBinding.FloatCurve(path,typeof(SkinnedMeshRenderer),"blendShape.Smile");
                if (!added) AnimationUtility.SetEditorCurve(clip,channel,AnimationCurve.Linear(0,10,1,40));
                owner.AddComponent<Animator>().runtimeAnimatorController=
                    AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Drive.controller",clip);
                JToken Preview()=>UnityModelAgent.Run(actor.Root,"{'mode':'character','action':'preview',"+
                    "'edits':[{'kind':'blendShape','name':'Smile','weight':65}]}")["ticket"];
                void Apply(JToken ticket)=>UnityModelAgent.Run(actor.Root,
                    "{'mode':'character','action':'apply','ticket':'"+ticket+"'}");
                var old=Preview();
                Assert.IsNotNull(old);
                AnimationUtility.SetEditorCurve(clip,channel,AnimationCurve.Linear(0,20,1,50));
                StringAssert.Contains("shape.character.changed",Assert.Throws<InvalidOperationException>(()=>Apply(old)).Message);
                Assert.AreEqual(0,actor.Skin.GetBlendShapeWeight(0));
                Apply(Preview());
                Assert.AreEqual(65,actor.Skin.GetBlendShapeWeight(0));
            }
            finally
            {
                if (parent) UnityEngine.Object.DestroyImmediate(owner);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [TestCase("","Smile",true)]
        [TestCase("Hips","Smile",false)]
        [TestCase("","SmileWide",false)]
        public void ExpressionPreviewReportsOnlyExactControllerCurves(string path,string channel,bool match)
        {
            using var actor=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","ExpressionMotion"));
            Assert.IsNotEmpty(folder);
            try
            {
                var clip=new AnimationClip();
                AssetDatabase.CreateAsset(clip,folder+"/Override.anim");
                var binding=EditorCurveBinding.FloatCurve(path,typeof(SkinnedMeshRenderer),"blendShape."+channel);
                AnimationUtility.SetEditorCurve(clip,binding,AnimationCurve.Linear(0,10,1,40));
                actor.Root.AddComponent<Animator>().runtimeAnimatorController=
                    AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Override.controller",clip);
                var plan=UnityModelAgent.Run(actor.Root,"{'mode':'character','action':'preview','compact':true,"+
                    "'edits':[{'kind':'blendShape','name':'Smile','weight':65}]}");
                var curves=plan["changes"][0]["controllerCurves"];
                Assert.AreEqual(match,curves!=null);
                if (match) Assert.AreEqual(clip.name,(string)curves[0]["clip"]);
                Assert.AreEqual(0,actor.Skin.GetBlendShapeWeight(0));
                Assert.AreEqual(65,(float)plan["changes"][0]["after"]);
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void LongControllerScanEnforcesCumulativePlaybackBudget()
        {
            using var actor=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","LongPlayback"));
            Assert.IsNotEmpty(folder);
            try
            {
                var clip=new AnimationClip { name="Dance" };
                AssetDatabase.CreateAsset(clip,folder+"/Dance.anim");
                var binding=EditorCurveBinding.FloatCurve("Hips",typeof(Transform),"m_LocalScale.x");
                AnimationUtility.SetEditorCurve(clip,binding,AnimationCurve.Linear(0,1,30,1.2f));
                actor.Root.AddComponent<Animator>().runtimeAnimatorController=
                    AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Dance.controller",clip);
                var q=JObject.Parse("{'mode':'character','action':'preview','edits':[{'kind':'pose','bone':'Head','euler':[0,0,20]}],"+
                    "'motionCheck':{'clip':'Dance','fps':1,'controller':true}}");
                JObject Preview()=>UnityModelAgent.Run(actor.Root,q.ToString());
                Assert.AreEqual(31,(int)Preview()["motionCheck"]["samples"]);
                q["motionCheck"]["fps"]=20;
                StringAssert.Contains("300000",Assert.Throws<ArgumentException>(()=>Preview()).Message);
                AnimationUtility.SetEditorCurve(clip,binding,AnimationCurve.Linear(0,1,31,1.2f));
                q["motionCheck"]["fps"]=1;
                Assert.Throws<ArgumentException>(()=>Preview());
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void ControllerDefaultsDetectAnOverlayThatTheBaseClipCannotSee()
        {
            using var actor=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","LayerPlayback"));
            Assert.IsNotEmpty(folder);
            int scenes=UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount;
            try
            {
                var carry=new AnimationClip { name="Carry" };
                var overlay=new AnimationClip { name="Look" };
                AssetDatabase.CreateAsset(carry,folder+"/Carry.anim");
                AssetDatabase.CreateAsset(overlay,folder+"/Look.anim");
                AnimationUtility.SetEditorCurve(carry,EditorCurveBinding.FloatCurve("Hips",typeof(Transform),
                    "m_LocalScale.x"),AnimationCurve.Linear(0,1,1,1.2f));
                var binding=EditorCurveBinding.FloatCurve("Hips/Head",typeof(Transform),"m_LocalRotation.z");
                var turn=Quaternion.Euler(0,0,45);
                for (int i=0;i<4;i++)
                    AnimationUtility.SetEditorCurve(overlay,EditorCurveBinding.FloatCurve(binding.path,typeof(Transform),
                        "m_LocalRotation."+"xyzw"[i]),AnimationCurve.Linear(0,turn[i],1,turn[i]));
                var controller=AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Actor.controller",carry);
                controller.AddLayer("Look");
                var layers=controller.layers;
                layers[1].defaultWeight=1;
                controller.layers=layers;
                controller.AddMotion(overlay,1);
                var animator=actor.Root.AddComponent<Animator>();
                animator.runtimeAnimatorController=controller;
                var before=actor.Head.localRotation=Quaternion.Euler(0,0,-7);
                var q=JObject.Parse("{'mode':'character','action':'preview','edits':[{'kind':'pose','bone':'Head','euler':[0,0,20]}],"+
                    "'motionCheck':[{'clip':'Carry','seconds':0.5},{'clip':'Carry','seconds':0.5,'controller':true,'requireRetained':true}]}");
                JObject Preview()=>UnityModelAgent.Run(actor.Root,q.ToString());
                var plan=Preview();
                Assert.IsTrue((bool)plan["motionCheck"][0]["retained"]);
                var playback=plan["motionCheck"][1];
                Assert.AreEqual("controllerDefaults",(string)playback["scope"]);
                Assert.IsTrue(playback["activeClips"].Any(c=>(int)c["layer"]==1 && (string)c["clip"]=="Look"));
                Assert.AreEqual("overwritten",(string)playback["joints"].Single()["status"]);
                Assert.IsFalse((bool)plan["ready"]);
                Assert.IsNull(plan["ticket"]);
                q["motionCheck"][1]["requireRetained"]=false;
                var ticket=Preview()["ticket"];
                Assert.IsNotNull(ticket);
                AnimationUtility.SetEditorCurve(overlay,binding,AnimationCurve.Linear(0,0,1,0));
                Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(actor.Root,
                    "{'mode':'character','action':'apply','ticket':'"+ticket+"'}"));
                layers=controller.layers;
                layers[1].defaultWeight=0;
                controller.layers=layers;
                q["motionCheck"][1]["clip"]="Look";
                Assert.Throws<ArgumentException>(()=>Preview());
                Assert.Less(Quaternion.Angle(before,actor.Head.localRotation),.08f);
                Assert.AreSame(controller,animator.runtimeAnimatorController);
                Assert.AreEqual(scenes,UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount);
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [TestCase(false,false)]
        [TestCase(true,false)]
        [TestCase(false,true)]
        public void StrictLayerCheckInspectsUnderlyingControllerAndInvalidatesTickets(bool extra,bool ik)
        {
            using var actor=new SkinnedSample();
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","LayerGuard"));
            Assert.IsNotEmpty(folder);
            AnimatorOverrideController wrapper=null;
            try
            {
                var clip=new AnimationClip { name="Carry" };
                AssetDatabase.CreateAsset(clip,folder+"/Carry.anim");
                AnimationUtility.SetEditorCurve(clip,EditorCurveBinding.FloatCurve("Hips",typeof(Transform),
                    "m_LocalScale.x"),AnimationCurve.Linear(0,1,1,1.2f));
                var controller=AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Carry.controller",clip);
                wrapper=new AnimatorOverrideController(controller);
                actor.Root.AddComponent<Animator>().runtimeAnimatorController=wrapper;
                var q=JObject.Parse("{'mode':'character','action':'preview','edits':[{'kind':'headRatio','heads':5}],"+
                    "'motionCheck':{'clip':'Carry','seconds':0.5,'requireSingleLayer':true}}");
                JObject Preview()=>UnityModelAgent.Run(actor.Root,q.ToString());
                var ticket=Preview()["ticket"];
                Assert.IsNotNull(ticket);
                if (extra) controller.AddLayer("Overlay");
                var layers=controller.layers;
                layers[0].iKPass=ik;
                controller.layers=layers;
                if (extra || ik)
                {
                    Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(actor.Root,
                        "{'mode':'character','action':'apply','ticket':'"+ticket+"'}"));
                    Assert.Throws<ArgumentException>(()=>Preview());
                }
                q["motionCheck"]["requireSingleLayer"]=false;
                var result=Preview();
                var info=result["motionCheck"]["layers"];
                Assert.AreEqual(extra ? 2 : 1,(int)info["count"]);
                Assert.AreEqual(ik,(bool)info["ikPass"]);
                Assert.IsTrue(JToken.DeepEquals(info,result["analysis"]["animators"][0]["layers"]));
                Assert.AreEqual(Vector3.one,actor.Head.localScale);
            }
            finally
            {
                if (wrapper) UnityEngine.Object.DestroyImmediate(wrapper);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [TestCase("Hips/Head","Pose",0.1f,"overwritten")]
        [TestCase("Hips","Pose",0.1f,"retained")]
        [TestCase("OtherRig/Hips","Pose",0.1f,"reject")]
        [TestCase("Hips/Head","Missing",0.1f,"reject")]
        [TestCase("Hips/Head","Pose",-0.1f,"reject")]
        [TestCase("Hips/Head","Pose",0.3f,"reject")]
        public void PreviewChecksLocalRotationWithoutChangingTheActor(string path,string name,float seconds,string expected)
        {
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","MotionFixture"));
            Assert.IsNotEmpty(folder);
            try
            {
                using var actor=new SkinnedSample();
                var clip=new AnimationClip { name="Pose" };
                AssetDatabase.CreateAsset(clip,folder+"/Pose.anim");
                var turn=Quaternion.Euler(0,0,50);
                for (int i=0;i<4;i++)
                    AnimationUtility.SetEditorCurve(clip,EditorCurveBinding.FloatCurve(path,typeof(Transform),
                        "m_LocalRotation."+"xyzw"[i]),AnimationCurve.Linear(0,Quaternion.identity[i],0.2f,turn[i]));
                clip.EnsureQuaternionContinuity();
                var controller=AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Pose.controller",clip);
                var animator=actor.Root.AddComponent<Animator>();
                animator.runtimeAnimatorController=controller;
                var before=actor.Head.localRotation=Quaternion.Euler(8,7,-13);
                var request=JObject.Parse("{'mode':'character','action':'preview','edits':[{'kind':'pose','bone':'Head','euler':[0,0,20]}]}");
                request["motionCheck"]=new JObject { ["clip"]=name,["seconds"]=seconds };
                JObject Preview()=>UnityModelAgent.Run(actor.Root,request.ToString());
                if (expected=="reject")
                    Assert.Throws<ArgumentException>(()=>Preview());
                else
                {
                    // Establish the expected same-time delta independently on a second hierarchy.
                    using var probe=new SkinnedSample();
                    Quaternion Sample(Quaternion start)
                    {
                        probe.Head.localRotation=start;
                        clip.SampleAnimation(probe.Root,seconds);
                        return probe.Head.localRotation;
                    }
                    float delta=Quaternion.Angle(Sample(before),Sample(before*Quaternion.Euler(0,0,20)));
                    Assert.AreEqual(expected=="retained" ? 20f : 0f,delta,.08f);
                    var result=Preview();
                    Assert.IsFalse((bool)result["applied"]);
                    var check=result["motionCheck"];
                    Assert.AreEqual(name,(string)check["clip"]);
                    Assert.AreEqual(seconds,(float)check["seconds"],1e-5f);
                    var joint=check["joints"].Single();
                    Assert.AreEqual("Head",(string)joint["bone"]);
                    Assert.AreEqual("localRotation",(string)joint["property"]);
                    Assert.AreEqual(expected,(string)joint["status"]);
                }
                Assert.Less(Quaternion.Angle(actor.Head.localRotation,before),.08f);
                Assert.Less(Quaternion.Angle(actor.Hips.localRotation,Quaternion.identity),.08f);
                Assert.IsTrue(animator.enabled);
                Assert.AreSame(controller,animator.runtimeAnimatorController);
                Assert.AreSame(clip,controller.animationClips.Single());
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void StrictProbeRejectsOverwritesAndProtectsTicketsFromClipEdits(bool controlled)
        {
            var previous=Selection.objects;
            int scenes=UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount;
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","MotionGuard"));
            Assert.IsNotEmpty(folder);
            using var actor=new SkinnedSample();
            try
            {
                Selection.activeGameObject=actor.Root;
                var clip=new AnimationClip { name="Lean" };
                AssetDatabase.CreateAsset(clip,folder+"/Lean.anim");
                var binding=EditorCurveBinding.FloatCurve(controlled?"Hips/Head":"Hips",typeof(Transform),"m_LocalScale.x");
                void Set(float middle)=>AnimationUtility.SetEditorCurve(clip,binding,new AnimationCurve(
                    new Keyframe(0,1),new Keyframe(.5f,middle),new Keyframe(1,1)));
                Set(1.2f);
                actor.Root.AddComponent<Animator>().runtimeAnimatorController=
                    AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Lean.controller",clip);
                var q=JObject.Parse("{'mode':'character','action':'preview','edits':[{'kind':'headRatio','heads':5}],"+
                    "'motionCheck':{'clip':'Lean','seconds':0.5,'requireRetained':true}}");
                JObject Call()=>UnityModelAgent.Run(actor.Root,q.ToString());
                JObject Apply(JToken ticket)=>UnityModelAgent.Run(actor.Root,
                    "{'mode':'character','action':'apply','ticket':'"+ticket+"'}");
                var preview=Call();
                Assert.AreEqual(!controlled,(bool)preview["motionCheck"]["retained"]);
                if (controlled)
                {
                    Assert.IsNull(preview["ticket"]);
                    Assert.IsFalse((bool)preview["ready"]);
                    q["action"]="edit";
                    StringAssert.Contains("shape.character.motion",Assert.Throws<InvalidOperationException>(()=>Call()).Message);
                }
                else
                {
                    Assert.IsNotNull(preview["ticket"]);
                    Set(1.6f);
                    StringAssert.Contains("shape.character.changed",Assert.Throws<InvalidOperationException>(()=>
                        Apply(preview["ticket"])).Message);
                    Assert.AreEqual(Vector3.one,actor.Head.localScale);
                    var applied=Apply(Call()["ticket"]);
                    Assert.IsTrue((bool)applied["motionCheck"]["retained"]);
                    Undo.PerformUndo();
                }
                Assert.AreEqual(Vector3.one,actor.Head.localScale);
                Assert.AreEqual(scenes,UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount);
            }
            finally
            {
                Selection.objects=previous;
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void StrictProbeChecksTwistHelpersWithoutHumanoidNames()
        {
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","TwistFixture"));
            Assert.IsNotEmpty(folder);
            var root=new GameObject("Actor");
            try
            {
                Transform Joint(string label,Transform parent,float x)
                {
                    var node=new GameObject(label).transform;
                    node.SetParent(parent,false);
                    node.localPosition=Vector3.right*x;
                    return node;
                }
                foreach (var side in new[]{"Left","Right"})
                {
                    float sign=side=="Left" ? -1 : 1;
                    var arm=Joint(side+"UpperArm",root.transform,sign*.2f);
                    var twist=Joint("Twist",arm,sign*.1f);
                    var lower=Joint(side+"LowerArm",twist,sign*.2f);
                    Joint(side+"Hand",lower,sign*.25f);
                }
                var clip=new AnimationClip { name="Stretch" };
                AssetDatabase.CreateAsset(clip,folder+"/Stretch.anim");
                AnimationUtility.SetEditorCurve(clip,EditorCurveBinding.FloatCurve("LeftUpperArm/Twist",typeof(Transform),
                    "m_LocalPosition.x"),AnimationCurve.Linear(0,-.1f,1,-.11f));
                root.AddComponent<Animator>().runtimeAnimatorController=
                    AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Stretch.controller",clip);
                var check=UnityModelAgent.Run(root,"{'mode':'character','action':'preview','edits':["+
                    "{'kind':'armLength','factor':1.2}],'motionCheck':{'clip':'Stretch','seconds':0.5,'requireRetained':true}}");
                Assert.IsNull(check["ticket"]);
                var twistRow=check["motionCheck"]["joints"].Single(row=>(string)row["path"]=="LeftUpperArm/Twist");
                Assert.AreEqual("overwritten",(string)twistRow["status"]);
                Assert.AreEqual(-.1f,root.transform.Find("LeftUpperArm/Twist").localPosition.x);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void MotionBatchChecksEveryStrictSampleAndTracksTheSecondClip()
        {
            var previous=Selection.objects;
            int scenes=UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount;
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","MotionBatch"));
            Assert.IsNotEmpty(folder);
            using var actor=new SkinnedSample();
            try
            {
                Selection.activeGameObject=actor.Root;
                AnimationClip Clip(string name,string path)
                {
                    var clip=new AnimationClip { name=name };
                    AssetDatabase.CreateAsset(clip,folder+"/"+name+".anim");
                    AnimationUtility.SetEditorCurve(clip,EditorCurveBinding.FloatCurve(path,typeof(Transform),"m_LocalScale.x"),
                        AnimationCurve.Linear(0,1,1,1.2f));
                    return clip;
                }
                var first=Clip("Carry","Hips");
                var second=Clip("Reset","Hips/Head");
                var controller=AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Batch.controller",first);
                controller.AddMotion(second);
                var animator=actor.Root.AddComponent<Animator>();
                animator.runtimeAnimatorController=controller;
                var q=JObject.Parse("{'mode':'character','edits':[{'kind':'headRatio','heads':5}]}");
                JObject Call(JArray checks,string action="preview")
                {
                    q["action"]=action;
                    q["motionCheck"]=checks;
                    return UnityModelAgent.Run(actor.Root,q.ToString());
                }
                JObject Apply(JToken ticket)=>UnityModelAgent.Run(actor.Root,
                    "{'mode':'character','action':'apply','ticket':'"+ticket+"'}");
                void Unchanged()
                {
                    Assert.AreEqual(Vector3.one,actor.Head.localScale);
                    Assert.AreEqual(Vector3.one,actor.Hips.localScale);
                    Assert.AreSame(controller,animator.runtimeAnimatorController);
                    Assert.AreSame(actor.Root,Selection.activeGameObject);
                    Assert.AreEqual(scenes,UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount);
                }

                JArray Batch(int count)=>new JArray(Enumerable.Range(0,count).Select(i=>
                    new JObject { ["clip"]="Carry",["seconds"]=i*.1f }));
                foreach (int count in new[]{1,8})
                    Assert.AreEqual(count,((JArray)Call(Batch(count))["motionCheck"]).Count);
                foreach (var invalid in new[]{Batch(0),Batch(9),new JArray(Batch(1)[0],false)})
                    Assert.Throws<ArgumentException>(()=>Call(invalid));
                var missing=EditorCurveBinding.FloatCurve("OtherRig/Head",typeof(Transform),"m_LocalScale.y");
                AnimationUtility.SetEditorCurve(first,missing,AnimationCurve.Linear(0,1,1,2));
                StringAssert.Contains("OtherRig/Head",Assert.Throws<ArgumentException>(()=>Call(Batch(1))).Message);
                var auxiliary=new GameObject("OtherRig").transform;
                auxiliary.SetParent(actor.Root.transform,false);
                var socket=new GameObject("Socket").transform;
                socket.SetParent(auxiliary,false);
                AnimationUtility.SetEditorCurve(first,missing,null);
                var track=EditorCurveBinding.FloatCurve("OtherRig/Socket",typeof(Transform),"m_LocalScale.y");
                AnimationUtility.SetEditorCurve(first,track,AnimationCurve.Linear(0,1,1,2));
                Assert.IsNotNull(Call(Batch(1))["ticket"]);
                var duplicate=new GameObject("Socket").transform;
                duplicate.SetParent(auxiliary,false);
                duplicate.gameObject.SetActive(false);
                StringAssert.Contains("duplicate sibling name: OtherRig/Socket",
                    Assert.Throws<ArgumentException>(()=>Call(Batch(1))).Message);
                duplicate.SetParent(actor.Root.transform,false);
                Assert.IsNotNull(Call(Batch(1))["ticket"]);
                AnimationUtility.SetEditorCurve(first,track,null);
                var pair=Batch(2);
                pair[0]["review"]=pair[1]["review"]=true;
                Assert.Throws<ArgumentException>(()=>Call(pair));
                pair[1]["review"]=false;
                pair[0]["review"]="full";
                Assert.Throws<ArgumentException>(()=>Call(pair));
                Unchanged();

                var checks=JArray.Parse("[{'clip':'Carry','seconds':0.2,'requireRetained':true},"+
                    "{'clip':'Reset','seconds':0.5,'requireRetained':true},{'clip':'Carry','seconds':0.8}]");
                var blocked=Call(checks);
                Assert.IsNull(blocked["ticket"]);
                Assert.IsFalse((bool)blocked["ready"]);
                var rows=(JArray)blocked["motionCheck"];
                CollectionAssert.AreEqual(new[]{"Carry","Reset","Carry"},rows.Select(r=>(string)r["clip"]));
                CollectionAssert.AreEqual(new[]{.2f,.5f,.8f},rows.Select(r=>(float)r["seconds"]));
                CollectionAssert.AreEqual(new[]{true,false,true},rows.Select(r=>(bool)r["retained"]));
                Assert.Throws<InvalidOperationException>(()=>Call(checks,"edit"));
                Unchanged();

                checks[1]["requireRetained"]=false;
                var ticket=Call(checks)["ticket"];
                Assert.IsNotNull(ticket);
                AnimationUtility.SetEditorCurve(second,EditorCurveBinding.FloatCurve("Hips/Head",typeof(Transform),"m_LocalScale.x"),
                    AnimationCurve.Linear(0,1,1,1.6f));
                StringAssert.Contains("shape.character.changed",Assert.Throws<InvalidOperationException>(()=>Apply(ticket)).Message);
                Unchanged();
                var applied=Apply(Call(checks)["ticket"]);
                Assert.AreEqual(3,((JArray)applied["motionCheck"]).Count);
                Undo.PerformUndo();
                Unchanged();
            }
            finally
            {
                Selection.objects=previous;
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
