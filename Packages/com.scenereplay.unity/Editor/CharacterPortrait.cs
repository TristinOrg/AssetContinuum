using System;
using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.Mathf;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Symmetric identity controls in normalized units. Pose is separate from identity.</summary>
    [Serializable]
    public sealed class CharacterFace
    {
        [Range(-1,1)] public float cheekWidth;
        [Range(-1,1)] public float jawWidth;
        [Range(-1,1)] public float chinLength;
        [Range(-1,1)] public float chinProjection;
        [Range(-1,1)] public float eyeElevation;
        [Range(-1,1)] public float eyeSpacing;
        [Range(-1,1)] public float eyeWidth;
        [Range(-1,1)] public float eyeHeight;
        [Range(-1,1)] public float eyeTilt;
        [Range(-1,1)] public float eyeDepth;
        [Range(-1,1)] public float irisSize;
        [Range(-1,1)] public float browHeight;
        [Range(-1,1)] public float browAngle;
        [Range(-1,1)] public float browWeight;
        [Range(-1,1)] public float bridgeHeight;
        [Range(-1,1)] public float noseWidth;
        [Range(-1,1)] public float noseLength;
        [Range(-1,1)] public float mouthWidth;
        [Range(-1,1)] public float lipFullness;
        [Range(-1,1)] public float mouthHeight;
        [Range(-1,1)] public float mouthCorner;

        public void Validate()
        {
            foreach (var field in typeof(CharacterFace).GetFields())
            {
                float value = (float)field.GetValue(this);
                if (!(value >= -1 && value <= 1))
                    throw new ArgumentOutOfRangeException(field.Name);
            }
        }

        public float EyeY => 1612 + 13 * eyeElevation;
        public float EyeX => 31 + 4 * eyeSpacing;
        public float EyeSpan => 34 + 5 * eyeWidth;
        public float EyeRise => 2.6f + 4 * eyeTilt;
        public float NoseY => 1584 - 5 * noseLength;
        public float LipY => 1559 + 5 * mouthHeight;
        public float LipX => 23 + 4 * mouthWidth;
        public float ChinY => 1524 - 10 * chinLength;
    }

    /// <summary>Indexed sRGB vertex-colour head in mm (+Z forward, 1760 mm rest rig).
    /// Expressions have identical indexing and can be used to construct blend shape deltas.</summary>
    public sealed class CharacterPortrait
    {
        public readonly List<Vector3> Points = new();
        public readonly List<int> Colors = new();
        public readonly List<int> Indices = new();
        readonly CharacterFace f;
        readonly int skin, iris, hair;
        readonly float blink, smile, open;
        float EyeY => f.EyeY;
        const int Ink = 0x291e25;

        public CharacterPortrait(CharacterFace face, int skinRgb, int irisRgb, int browRgb,
            float blink = 0, float smile = 0, float open = 0)
        {
            f = face ?? throw new ArgumentNullException(nameof(face));
            f.Validate();
            if (!(blink >= 0 && blink <= 1 && smile >= 0 && smile <= 1 && open >= 0 && open <= 1))
                throw new ArgumentOutOfRangeException("expression");
            this.blink = blink;
            this.smile = smile;
            this.open = open;
            skin = skinRgb;
            iris = irisRgb;
            hair = browRgb;
            Skull();
            foreach (int side in new[] { -1, 1 })
            {
                Ear(side);
                Eye(side);
                Nostril(side);
            }
            Lips();
        }

        static int Mix(int a, int b, float t)
        {
            int C(int n) => RoundToInt(Lerp((a >> n) & 255, (b >> n) & 255, t));
            return (C(16) << 16) | (C(8) << 8) | C(0);
        }

        void Grid(int steps, int rows, Func<float,float,(Vector3 p,int color)> sample, bool closed = false)
        {
            int stride = closed ? steps : steps + 1;
            for (int j = 0; j <= rows; j++)
            for (int i = 0; i < stride; i++)
            {
                var (p, color) = sample(i / (float)steps, j / (float)rows);
                int a = Points.Count - stride;
                Points.Add(p);
                Colors.Add(color);
                if (j == 0 || i == steps) continue;
                int b = i == stride - 1 ? a - i : a + 1;
                Indices.Add(a); Indices.Add(b); Indices.Add(a + stride);
                Indices.Add(b); Indices.Add(b + stride); Indices.Add(a + stride);
            }
        }

        // A smooth cross-section interpolates width, sagittal depth and skull centre.
        static readonly Vector3[] Profile = {
            new(1, 2, 62), new(26, 31, 43), new(41, 46, 29), new(52, 57, 19),
            new(59, 67, 11), new(64, 74, 5), new(68, 79, 0), new(71, 83, -3),
            new(74, 86, -6), new(75, 88, -8), new(75, 91, -8), new(76, 94, -9),
            new(77, 95, -10), new(77, 94, -10), new(76, 91, -10), new(73, 86, -10),
            new(67, 79, -10), new(57, 67, -10), new(42, 49, -10), new(1, 2, -10)
        };
        static float G(float x, float width) => Exp(-x * x / (width * width));
        static float Spot(float x,float y,float w,float h) => G(x,w) * G(y,h);

        Vector3 Section(float y)
        {
            float k = Clamp((y - 1524) / 11.3f, 0, Profile.Length - 1);
            int i = Min((int)k, Profile.Length - 2);
            float t = k - i;
            if (i == 0) t = Sqrt(t) * (1 + .5f*t*(t-1));
            var a = Profile[Max(i - 1, 0)];
            var b = Profile[i];
            var c = Profile[i + 1];
            var d = Profile[Min(i + 2, Profile.Length - 1)];
            Vector3 r = b + .5f * t * (c - a + t * (2*a - 5*b + 4*c - d + t * (3*(b-c) + d-a)));
            r.x *= 1 + .13f*f.jawWidth*G(y-1555,29) + .065f*f.cheekWidth*G(y-1598,26);
            r.z += 5*f.chinProjection*G(y-1535,17);
            return r;
        }

        float Relief(float x, float y)
        {
            x = Abs(x);
            float nose = y - f.NoseY, wing = 10 + f.noseWidth * 2;
            float socket = x - f.EyeX, dy = y - EyeY;
            return (12 + f.bridgeHeight*3)*Spot(x,nose-17,8.5f,23) +
                (12 + f.bridgeHeight*3)*Spot(x,nose-3,9 + f.noseWidth,7.8f) +
                4.6f*Spot(x-wing,nose,5.6f,5) - 1.1f*Spot(x-wing*.8f,nose+3,3,2) -
                (4 + f.eyeDepth*1.8f)*Spot(socket,dy,19,10) +
                3*Spot(socket,dy-14,22,7) + (3 + smile*2)*Spot(x-40,dy+15,22,14) +
                3.2f*Spot(x,y-f.LipY,29,10) + 2*Spot(x,y-1536,18,9) -
                G(x,3)*G(y-1571,5);
        }

        float Front(float x, float y)
        {
            var r = Section(y);
            return r.z + r.y*Pow(Max(0, 1-Pow(Abs(x)/r.x, 2.45f)), 1/2.45f) + Relief(x,y);
        }

        static float Signed(float v) => Sign(v) * Pow(Abs(v),2/2.45f);

        void Skull()
        {
            // Dense on the face and sparse under the hair. Both sides share the same seam.
            Grid(140, 112, (u,v) =>
            {
                float y = 1524 + 11.3f*19*(v*.19f + v*v*.81f);
                var r = Section(y);
                float a = (u-.5f)*2;
                a = PI * (.31f*a + .69f*a*a*a);
                float x = r.x*Signed(Sin(a));
                float front = SmoothStep(0,1,Clamp01(Cos(a)*3));
                float z = r.z + r.y*Signed(Cos(a)) + front*Relief(x,y);
                float ax = Abs(x), dy = y - EyeY;
                int c = Mix(skin,0xb56864,front*(.26f*Spot(ax-41,dy+18,23,15) +
                    .44f*Spot(ax-f.EyeX,dy-3,22,10) + .29f*Spot(x,y-f.NoseY+3,14,4) +
                    .15f*Spot(x,y-f.LipY,28,9)));
                c = Mix(c,0x85474a,.21f*G(y-1523,9) + .19f*front*G(y-1651,15));
                c = Mix(c,0x8e5749,front*(.22f*Spot(ax-10,y-f.NoseY-6,4,11)
                    + .14f*Spot(ax,y-f.LipY+8,14,4) + .16f*Spot(ax-64,dy,12,45)));
                y += (f.ChinY-1524 - open*5)*G(y-1524,18);
                return (new Vector3(x,y,z),c);
            },true);
            // Cap both pole rings without duplicating seam vertices.
            int top = Points.Count - 140;
            for (int i=1; i<139; i++)
            {
                Indices.Add(0); Indices.Add(i+1); Indices.Add(i);
                Indices.Add(top); Indices.Add(top+i); Indices.Add(top+i+1);
            }
        }

        void Ear(int side)
        {
            Grid(24,18,(u,v) =>
            {
                float a = 2*PI*u, b = (v-.5f)*3.12f;
                float h = Sin(b), lateral = Sin(a)*Cos(b);
                float x = side*(73 + h*3) + lateral*12;
                float inset = Spot(lateral,h, .56f,.68f);
                float z = -3 + Cos(a)*Cos(b)*13 - 7*inset;
                return (new Vector3(x,1600+24*h,z),Mix(skin,0xaa5453,inset*.78f));
            },true);
        }

        void Nostril(int side)
        {
            Grid(12,3,(u,v) =>
            {
                float x = side*(4.5f + 5.7f*u + 1.6f*f.noseWidth);
                float y = f.NoseY-3.4f + 1.6f*u + (v-.5f)*1.55f*Sin(PI*u);
                return (new Vector3(x,y,Front(x,y)+.55f), Mix(0x653938,skin,.22f+.6f*Abs(u-.5f)));
            });
        }
        void Eye(int side)
        {
            // Lids, liner, iris and sclera share an aperture. Closing it moves all layers together.
            float half = f.EyeSpan*.5f;
            float opening = (1 + .24f*f.eyeHeight)*(1 - .98f*blink);
            float X(float u) => side*(f.EyeX + (2*u-1)*half);
            float Axis(float u) => EyeY + f.EyeRise*(u-.5f) - 1.4f*blink;
            float Arc(float u) => Pow(Max(.002f,Sin(PI*u)),.82f);
            float Lid(float u, float v) => Axis(u) + Arc(u)*(opening*((9.4f+1.65f*u)*v - 4.8f) - 1.3f*blink);
            Vector3 Surface(float u, float y, float lift)
            {
                float x = X(u);
                return new Vector3(x,y,Front(x,y) + 1.25f + 2.4f*Arc(u) + lift);
            }
            float radius = 6.95f + f.irisSize;
            Grid(88,24,(s,v) =>
            {
                float u = side > 0 ? s : 1-s;
                float y = Lid(u,v);
                float dx = side*((2*u-1)*half + .65f), dy = Arc(u)*((9.4f+1.65f*u)*v-4.8f) - 1.25f;
                float r = Sqrt(dx*dx+dy*dy)/radius;
                int white = Mix(0xe6d6ce,0x927376, .5f*Pow(v,4)+.65f*Pow(Abs(u*2-1),4));
                int c = Mix(iris,Ink,Clamp01(.27f + dy*.09f));
                c = Mix(c,0xe5b277,.43f*Spot(dx,dy+4,4,1.8f));
                c = Mix(c,0x16131b,Max(SmoothStep(0,1,InverseLerp(.78f,1,r)),
                    1-SmoothStep(0,1,InverseLerp(.4f,.53f,r))));
                c = Mix(c,white,InverseLerp(.96f,1.04f,r));
                c = Mix(c,0xfffafa,Clamp01(2*Spot(dx+2.5f,dy-2,1.28f,1.2f)+Spot(dx-3,dy+3,.9f,.75f)));
                return (Surface(u,y,0), c);
            });
            // Warm lower edge, upper lash line, supratarsal fold.
            for (int line=0;line<3;line++)
            {
                Grid(36,3,(s,v) =>
                {
                    float u = side > 0 ? s : 1-s;
                    float width = line==0 ? .86f : line==1 ? 1.86f+u : .88f;
                    float y = Lid(u,line==0 ? 0 : 1) + (v-.26f)*width*(.28f+.72f*Arc(u));
                    if (line==2) y += 1.3f + 3*Arc(u);
                    int c = line==1 ? Ink : Mix(skin,0x743c39,line==0 ? .42f : .36f);
                    return (Surface(u,y,.38f), c);
                });
            }
            Grid(36,5,(s,v) =>
            {
                float u = side > 0 ? s : 1-s, x = side*(13+43*u);
                float y = EyeY+13.1f + 5*f.browHeight + (3+8*f.browAngle)*(u-.5f) + 4*Sin(PI*(u-.08f));
                y += (v-.5f)*(.24f + (5.6f + 2.3f*f.browWeight)*Pow(Max(0,Sin(PI*(u*.72f+.28f))),.72f)*SmoothStep(.12f,1,Clamp01(u*9)));
                return (new Vector3(x,y,Front(x,y)+1),Mix(hair,skin,.09f+.38f*Pow(v,4)+.58f*Pow(1-u,10)));
            });
        }

        void Lips()
        {
            float width = f.LipX + smile*3;
            for (int band=0;band<3;band++)
            {
                Grid(44,6,(u,v) =>
                {
                    float a = u*2-1, taper = Max(.003f,1-a*a);
                    float x = width*a;
                    float y = f.LipY + (f.mouthCorner*3 + smile*6)*a*a + .56f*G(a,.18f);
                    float gap = (.62f + open*9)*taper;
                    float thickness = (1+.36f*f.lipFullness)*Pow(taper,.8f);
                    float volume = 0;
                    int c;
                    if (band == 0)
                    {
                        y -= gap*(1-v);
                        c = 0x602d32;
                    }
                    else if (band == 1)
                    {
                        y += v*thickness*(3.3f+G(Abs(a)-.22f,.17f));
                        c = Mix(0x9f534e,skin,.27f+.72f*v*v);
                        volume = 1.5f*Sin(v*PI);
                    }
                    else
                    {
                        y -= gap + (1-v)*thickness*4.4f;
                        c = Mix(0xb65650,skin,.36f+.64f*Pow(1-v,2));
                        c = Mix(c,0xffddd0,.34f*Spot(a,v-.48f,.47f,.17f));
                        volume = 2*Sin(v*PI);
                    }
                    return (new Vector3(x,y,Front(x,y)+.5f + (1.2f+volume)*taper), c);
                });
            }
        }
    }
}
