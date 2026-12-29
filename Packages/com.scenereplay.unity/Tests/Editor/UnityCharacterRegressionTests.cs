using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Take=SceneReplay.Unity.Editor.UnityCharacterRegression;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityCharacterRegressionTests
    {
        // The two triangles move independently. The denser target has one extra positive-X sample.
        private static void Surface(SkinnedSample sample,bool dense=false)
        {
            var mesh=sample.Mesh;
            var weights=mesh.boneWeights;
            mesh.ClearBlendShapes();
            var vertices=new[] { new Vector3(-.2f,0,0),new Vector3(.2f,0,0),new Vector3(.12f,.3f,0),
                new Vector3(-1,-1,0),new Vector3(2,-1,0),new Vector3(-1,2,0) };
            mesh.vertices=dense ? vertices.Append(new Vector3(.04f,.25f,0)).ToArray() : vertices;
            mesh.boneWeights=dense ? weights.Append(weights[0]).ToArray() : weights;
            mesh.subMeshCount=2;
            mesh.SetTriangles(dense ? new[]{0,1,2,0,2,6} : new[]{0,1,2},0);
            mesh.SetTriangles(new[]{3,4,5},1);
        }

        private static Take Capture(SkinnedSample sample,float[] depths,bool coverage=true,int[] tips=null,
            string clip="turn",float rate=30,float? duration=null)
        {
            var take=new Take(clip,depths.Length,rate,duration);
            for (int i=0;i<depths.Length;i++)
            {
                sample.Head.localPosition=new Vector3(0,.625f,depths[i]);
                take.Sample(i,sample.Skin,0,sample.Skin,1,sample.Root.transform,tips,coverage,take.Seconds(i));
            }
            return take;
        }

        [Test]
        public void UnknownRunsAndUnsafePathsCannotChangeTheClock()
        {
            float delta=Time.captureDeltaTime;
            const string prefix="{'mode':'character','action':'regression',";
            Assert.Throws<ArgumentException>(()=>Editor.UnityModelAgent.Run(null,prefix+"'run':'stale','cancel':true}"));
            Assert.Throws<ArgumentException>(()=>Editor.UnityModelAgent.Run(null,prefix+"'wholeBody':true,'coverage':false}"));
            Assert.Throws<ArgumentException>(()=>Editor.UnityModelAgent.Run(null,prefix+"'wholeBody':'true'}"));
            Assert.Throws<ArgumentException>(()=>Editor.UnityModelAgent.Run(null,prefix+
                "'clips':[{}],'baseline':{'asset':'Assets/../x','target':'a','slot':0,'blocker':'b','blockerSlot':1}}"));
            Assert.AreEqual(delta,Time.captureDeltaTime);
        }

        [Test]
        public void PlaybackRequiresExplicitPlayModeAndPersistedSubjects()
        {
            using var sample=new SkinnedSample();
            float delta=Time.captureDeltaTime;
            Assert.Throws<ArgumentException>(()=>new Editor.UnityCharacterPlayback.Subject(sample.Root,".",0,".",1));
            Assert.Throws<InvalidOperationException>(()=>Editor.UnityCharacterPlayback.Start(null,null,null,null,null));
            Assert.AreEqual(delta,Time.captureDeltaTime);
        }

        [Test]
        public void EqualContactCountsStillExposeANewContactAtThePartialEndpoint()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            var a=Capture(sample,new[]{0f,0f,-1f},false,rate:2,duration:.8f);
            var b=Capture(sample,new[]{-1f,0f,0f},false,rate:2,duration:.8f);
            var report=Take.Compare(a,b);
            Assert.IsFalse((bool)report["passed"]);
            Assert.AreEqual(2,(int)report["baseline"]["contactFrames"]);
            Assert.AreEqual(2,(int)report["candidate"]["contactFrames"]);
            Assert.AreEqual(1,(int)report["newContactFrames"]);
            Assert.AreEqual(2,(int)report["issues"][0]["frame"]);
            Assert.AreEqual(.8f,(float)report["issues"][0]["seconds"]);
            Assert.AreEqual("newContact",(string)report["issues"][0]["kind"]);
            Assert.IsFalse((bool)report["tipsChecked"]);
            Assert.IsFalse((bool)report["coverageChecked"]);
            Assert.AreEqual(JTokenType.Null,report["candidate"]["tips"].Type);
            Assert.AreEqual(JTokenType.Null,report["candidate"]["negativeX"].Type);
            var same=Take.Compare(a,a);
            Assert.IsTrue((bool)same["passed"]);
            Assert.IsFalse((bool)same["contactFree"]);
            var strict=Take.Compare(a,a,requireClear:true);
            Assert.IsFalse((bool)strict["passed"]);
            Assert.AreEqual(0,(int)strict["newContactFrames"]);
            Assert.AreEqual("existingContact",(string)strict["issues"][0]["kind"]);
            Assert.AreEqual(2,strict["issues"].Count());
        }

        [Test]
        public void ComparesNormalizedPerSideCoverageAcrossVersionsAndDoesNotAverageAwayABadFrame()
        {
            using var sample=new SkinnedSample();
            using var dense=new SkinnedSample();
            Surface(sample);
            Surface(dense,true);
            var a=Capture(sample,new[]{1f,-1f},tips:new[]{3});
            var b=Capture(dense,new[]{1f,-1f},tips:new[]{4,5});
            var same=Take.Compare(a,b,0,10);
            Assert.IsTrue((bool)same["passed"]);
            Assert.AreEqual(4,(int)same["baseline"]["positiveX"]["samples"]);
            Assert.AreEqual(6,(int)same["candidate"]["positiveX"]["samples"]);
            Assert.AreEqual(2,(int)same["candidate"]["negativeX"]["samples"]);
            Assert.AreEqual(.5,(double)same["candidate"]["positiveX"]["ratio"]);
            var shifted=Capture(dense,new[]{-1f,1f},tips:new[]{4,5});
            var result=Take.Compare(a,shifted,.99f,10);
            Assert.IsFalse((bool)result["passed"]);
            Assert.AreEqual(1,(int)result["coverageRegressionFrames"]);
            Assert.AreEqual(1,(int)result["candidate"]["negativeX"]["peakFrame"]);
            CollectionAssert.AreEquivalent(new[]{"negativeX","positiveX"},
                result["issues"].Select(x=>(string)x["side"]));
            Assert.IsTrue((bool)Take.Compare(a,shifted,1,10)["passed"]);
        }

        [Test]
        public void MeasuresTipDeformationAfterRemovingRigidHeadMotion()
        {
            using var sample=new SkinnedSample();
            sample.Mesh.subMeshCount=2;
            sample.Mesh.SetTriangles(new[]{0,1,2},0);
            sample.Mesh.SetTriangles(new[]{3,4,5},1);
            Take Run(float weight)
            {
                var take=new Take("nod",3,30);
                for (int i=0;i<3;i++)
                {
                    sample.Head.localRotation=Quaternion.Euler(8*i,15*i,0);
                    sample.Head.localPosition=new Vector3(.1f*i,.625f,.15f*i);
                    sample.Skin.SetBlendShapeWeight(0,i==0 ? 0 : weight);
                    take.Sample(i,sample.Skin,0,sample.Skin,1,sample.Head,new[]{5,3},false);
                }
                return take;
            }
            var a=Run(0);
            var b=Run(100);
            var result=Take.Compare(a,b,maxTipStep:.01f);
            Assert.IsTrue((bool)result["tipsChecked"]);
            Assert.AreEqual(0,(float)result["baseline"]["tips"]["peakDisplacement"],.00001f);
            Assert.AreEqual(.02f,(float)result["candidate"]["tips"]["peakDisplacement"],.00001f);
            Assert.AreEqual(.02f,(float)result["candidate"]["tips"]["peakStep"],.00001f);
            Assert.AreEqual(1,(int)result["tipJumpFrames"]);
            Assert.AreEqual(1,(int)result["issues"][0]["frame"]);
            Assert.AreEqual(3,(int)result["issues"][0]["vertex"]);
            Assert.IsTrue((bool)Take.Compare(a,b,maxTipStep:.021f)["passed"]);
        }

        [Test]
        public void BoundsEvidenceWithoutDroppingLateFailureKindsOrTheirCounts()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            var a=Capture(sample,Enumerable.Repeat(-1f,20).ToArray(),tips:new[]{3});
            var b=Capture(sample,new float[19].Append(1f).ToArray(),tips:new[]{3});
            var result=Take.Compare(a,b);
            Assert.AreEqual(19,(int)result["newContactFrames"]);
            Assert.AreEqual(11,(int)result["issuesOmitted"]);
            Assert.AreEqual(11,result["issues"].Count());
            Assert.AreEqual("tipJump",(string)result["issues"].Last["kind"]);
            Assert.AreEqual(19,(int)result["issues"].Last["frame"]);
        }

        [Test]
        public void RefusesMismatchedTakesAndInvalidLimits()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            var depth=new[]{0f,0f};
            var take=Capture(sample,depth);
            Assert.Throws<ArgumentException>(()=>Take.Compare(take,Capture(sample,depth,clip:"jump")));
            Assert.Throws<ArgumentException>(()=>Take.Compare(take,Capture(sample,depth,rate:60)));
            Assert.Throws<ArgumentException>(()=>Take.Compare(take,Capture(sample,depth,duration:.03f)));
            Assert.Throws<ArgumentException>(()=>Take.Compare(take,Capture(sample,depth,false)));
            Assert.Throws<ArgumentException>(()=>Take.Compare(take,Capture(sample,depth,tips:new[]{3})));
            Assert.Throws<ArgumentException>(()=>Take.Compare(take,take,float.NaN));
            Assert.Throws<ArgumentException>(()=>Take.Compare(take,take,maxTipStep:-1));
            Assert.Throws<ArgumentException>(()=>new Take("turn",2,30,.4f));
            Assert.Throws<ArgumentException>(()=>new Take("turn",2,float.NaN));
            Assert.Throws<ArgumentException>(()=>new Take("turn",int.MaxValue,30));
        }

        [Test]
        public void RejectsSkippedOrReorderedFramesAndChangesToTheSampledSurface()
        {
            using var sample=new SkinnedSample();
            Surface(sample);
            var take=new Take("turn",2,30);
            void Sample(int i,int[] tips,float? time=null)=>take.Sample(i,sample.Skin,0,sample.Skin,1,
                sample.Root.transform,tips,seconds:time);
            var ids=new[]{3,4};
            Assert.Throws<ArgumentException>(()=>Sample(1,ids));
            Assert.Throws<ArgumentException>(()=>Sample(0,ids,float.NaN));
            Assert.Throws<ArgumentException>(()=>Sample(0,ids,.001f));
            Assert.Throws<ArgumentException>(()=>Sample(0,new[]{2}));
            Assert.Throws<ArgumentException>(()=>Sample(0,new[]{4,4}));
            Assert.Throws<ArgumentException>(()=>Sample(0,Array.Empty<int>()));
            Sample(0,ids);
            Assert.Throws<ArgumentException>(()=>Take.Compare(take,take));
            Assert.Throws<ArgumentException>(()=>Sample(0,ids));
            Assert.Throws<ArgumentException>(()=>take.Sample(1,sample.Skin,1,sample.Skin,0,sample.Root.transform,ids));
            ids[1]=5;
            Assert.Throws<ArgumentException>(()=>Sample(1,ids));
            Assert.Throws<ArgumentException>(()=>Sample(1,null));
            Sample(1,new[]{3,4});
            Assert.IsTrue((bool)Take.Compare(take,take)["passed"]);
        }
    }
}
