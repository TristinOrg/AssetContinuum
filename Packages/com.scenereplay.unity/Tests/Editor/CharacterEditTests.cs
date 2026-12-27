using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterEditTests
    {
        private GameObject root;
        private Mesh mesh;
        private int group;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Character");
            root.transform.rotation = Quaternion.Euler(13,37,-9);
            Undo.IncrementCurrentGroup();
            group = Undo.GetCurrentGroup();
        }

        [TearDown]
        public void TearDown()
        {
            Undo.FlushUndoRecordObjects();
            Undo.RevertAllDownToGroup(group);
            Undo.IncrementCurrentGroup();
            Object.DestroyImmediate(root);
            if (mesh != null) Object.DestroyImmediate(mesh);
        }

        private Transform Joint(string name, Transform parent, float x, float y, float z = 0)
        {
            var joint = new GameObject(name).transform;
            joint.SetParent(parent,false);
            joint.localPosition = new Vector3(x,y,z);
            return joint;
        }

        private JArray Apply(string edits) => UnityCharacterEdits.Apply(root,JArray.Parse(edits));

        [Test]
        public void ProportionsScaleBothSidesAndHelpersWithoutScalingHands()
        {
            var hips = Joint("Hips",root.transform,0,1);
            var spine = Joint("Spine",hips,0,0.3f);
            var chest = Joint("Chest",spine,0,0.2f);
            var neck = Joint("Neck",chest,0,0.1f);
            Transform Arm(string side, float sign)
            {
                var arm = Joint(side+"UpperArm",chest,sign*0.2f,0);
                var twist = Joint(side+"Twist",arm,sign*0.1f,0);
                var elbow = Joint(side+"LowerArm",twist,sign*0.2f,0);
                return Joint(side+"Hand",elbow,sign*0.25f,0);
            }
            var left = Arm("Left",-1);
            var right = Arm("Right",1);
            var result = Apply(@"[{'kind':'armLength','factor':1.2},{'kind':'torsoLength','factor':1.5},
                {'kind':'shoulderWidth','factor':0.75}]");
            Assert.AreEqual(3,result.Count);
            Assert.AreEqual(0.36f,(float)result[0]["after"][0],1e-5f);
            Assert.AreEqual(0.3f,(float)result[0]["after"][3],1e-5f);
            Assert.AreEqual(0.3f,(float)result[2]["after"][0],1e-5f);
            Assert.AreEqual(0.9f,Vector3.Distance(neck.position,hips.position),1e-5f);
            Assert.AreEqual(1.62f,Vector3.Distance(left.position,right.position),1e-5f);
            Assert.Less(Vector3.Distance(Vector3.one,left.lossyScale),1e-5f);
            Assert.AreEqual(-0.12f,left.parent.parent.localPosition.x,1e-5f);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreEqual(1.5f,Vector3.Distance(left.position,right.position),1e-5f);
            Assert.AreEqual(0.6f,Vector3.Distance(neck.position,hips.position),1e-5f);
        }

        [Test]
        public void MixedPoseAndLengthHoldEachFootInWorldSpace()
        {
            root.transform.localScale = new Vector3(1.5f,2,1.2f);
            var hips = Joint("Hips",root.transform,0,1);
            var l = Joint("LeftUpperLeg",hips,-0.1f,0);
            var r = Joint("RightUpperLeg",hips,0.1f,0);
            var lf = Joint("LeftFoot",Joint("LeftLowerLeg",l,0,-0.5f,0.1f),0,-0.5f,-0.1f);
            var rf = Joint("RightFoot",Joint("RightLowerLeg",r,0,-0.5f),0,-0.45f);
            var left = lf.position;
            var right = rf.position;
            var result = Apply(@"[{'kind':'pose','bone':'LeftFoot','euler':[5,0,0],'mirror':true},
                {'kind':'legLength','factor':1.25}]");
            Assert.Less(Vector3.Distance(left,lf.position),1e-5f);
            Assert.Less(Vector3.Distance(right,rf.position),1e-5f);
            Assert.AreEqual(1.24375f,hips.localPosition.y,1e-5f);
            Assert.Less((float)result[1]["footDrift"],1e-5f);
            Assert.AreEqual(1.125f,(float)result[1]["after"][3],1e-5f);
            Assert.AreEqual(5,Quaternion.Angle(rf.localRotation,Quaternion.identity),0.001f);
        }

        [Test]
        public void MirrorsAnIncrementAcrossDifferentLocalBindAxes()
        {
            var a = Joint("LeftHand",root.transform,-1,0);
            var b = Joint("RightHand",root.transform,1,0);
            var originalA = a.localRotation = Quaternion.Euler(0,90,0);
            var originalB = b.localRotation = Quaternion.Euler(0,0,70);
            var result = Apply("[{'kind':'pose','bone':'LeftHand','euler':[20,0,0],'mirror':true}]");
            Assert.AreEqual(2,result[0]["rotations"].Count());
            Assert.Less(Quaternion.Angle(originalA*Quaternion.Euler(20,0,0),a.localRotation),0.05f);
            Assert.Less(Quaternion.Angle(Quaternion.Euler(0,0,20)*originalB,b.localRotation),0.05f);
        }

        private void CheckDirection(Transform start, Transform end, Vector3 target)
        {
            var actual = Quaternion.Inverse(root.transform.rotation) * (end.position-start.position).normalized;
            Assert.Less((actual-target.normalized).magnitude,1e-4f);
        }

        [Test]
        public void AimsMirroredArmsFromDifferentBindAxesAndPreservesRollAndUndo()
        {
            root.transform.localScale = Vector3.one * 1.5f;
            var left = Joint("LeftUpperArm",root.transform,-0.2f,1);
            var right = Joint("RightUpperArm",root.transform,0.2f,1);
            var originalLeft = left.localRotation = Quaternion.Euler(35,0,0);
            var originalRight = right.localRotation = Quaternion.Euler(0,0,90);
            var helper = Joint("Twist",left,-0.1f,0);
            var elbow = Joint("LeftLowerArm",helper,-0.2f,0);
            var peer = Joint("RightLowerArm",right,0,-0.3f,0.04f);
            var result = Apply("[{'kind':'aim','bone':'LeftUpperArm','direction':[-0.45,-0.89,0],'mirror':true}]");
            var target = new Vector3(-0.45f,-0.89f,0).normalized;
            CheckDirection(left,elbow,target);
            CheckDirection(right,peer,new Vector3(-target.x,target.y,0));
            Assert.AreEqual(2,result[0]["rotations"].Count());
            Assert.AreEqual(-target.x,(float)result[0]["rotations"][1]["afterDirection"][0],1e-4f);
            Assert.Less(Quaternion.Angle(Quaternion.FromToRotation(Vector3.left,target)*originalLeft,left.localRotation),0.05f);
            Assert.AreEqual(0.45f,Vector3.Distance(left.position,elbow.position),1e-5f);
            Assert.AreEqual(Quaternion.identity,helper.localRotation);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.Less(Quaternion.Angle(originalLeft,left.localRotation),0.05f);
            Assert.Less(Quaternion.Angle(originalRight,right.localRotation),0.05f);
        }

        [TestCase("Arm","Hand")]
        [TestCase("Leg","Foot")]
        public void AimsBothSegmentsInOneBatchInCharacterSpace(string limb,string tip)
        {
            Transform[] Chain(string side,float sign)
            {
                var upper = Joint(side+"Upper"+limb,root.transform,sign*0.2f,1);
                var lower = Joint(side+"Lower"+limb,upper,sign*0.25f,-0.2f);
                var end = Joint(side+tip,lower,0,-0.3f,0.1f);
                return new[]{upper,lower,end};
            }
            var left = Chain("Left",-1);
            var right = Chain("Right",1);
            Apply("[{'kind':'aim','bone':'RightUpper"+limb+"','direction':[45,-89,0],'mirror':true},"+
                "{'kind':'aim','bone':'RightLower"+limb+"','direction':[1,-9,2],'mirror':true}]");
            var read=UnityCharacterRig.Analyze(root)["directions"];
            var values=read["LeftUpper"+limb].ToObject<float[]>();
            Assert.Less(Vector3.Distance(new Vector3(values[0],values[1],values[2]),
                new Vector3(-45,-89,0).normalized),1e-5f);
            CheckDirection(left[0],left[1],new Vector3(-45,-89,0));
            CheckDirection(left[1],left[2],new Vector3(-1,-9,2));
            CheckDirection(right[0],right[1],new Vector3(45,-89,0));
            CheckDirection(right[1],right[2],new Vector3(1,-9,2));
        }

        [TestCase("{'kind':'aim','bone':'LeftUpperArm','direction':[0,0,0]}")]
        [TestCase("{'kind':'aim','bone':'LeftUpperArm','direction':[0,NaN,0]}")]
        [TestCase("{'kind':'aim','bone':'LeftUpperArm','direction':[0,-1]}")]
        [TestCase("{'kind':'aim','bone':'LeftUpperArm','direction':[1,0,0]}")]
        [TestCase("{'kind':'aim','bone':'LeftUpperArm','direction':[0,-1,0],'mirror':true}")]
        [TestCase("{'kind':'aim','bone':'LeftHand','direction':[0,-1,0]}")]
        public void RejectsInvalidAimBeforeWritingUnrelatedPose(string invalid)
        {
            var head = Joint("Head",root.transform,0,1);
            var upper = Joint("LeftUpperArm",root.transform,-0.2f,1);
            var lower = Joint("LeftLowerArm",upper,-0.3f,0);
            Joint("LeftHand",lower,-0.3f,0);
            Assert.Throws<ArgumentException>(() =>
                Apply("[{'kind':'pose','bone':'Head','euler':[0,20,0]},"+invalid+"]"));
            Assert.AreEqual(Quaternion.identity,head.localRotation);
            Assert.AreEqual(Quaternion.identity,upper.localRotation);
        }

        [Test]
        public void RejectsDegenerateDetachedAndNonuniformChains()
        {
            var upper = Joint("LeftUpperArm",root.transform,-0.2f,1);
            var lower = Joint("LeftLowerArm",upper,0,0);
            const string aim = "[{'kind':'aim','bone':'LeftUpperArm','direction':[0,-1,0]}]";
            Assert.Throws<ArgumentException>(() => Apply(aim));
            lower.localPosition = Vector3.left;
            root.transform.localScale = new Vector3(1,2,1);
            Assert.Throws<ArgumentException>(() => Apply(aim));
            root.transform.localScale = Vector3.one;
            lower.SetParent(root.transform);
            Assert.Throws<ArgumentException>(() => Apply(aim));
            Assert.AreEqual(Quaternion.identity,upper.localRotation);
        }

        [Test]
        public void RejectsDuplicateConflictingAndPredictedHalfTurnAimsBeforeWriting()
        {
            var upper = Joint("LeftUpperArm",root.transform,-0.2f,1);
            var lower = Joint("LeftLowerArm",upper,-0.3f,0);
            Joint("LeftHand",lower,-0.3f,0);
            const string first = "{'kind':'aim','bone':'LeftUpperArm','direction':[0,-1,0]}";
            const string second = "{'kind':'aim','bone':'LeftLowerArm','direction':[0,1,0]}";
            const string pose = "{'kind':'pose','bone':'LeftLowerArm','euler':[10,0,0]}";
            void Reject(string a,string b) => Assert.Throws<ArgumentException>(() => Apply("["+a+","+b+"]"));
            Reject(first,first);
            Reject(first,pose);
            Reject(pose,first);
            Reject(second,first);
            Reject(first,second); // After the first swing the forearm points down, making the second turn ambiguous.
            Assert.AreEqual(Quaternion.identity,upper.localRotation);
            Assert.AreEqual(Quaternion.identity,lower.localRotation);
        }

        [Test]
        public void ExpressionNeedsAUniqueSkinAndNeverMutatesTheSharedMesh()
        {
            mesh = new Mesh { vertices = new[] { Vector3.zero,Vector3.right,Vector3.up }, triangles = new[] { 0,1,2 } };
            mesh.AddBlendShapeFrame("Smile",100,new[] { Vector3.up,Vector3.zero,Vector3.zero },null,null);
            mesh.AddBlendShapeFrame("Blink",1,new[] { Vector3.zero,Vector3.down,Vector3.zero },null,null);
            var head = Joint("Head",root.transform,0,1);
            var face = Joint("Face",head,0,0).gameObject.AddComponent<SkinnedMeshRenderer>();
            var other = Joint("Other",root.transform,1,0).gameObject.AddComponent<SkinnedMeshRenderer>();
            face.sharedMesh = other.sharedMesh = mesh;
            Assert.Throws<ArgumentException>(() => Apply("[{'kind':'blendShape','name':'Smile','weight':77}]"));
            Assert.Throws<ArgumentException>(() => Apply("[{'kind':'blendShape','name':'Blink','weight':77,'renderer':'Face'}]"));
            var result = Apply(@"[{'kind':'pose','bone':'Head','euler':[0,10,0]},
                {'kind':'blendShape','name':'Smile','renderer':'Head/Face','weight':77}]");
            Assert.AreEqual(77,(float)result[1]["after"]);
            Assert.AreEqual(77,face.GetBlendShapeWeight(0));
            Assert.AreEqual(0,other.GetBlendShapeWeight(0));
            Assert.AreSame(mesh,face.sharedMesh);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreEqual(0,face.GetBlendShapeWeight(0));
            Assert.AreEqual(Quaternion.identity,head.localRotation);
        }

        [Test]
        public void ADetachedHandCannotBeEditedAsPartOfAnArm()
        {
            foreach (var side in new[] { "Left","Right" })
            {
                var upper = Joint(side+"UpperArm",root.transform,1,0);
                var lower = Joint(side+"LowerArm",upper,1,0);
                Joint(side+"Hand",side == "Left" ? lower : root.transform,1,0);
            }
            Assert.Throws<ArgumentException>(() => Apply("[{'kind':'armLength','factor':1.1}]"));
        }

        [TestCase("{'kind':'armLength','factor':2.001}")]
        [TestCase("{'kind':'torsoLength','factor':'1'}")]
        [TestCase("{'kind':'legLength','factor':NaN}")]
        [TestCase("{'kind':'pose','bone':'0','euler':[1,2,3]}")]
        [TestCase("{'kind':'pose','bone':'Hips','euler':[1,2,3],'mirror':true}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[1,2,3],'mirror':true}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[1,2,3],'mirror':1}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[181,2,3]}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[1,2,3,4]}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[1,2,3],'extra':false}")]
        [TestCase("{'kind':'blendShape','name':'Smile','weight':101}")]
        public void RejectsBadRequestsBeforeWritingEarlierEdits(string invalid)
        {
            var hips = Joint("Hips",root.transform,0,1);
            Joint("LeftHand",hips,1,0);
            Assert.Throws<ArgumentException>(() =>
                Apply("[{'kind':'pose','bone':'Hips','euler':[0,20,0]}," + invalid + "]"));
            Assert.AreEqual(Quaternion.identity,hips.localRotation);
        }

        [Test]
        public void LimitsRejectRepeatedTargetsAndExcessiveBatches()
        {
            Joint("Head",root.transform,0,1);
            var pose = JObject.Parse("{'kind':'pose','bone':'Head','euler':[0,10,0]}");
            Assert.Throws<ArgumentException>(() => UnityCharacterEdits.Apply(root,new JArray()));
            Assert.Throws<ArgumentException>(() => UnityCharacterEdits.Apply(root,new JArray(pose,pose)));
            var tooMany = new JArray(Enumerable.Repeat(pose,33));
            StringAssert.Contains("limit",Assert.Throws<ArgumentException>(() => UnityCharacterEdits.Apply(root,tooMany)).Message);
        }
    }
}
