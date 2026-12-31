using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace SceneReplay.Unity.Editor
{
    // Strict Bob scene OBJ subset. Coordinates are metres: screen right, depth, up -> right, up, depth.
    internal sealed class BobGeometry
    {
        internal readonly Dictionary<string,List<Vector3>> Objects=new(StringComparer.Ordinal);
        internal readonly JObject Stamps=new();
        internal readonly JObject Palette=new();
        internal readonly JObject Volumes=new();
        internal int Triangles;
        internal static string Part(string name)=>name.Split(new[]{"__"},StringSplitOptions.None)[0];
        static readonly Regex Label=new(@"\A([a-zA-Z_][a-zA-Z_0-9]*?)__([a-fA-F0-9]{6})__([a-zA-Z0-9_]+)\z");

        internal BobGeometry(byte[] obj,JObject colors)
        {
            var points=new List<Vector3>();
            List<Vector3> current=null;
            using var input=new StringReader(Encoding.UTF8.GetString(obj));
            string line;
            while ((line=input.ReadLine())!=null)
            {
                var w=line.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if (w.Length==0 || w[0].StartsWith("#")) continue;
                if (w[0]=="o" && w.Length==2)
                {
                    string key=w[1];
                    var match=Label.Match(key);
                    if (!BobCli.Identifier(key) || key.Contains("__") && (!match.Success || match.Groups[1].Value!=Part(key)))
                        throw new InvalidDataException("Use unique IDs or part__RRGGBB__element.");
                    current=new List<Vector3>();
                    Objects.Add(key,current);
                    string color=match.Success ? match.Groups[2].Value : (string)colors?[key]??"aaaaaa";
                    if (!Regex.IsMatch(color,@"\A[0-9a-fA-F]{6}\z")) throw new InvalidDataException("Invalid RGB.");
                    Palette[key]=color.ToLowerInvariant();
                }
                else if (w[0]=="v" && w.Length==4)
                {
                    float Read(int i)=>float.Parse(w[i],CultureInfo.InvariantCulture);
                    var v=new Vector3(Read(1),Read(3),Read(2));
                    if (!(v.sqrMagnitude<1e12f)) throw new InvalidDataException("Invalid vertex.");
                    points.Add(v);
                }
                else if (w[0]=="f" && current!=null && w.Length>=4)
                {
                    Vector3 At(int i)=>points[int.Parse(w[i],CultureInfo.InvariantCulture)-1];
                    var a=At(1);
                    for (int i=2;i<w.Length-1;i++)
                    {
                        var b=At(i+1); var c=At(i);
                        if (Vector3.Cross(b-a,c-a).sqrMagnitude<1e-20f) continue;
                        if (++Triangles>500000) throw new InvalidDataException("Bob triangle budget exceeded.");
                        current.Add(a); current.Add(b); current.Add(c);
                    }
                }
                else throw new InvalidDataException("Unsupported Bob OBJ record: "+w[0]);
            }
            if (Objects.Count==0 || Objects.Count>4096) throw new InvalidDataException("Invalid object count.");
            foreach (var item in Objects)
            {
                if (item.Value.Count==0) throw new InvalidDataException("Empty object: "+item.Key);
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                writer.Write((string)Palette[item.Key]);
                foreach (var v in item.Value) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); }
                Stamps[item.Key]=BobCli.Hash(bytes.ToArray());
                // Signed tetrahedra about a nearby point reduce cancellation for small offset details.
                var triangle=item.Value;
                var origin=triangle[0];
                double volume=0;
                for (int i=0;i<triangle.Count;i+=3)
                    volume+=Vector3.Dot(triangle[i]-origin,Vector3.Cross(triangle[i+1]-origin,triangle[i+2]-origin));
                Volumes[item.Key]=volume/6;

            }
        }

        internal IEnumerable<string> Ids=>Objects.Keys.Select(Part).Distinct();
        internal string[] Slots(string id)=>Objects.Keys.Where(k=>Part(k)==id).Select(k=>(string)Palette[k])
            .Distinct().OrderBy(k=>k,StringComparer.Ordinal).ToArray();

        internal Mesh Build(string id,out string[] owners)
        {
            var slots=Slots(id);
            var vertices=new List<Vector3>();
            var colors=new List<Color32>();
            var labels=slots.Select(_=>new List<string>()).ToArray();
            var indices=slots.Select(_=>new List<int>()).ToArray();
            foreach (string name in Objects.Keys.Where(k=>Part(k)==id).OrderBy(k=>k,StringComparer.Ordinal))
            {
                string rgb=(string)Palette[name];
                ColorUtility.TryParseHtmlString("#"+rgb,out var color);
                var points=Objects[name];
                labels[Array.IndexOf(slots,rgb)].AddRange(Enumerable.Repeat(name,points.Count/3));
                indices[Array.IndexOf(slots,rgb)].AddRange(Enumerable.Range(vertices.Count,points.Count));
                vertices.AddRange(points);
                colors.AddRange(Enumerable.Repeat((Color32)color,points.Count));
            }
            owners=labels.SelectMany(x=>x).ToArray();
            var mesh=new Mesh { name=id,indexFormat=vertices.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.subMeshCount=slots.Length;
            for (int i=0;i<slots.Length;i++) mesh.SetTriangles(indices[i],i);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
