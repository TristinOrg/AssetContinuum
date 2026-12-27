using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Shared slider and AI interchange format. Geometry is evaluated by the host's wardrobe.</summary>
    [Serializable]
    public class CharacterDesign
    {
        public CharacterFace face = new();
        public CharacterPhysique body = new();
        [Range(-1,1)] public float headScale;
        [Range(-1,1)] public float fringe;
        [Range(-1,1)] public float hairVolume;

        public static CharacterDesign Preset(string name) => name switch
        {
            "uniform" => new CharacterDesign
            {
                face = new CharacterFace
                {
                    jawWidth=-.23f, cheekWidth=-.35f, chinLength=.67f, eyeElevation=.7f,
                    eyeHeight=-.4f, eyeTilt=.03f, eyeDepth=.18f, browWeight=-.22f,
                    browHeight=-.38f, noseWidth=-.28f, noseLength=.28f, bridgeHeight=-.15f,
                    mouthCorner=-.18f, mouthHeight=-.35f, lipFullness=-.22f
                },
                body = new CharacterPhysique { upperArm=-.48f, forearm=-.42f, waistWidth=-.12f, calf=-.25f },
                headScale=-.57f, hairVolume=-.48f
            },
            "track" => new CharacterDesign
            {
                face = new CharacterFace
                {
                    jawWidth=.37f, chinLength=.56f, chinProjection=.3f, eyeElevation=.56f,
                    eyeTilt=-.21f, eyeSpacing=.23f, eyeWidth=.15f, eyeDepth=.35f,
                    browWeight=.71f, browHeight=-.12f, browAngle=-.12f, noseWidth=.14f,
                    bridgeHeight=.44f, noseLength=.47f, mouthCorner=.62f, mouthWidth=.46f
                },
                body = new CharacterPhysique { upperArm=-.26f, forearm=-.28f, chestDepth=.15f, waistWidth=-.27f, calf=-.34f },
                headScale=-.75f, hairVolume=-.19f
            },
            _ => throw new ArgumentException("Choose uniform or track.",nameof(name))
        };

        public void Validate()
        {
            if (face == null || body == null || !(headScale >= -1 && headScale <= 1 && fringe >= -1 && fringe <= 1 && hairVolume >= -1 && hairVolume <= 1))
                throw new ArgumentException("Invalid character design.");
            face.Validate();
            body.Validate();
        }

        public string Export()
        {
            Validate();
            return JsonUtility.ToJson(this, true);
        }

        /// <summary>Patch only known keys on an independent copy. No file I/O or target mutation.</summary>
        public CharacterDesign With(string json)
        {
            var values = JObject.Parse(Export());
            void Merge(JObject dst,JObject changes)
            {
                foreach (var prop in changes.Properties())
                {
                    if (dst[prop.Name] is JObject group && prop.Value is JObject patch) Merge(group,patch);
                    else if (dst[prop.Name] is JValue && prop.Value.Type is JTokenType.Float or JTokenType.Integer
                        && (double)prop.Value >= -1 && (double)prop.Value <= 1) dst[prop.Name] = prop.Value;
                    else throw new ArgumentException("Unknown or invalid control: " + prop.Path);
                }
            }
            Merge(values,JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }));
            var result = JsonUtility.FromJson<CharacterDesign>(values.ToString(Formatting.None));
            result.Validate();
            return result;
        }

        /// <summary>Pixel marks on a near-frontal reference, top left origin. Mark both sides in screen order.
        /// Calibrate scale from cheek span, preserving the artist's cheek width and invisible depth controls.</summary>
        public CharacterDesign FitFace(Vector2[] marks)
        {
            if (marks == null || marks.Length != 9 ||
                marks.Any(p=>!float.IsFinite(p.sqrMagnitude)))
                throw new ArgumentException("Supply nine finite face landmarks.");
            Vector2 left = marks[2], right = marks[3], origin = (left+right)*.5f;
            Vector2 axis = (right-left).normalized;
            Vector2 down = new(-axis.y,axis.x);
            float span = Vector2.Dot(marks[1]-marks[0],axis);
            float X(int i) => Vector2.Dot(marks[i]-origin,axis);
            float Y(int i) => Vector2.Dot(marks[i]-origin,down);
            if (span < 12 || X(0)>=X(2) || X(1)<=X(3) || X(4)>=X(2) || X(4)<=X(0) ||
                X(6)>=0 || X(7)<=0 || Y(5)<=0 || Y(5)>=Y(6) || Y(5)>=Y(7) ||
                Y(8)<=Mathf.Max(Y(6),Y(7)) || Y(8)/span<.32f || Y(8)/span>1.05f)
                throw new ArgumentException("Check frontal landmark order and cheek width.");
            var result = With("{}");
            var f = result.face;
            float scale = 144*(1+.065f*f.cheekWidth)/span;
            float Limit(float value) => Mathf.Clamp(value,-1,1);
            f.eyeSpacing = Limit((X(3)*scale-31)/4);
            f.eyeWidth = Limit((2*(X(2)-X(4))*scale-34)/5);
            // A one-pixel corner uncertainty dominates tilt in small full-length views.
            float confidence = Mathf.InverseLerp(48,120,span);
            f.eyeTilt = Mathf.Lerp(f.eyeTilt,Limit((-2*Y(4)*scale-2.6f)/4),confidence);
            // Eye level is shared by all three distances. Prefer the current level if it
            // already fits, otherwise shift until the largest residual is within reach.
            float nasal = Y(5)*scale-28;
            float oral = (Y(6)+Y(7))*.5f*scale-53;
            float chin = Y(8)*scale-88;
            float lower = Mathf.Max(nasal-5,oral-5,chin-10);
            float upper = Mathf.Min(nasal+5,oral+5,chin+10);
            f.eyeElevation = Limit((lower>upper ? (lower+upper)*.5f :
                Mathf.Clamp(f.eyeElevation*13,lower,upper))/13);
            float shift = f.eyeElevation*13;
            f.noseLength = Limit((nasal-shift)/5);
            f.mouthWidth = Limit(((X(7)-X(6))*.5f*scale-23)/4);
            f.mouthHeight = Limit((shift-oral)/5);
            f.chinLength = Limit((chin-shift)/10);
            return result;
        }

        /// <summary>Bounded coordinate search. The evaluator measures the actual clothed front
        /// widths divided by height in the same four bands as CharacterSilhouette.</summary>
        public CharacterDesign FitBody(float[] goal, Func<CharacterPhysique,float[]> measure,
            out float before, out float after)
        {
            if (measure == null || goal == null || goal.Length != 4 ||
                goal.Any(x=>!(x>=.08f && x<=.38f))) throw new ArgumentException("Invalid target proportions.");
            var result = With("{}");
            var b = result.body;
            float Error()
            {
                var actual = measure(b);
                if (actual == null || actual.Length != 4 || actual.Any(x=>!(x>0 && x<=1)))
                    throw new ArgumentException("Invalid wardrobe measurements.");
                float sum = 0;
                for (int i=0;i<4;i++) sum += (goal[i]-actual[i])*(goal[i]-actual[i]);
                return Mathf.Sqrt(sum*.25f);
            }
            float best = before = Error();
            void Refine(ref float control, float step)
            {
                float start = control, keep = start;
                for (int sign=-1; sign<=1; sign+=2)
                {
                    control = Mathf.Clamp(start+sign*step,-1,1);
                    float score = Error();
                    if (score < best) { best = score; keep = control; }
                }
                control = keep;
            }
            for (float step = 1; step >= 1f/64; step *= .5f)
            {
                Refine(ref b.shoulderWidth,step);
                Refine(ref b.chestWidth,step);
                Refine(ref b.waistWidth,step);
                Refine(ref b.hipWidth,step);
            }
            after = best;
            return result;
        }
    }
}
