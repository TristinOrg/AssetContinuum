using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Scan=SceneReplay.Unity.Editor.UnityCharacterBodyScan;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityCharacterBodyScanTests
    {
        private static void Surface(SkinnedSample sample,bool split=true)
        {
            var mesh=sample.Mesh;
            mesh.ClearBlendShapes();
            mesh.vertices=new[]{new Vector3(-1,0,0),new Vector3(1,0,0),Vector3.up,
                new Vector3(-.1f,.2f,0),new Vector3(.1f,.2f,0),new Vector3(0,.4f,0)};
            if (!split) return;
            mesh.subMeshCount=2;
            mesh.SetTriangles(new[]{0,1,2},0);
            mesh.SetTriangles(new[]{3,4,5},1);
        }

        private static Scan Capture(SkinnedSample sample,params float[] depth)
        {
            var scan=new Scan("step",depth.Length,30);
            for (int i=0;i<depth.Length;i++)
            {
                sample.Head.localPosition=new Vector3(0,.625f,depth[i]);
                scan.Sample(sample.Root,i);
            }
            return scan;
        }

        private static SkinnedMeshRenderer ExtraSkin(SkinnedSample sample)
        {
            var skin=new GameObject("Layer").AddComponent<SkinnedMeshRenderer>();
            skin.transform.SetParent(sample.Root.transform,false);
            skin.bones=sample.Skin.bones;
            skin.rootBone=sample.Skin.rootBone;
            skin.sharedMesh=sample.Mesh;
            return skin;
        }

        [Test]
        public void MatchedRegionPairsSeparateNewRemovedAndPersistentContactFrames()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            var a=Capture(sample,0,0,1);
            var b=Capture(sample,0,1,0);
            var result=Scan.Compare(a,b);
            Assert.IsTrue((bool)result["complete"]);
            Assert.IsFalse((bool)result["passed"]);
            Assert.AreEqual(1,(int)result["persistentPairFrames"]);
            Assert.AreEqual(1,(int)result["newPairFrames"]);
            Assert.AreEqual(1,(int)result["removedPairFrames"]);
            Assert.AreEqual(2,(int)result["candidate"]["contactFrames"]);
            var issue=result["issues"].Single(x=>(string)x["kind"]=="new");
            Assert.AreEqual(2,(int)issue["frame"]);
            Assert.AreEqual(0,(int)issue["first"]["slot"]);
            Assert.AreEqual(1,(int)issue["second"]["slot"]);
            Assert.IsTrue((bool)Scan.Compare(a,a)["passed"]);
            Assert.IsFalse((bool)Scan.Compare(a,a,true)["passed"]);
            Assert.IsTrue((bool)Scan.Compare(a,Capture(sample,1,1,1),true)["passed"]);
        }

        [Test]
        public void LaterRegressionsKeepTheCorrectSubmeshTriangleAndSourceAfterTheExampleCap()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            sample.Mesh.SetTriangles(new[]{3,3,3,3,4,5},1);
            var a=Capture(sample,Enumerable.Repeat(0f,10).Concat(new[]{1f,0f}).ToArray());
            var b=Capture(sample,Enumerable.Repeat(0f,10).Concat(new[]{0f,1f}).ToArray());
            var result=Scan.Compare(a,b);
            Assert.AreEqual(8,result["candidate"]["examples"].Count());
            Assert.AreEqual(0,(int)result["candidate"]["omittedTriangleWitnesses"]);
            foreach (string kind in new[]{"new","removed"})
            {
                var hit=result["issues"].Single(item=>(string)item["kind"]==kind);
                Assert.AreEqual(kind=="new" ? 10 : 11,(int)hit["frame"]);
                Assert.AreEqual(kind=="new" ? "candidate" : "baseline",(string)hit["triangleSource"]);
                CollectionAssert.AreEqual(new[]{0,1},hit["triangles"].ToObject<int[]>());
            }
        }

        [Test]
        public void MergedSurfaceChecksAdjacentJointsAndFindsDistantSelfContact()
        {
            using var sample=new SkinnedSample();
            Surface(sample,false);
            var adjacent=Capture(sample,0).Report();
            Assert.AreEqual(1,(int)adjacent["eligiblePairs"]);
            Assert.IsTrue((bool)adjacent["complete"]);
            Assert.AreEqual(1,(int)adjacent["ignoredNearTouches"]);
            Assert.AreEqual(0,(int)adjacent["contactFrames"]);
            var middle=new GameObject("Intermediate").transform;
            middle.SetParent(sample.Hips,false);
            var neck=new GameObject("Neck").transform;
            neck.SetParent(middle,false);
            sample.Head.SetParent(neck,false);
            var report=Capture(sample,1,0).Report();
            Assert.IsTrue((bool)report["complete"]);
            Assert.AreEqual(1,(int)report["selfPairs"]);
            Assert.AreEqual(1,(int)report["remoteSelfPairFrames"]);
            Assert.AreEqual(1,(int)report["firstContactFrame"]);
            var hit=report["examples"][0];
            Assert.AreEqual("Hips",(string)hit["first"]["bone"]);
            Assert.AreEqual("Hips/Intermediate/Neck/Head",(string)hit["second"]["bone"]);
            CollectionAssert.AreEqual(new[]{0,1},hit["triangles"].ToObject<int[]>());
        }

        [Test]
        public void ParentAndChildCrossingAwayFromASeamFailsAWholeBodyComparison()
        {
            using var sample=new SkinnedSample();
            Surface(sample,false);
            var a=Capture(sample,0,0);
            sample.Head.localRotation=Quaternion.Euler(0,40,0);
            var result=Scan.Compare(a,Capture(sample,1,0));
            Assert.IsTrue((bool)result["complete"]);
            Assert.IsFalse((bool)result["passed"]);
            Assert.AreEqual(1,(int)result["candidate"]["adjacentSelfPairs"]);
            Assert.AreEqual(1,(int)result["candidate"]["adjacentCrossingPairFrames"]);
            Assert.AreEqual(1,(int)result["candidate"]["nearSelfPairFrames"]);
            Assert.AreEqual(1,(int)result["issues"][0]["frame"]);
            Assert.IsTrue((bool)result["issues"][0]["adjacentJoint"]);
            Assert.IsTrue((bool)result["issues"][0]["crossing"]);
        }

        [Test]
        public void NearJointTouchIsExcludedButANewCrossingAtTheSameJointFails()
        {
            using var sample=new SkinnedSample();
            Surface(sample,false);
            var middle=new GameObject("Intermediate").transform;
            middle.SetParent(sample.Hips,false);
            sample.Head.SetParent(middle,false);
            var a=Capture(sample,0);
            sample.Head.localRotation=Quaternion.Euler(0,40,0);
            var result=Scan.Compare(a,Capture(sample,0));
            Assert.IsTrue((bool)result["complete"]);
            Assert.IsFalse((bool)result["passed"]);
            Assert.AreEqual(1,(int)result["baseline"]["ignoredNearTouches"]);
            Assert.AreEqual(0,(int)result["baseline"]["contactFrames"]);
            Assert.AreEqual(1,(int)result["candidate"]["nearSelfPairFrames"]);
            Assert.AreEqual(1,(int)result["newPairFrames"]);
        }

        [Test]
        public void SplitUvEdgeIsFilteredOnlyWhileItsPosedVerticesMeet()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            var vertices=sample.Mesh.vertices;
            vertices[3]=vertices[0];
            vertices[4]=vertices[1];
            vertices[5]=new Vector3(0,.6f,1);
            sample.Mesh.vertices=vertices;
            var result=Scan.Compare(Capture(sample,0),Capture(sample,-.2f));
            Assert.AreEqual(1,(int)result["baseline"]["ignoredSeamTouches"]);
            Assert.AreEqual(0,(int)result["baseline"]["contactFrames"]);
            Assert.AreEqual(1,(int)result["newPairFrames"]);
            Assert.IsTrue((bool)result["issues"][0]["crossing"]);
            Assert.IsFalse((bool)result["passed"]);
        }

        [Test]
        public void ExistingTouchCannotHideNewCrossingOfTheSameRegionPair()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            var a=Capture(sample,0);
            sample.Head.localRotation=Quaternion.Euler(0,40,0);
            var result=Scan.Compare(a,Capture(sample,0));
            Assert.IsTrue((bool)result["complete"]);
            Assert.IsFalse((bool)result["passed"]);
            Assert.AreEqual(0,(int)result["newPairFrames"]);
            Assert.AreEqual(1,(int)result["persistentPairFrames"]);
            Assert.AreEqual(1,(int)result["touchToCrossingPairFrames"]);
            Assert.AreEqual("touchToCrossing",(string)result["issues"][0]["kind"]);
        }

        [Test]
        public void MixedBoneTriangleStillChecksForCrossingsInAMergedSurface()
        {
            using var sample=new SkinnedSample();
            Surface(sample,false);
            var extra=new GameObject("Auxiliary").transform;
            extra.SetParent(sample.Root.transform,false);
            var weights=sample.Mesh.boneWeights;
            weights[3]=weights[0];
            weights[5]=new BoneWeight { boneIndex0=2,weight0=1 };
            sample.Mesh.bindposes=sample.Mesh.bindposes.Append(extra.worldToLocalMatrix).ToArray();
            sample.Skin.bones=sample.Skin.bones.Append(extra).ToArray();
            sample.Mesh.boneWeights=weights;
            extra.localPosition=Vector3.forward*.1f;
            var report=Capture(sample,-.1f).Report();
            Assert.IsTrue((bool)report["complete"]);
            Assert.AreEqual(1,(int)report["unassignedTriangles"]);
            Assert.AreEqual(1,(int)report["crossingPairFrames"]);
        }

        [Test]
        public void IgnoresSharedIndicesOnlyWithinTheSameRendererAndNotAcrossInstances()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            sample.Mesh.SetTriangles(new[]{0,2,3},1);
            Assert.AreEqual(0,(int)Capture(sample,0).Report()["contactFrames"]);
            var extra=ExtraSkin(sample);
            var scan=new Scan("touch",2,30);
            scan.Sample(sample.Root,0);
            extra.enabled=false;
            scan.Sample(sample.Root,1);
            var report=scan.Report();
            Assert.AreEqual(2,(int)report["renderers"]);
            Assert.AreEqual(1,(int)report["contactFrames"]);
            Assert.AreEqual(1,(int)report["firstUnverifiedFrame"]);
            Assert.IsFalse((bool)report["complete"]);
            Assert.IsFalse((bool)Scan.Compare(scan,scan)["passed"]);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RefitsSortedBvhLeavesAfterMotion(bool swap)
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            var mesh=sample.Mesh;
            var vertices=mesh.vertices;
            var weights=mesh.boneWeights;
            for (int i=3;i<6;i++) vertices[i]+=Vector3.forward;
            mesh.vertices=vertices.Concat(new[]{new Vector3(4,0,0),new Vector3(5,0,0),new Vector3(4,1,0)}).ToArray();
            mesh.boneWeights=weights.Concat(weights.Skip(3)).ToArray();
            // The remote triangle keeps the two region bounds overlapping even when none of
            // the nine foreground triangles intersects, so the tree is built before motion.
            mesh.SetTriangles(new[]{0,1,2},swap ? 1 : 0);
            mesh.SetTriangles(Enumerable.Range(0,9).SelectMany(i=>new[]{3,4,5})
                .Concat(new[]{6,7,8}).ToArray(),swap ? 0 : 1);
            var report=Capture(sample,0,-1,0).Report();
            Assert.IsTrue((bool)report["complete"]);
            Assert.AreEqual(1,(int)report["contactFrames"]);
            Assert.AreEqual(1,(int)report["firstContactFrame"]);
        }

        [Test]
        public void InsufficientBudgetNeverTreatsPartialResultsAsResolvedContacts()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            ExtraSkin(sample);
            var a=Capture(sample,0);
            var limited=new Scan("step",1,30,1);
            limited.Sample(sample.Root,0);
            var result=Scan.Compare(a,limited);
            Assert.IsTrue((bool)result["baseline"]["complete"]);
            Assert.IsFalse((bool)result["complete"]);
            Assert.IsFalse((bool)result["passed"]);
            Assert.AreEqual(0,(int)result["removedPairFrames"]);
            Assert.AreEqual(1,(int)result["candidate"]["unverifiedFrames"]);
            Assert.IsEmpty((JArray)result["candidate"]["examples"]);
            Assert.IsNotEmpty((string)result["candidate"]["reason"]);
        }

        [Test]
        public void ChangedRegionIdentityAndMissingFramesAreInconclusiveAndOutputIsBounded()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            var a=Capture(sample,new float[12]);
            var comparison=Scan.Compare(a,a);
            Assert.AreEqual(12,(int)comparison["persistentPairFrames"]);
            Assert.AreEqual(8,comparison["issues"].Count());
            Assert.AreEqual(4,(int)comparison["issuesOmitted"]);
            sample.Head.name="Replacement";
            var b=Capture(sample,new float[12]);
            var changed=Scan.Compare(a,b);
            Assert.IsFalse((bool)changed["complete"]);
            Assert.IsFalse((bool)changed["passed"]);
            Assert.AreEqual(2,(int)changed["unmatchedPairs"]);
            var skipped=new Scan("step",12,30);
            Assert.Throws<ArgumentException>(()=>skipped.Sample(sample.Root,1));
            Assert.IsFalse((bool)Scan.Compare(a,skipped)["passed"]);
            Assert.Throws<ArgumentException>(()=>Scan.Compare(a,new Scan("step",12,60)));
        }
    }
}
