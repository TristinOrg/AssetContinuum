using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    // A palette belongs to one reviewed renderer and one mesh revision, never a global RGB search.
    internal sealed class UnityCharacterPigments
    {
        private readonly Renderer target;
        private readonly Mesh mesh;
        private readonly string path,revision;
        private readonly Color32[] colors;
        private readonly Vector3[] scopedPoints;
        private readonly Vector3 lower,upper;

        private static ArgumentException Error(string reason)=>new("shape.character.palette: "+reason);

        internal UnityCharacterPigments(GameObject root,JObject request)
        {
            var renderer=request["renderer"];
            if (renderer?.Type!=JTokenType.String || string.IsNullOrWhiteSpace(path=(string)renderer) || path.Length>512)
                throw Error("provide a relative renderer path or . for the root.");
            var matches=root.GetComponentsInChildren<Renderer>(true)
                .Where(r=>path=="." ? r.transform==root.transform :
                    AnimationUtility.CalculateTransformPath(r.transform,root.transform)==path).Take(2).ToArray();
            if (matches.Length!=1) throw Error("renderer is missing or ambiguous.");
            target=matches[0];
            if (target is SkinnedMeshRenderer skin) mesh=skin.sharedMesh;
            else if (target is MeshRenderer rigid && !rigid.additionalVertexStreams && !rigid.isPartOfStaticBatch)
                mesh=rigid.GetComponent<MeshFilter>()?.sharedMesh;
            if (!mesh || !mesh.isReadable || mesh.vertexCount is <1 or >1000000 ||
                !mesh.HasVertexAttribute(VertexAttribute.Color) ||
                mesh.GetVertexAttributeFormat(VertexAttribute.Color)!=VertexAttributeFormat.UNorm8 ||
                mesh.GetVertexAttributeDimension(VertexAttribute.Color)!=4)
                throw Error("expected one readable, unbatched RGBA32 mesh without extra vertex streams.");
            colors=mesh.colors32;
            revision=UnitySelectionStamp.MeshContent(mesh)+"."+UnitySelectionStamp.SkinContent(mesh);
            if (request["box"]!=null)
            {
                var box=request["box"] as JObject;
                UnityMeshEdit.Fields(box,"min","max");
                var min=UnityMeshEdit.Vector(box["min"]);
                var max=UnityMeshEdit.Vector(box["max"]);
                if (min.x>max.x || min.y>max.y || min.z>max.z)
                    throw Error("box min must not exceed max in mesh coordinates.");
                // Equal counts on opposite sides must not authorize each other's edits.
                var scope=Hash128.Compute(path);
                scope.Append(ref min);
                scope.Append(ref max);
                revision+="."+scope;
                lower=min;
                upper=max;
                scopedPoints=mesh.vertices;
            }
        }

        private static int Rgb(Color32 c)=>(c.r<<16)|(c.g<<8)|c.b;

        private bool Selected(int index)
        {
            if (scopedPoints==null) return true;
            var p=scopedPoints[index];
            return p.x>=lower.x && p.x<=upper.x && p.y>=lower.y && p.y<=upper.y &&
                p.z>=lower.z && p.z<=upper.z;
        }

        internal JObject Inspect()
        {
            var points=scopedPoints ?? mesh.vertices;
            var entries=Enumerable.Range(0,colors.Length).Where(Selected)
                .GroupBy(i=>Rgb(colors[i])).OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key).ToArray();
            return new JObject { ["mode"]="character", ["action"]="palette", ["applied"]=false,
                ["renderer"]=path, ["revision"]=revision, ["vertices"]=colors.Length,
                ["selectedVertices"]=entries.Sum(g=>g.Count()), ["distinct"]=entries.Length,
                ["colors"]=new JArray(entries.Take(64).Select(g=>
                {
                    var min=points[g.First()];
                    var max=min;
                    foreach (int i in g)
                    {
                        min=Vector3.Min(min,points[i]);
                        max=Vector3.Max(max,points[i]);
                    }
                    return new JObject { ["rgb"]="#"+g.Key.ToString("X6"), ["count"]=g.Count(),
                        ["min"]=UnityMeshRegions.Vec(min), ["max"]=UnityMeshRegions.Vec(max) };
                })) };
        }

        internal UnityCharacterReview.PaintCheck Review(JObject edit)
        {
            if (edit["viewLimits"]!=null)
                return new UnityCharacterReview.PaintCheck(target,mesh,edit["viewLimits"],edit["frontAxis"]);
            if (edit["frontAxis"]!=null) throw Error("frontAxis requires viewLimits.");
            return null;
        }

        internal JObject Apply(JObject edit,UnityCharacterGeometry geometry)
        {
            if (edit.Properties().Any(p=>p.Name is not ("kind" or "renderer" or "box" or "revision" or "from" or "to" or "expectedCount" or "viewLimits" or "frontAxis")))
                throw Error("unexpected vertexTint field.");
            if (edit["revision"]?.Type!=JTokenType.String || (string)edit["revision"]!=revision)
                throw new InvalidOperationException("shape.character.palette: surface or selection changed. Review the current palette.");
            Color32 Parse(string field)
            {
                if (edit[field]?.Type!=JTokenType.String || (string)edit[field] is not { Length:7 } text ||
                    text[0]!='#' || !ColorUtility.TryParseHtmlString(text,out var value))
                    throw Error("supply #RRGGBB colors.");
                return value;
            }
            int from=Rgb(Parse("from"));
            var to=Parse("to");
            if (Rgb(to)==from) throw Error("choose a different color.");
            int count=0;
            for (int i=0;i<colors.Length;i++)
            {
                if (!Selected(i) || Rgb(colors[i])!=from) continue;
                colors[i]=new Color32(to.r,to.g,to.b,colors[i].a);
                count++;
            }
            if (count==0 || edit["expectedCount"]?.Type!=JTokenType.Integer || (double)edit["expectedCount"]!=count)
                throw Error("expectedCount must match the reviewed nonzero RGB count.");
            var copy=Object.Instantiate(mesh);
            try
            {
                copy.name=mesh.name;
                copy.colors32=colors;
                // Unity replays the creation snapshot on Redo. Register the finished copy.
                Undo.RegisterCreatedObjectUndo(copy,"Copy vertex colors");
            }
            catch
            {
                Object.DestroyImmediate(copy);
                throw;
            }
            Component owner=target is SkinnedMeshRenderer ? target : target.GetComponent<MeshFilter>();
            Undo.RegisterCompleteObjectUndo(owner,"Replace vertex colors");
            if (target is SkinnedMeshRenderer skin) skin.sharedMesh=copy;
            else ((MeshFilter)owner).sharedMesh=copy;
            if (PrefabUtility.IsPartOfPrefabInstance(owner)) PrefabUtility.RecordPrefabInstancePropertyModifications(owner);
            if (!copy.colors32.SequenceEqual(colors) || UnitySelectionStamp.SkinContent(mesh)!=UnitySelectionStamp.SkinContent(copy))
                throw new InvalidOperationException("shape.character.palette: copy failed verification.");
            geometry.TrackColorCopy(target,mesh,copy);
            return new JObject { ["kind"]="vertexTint", ["renderer"]=path, ["changedVertices"]=count,
                ["from"]=edit["from"], ["to"]=edit["to"] };
        }
    }
}
