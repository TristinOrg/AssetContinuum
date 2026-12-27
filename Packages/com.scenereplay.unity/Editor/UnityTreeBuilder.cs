using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Transient, rooted broadleaf tree. All geometry and randomness are local to one call.</summary>
    public static class UnityTreeBuilder
    {
        static readonly Dictionary<GameObject,List<Object>> Owned = new();

        /// <summary>Height in metres [2,24], crown spread [.6,1.5], leaf density [.4,1.6].</summary>
        public static GameObject Create(int seed=42, float height=7, float spread=1, float density=1)
        {
            if (!(height>=2 && height<=24)) throw new ArgumentOutOfRangeException(nameof(height));
            if (!(spread>=.6f && spread<=1.5f)) throw new ArgumentOutOfRangeException(nameof(spread));
            if (!(density>=.4f && density<=1.6f)) throw new ArgumentOutOfRangeException(nameof(density));
            var shader = Shader.Find("SceneReplay/Canopy");
            if (!shader) throw new InvalidOperationException("SceneReplay/Canopy shader is missing.");
            var root = new GameObject("Campus Tree");
            var owned = new List<Object>();
            Owned.Add(root,owned);
            try
            {
                var material = new Material(shader) { name="Campus tree" };
                owned.Add(material);
                void Part(string name,Mesh mesh)
                {
                    owned.Add(mesh);
                    mesh.name = name;
                    var child = new GameObject(name);
                    child.transform.SetParent(root.transform,false);
                    child.AddComponent<MeshFilter>().sharedMesh = mesh;
                    child.AddComponent<MeshRenderer>().sharedMaterial = material;
                }

                var tree = new Branches(seed,height,spread);
                var wood = new Mesh();
                Part("Bark",wood);
                tree.Grow(wood);
                Part("Foliage",TreeFoliage.Build(tree.Tips,seed,height,spread,density));
                return root;
            }
            catch
            {
                Dispose(root);
                throw;
            }
        }

        /// <summary>Only release the transient resources created for this exact preview.</summary>
        public static void Dispose(GameObject root)
        {
            if (ReferenceEquals(root,null) || !Owned.TryGetValue(root,out var owned)) return;
            Owned.Remove(root);
            if (root && !EditorUtility.IsPersistent(root)) Object.DestroyImmediate(root);
            foreach (var resource in owned)
                if (resource && !EditorUtility.IsPersistent(resource)) Object.DestroyImmediate(resource);
        }

        sealed class Branches
        {
            readonly List<Vector3> vertices = new();
            readonly List<Color32> colors = new();
            readonly List<int> triangles = new();
            readonly System.Random rng;
            readonly float height, spread;
            internal readonly List<Vector3> Tips = new(96);

            internal Branches(int seed,float height,float spread)
            {
                this.height = height;
                this.spread = spread;
                rng = new System.Random(seed);
            }

            float Noise(float amplitude) => amplitude*(2*(float)rng.NextDouble()-1);
            static Vector3 Radial(float angle) => new(Mathf.Cos(angle),0,Mathf.Sin(angle));

            internal void Grow(Mesh mesh)
            {
                // Coordinates in fractions of stature until the point of mesh emission.
                float angle = Noise(Mathf.PI);
                var lean = Radial(angle)*Noise(.046f);
                float[] levels = {0,.018f,.06f,.135f,.23f,.292f,.327f,.36f,.393f,
                    .435f,.488f,.536f,.581f,.625f,.665f,.706f,.765f};
                var trunk = new Vector3[levels.Length];
                for (int i=0;i<trunk.Length;i++)
                {
                    float y = levels[i];
                    float bend = Mathf.Min(y,.32f);
                    trunk[i] = Vector3.up*y + lean*y + Radial(angle+y*13)*(.03f*bend)
                        + Radial(angle-y*23)*(.014f*bend);
                }
                Tube(trunk,20,.024f,.0038f,true);

                // Each tier overlaps its neighbours. The final leader grows out of the trunk,
                // while alternating radial forks leave gaps for views through the crown.
                for (int i=0;i<12;i++)
                {
                    angle += 2.399963f + Noise(.26f);
                    var outward = Radial(angle);
                    float t = i/11f;
                    float reach = i==11 ? .046f : .212f + .043f*Mathf.Sin(t*5.1f) + Noise(.026f);
                    float level = i==11 ? .87f : .495f + .32f*t + Noise(.028f);
                    Limb(trunk[5+i],outward,reach,level,i);
                }

                mesh.SetVertices(vertices);
                mesh.SetColors(colors);
                mesh.SetTriangles(triangles,0);
                mesh.RecalculateNormals();
            }

            void Limb(Vector3 start,Vector3 outward,float reach,float level,int index)
            {
                var side = Vector3.Cross(Vector3.up,outward);
                var end = outward*(reach*spread) + Vector3.up*(level-.066f);
                var joints = new Vector3[6];
                joints[0] = start;
                for (int i=1;i<joints.Length;i++)
                {
                    float t = i/5f;
                    float sway = Mathf.Min(.015f,(end-start).magnitude*.062f);
                    joints[i] = Vector3.Lerp(start,end,t) + side*Noise(sway)
                        + Vector3.up*(Noise(.55f*sway)+sway*Mathf.Sin(t*Mathf.PI*2));
                }
                Tube(joints,10,Mathf.Lerp(.0108f,.0044f,index/11f),.0028f);

                for (int j=0;j<4;j++)
                {
                    float sign = j%2==0 ? 1 : -1;
                    var fork = joints[j+2];
                    var tip = end + side*(sign*(.087f-.016f*j)*spread)
                        + outward*((.047f*j-.091f+Noise(.019f))*spread)
                        + Vector3.up*(.045f+Noise(.026f));
                    var mid = Vector3.Lerp(fork,tip,.48f) + outward*Noise(.018f) + Vector3.up*Noise(.019f);
                    Tube(new[] { fork,mid,tip },7,.0036f,.00135f);
                    for (int k=-1;k<=1;k+=2)
                    {
                        var leaf = tip + side*((.045f*k+Noise(.012f))*spread)
                            + outward*(Noise(.042f)*spread) + Vector3.up*Noise(.044f);
                        leaf.y = Mathf.Clamp(leaf.y,.429f,.927f);
                        if (index==11 && j==3 && k==1) leaf.y = .93f;
                        var twig = Vector3.Lerp(tip,leaf,.5f) + Vector3.up*.011f;
                        Tube(new[] { tip,twig,leaf },5,.0016f,.00047f);
                        Tips.Add(leaf*height);
                    }
                }
            }

            // Parallel transport keeps bark ridges on the same side through each bend.
            void Tube(Vector3[] path,int sides,float startRadius,float endRadius,bool trunk=false)
            {
                int first = vertices.Count;
                var across = Vector3.forward;
                float phase = Noise(Mathf.PI);
                for (int i=0;i<path.Length;i++)
                {
                    var axis = (path[Mathf.Min(path.Length-1,i+1)] - path[Mathf.Max(i-1,0)]).normalized;
                    if (trunk && i==0) axis = Vector3.up;
                    across -= axis*Vector3.Dot(axis,across);
                    if (across.sqrMagnitude<.001f)
                        across = Vector3.Cross(axis,Mathf.Abs(axis.x)>.9f ? Vector3.up : Vector3.right);
                    across.Normalize();
                    var normal = Vector3.Cross(axis,across);
                    float t = trunk ? path[i].y/path[path.Length-1].y : i/(path.Length-1f);
                    float radius = Mathf.Lerp(startRadius,endRadius,t*(.69f+.31f*t));
                    float root = trunk ? Mathf.Pow(Mathf.Clamp01(1-path[i].y/.091f),2) : 0;
                    for (int j=0;j<sides;j++)
                    {
                        float a = j*2*Mathf.PI/sides;
                        float ridge = Mathf.Sin(a*5+phase) + .4f*Mathf.Cos(a*3-phase);
                        float size = radius*(1+.052f*ridge) + root*(.018f+.012f*ridge);
                        var radial = across*Mathf.Cos(a) + normal*Mathf.Sin(a);
                        vertices.Add((path[i]+radial*size)*height);
                        float value = .93f + ridge*.105f + Noise(.038f) - .22f*root;
                        colors.Add(new Color32((byte)(111*value),(byte)(78*value),(byte)(57*value),0));
                        if (i==0) continue;
                        int lo = first+(i-1)*sides;
                        int u = lo+j, v = lo+(j+1)%sides;
                        Tri(u,v,v+sides);
                        Tri(u,v+sides,u+sides);
                    }
                }
                int last = vertices.Count-sides;
                for (int i=1;i<sides-1;i++)
                {
                    Tri(first,first+i+1,first+i);
                    Tri(last,last+i,last+i+1);
                }
            }

            void Tri(int i,int j,int k)
            {
                triangles.Add(i);
                triangles.Add(j);
                triangles.Add(k);
            }
        }
    }
}
