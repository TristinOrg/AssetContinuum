using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using static UnityEngine.Mathf;

namespace SceneReplay.Unity.Editor
{
    /// <summary>One mesh of terminal shoots and folded leaves. Each blade shares its
    /// base point with a shoot, so gaps in the canopy reveal branches from any angle.</summary>
    internal static class TreeFoliage
    {
        internal static Mesh Build(IReadOnlyList<Vector3> tips, int seed, float height, float spread, float density)
        {
            const int shoots = 7;
            int capacity = tips.Count * shoots * 76;
            var points = new List<Vector3>(capacity);
            var colors = new List<Color32>(capacity);
            var normals = new List<Vector3>(capacity);
            var triangles = new List<int>(capacity * 3);
            float breadth = Sqrt(spread);
            var shade = new Color32(32,74,55,255);
            var green = new Color32(92,137,59,255);
            var sun = new Color32(191,202,80,255);

            void Vertex(Vector3 p, Vector3 n, Color32 c)
            {
                // Roll off the highest sprays smoothly instead of cutting them flat.
                float above = (p.y / height - .93f) / .07f;
                if (above > 0) p.y = height * (1 - .07f * Exp(-above));
                points.Add(p);
                normals.Add(n.normalized);
                colors.Add(c);
            }

            void Triangle(int a, int b, int c)
            {
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);
            }

            void Shoot(Vector3 start, Vector3 end, Vector3 side)
            {
                int first = points.Count;
                var up = Vector3.Cross(end - start, side).normalized;
                for (int i=0; i<3; i++)
                {
                    float angle = i * (2*PI/3);
                    var n = side * Cos(angle) + up * Sin(angle);
                    Vertex(start + n*(.0015f*height), n, new Color32(92,73,43,0));
                    Vertex(end + n*(.00046f*height), n, new Color32(119,111,51,0));
                    int a = first + 2*i, b = first + 2*((i+1)%3);
                    Triangle(a,b,a+1);
                    Triangle(a+1,b,b+1);
                }
            }

            void Blade(Vector3 origin, Vector3 forward, float length, float width, float roll, float light)
            {
                Vector3 side = Vector3.Cross(forward, Vector3.up).normalized;
                Vector3 normal = Vector3.Cross(side,forward);
                side = side*Cos(roll) + normal*Sin(roll);
                normal = Vector3.Cross(side,forward);
                var axis = forward * length;
                var across = side * width;
                var drop = normal * (.14f*length);
                var pigment = light < .54f ? Color32.Lerp(shade,green,light/.54f)
                    : Color32.Lerp(green,sun,(light-.54f)/.46f);
                var dark = Color32.Lerp(pigment,shade,.34f);
                var bright = Color32.Lerp(pigment,sun,.23f);
                int first = points.Count;
                Vertex(origin, normal - forward*.13f, dark);
                Vertex(origin + .28f*axis + across, normal + .39f*side, dark);
                Vertex(origin + .66f*axis + .72f*across - .32f*drop, normal + .29f*side, pigment);
                Vertex(origin + axis - drop, normal + forward*.42f, bright);
                Vertex(origin + .68f*axis - .76f*across - .32f*drop, normal - .29f*side, bright);
                Vertex(origin + .31f*axis - across, normal - .39f*side, pigment);
                Vertex(origin + .43f*axis + .29f*drop, normal, bright);
                for (int i=0; i<6; i++) Triangle(first+i,first+(i+1)%6,first+6);
            }

            for (int i=0; i<tips.Count; i++)
            {
                var tip = tips[i];
                float elevation = InverseLerp(.39f*height,.96f*height,tip.y);
                float outer = Clamp01(new Vector2(tip.x,tip.z).magnitude / (.37f*height*spread));
                float angle = Atan2(tip.z,tip.x);
                for (int j=0; j<shoots; j++)
                {
                    // Independent sequences keep density edits local to each shoot.
                    var random = new System.Random(unchecked(seed*7919 + 1013*i + 137*j));
                    float Range(float a,float b) => Lerp(a,b,(float)random.NextDouble());
                    float azimuth = angle + j*2.399963f + Range(-.49f,.49f);
                    var radial = new Vector3(Cos(azimuth),0,Sin(azimuth));
                    var side = Vector3.Cross(radial,Vector3.up);
                    float slope = j==0 ? Range(.55f,1.32f) : Range(-.88f,.86f);
                    var step = (radial * breadth + Vector3.up*slope) * (height*Range(.053f,.104f));
                    Shoot(tip,tip+step,side);
                    float light = .09f+.49f*elevation+.19f*outer + Range(-.14f,.12f);
                    int count = RoundToInt(3 + density*4 + Range(-.45f,.45f));
                    for (int k=0; k<count; k++)
                    {
                        float t = (k + Range(.68f,1f))/count;
                        float turn = (k%2==0 ? -1 : 1)*Range(.54f,1.25f)*(1-.42f*t);
                        var direction = radial*Cos(turn) + side*Sin(turn) +
                            Vector3.up*(slope*.46f+Range(-.8f,.35f));
                        float length = height*Range(.027f,.049f)*Lerp(.88f,1.09f,(density-.4f)/1.2f);
                        Blade(tip+t*step,direction.normalized,length,length*Range(.25f,.43f),
                            Range(-.91f,.91f),light+.13f*t+Range(-.11f,.11f));
                    }
                }
            }

            var mesh = new Mesh { name = "Leaf sprays" };
            if (points.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(points);
            mesh.SetNormals(normals);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles,0);
            return mesh;
        }
    }
}
