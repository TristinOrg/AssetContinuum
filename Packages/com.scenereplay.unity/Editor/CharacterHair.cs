using System;
using System.Collections.Generic;
using UnityEngine;
using V = UnityEngine.Vector3;
using static UnityEngine.Mathf;

namespace SceneReplay.Unity.Editor
{
    internal sealed class CharacterHair
    {
        internal readonly List<V> Points = new();
        internal readonly List<Color32> Colors = new();
        internal readonly List<int> Indices = new();

        static V[] Curve(V root,V lift,V bend,V end,int steps)
        {
            var path = new V[steps+1];
            for (int i=0;i<=steps;i++)
            {
                float u=i/(float)steps, t=1-u;
                path[i]=t*t*t*root+3*t*t*u*lift+3*t*u*u*bend+u*u*u*end;
            }
            return path;
        }

        void Patch(int steps,int count,Func<int,float,V> vertex,Func<int,float,Color32> shade)
        {
            for (int i=0; i<count; i++)
            for (int j=0; j<steps; j++)
            {
                float u=j/(float)steps;
                int a=Points.Count-steps;
                Points.Add(vertex(i,u));
                Colors.Add(shade(i,u));
                if (i==0) continue;
                int b=j+1<steps ? a+1 : a-j;
                Indices.Add(a); Indices.Add(b); Indices.Add(a+steps);
                Indices.Add(b); Indices.Add(b+steps); Indices.Add(a+steps);
            }
        }

        internal CharacterHair(bool swept,float fringe,float hairVolume,Color hair)
        {
            Color32 Shade(float amount) => new Color(hair.r*amount,hair.g*amount,hair.b*amount,1);
            var rng = new System.Random(swept ? 67 : 42);
            float Jitter(float size) => size * (float)(rng.NextDouble() * 2 - 1);
            var crown = new V(0, 1641, -12);
            int first = Points.Count;

            // Taper the hairline around each temple, keeping the front above the brows.
            V Skull(float angle, float t, float lift = 0)
            {
                float front = .5f + .5f * Cos(angle);
                float edge = -.93f + 1.13f * front + (swept ? .12f : 0) * front * front;
                float a = Lerp(1.568f, edge + .023f * Cos(9 * angle), t);
                float r = Cos(a);
                return crown + new V((88 + lift) * Sin(angle) * r, (108 + lift * .46f) * Sin(a),
                    (108 + lift) * Cos(angle) * r);
            }
            Patch(56, 17, (j, u) => Skull(u * PI * 2, 1 - j / 16f),
                (j, u) => Shade(.65f + .017f * j));

            // A lock is a tapered blade. Its wide face follows the scalp, with a narrow
            // longitudinal ridge and a broader glint across the bend of the hair.
            void Lock(V root, V lift, V bend, V tip, float width, float light = 1)
            {
                bool fine = width < 6;
                int steps = fine ? 6 : 12;
                var path = Curve(root, lift, bend, tip, fine ? 10 : 14);
                int mid = path.Length / 2;
                var span = new V[path.Length];
                var depth = new V[path.Length];
                float peak = .42f + Jitter(.09f);
                float sheen = Jitter(.24f);
                float tone = light * (1 + Jitter(.08f));
                // Start at the bend, where the tangent runs along the head. Transport
                // the frame in both directions so a lifted root cannot flip the blade.
                void Frame(int i, V across)
                {
                    var tangent = V.Normalize(path[Math.Min(path.Length - 1, i + 1)] - path[Math.Max(0, i - 1)]);
                    across -= V.Dot(across, tangent) * tangent;
                    if (across.sqrMagnitude < .0001f)
                        across = V.Cross(tangent, Math.Abs(tangent.y) < .9f ? V.up : V.forward);
                    span[i] = V.Normalize(across);
                    depth[i] = V.Cross(span[i], tangent);
                }
                Frame(mid, V.Cross(path[mid + 1] - path[mid - 1], path[mid] - crown));
                for (int i = mid - 1; i >= 0; i--) Frame(i, span[i + 1]);
                for (int i = mid + 1; i < path.Length; i++) Frame(i, span[i - 1]);
                Patch(steps, path.Length, (j, u) =>
                {
                    float t = j / (path.Length - 1f);
                    float w = .12f + width * (.1f * (1 - t) + .9f * Sin(PI * Pow(t,.82f)));
                    float x = Sin(2 * PI * u), z = Cos(2 * PI * u);
                    return path[j] + w * (span[j] * x + depth[j] * (z * (fine ? .46f : .32f) + .12f * x * x));
                }, (j, u) =>
                {
                    float t = j / (path.Length - 1f);
                    float x = Sin(2 * PI * u), face = Clamp01(Cos(2 * PI * u));
                    float band = Clamp01(1 - Math.Abs(t - peak - x * sheen * .4f) * 4);
                    float ridge = Clamp01(1 - Math.Abs(x - sheen) * 3);
                    float value = .65f + .24f * Sin(PI * t) + face * (.21f + .54f * band + .31f * ridge);
                    return Shade(value * tone);
                });
                if (fine) return;
                // Fine bright and shadowed strands follow the same moving frame as the lock.
                for (int k=0; k<2; k++)
                {
                    float shift = (k-.5f)*.46f + .12f*Sin(tone*width+k);
                    Patch(3, path.Length, (j,u) =>
                    {
                        float t = j / (path.Length-1f);
                        float w = width*(.1f*(1-t)+.9f*Sin(PI*Pow(t,.82f)));
                        float x = shift+.11f*Sin(t*4+k);
                        float h = .32f*Sqrt(1-x*x)+.12f*x*x;
                        float r = .03f+.49f*Sin(PI*t);
                        return path[j]+span[j]*(w*x+Sin(2*PI*u)*r)+depth[j]*(w*h+.3f+r*Cos(2*PI*u));
                    }, (j,u) => Shade(tone*(k==1 ? .72f : 1.37f+.46f*Sin(j*.25f))));
                }
            }

            // Short lower layers hug the nape. Stagger the upper row so the outline
            // breaks into loose points on the swept and a soft arc on the lead.
            for (int i = 0; i < 23; i++)
            {
                float a = 1.03f + i * (2 * PI - 2.06f) / 22;
                float sweep = .22f + Jitter(.15f);
                V tip = Skull(a, 1, 4 + Jitter(4)) - V.up * ((swept ? 1 : 19) + Jitter(10));
                Lock(Skull(a - sweep, .17f, -4), Skull(a - sweep, .51f, 20), Skull(a, .87f, 16),
                    tip, 17 + Jitter(3), .84f);
            }
            for (int i = 0; i < 17; i++)
            {
                float a = 1.14f + i * (2 * PI - 2.28f) / 16;
                float lift = swept ? 38 : 32;
                var from = new V(-14, 1730, -26);
                var high = Skull(a - .51f, .21f, lift);
                var low = Skull(a - .22f, .57f, lift);
                var end = Skull(a, .79f + Jitter(.09f), (swept ? 21 : 7) + Jitter(7));
                if (swept) end.y += 14;
                Lock(from, high, low, end, 22 + Jitter(4));
                Lock(Skull(a - .54f, .24f), high + 4 * V.up, low + 6 * V.up,
                    end + new V(12 * Cos(a), Jitter(12), -12 * Sin(a)), 3.3f, 1.18f);
            }

            // A common part line fans out over both temples, then turns back behind
            // the ears. The lifted quiff has a shorter, more open forehead.
            foreach (int side in new[] { -1, 1 })
            {
                for (int i = 0; i < 9; i++)
                {
                    float t = i / 8f;
                    float part = swept ? -7 : -18;
                    var from = new V(part + side * Jitter(5), 1727 - 55 * t, -23 + 94 * t);
                    var high = new V(part + side * (53 - 25 * t), 1776 - 33 * t + Jitter(9), 4 + 94 * t);
                    var low = new V(side * (95 - 32 * t), 1716 - 46 * t, -4 + 118 * t);
                    var tip = new V(side * (100 - 31 * t + Jitter(5)), 1648 - 53 * t + Jitter(10), -16 + 93 * t);
                    if (swept)
                    {
                        high.y += 12;
                        low.y += 35;
                        tip += new V(side * (19 - 9 * t), 41 + Jitter(12), -13);
                    }
                    tip.y -= fringe * 13 * t;
                    Lock(from, high, low, tip, 21 + Jitter(3));
                    if (i % 2 == 1)
                        Lock(from, high + 6 * V.up, low + 6 * V.forward,
                            tip + new V(side * 10, 4 + Jitter(13), 6), 3.5f, 1.21f);
                }
                Lock(new(side * 47, 1684, 42), new(side * 87, 1674, 55), new(side * 83, 1634, 42),
                    new(side * 69, 1583 + (swept ? 10 : 0), 30), 13, .77f);
            }

            // Keep the lower curtain outside the eye corners. Only the fine centre
            // wisps reach the bridge, even with the longest permitted fringe.
            if (!swept)
            {
                var part = new V(-18, 1683, 72);
                Lock(part,new(10,1755,116),new(5,1650,126),new(-29,1637-fringe*7,94),12,.93f);
                Lock(part,new(27,1725,99),new(51,1677,125),new(47,1637-fringe*6,96),13,1.09f);
                for (int i = 0; i < 6; i++)
                {
                    float t = i / 5f;
                    float y = 1610 + 37 * t - 11 * fringe;
                    Lock(part, new(23 - 21*t, 1751, 95), new(74 - 42*t, 1678, 106),
                        new(62 - 51*t, Math.Max(y, i < 1 ? 1598 : 1636) + Jitter(2), 80 + 30*t), 18 - 6*t, .97f);
                }
                Lock(part, new(19,1744,97), new(15,1668,123), new(-1,1614 - fringe * 9,103), 9, 1.08f);
                Lock(part, new(0,1730,94), new(9,1680,118), new(-4,1618 - fringe * 8,99), 3, 1.35f);
                Lock(part, new(-54,1739,98), new(-72,1660,90), new(-64,1609 - fringe * 9,75), 16, .93f);
                Lock(part, new(-38,1724,102), new(-58,1672,104), new(-32,1644 - fringe * 9,91), 13);
                Lock(part, new(-27,1727,91), new(-41,1660,101), new(-19,1646 - fringe * 9,97), 4, 1.22f);
            }
            else
            {
                var part = new V(-8, 1688, 66);
                for (int i = 0; i < 5; i++)
                {
                    float t = i / 4f;
                    Lock(part, new(20 + 7*t, 1764, 111 - 36*t), new(49 + 32*t, 1724 + 38*t, 117 - 65*t),
                        new(25 + 67*t, 1650 + 87*t - fringe * 11 + Jitter(5), 94 - 81*t), 14 + 4*t, 1.06f);
                }
                Lock(part, new(15,1758,104), new(49,1701,119), new(11,1650 - fringe * 11,97), 7, 1.12f);
                Lock(part, new(-37,1743,107), new(-51,1699,103), new(-35,1656 - fringe * 12,90), 12, 1.02f);
                Lock(part, new(-55,1767,89), new(-71,1714,78), new(-85,1671 - fringe * 9,59), 15, .94f);
                Lock(part, new(-26,1724,92), new(-38,1681,108), new(-25,1650 - fringe * 11,98), 3, 1.27f);
            }

            // Break the symmetry of the part, using narrow locks to soften the crown.
            for (int i=0; i<17; i++)
            {
                float t=i/16f, side=i%2==0 ? -1 : 1;
                var start=new V(-10+Jitter(18),1708+Jitter(20),23+Jitter(23));
                var lift=new V(15*side+Jitter(36),1784+Jitter(16),89+Jitter(24));
                var bend=new V(55*side+Jitter(26),1700+Jitter(20),121+Jitter(8));
                var end=new V(side*(27+50*t), (swept?1653:1646)+Jitter(9)-fringe*5,108-39*t);
                Lock(start,lift,bend,end,6+Jitter(4),.9f+Jitter(.2f));
                Lock(start,lift+V.up*6,bend+V.forward*5,end+V.right*3,1.35f,1.34f);
            }
            if (swept)
            {
                for (int i=0; i<11; i++)
                {
                    float x = i*9-44;
                    Lock(new(x*.65f,1710,30),new(x-20,1751+Jitter(10),77),
                        new(x-47,1763+Jitter(9),81),new(x-59,1746+Jitter(13),57),9+Jitter(4),1.12f);
                }
            }
            // Keep the cap fitted while expanding the outer silhouette.
            for (int i = first; i < Points.Count; i++)
            {
                var p = Points[i] - crown;
                float weight = Clamp01((p.magnitude - 85) / 30);
                Points[i] += hairVolume * weight * new V(.078f * p.x, .054f * p.y, .064f * p.z);
            }
        }
    }
}
