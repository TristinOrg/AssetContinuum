using System;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterPhysiqueTests
    {
        static CharacterPhysique Extreme(float value) => new CharacterPhysique
        {
            shoulderWidth = value, chestWidth = value, chestDepth = value,
            waistWidth = value, waistDepth = value, hipWidth = value, hipDepth = value,
            upperArm = value, forearm = value, thigh = value, calf = value
        };

        [Test]
        public void NeutralIsIdentityAndExtremesLeaveContactsAndHeadAlone()
        {
            var neutral = new CharacterPhysique();
            var anchors = new[]
            {
                new Vector3(102, 0, 208), new Vector3(-102, 98, -4), new Vector3(724, 1406, 0),
                new Vector3(-807, 1408, 17), new Vector3(65, 1524, 75), new Vector3(0, 1760, 0)
            };
            foreach (var sign in new[] { -1f, 1f })
            {
                var shape = Extreme(sign);
                shape.Validate();
                foreach (var point in anchors) Assert.AreEqual(point, shape.Shape(point));
                for (int y = 0; y <= 1760; y += 8)
                {
                    var p = new Vector3(159, y, 81);
                    Assert.AreEqual(p, neutral.Shape(p));
                    Vector3 Reflect(Vector3 v) => new Vector3(-v.x, v.y, v.z);
                    Assert.AreEqual(Reflect(shape.Shape(p)), shape.Shape(Reflect(p)));
                }
            }
        }

        [TestCase("shoulderWidth", 190, 1406, 0)]
        [TestCase("chestWidth", 152, 1300, 0)]
        [TestCase("chestDepth", 152, 1300, 2)]
        [TestCase("waistWidth", 150, 1130, 0)]
        [TestCase("waistDepth", 150, 1130, 2)]
        [TestCase("hipWidth", 153, 936, 0)]
        [TestCase("hipDepth", 153, 936, 2)]
        [TestCase("upperArm", 350, 1438, 1)]
        [TestCase("forearm", 590, 1438, 1)]
        [TestCase("thigh", 150, 704, 0)]
        [TestCase("calf", 150, 330, 0)]
        public void ControlsRoundTripAndShapeTheSpecifiedAxis(string field, int x, int y, int axis)
        {
            var shape = new CharacterPhysique();
            var point = new Vector3(x, y, 90);
            var control = typeof(CharacterPhysique).GetField(field);
            control.SetValue(shape, 1f);
            var copy = JsonUtility.FromJson<CharacterPhysique>(JsonUtility.ToJson(shape));
            var result = copy.Shape(point);
            Assert.Greater(result[axis], point[axis] + 2f);
            if (field.EndsWith("Width")) Assert.AreEqual(point.z, result.z);
            if (field.EndsWith("Depth")) Assert.AreEqual(point.x, result.x);
            foreach (var invalid in new[] { float.NaN, float.PositiveInfinity, -1.01f, 1.01f })
            {
                control.SetValue(shape, invalid);
                Assert.AreEqual(field, Assert.Throws<ArgumentOutOfRangeException>(shape.Validate).ParamName);
            }
        }

        [Test]
        public void CombinedControlsPreserveCrossSectionOrderEvenNearInnerThighs()
        {
            foreach (var sign in new[] { -1f, 1f })
            {
                var shape = Extreme(sign);
                shape.chestWidth = shape.hipWidth = -sign;
                for (int y = 150; y < 1500; y += 25)
                {
                    float previous = shape.Shape(new Vector3(0, y, 0)).x;
                    Assert.AreEqual(0, previous);
                    for (int x = 5; x <= 750; x += 5)
                    {
                        float next = shape.Shape(new Vector3(x, y, 0)).x;
                        Assert.Greater(next, previous);
                        previous = next;
                    }
                }
            }
        }
    }
}
