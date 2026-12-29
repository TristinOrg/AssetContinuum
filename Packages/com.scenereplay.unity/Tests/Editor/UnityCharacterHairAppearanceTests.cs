using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityCharacterHairAppearanceTests
    {
        private const int Size=128;
        private readonly JArray views=new("front","yaw90");
        private Color32[] full,clear;
        private Vector2[,] left,right;
        private static readonly Color32 Ink=new(35,27,25,255);

        [SetUp]
        public void SetUp()
        {
            clear=Enumerable.Repeat(new Color32(210,205,200,255),Size*Size*6).ToArray();
            full=(Color32[])clear.Clone();
            // Side projections nearly superimpose the eyes. Both panes must use front spacing.
            left=new[,] { {new Vector2(84,64),new Vector2(64,64)}, {new Vector2(84,64),new Vector2(64,64)} };
            right=new[,] { {new Vector2(44,64),new Vector2(64,64)}, {new Vector2(44,64),new Vector2(64,64)} };
        }

        private void Fill(int row,int pane,int x,int y,int width,int height,Color32 ink)
        {
            for (int j=y;j<y+height;j++)
            for (int i=x;i<x+width;i++) full[((2-row)*Size+j)*Size*2+pane*Size+i]=ink;
        }

        private JObject Read(bool selected=true)=>UnityCharacterHairAppearance.Measure(
            full,Size,views,left,right,selected ? clear : null);

        [Test]
        public void ReportsOpposingProfilesAndFragmentsWithoutACombinedBeautyScore()
        {
            for (int pane=0;pane<2;pane++) Fill(0,pane,40,72,48,40,Ink);
            Fill(1,0,36,72,56,46,Ink);
            Fill(1,1,40,72,48,34,Ink);
            Fill(1,1,42,72,2,8,clear[0]);
            Fill(1,1,24,80,1,1,Ink);
            var original=(Color32[])full.Clone();
            var report=Read();
            Assert.IsTrue((bool)report["available"]);
            Assert.AreEqual("selectedHairRgbDifference",(string)report["signal"]);
            var front=report["views"][0];
            var side=report["views"][1];
            Assert.AreEqual("higher",(string)front["heightTrend"]);
            Assert.AreEqual("wider",(string)front["widthTrend"]);
            Assert.AreEqual("lower",(string)side["heightTrend"]);
            Assert.AreEqual("stable",(string)side["widthTrend"]);
            Assert.Greater((float)side["delta"]["splitRowFraction"],0);
            Assert.Greater((float)side["delta"]["shortRunFraction"],0);
            Assert.AreEqual(1,(int)side["delta"]["tinyIslands"]);
            Assert.AreEqual(1.2f,(float)side["baseline"]["width"],1e-5f);
            CollectionAssert.AreEqual(original,full);
        }

        [Test]
        public void RenderedColourAloneDoesNotCreateAGeometricChange()
        {
            Fill(0,0,40,72,48,40,Ink);
            Fill(1,0,40,72,48,40,new Color32(116,95,80,255));
            var report=Read();
            Assert.AreEqual(0,(float)report["views"][0]["delta"]["area"]);
            Assert.AreEqual("stable",(string)report["views"][0]["widthTrend"]);
            Assert.AreEqual("insufficientHairSignal",(string)report["views"][1]["baseline"]["reason"]);
            Assert.IsNull(report["views"][1]["delta"]);
            Assert.AreEqual("headEnvelope",(string)Read(false)["signal"]);
        }

        [Test]
        public void DoesNotCompareClippedOrUncalibratedPanes()
        {
            Fill(0,0,40,72,48,40,Ink);
            Fill(1,0,40,72,48,56,Ink);
            left[1,1]=Vector2.zero;
            var report=Read();
            Assert.IsFalse((bool)report["available"]);
            Assert.AreEqual("clippedCrown",(string)report["views"][0]["candidate"]["reason"]);
            Assert.AreEqual("missingOrClippedEyes",(string)report["views"][1]["candidate"]["reason"]);
            Assert.IsNull(report["views"][0]["heightTrend"]);
            Assert.IsNull(report["views"][1]["delta"]);
            Assert.Throws<ArgumentException>(()=>UnityCharacterHairAppearance.Measure(full,Size,views,left,right,new Color32[10]));
        }
    }
}
