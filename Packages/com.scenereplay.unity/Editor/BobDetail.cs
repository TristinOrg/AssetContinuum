using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityVisualReference;

namespace SceneReplay.Unity.Editor
{
    // This compares unlit base colors, not the editor's lit beauty pass.
    internal sealed class BobDetail
    {
        readonly int view,n,left,bottom,right,top;
        readonly Color32[] target;
        readonly bool[] mask;

        internal BobDetail(Target frame,JObject spec)
        {
            Fields(spec,"view","rect","png");
            view=Array.IndexOf(Names,(string)spec["view"]);
            if (view<0 || frame.Masks[view]==null || spec["rect"] is not JArray rect || rect.Count!=4)
                throw new ArgumentException("Specify a training view and fixed normalized detail rectangle.");
            n=frame.resolution;
            mask=frame.Masks[view];
            int Axis(int i)=>(int)(Number(rect[i],0,1)*n);
            left=Axis(0); bottom=Axis(1); right=Axis(2); top=Axis(3);
            var image=ReadPixels(spec["png"]);
            int width=(int)Math.Sqrt(image.Length);
            target=new Color32[n*n];
            for (int y=bottom;y<top;y++)
            for (int x=left;x<right;x++)
                target[x+y*n]=image[Sample(x,width,n)+width*Sample(y,width,n)];
        }

        // A better average cannot justify worse color fidelity or worse edge contrast.
        internal static string Regression(JObject before,JObject after)
        {
            if (before["detail"]==null) return null;
            var a=before["detail"];
            var b=after["detail"];
            if ((double)b["rgbMae255"]>(double)a["rgbMae255"]) return "color";
            if ((double)b["edgeContrastMae"]>(double)a["edgeContrastMae"]) return "contrast";
            if ((double)b["score"]<(double)a["score"]) return "coverage";
            return null;
        }

        static float Distance(Color32 a,Color32 b)=>
            (Math.Abs(a.r-b.r)+Math.Abs(a.g-b.g)+Math.Abs(a.b-b.b))/765f;

        internal Evaluation Evaluate(BobAssembly assembly,Target frame)
        {
            var render=new UnityReviewRender(assembly.Root,n,true);
            var paints=new Color32[render.Count][];
            var elements=new string[render.Count][];
            for (int i=0;i<render.Count;i++)
            {
                var renderer=render.RendererAt(i);
                var mesh=renderer.GetComponent<MeshFilter>().sharedMesh;
                elements[i]=assembly.ElementIds[mesh];
                var materials=renderer.sharedMaterials;
                var rgb=new List<Color32>();
                for (int slot=0;slot<mesh.subMeshCount;slot++)
                {
                    var m=materials[slot];
                    if (!m || !m.HasProperty("_BaseColor") && !m.HasProperty("_Color"))
                        throw new InvalidOperationException("Missing base color on detail material.");
                    var color=m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : m.GetColor("_Color");
                    if (m.mainTexture || color.a<.999f)
                        throw new InvalidOperationException("Detail comparison requires opaque flat paint.");
                    rgb.AddRange(Enumerable.Repeat((Color32)color,(int)mesh.GetIndexCount(slot)/3));
                }
                paints[i]=rgb.ToArray();
            }

            var actual=new Color32[n*n];
            var owners=new string[n*n];
            render.DetailView=view;
            render.DetailPixel=(index,part,face)=>{
                actual[index]=paints[part][face];
                owners[index]=elements[part][face];
            };
            var result=frame.Evaluate(render);
            render.DetailPixel=null;
            var errors=new Dictionary<string,double>();
            int common=0,union=0,edges=0;
            double colors=0,gradient=0;
            bool Shared(int i)=>mask[i] && owners[i]!=null;
            for (int y=bottom;y<top;y++)
            for (int x=left;x<right;x++)
            {
                int i=x+y*n;
                if (mask[i] || owners[i]!=null) union++;
                if (!Shared(i)) continue;
                if (target[i].a<128) throw new ArgumentException("Transparent reference foreground.");
                common++;
                double error=Distance(target[i],actual[i]);
                colors+=error;
                void Edge(int j)
                {
                    if (!Shared(j)) return;
                    double e=Math.Abs(Distance(target[i],target[j])-Distance(actual[i],actual[j]));
                    gradient+=e;
                    error+=e;
                    edges++;
                }
                if (x>left) Edge(i-1);
                if (y>bottom) Edge(i-n);
                errors.TryGetValue(owners[i],out double prior);
                errors[owners[i]]=prior+error;
            }
            if (common<8 || edges==0) throw new ArgumentException("Insufficient detail overlap.");
            var cost=(colors/common+gradient/edges)*.5;
            result.Report["detail"]=new JObject {
                ["view"]=Names[view],["sharedPixels"]=common,["rgbMae255"]=255*colors/common,
                ["edgeContrastMae"]=gradient/edges,["elementErrors"]=JObject.FromObject(errors),
                ["score"]=(1-cost)*common/union };
            return result;
        }
    }
}
