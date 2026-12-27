using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterRigTests
    {
        private GameObject root;
        private Avatar avatar;

        [SetUp]
        public void SetUp() => root=new GameObject("Character");

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root);
            if (avatar!=null) Object.DestroyImmediate(avatar);
        }

        private Transform Child(string name,Transform parent=null,float x=0,float y=0,float z=0)
        {
            var t=new GameObject(name).transform;
            t.SetParent(parent==null ? root.transform : parent,false);
            t.localPosition=new Vector3(x,y,z);
            return t;
        }

        [Test]
        public void MixedSideNamesSkipHelpersAndMeasureInWorldUnits()
        {
            var spine=Child("mixamorig:Hips");
            var arm=Child("mixamorig:LeftArm",spine,-0.2f);
            var helper=Child("LeftArmTwist",arm);
            var lower=Child("forearm.L",helper,-0.3f);
            var hand=Child("J_Bip_L_Hand",lower,-0.2f);
            hand.gameObject.SetActive(false);
            var finger=Child("mixamorig1:LeftHandPinky2",hand);
            var right=Child("upper_arm.R",spine,0.2f);
            var thigh=Child("R_Thigh",spine);
            root.transform.localScale=Vector3.one*2;
            root.transform.rotation=Quaternion.Euler(10,20,30);
            var bones=UnityCharacterRig.Resolve(root);
            Assert.AreSame(arm,bones[Bone.LeftUpperArm]);
            Assert.AreSame(lower,bones[Bone.LeftLowerArm]);
            Assert.AreSame(hand,bones[Bone.LeftHand]);
            Assert.AreSame(finger,bones[Bone.LeftLittleIntermediate]);
            Assert.AreSame(right,bones[Bone.RightUpperArm]);
            Assert.AreSame(thigh,bones[Bone.RightUpperLeg]);
            var result=UnityCharacterRig.Analyze(root);
            Assert.IsTrue((bool)result["valid"],result.ToString());
            Assert.IsFalse((bool)result["complete"]);
            Assert.AreEqual(1,(float)result["measurements"]["leftArmLength"],1e-5f);
            Assert.AreEqual(0.8f,(float)result["measurements"]["shoulderWidth"],1e-5f);
            Assert.AreEqual("name",(string)result["bones"]["LeftHand"]["source"]);
            Assert.IsFalse(hand.gameObject.activeSelf);
        }

        [Test]
        public void AmbiguityAndScopeNeverSelectAnArbitraryTransform()
        {
            var selected=Child("Selected");
            Child("Head");
            Child("Head_end",selected);
            Child("LeftHand",selected);
            Child("Hand.L",selected);
            var result=UnityCharacterRig.Analyze(selected.gameObject);
            Assert.IsFalse((bool)result["valid"]);
            Assert.AreEqual(2,result["ambiguous"]["LeftHand"].Count());
            Assert.IsTrue(result["missing"].Any(t=>(string)t=="Head"));
            Assert.AreEqual(0,UnityCharacterRig.Resolve(selected.gameObject).Count);
        }

        [Test]
        public void ReportsCrossedBranchesAndConflictingLeftRightEvidence()
        {
            var hips=Child("Pelvis");
            Child("L_UpperArm",hips,-1);
            var right=Child("R_UpperArm",hips,1);
            Child("LeftForeArm",right);
            Child("LeftUpLeg",hips,0.2f);
            Child("RightUpLeg",hips,-0.2f);
            var result=UnityCharacterRig.Analyze(root);
            Assert.IsFalse((bool)result["valid"]);
            StringAssert.Contains("LeftLowerArm",result["risks"].ToString());
            StringAssert.Contains("left/right",result["risks"].ToString());
        }

        private Newtonsoft.Json.Linq.JObject Edit(string edits,string action="edit") =>
            UnityModelAgent.Run(root,"{'mode':'character','action':'"+action+"','edits':["+edits+"]}");

        private const string Curl="{'kind':'hand','bone':'LeftHand','curl':0.23}";

        [Test]
        public void HandOnlyWritesSelectedDigitsAndSupportsPreviewAndUndo()
        {
            var rig=BuildHumanoid(true);
            var finger=rig[Bone.LeftMiddleIntermediate];
            root.transform.rotation=Quaternion.Euler(14,63,0);
            rig[Bone.LeftHand].localRotation=Quaternion.Euler(18,-9,24);
            var before=rig.ToDictionary(p=>p.Key,p=>p.Value.localRotation);
            var plan=Edit(Curl,"preview");
            CollectionAssert.Contains(plan["analysis"]["rig"]["hands"].Select(x=>(string)x),"LeftHand");
            foreach(var p in rig) Assert.AreEqual(before[p.Key],p.Value.localRotation);
            UnityModelAgent.Run(root,"{'mode':'character','action':'apply','ticket':'"+plan["ticket"]+"'}");
            Assert.Greater(Quaternion.Angle(before[Bone.LeftMiddleIntermediate],finger.localRotation),4);
            foreach(var p in rig)
                if(!p.Value.IsChildOf(rig[Bone.LeftHand]) || p.Key==Bone.LeftHand)
                    Assert.AreEqual(before[p.Key],p.Value.localRotation,p.Key.ToString());
            UnityEditor.Undo.PerformUndo();
            foreach(var p in rig) Assert.AreEqual(before[p.Key],p.Value.localRotation,p.Key.ToString());
        }

        [Test]
        public void MirroredHandsSetAbsoluteTargetsWithoutCumulativeCurl()
        {
            var rig=BuildHumanoid(true);
            string request=Curl.Replace("0.23","0.45,'mirror':true");
            var tracked=new[]{rig[Bone.LeftMiddleIntermediate],rig[Bone.RightMiddleIntermediate]};
            var initial=tracked.Select(b=>b.localRotation).ToArray();
            Edit(request);
            var first=tracked.Select(b=>b.localRotation).ToArray();
            Edit(Curl);
            Edit(request);
            for(int i=0;i<tracked.Length;i++)
            {
                Assert.Greater(Quaternion.Angle(first[i],initial[i]),10);
                Assert.Less(Quaternion.Angle(first[i],tracked[i].localRotation),.1f);
            }
        }

        [Test]
        public void HandRequiresCompleteHumanoidBindings()
        {
            BuildHumanoid(false);
            StringAssert.Contains("shape.character.hand",Assert.Throws<System.ArgumentException>(()=>Edit(Curl)).Message);
        }

        [TestCase("1.1")]
        [TestCase("-0.01")]
        [TestCase("0.2,'mirror':1")]
        [TestCase("0.2},{'kind':'pose','bone':'LeftThumbDistal','euler':[0,20,0]")]
        [TestCase("0.2,'mirror':true},{'kind':'hand','bone':'RightHand','curl':0.4")]
        public void InvalidAndConflictingHandEditsDoNotWrite(string replacement)
        {
            var rig=BuildHumanoid(true);
            var before=rig.ToDictionary(p=>p.Key,p=>p.Value.localRotation);
            Assert.Throws<System.ArgumentException>(()=>Edit(Curl.Replace("0.23",replacement)));
            foreach(var p in rig) Assert.AreEqual(before[p.Key],p.Value.localRotation);
        }

        private Dictionary<Bone,Transform> BuildHumanoid(bool fingers)
        {
            var rig=new Dictionary<Bone,Transform>();
            Transform Joint(Bone role,Transform parent,float x,float y,float z=0)
            {
                var t=Child("joint"+rig.Count,parent,x,y,z);
                rig.Add(role,t);
                return t;
            }
            var hips=Joint(Bone.Hips,null,0,1);
            var spine=Joint(Bone.Spine,hips,0,0.25f);
            var chest=Joint(Bone.Chest,spine,0,0.25f);
            var neck=Joint(Bone.Neck,chest,0,0.2f);
            var head=Joint(Bone.Head,neck,0,0.2f);
            foreach (bool left in new[] { true,false })
            {
                int side=left ? -1 : 1;
                var arm=Joint(left ? Bone.LeftUpperArm : Bone.RightUpperArm,chest,side*0.3f,0.15f);
                var elbow=Joint(left ? Bone.LeftLowerArm : Bone.RightLowerArm,arm,side*0.35f,0);
                var hand=Joint(left ? Bone.LeftHand : Bone.RightHand,elbow,side*0.25f,0);
                if (fingers)
                {
                    int slot=0;
                    foreach(string digit in new[]{"Thumb","Index","Middle","Ring","Little"})
                    {
                        Bone Key(string link)=>System.Enum.Parse<Bone>((left?"Left":"Right")+digit+link);
                        var start=Joint(Key("Proximal"),hand,side*(slot==0?.022f:.07f),slot==0?-.01f:0,(2.5f-slot)*.02f);
                        var mid=Joint(Key("Intermediate"),start,side*.032f,0,slot==0?.025f:0);
                        Joint(Key("Distal"),mid,side*.021f,0,slot==0?.018f:0);
                        slot++;
                    }
                }
                var thigh=Joint(left ? Bone.LeftUpperLeg : Bone.RightUpperLeg,hips,side*0.15f,-0.45f);
                var knee=Joint(left ? Bone.LeftLowerLeg : Bone.RightLowerLeg,thigh,0,-0.45f);
                Joint(left ? Bone.LeftFoot : Bone.RightFoot,knee,0,-0.4f,0.1f);
            }
            Child("Head");
            avatar=AvatarBuilder.BuildHumanAvatar(root,new HumanDescription {
                skeleton=fingers ? root.GetComponentsInChildren<Transform>().Select(t=>new SkeletonBone {
                    name=t.name, position=t.localPosition, rotation=t.localRotation, scale=t.localScale
                }).ToArray() : System.Array.Empty<SkeletonBone>(),
                human=rig.Select(p=>new HumanBone { humanName=HumanTrait.BoneName[(int)p.Key],
                    boneName=p.Value.name,limit=new HumanLimit { useDefaultValues=true } }).ToArray()
            });
            Assert.IsTrue(avatar.isValid);
            var animator=root.AddComponent<Animator>();
            animator.avatar=avatar;
            animator.Rebind();
            return rig;
        }

        [Test]
        public void AnimatorWinsOverNameGuessOnACompleteHumanoid()
        {
            var rig=BuildHumanoid(false);
            Assert.AreSame(rig[Bone.Head],UnityCharacterRig.Resolve(root)[Bone.Head]);
            var result=UnityCharacterRig.Analyze(root);
            Assert.IsTrue((bool)result["complete"],result.ToString());
            Assert.AreEqual("humanoid",(string)result["bones"]["Head"]["source"]);
        }
    }
}
