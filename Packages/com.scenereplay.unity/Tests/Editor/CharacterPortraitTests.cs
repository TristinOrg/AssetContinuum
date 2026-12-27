using System;
using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public class CharacterPortraitTests
    {
        static CharacterPortrait Build(CharacterFace face,float blink=0,float smile=0,float open=0) =>
            new(face,0xe6b499,0x915541,0x503635,blink,smile,open);

        [TestCase(-1f)]
        [TestCase(0f)]
        [TestCase(1f)]
        public void ExpressionsKeepVertexCorrespondence(float value)
        {
            var face = new CharacterFace();
            foreach (var field in typeof(CharacterFace).GetFields()) field.SetValue(face,value);
            var neutral = Build(face);
            Assert.AreEqual(neutral.Points.Count,neutral.Colors.Count);
            Assert.Less(neutral.Points.Count,30000);
            Assert.True(neutral.Indices.All(i => i>=0 && i<neutral.Points.Count));
            Assert.True(neutral.Points.All(p => float.IsFinite(p.sqrMagnitude)));
            foreach (var pose in new[]{Build(face,1),Build(face,0,1),Build(face,0,0,1)})
            {
                Assert.True(pose.Indices.SequenceEqual(neutral.Indices));
                Assert.True(pose.Colors.SequenceEqual(neutral.Colors));
                float peak = pose.Points.Zip(neutral.Points, Vector3.Distance).Max();
                Assert.That(peak,Is.InRange(2f,15f));
            }
        }

        [Test]
        public void JawAndEyeChangesAffectDifferentRegions()
        {
            var a = Build(new CharacterFace());
            var b = Build(new CharacterFace { jawWidth=1 });
            var c = Build(new CharacterFace { eyeWidth=-1 });
            Assert.True(a.Points.Where((p,i)=>p.y<1570 && Vector3.Distance(p,b.Points[i])>1).Any());
            Assert.True(a.Points.Where((p,i)=>p.y<1570).SequenceEqual(c.Points.Where(p=>p.y<1570)));
            Assert.False(a.Points.SequenceEqual(c.Points));
        }

        [Test]
        public void InvalidMorphsAreNotSilentlyClamped()
        {
            Assert.Throws<ArgumentOutOfRangeException>(()=>Build(new CharacterFace { eyeSpacing=float.NaN }));
            Assert.Throws<ArgumentOutOfRangeException>(()=>Build(new CharacterFace { chinLength=-1.2f }));
            Assert.Throws<ArgumentOutOfRangeException>(()=>Build(new CharacterFace(),float.PositiveInfinity));
        }
    }
}
