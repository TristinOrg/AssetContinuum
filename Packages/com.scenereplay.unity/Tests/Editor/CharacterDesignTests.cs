using System;
using NUnit.Framework;
using Newtonsoft.Json;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public class CharacterDesignTests
    {
        [Test]
        public void PatchPreservesOtherRegionsAndRoundTrips()
        {
            var a = new CharacterDesign { fringe = .7f };
            a.body.calf = -.4f;
            var b = a.With(@"{""face"":{""eyeSpacing"":0.25}}");
            Assert.AreEqual(0,a.face.eyeSpacing);
            Assert.AreEqual(.25f,b.face.eyeSpacing);
            Assert.AreNotSame(a.body,b.body);
            Assert.AreEqual(a.body.calf,b.body.calf);
            Assert.AreEqual(a.fringe,b.fringe);
            Assert.AreEqual(b.Export(),new CharacterDesign().With(b.Export()).Export());
            Assert.Throws<ArgumentException>(()=>a.With(@"{""face"":{""eyeSpan"":0}}"));
            Assert.Throws<ArgumentException>(()=>a.With(@"{""fringe"":1.2}"));
            Assert.Throws<ArgumentException>(()=>a.With(@"{""fringe"":""1""}"));
            Assert.Throws<JsonReaderException>(()=>a.With(@"{""fringe"":1,""fringe"":0}"));
        }

        [Test]
        public void MarksFitVisibleFeaturesRegardlessOfScaleAndPosition()
        {
            var points = new Vector2[] { new(-72,10),new(72,10),new(-32,0),new(32,0),new(-49,-2),
                new(0,29),new(-24,54),new(24,54),new(0,88) };
            var design = new CharacterDesign();
            design.face.eyeDepth = .4f;
            for (int i=0;i<points.Length;i++) points[i] = points[i]*2+new Vector2(500,200);
            var fit = design.FitFace(points);
            Assert.AreEqual(32,fit.face.EyeX);
            Assert.AreEqual(34,fit.face.EyeSpan);
            Assert.AreEqual(24,fit.face.LipX);
            Assert.AreEqual(.4f,fit.face.eyeDepth);
            points[3] = points[2];
            Assert.Throws<ArgumentException>(()=>design.FitFace(points));
        }

        [Test]
        public void FitReturnsAnIndependentBoundedCandidate()
        {
            var design = new CharacterDesign();
            float[] Measure(CharacterPhysique b) => new[] {.23f + b.shoulderWidth*.02f,.2f,.18f,.19f};
            var fit = design.FitBody(new[]{.245f,.2f,.18f,.19f},Measure,out float before,out float after);
            Assert.Less(after,before);
            Assert.AreEqual(0,design.body.shoulderWidth);
            Assert.AreEqual(.75f,fit.body.shoulderWidth);
            Assert.Throws<ArgumentException>(()=>design.FitBody(new[]{.23f,.2f,.18f,float.NaN},Measure,out _,out _));
            Assert.Throws<ArgumentException>(()=>design.FitBody(Measure(design.body),b=>new float[0],out _,out _));
        }
    }
}
