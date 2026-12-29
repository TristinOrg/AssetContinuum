using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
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

        [TestCase(true)]
        [TestCase(false)]
        public void SplitWristNeedsAnUnambiguousForearmChain(bool connected)
        {
            var arm=Child("lowerarm.l");
            var wrist=Child("wrist.l",arm,0,.26f);
            Child("hand.l",connected?wrist:arm,0,.07f);
            var rig=UnityCharacterRig.Resolve(root);
            if (connected) Assert.AreSame(wrist,rig[Bone.LeftHand]);
            else Assert.IsFalse(rig.ContainsKey(Bone.LeftHand));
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

        [TestCase("DEF-hand.L","DEF-f_index.0",".L",Bone.LeftIndexProximal,Bone.LeftIndexIntermediate,Bone.LeftIndexDistal)]
        [TestCase("DEF-hand.R","DEF-thumb.0",".R",Bone.RightThumbProximal,Bone.RightThumbIntermediate,Bone.RightThumbDistal)]
        [TestCase("hand_l","pinky_0","_l",Bone.LeftLittleProximal,Bone.LeftLittleIntermediate,Bone.LeftLittleDistal)]
        public void NumberedFingerChainsRespectHandsAndIgnoreControls(string wrist,string prefix,string suffix,
            Bone first,Bone second,Bone third)
        {
            var hand=Child("Rig:"+wrist);
            var start=Child("Rig:"+prefix+"1"+suffix,hand);
            var mid=Child(prefix+"2"+suffix,start);
            Child(prefix+"3"+suffix,hand); // not a child of the intermediate joint
            Assert.IsFalse(UnityCharacterRig.Resolve(root).ContainsKey(first));
            var end=Child(prefix+"3"+suffix,mid);
            Child("f_index.01.L",hand);
            Child(prefix+"1"+suffix+"_twist",hand);
            Child(prefix+"1"+suffix);
            var roles=UnityCharacterRig.Resolve(root);
            Assert.AreSame(start,roles[first]);
            Assert.AreSame(mid,roles[second]);
            Assert.AreSame(end,roles[third]);
            Child(prefix+"2"+suffix,start);
            Assert.IsFalse(UnityCharacterRig.Resolve(root).ContainsKey(first));
            Assert.AreEqual(2,UnityCharacterRig.Analyze(root)["ambiguous"][second.ToString()].Count());
        }

        [Test]
        public void IndependentGenericAnimatorsCannotSupplyEachOthersMissingBones()
        {
            var a=Child("First");
            var b=Child("Second");
            a.gameObject.AddComponent<Animator>();
            b.gameObject.AddComponent<Animator>();
            var head=Child("Head",a);
            Assert.AreSame(head,UnityCharacterRig.Resolve(root)[Bone.Head]);
            b.gameObject.SetActive(false);
            var hand=Child("LeftHand",b);
            Assert.AreSame(head,UnityCharacterRig.Resolve(a.gameObject)[Bone.Head]);
            Assert.AreSame(hand,UnityCharacterRig.Resolve(b.gameObject)[Bone.LeftHand]);
            Assert.IsEmpty(UnityCharacterRig.Resolve(root));
            CollectionAssert.Contains(UnityCharacterRig.Analyze(root)["risks"].Values<string>(),"multiple independent animators");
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

        [Test]
        public void RetargetArmsSavePersistsOnlyOurPrivateCopyAndLeavesSourcePosed()
        {
            var rig=BuildHumanoid(true,eyes:true);
            var animator=root.GetComponent<Animator>();
            var previous=Selection.objects;
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","ArmSource"));
            Assert.IsNotEmpty(folder);
            string variant=null;
            using var sample=new SkinnedSample();
            Avatar copy=null;
            try
            {
                AssetDatabase.CreateAsset(sample.Mesh,folder+"/Skin.asset");
                var skin=root.AddComponent<SkinnedMeshRenderer>();
                skin.bones=new[]{rig[Bone.Hips],rig[Bone.LeftHand]};
                skin.rootBone=rig[Bone.Hips];
                skin.sharedMesh=sample.Mesh;
                skin.SetBlendShapeWeight(0,36);
                const string save="{'mode':'character','action':'save'}";
                Assert.Throws<System.ArgumentException>(()=>UnityModelAgent.Run(root,save));
                var hand=rig[Bone.LeftHand];
                var pose=hand.localRotation=Quaternion.Euler(2,6,34);
                var offset=hand.localPosition;
                UnityModelAgent.Run(root,Retarget);
                copy=animator.avatar;
                var temporary=new UnityEditor.Animations.AnimatorController();
                try
                {
                    animator.runtimeAnimatorController=temporary;
                    Assert.AreSame(temporary,animator.runtimeAnimatorController);
                    Assert.Throws<System.ArgumentException>(()=>UnityModelAgent.Run(root,save));
                }
                finally
                {
                    animator.runtimeAnimatorController=null;
                    Object.DestroyImmediate(temporary);
                }
                hand.localRotation=pose;
                skin.SetBlendShapeWeight(0,36);
                var saved=UnityModelAgent.Run(root,save);
                string path=(string)saved["prefab"];
                variant=System.IO.Path.GetDirectoryName(path)?.Replace((char)92,'/');
                var asset=AssetDatabase.LoadAssetAtPath<Avatar>((string)saved["avatarAsset"]);
                Assert.IsTrue(asset && asset.isValid && asset.isHuman && asset!=avatar && asset!=copy);
                Assert.AreSame(asset,AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<Animator>().avatar);
                Assert.AreSame(copy,animator.avatar);
                Assert.Less(Quaternion.Angle(pose,hand.localRotation),.08f);
                Assert.AreEqual(36,skin.GetBlendShapeWeight(0));
                Undo.PerformUndo();
                Assert.AreSame(avatar,animator.avatar);
                Assert.AreEqual(offset,hand.localPosition);
                Assert.Less(Quaternion.Angle(pose,hand.localRotation),.08f);
                Assert.IsTrue(asset && asset.isHuman);
                Undo.PerformRedo();
                Assert.AreNotSame(avatar,animator.avatar);
                Assert.AreEqual(offset*1.1f,hand.localPosition);
                Assert.Less(Quaternion.Angle(pose,hand.localRotation),.08f);
                copy=animator.avatar;
                var again=UnityModelAgent.Run(root,save);
                AssetDatabase.DeleteAsset(((string)again["prefab"]).Replace("/Character.prefab",""));
            }
            finally
            {
                Selection.objects=previous;
                if (copy && copy!=avatar && !EditorUtility.IsPersistent(copy)) Object.DestroyImmediate(copy);
                if (!string.IsNullOrEmpty(variant)) AssetDatabase.DeleteAsset(variant);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        private const string Retarget="{'mode':'character','action':'edit','retargetArms':true,"+
            "'edits':[{'kind':'armLength','factor':1.1}]}";

        [TestCase(true)]
        [TestCase(false)]
        public void RetargetArmsUsesRestPoseAndPreservesOptionalMappingsThroughUndo(bool preview)
        {
            var rig=BuildHumanoid(true,eyes:true);
            var animator=root.GetComponent<Animator>();
            var rest=avatar.humanDescription.skeleton.ToDictionary(b=>b.name);
            rig[Bone.LeftUpperArm].localRotation=Quaternion.Euler(18,7,-32);
            rig[Bone.RightMiddleIntermediate].localRotation=Quaternion.Euler(0,0,24);
            var pose=rig.ToDictionary(p=>p.Key,p=>(p.Value.localPosition,p.Value.localRotation));
            var previous=Selection.objects;
            var live=Resources.FindObjectsOfTypeAll<Avatar>().Where(a=>!EditorUtility.IsPersistent(a)).ToHashSet();
            float Factor(Bone role)=>role is Bone.LeftLowerArm or Bone.RightLowerArm or Bone.LeftHand or Bone.RightHand ? 1.1f : 1;
            void CheckPose(bool changed)
            {
                foreach (var (role,joint) in rig)
                {
                    float factor=changed ? Factor(role) : 1;
                    Assert.Less(Vector3.Distance(pose[role].localPosition*factor,joint.localPosition),1e-5f,role.ToString());
                    Assert.Less(Quaternion.Angle(pose[role].localRotation,joint.localRotation),.08f,role.ToString());
                    Assert.AreSame(joint,animator.GetBoneTransform(role),role.ToString());
                }
                if (changed) return;
                Assert.AreSame(avatar,animator.avatar);
                Assert.IsFalse(Resources.FindObjectsOfTypeAll<Avatar>().Any(a=>!EditorUtility.IsPersistent(a) && !live.Contains(a)),
                    "A temporary Avatar survived rollback.");
            }

            Avatar copy=null;
            try
            {
                string request=Retarget;
                if (preview)
                {
                    var plan=UnityModelAgent.Run(root,Retarget.Replace("'edit'","'preview'"));
                    Assert.IsInstanceOf<JObject>(plan["retargetArms"]);
                    CheckPose(false);
                    request="{'mode':'character','action':'apply','ticket':'"+plan["ticket"]+"'}";
                }
                var result=UnityModelAgent.Run(root,request);
                copy=animator.avatar;
                Assert.IsTrue((bool)result["applied"]);
                Assert.IsInstanceOf<JObject>(result["retargetArms"]);
                Assert.AreNotSame(avatar,copy);
                Assert.IsTrue(copy && copy.isHuman && copy.isValid && !EditorUtility.IsPersistent(copy));
                CheckPose(true);
                var updated=copy.humanDescription.skeleton.ToDictionary(b=>b.name);
                foreach (var (role,joint) in rig)
                {
                    var bone=updated[joint.name];
                    Assert.Less(Vector3.Distance(rest[joint.name].position*Factor(role),bone.position),1e-5f,joint.name);
                    Assert.Less(Quaternion.Angle(rest[joint.name].rotation,bone.rotation),.08f,joint.name);
                }
                foreach (var bone in avatar.humanDescription.skeleton)
                {
                    Assert.AreEqual(rest[bone.name].position,bone.position);
                    Assert.AreEqual(rest[bone.name].rotation,bone.rotation);
                }
                Undo.PerformUndo();
                CheckPose(false);
            }
            finally
            {
                Selection.objects=previous;
                if (copy && copy!=avatar && !EditorUtility.IsPersistent(copy)) Object.DestroyImmediate(copy);
            }
        }

        [TestCase(true,"legLength",false)]
        [TestCase(1,"armLength",false)]
        [TestCase(true,"armLength",true)]
        public void RetargetArmsRejectsInvalidRequestsBeforeEditing(object flag,string kind,bool extra)
        {
            var rig=BuildHumanoid(true,eyes:true);
            var before=rig.ToDictionary(p=>p.Key,p=>p.Value.localPosition);
            var request=JObject.Parse(Retarget);
            request["retargetArms"]=JToken.FromObject(flag);
            request["edits"][0]["kind"]=kind;
            if (extra) ((JArray)request["edits"]).Add(JObject.Parse("{'kind':'legLength','factor':1.1}"));
            Assert.Throws<System.ArgumentException>(()=>UnityModelAgent.Run(root,request.ToString()));
            Assert.AreSame(avatar,root.GetComponent<Animator>().avatar);
            foreach (var (role,joint) in rig) Assert.AreEqual(before[role],joint.localPosition);
        }

        [Test]
        public void RetargetArmsRejectsAnEarlierShoulderWidthChange()
        {
            var rig=BuildHumanoid(true,eyes:true);
            var previous=Selection.objects;
            try
            {
                UnityModelAgent.Run(root,Retarget.Replace("armLength","shoulderWidth").Replace("true","false"));
                var before=rig.ToDictionary(p=>p.Key,p=>p.Value.localPosition);
                Assert.Throws<System.ArgumentException>(()=>UnityModelAgent.Run(root,Retarget));
                Assert.AreSame(avatar,root.GetComponent<Animator>().avatar);
                foreach (var (role,joint) in rig) Assert.AreEqual(before[role],joint.localPosition);
            }
            finally { Selection.objects=previous; }
        }

        [Test]
        public void RetargetArmsRejectsAnAlreadyDisplacedElbowWithoutResettingIt()
        {
            var rig=BuildHumanoid(true,eyes:true);
            rig[Bone.LeftLowerArm].localPosition+=Vector3.up*.04f;
            var before=rig.ToDictionary(p=>p.Key,p=>p.Value.localPosition);
            Assert.Throws<System.ArgumentException>(()=>UnityModelAgent.Run(root,Retarget));
            Assert.AreSame(avatar,root.GetComponent<Animator>().avatar);
            foreach (var (role,joint) in rig) Assert.AreEqual(before[role],joint.localPosition);
        }

        private Dictionary<Bone,Transform> BuildHumanoid(bool fingers,bool eyes=false)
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
            if (eyes)
            {
                Joint(Bone.LeftEye,head,-.032f,.04f,.08f);
                Joint(Bone.RightEye,head,.032f,.04f,.08f);
            }
            else Child("Head");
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
