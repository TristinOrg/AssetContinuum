using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityCharacterAppearanceTests
    {
        private const int Size=128;
        private readonly JArray views=new("front");
        private Vector2[,] left,right;
        private Color32[] pixels;
        private static readonly Color32 Skin=new(235,184,145,255);
        private static readonly Color32 Ink=new(32,26,25,255);

        [SetUp]
        public void SetUp()
        {
            left=new[,] { {new Vector2(84,70)}, {new Vector2(84,70)} };
            right=new[,] { {new Vector2(44,70)}, {new Vector2(44,70)} };
            pixels=Enumerable.Repeat(Skin,Size*Size*3).ToArray();
            for (int row=0;row<2;row++)
            {
                int top=((3-row)*Size-1)*Size;
                pixels[top]=pixels[top+Size-1]=Color.gray;
            }
        }

        private static void Mark(Color32[] sheet,int row,int x,int y,int height)
        {
            for (int i=-9;i<9;i++)
            for (int j=0;j<height;j++)
                sheet[((2-row)*Size+y+j)*Size+x+i]=Ink;
        }

        private JObject Read(Color32[] clear)=>UnityCharacterAppearance.Measure(pixels,Size,views,left,right,clear);

        [Test]
        public void SeparatesOneNarrowerEyeFromHairCrossingTheOther()
        {
            for (int row=0;row<2;row++)
            {
                Mark(pixels,row,84,66,row==0 ? 8 : 2);
                Mark(pixels,row,44,66,8);
                Mark(pixels,row,84,79+row*2,2);
                Mark(pixels,row,64,41,2+row*5);
            }
            var clear=(Color32[])pixels.Clone();
            Mark(pixels,1,44,64,13);
            var original=(Color32[])pixels.Clone();
            var result=Read(clear);
            Assert.IsTrue((bool)result["available"]);
            var cues=result["eyeCues"];
            Assert.AreEqual("narrower",(string)cues["leftEye"]["markHeight"]);
            Assert.AreEqual("stable",(string)cues["leftEye"]["hairSignal"]);
            Assert.AreEqual("stable",(string)cues["rightEye"]["markHeight"]);
            Assert.AreEqual("more",(string)cues["rightEye"]["hairSignal"]);
            Assert.AreEqual(0,(float)result["regions"]["rightEye"]["changedFraction"]);
            Assert.Greater((float)result["regions"]["leftBrow"]["centerYDelta"],0);
            Assert.Greater((float)result["regions"]["mouth"]["heightDelta"],0);
            CollectionAssert.AreEqual(original,pixels);
        }

        [Test]
        public void EqualAreaFringeShiftIsNotMistakenForAnUnchangedEye()
        {
            var clear=(Color32[])pixels.Clone();
            Mark(pixels,0,81,64,9);
            Mark(pixels,1,87,64,9);
            var report=Read(clear);
            var eye=report["regions"]["leftEye"];
            Assert.AreEqual(0f,(float)eye["hairSignalDelta"],.0001f);
            Assert.AreEqual("redistributed",(string)report["eyeCues"]["leftEye"]["hairSignal"]);
            var c=eye["comparison"];
            Assert.AreEqual("compositeOnly",(string)c["change"]);
            Assert.Greater((float)c["gainedHairFraction"],0);
            Assert.AreEqual((float)c["lostHairFraction"],(float)c["gainedHairFraction"],.0001f);
            Assert.AreEqual("belowThreshold",(string)report["eyeCues"]["rightEye"]["change"]);
        }

        [Test]
        public void HiddenAndVisibleChangesRemainSeparate()
        {
            var clear=(Color32[])pixels.Clone();
            Mark(clear,1,84,66,7);
            Mark(clear,1,44,66,7);
            Mark(pixels,1,44,66,7);
            var regions=Read(clear)["regions"];
            Assert.AreEqual("revealedOnly",(string)regions["leftEye"]["comparison"]["change"]);
            var visible=regions["rightEye"]["comparison"];
            Assert.AreEqual("bothPasses",(string)visible["change"]);
            Assert.Greater((float)visible["bothFraction"],0);
            Assert.AreEqual(0f,(float)visible["compositeOnlyFraction"]);
            Assert.IsNull(Read(null)["regions"]["leftEye"]["comparison"]);
        }

        [Test]
        public void ClippedMarksAndBlankRevealedFacesCannotClaimStability()
        {
            Mark(pixels,0,64,28,18);
            Mark(pixels,1,64,10,36);
            var mouth=Read(pixels)["regions"]["mouth"];
            Assert.AreEqual("clippedMarks",(string)mouth["baseline"]["reason"]);
            Assert.IsNull(mouth["heightDelta"]);
            var blank=(Color32[])pixels.Clone();
            Array.Clear(blank,Size*Size,Size*Size);
            var result=Read(blank);
            Assert.IsFalse((bool)result["available"]);
            Assert.AreEqual("missingRevealedFaceEvidence",(string)result["reason"]);
            Assert.IsNull(result["eyeCues"]["leftEye"]);
        }

        [Test]
        public void MatchedTranslationAndUnrelatedHeatMapDoNotCreateDifferences()
        {
            left[1,0]+=new Vector2(6,-4);
            right[1,0]+=new Vector2(6,-4);
            Mark(pixels,0,84,66,7);
            Mark(pixels,1,90,62,7);
            for (int i=0;i<Size*Size;i++) pixels[i]=Ink;
            var result=Read(pixels);
            Assert.AreEqual("stable",(string)result["eyeCues"]["leftEye"]["markHeight"]);
            Assert.AreEqual("unresolved",(string)result["eyeCues"]["rightEye"]["markHeight"]);
            Assert.IsTrue(result["regions"].Values().All(r=>(float)r["meanAbsoluteRgb"]==0));
        }

        [Test]
        public void NoEyeClaimsFromCompositeOrUnresolvedAnchors()
        {
            Mark(pixels,0,44,65,10);
            var composite=Read(null);
            Assert.Greater((float)composite["regions"]["rightEye"]["changedFraction"],0);
            Assert.IsNull(composite["eyeCues"]);
            Assert.IsNull(composite["regions"]["rightEye"]["heightDelta"]);
            left[0,0]=Vector2.zero;
            Assert.AreEqual("missingOrClippedEyes",(string)Read(pixels)["reason"]);
            left[0,0]=right[0,0]+Vector2.right*10;
            Assert.AreEqual("unresolvedEyeSpacing",(string)Read(pixels)["reason"]);
            left[0,0]=right[0,0]-Vector2.right*30;
            Assert.AreEqual("reversedEyeOrder",(string)Read(pixels)["reason"]);
        }

        [Test]
        public void ClippedMouthIsUnmeasuredAndMalformedPairsAreRejected()
        {
            left[1,0]=new Vector2(84,30);
            right[1,0]=new Vector2(44,30);
            var result=Read(pixels);
            Assert.AreEqual("clippedWindow",(string)result["regions"]["mouth"]["reason"]);
            Assert.IsNull(result["regions"]["mouth"]["heightDelta"]);
            Assert.Throws<ArgumentException>(()=>Read(new Color32[10]));
            left=new Vector2[1,2];
            Assert.Throws<ArgumentException>(()=>Read(pixels));
        }
    }
}
