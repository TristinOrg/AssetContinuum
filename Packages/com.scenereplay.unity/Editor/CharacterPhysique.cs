using System;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>
    /// Local girth and shoulder controls for the +Z facing 1760 mm reference T-pose.
    /// Zero preserves the authored surface. Positive values increase the corresponding dimension.
    /// </summary>
    [Serializable]
    public sealed class CharacterPhysique
    {
        [Range(-1, 1)] public float shoulderWidth;
        [Range(-1, 1)] public float chestWidth;
        [Range(-1, 1)] public float chestDepth;
        [Range(-1, 1)] public float waistWidth;
        [Range(-1, 1)] public float waistDepth;
        [Range(-1, 1)] public float hipWidth;
        [Range(-1, 1)] public float hipDepth;
        [Range(-1, 1)] public float upperArm;
        [Range(-1, 1)] public float forearm;
        [Range(-1, 1)] public float thigh;
        [Range(-1, 1)] public float calf;

        /// <summary>Validate once before shaping a batch. Serialized clients can bypass Inspector ranges.</summary>
        public void Validate()
        {
            void Check(float value, string field)
            {
                if (!(value >= -1f && value <= 1f))
                    throw new ArgumentOutOfRangeException(field, value, "Expected a finite value from -1 to 1.");
            }
            Check(shoulderWidth, nameof(shoulderWidth));
            Check(chestWidth, nameof(chestWidth));
            Check(chestDepth, nameof(chestDepth));
            Check(waistWidth, nameof(waistWidth));
            Check(waistDepth, nameof(waistDepth));
            Check(hipWidth, nameof(hipWidth));
            Check(hipDepth, nameof(hipDepth));
            Check(upperArm, nameof(upperArm));
            Check(forearm, nameof(forearm));
            Check(thigh, nameof(thigh));
            Check(calf, nameof(calf));
        }

        static float Ramp(float from, float to, float value)
            => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(from, to, value));

        // Smooth falloff at both ends and at the anatomical landmark.
        static float Band(float start, float peak, float end, float value)
            => value < peak ? Ramp(start, peak, value) : 1 - Ramp(peak, end, value);

        /// <summary>
        /// Shape each original vertex once before applying global height and build.
        /// Use the same map on clothing and its trims so shared stitch positions remain coincident.
        /// Skeleton lengths and contact points remain fixed.
        /// </summary>
        public Vector3 Shape(Vector3 point)
        {
            float x = Mathf.Abs(point.x), y = point.y;
            if (y <= 130 || y >= 1500 || x >= 708) return point;

            float side = Mathf.Sign(point.x);
            var result = point;
            if (y < 910 && x < 300)
            {
                // Leg sections expand around the hip-knee-ankle chain. Fade the inward shift
                // near the sagittal plane to preserve the order of closely spaced vertices.
                float leg = calf * Band(130, 330, 506, y) + thigh * Band(506, 705, 910, y);
                float radius = .14f * leg * (1 - Ramp(190, 300, x));
                float axisX = y < 506 ? Mathf.Lerp(102, 100, Mathf.InverseLerp(98, 506, y))
                                      : Mathf.Lerp(100, 85, Mathf.InverseLerp(506, 910, y));
                float axisZ = y < 506 ? Mathf.Lerp(-4, 21, Mathf.InverseLerp(98, 506, y))
                                      : Mathf.Lerp(21, 0, Mathf.InverseLerp(506, 910, y));
                result.x += side * (x - axisX) * radius * Ramp(0, 44, x);
                result.z += (point.z - axisZ) * radius;
            }
            if (y > 770 && x < 330)
            {
                float torso = 1 - Ramp(170, 330, x);
                float hips = Band(770, 936, 1130, y);
                float waist = Band(936, 1130, 1300, y);
                float chest = Band(1130, 1300, 1445, y);
                result.x += point.x * torso * .115f * (hips * hipWidth + waist * waistWidth + chest * chestWidth);
                result.z += point.z * torso * .14f * (hips * hipDepth + waist * waistDepth + chest * chestDepth);
            }
            if (y > 1220)
            {
                float shoulder = Ramp(65, 190, x) * (1 - Ramp(225, 445, x));
                result.x += side * 19 * shoulderWidth * shoulder * Band(1260, 1406, 1500, y);

                float arm = upperArm * Band(190, 345, 489, x) + forearm * Band(489, 585, 708, x);
                float radius = .16f * arm * Ramp(1220, 1320, y) * (1 - Ramp(1460, 1500, y));
                result.y += (y - 1406) * radius;
                result.z += (point.z + 12 * Band(189, 489, 724, x)) * radius;
            }
            return result;
        }
    }
}
