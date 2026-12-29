using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Eye-registered observations on paired material portraits. No expression classifier.</summary>
    public static class UnityCharacterAppearance
    {
        // Same bottom-up RGB sheet as UnityCharacterComparison. Row two (the heat map)
        // is deliberately ignored, so measurement is independent of display formatting.
        internal sealed class Sheet
        {
            internal readonly int Size,Front;
            internal readonly Vector2[,] Left,Right;
            internal readonly float[] Spacing=new float[2];
            internal readonly string Issue;
            private readonly Color32[] full,clear;
            private readonly int stride;

            internal Sheet(Color32[] data,int size,JArray views,Vector2[,] left,Vector2[,] right,Color32[] revealed)
            {
                bool Valid(Vector2[,] eyes)=>eyes!=null && eyes.GetLength(0)==2 && eyes.GetLength(1)==views.Count;
                if (size is <64 or >1024 || views==null || views.Count is <1 or >8 ||
                    views.Any(v=>v.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)v)) ||
                    views.Select(v=>(string)v).Distinct().Count()!=views.Count ||
                    data==null || data.Length!=size*size*views.Count*3 ||
                    revealed!=null && revealed.Length!=data.Length || !Valid(left) || !Valid(right))
                    throw new ArgumentException("shape.character.appearance: expected paired portrait sheets and two rows of projected eyes.");
                Size=size;
                stride=size*views.Count;
                full=data;
                clear=revealed;
                Left=left;
                Right=right;
                Front=Array.IndexOf(views.Select(v=>(string)v).ToArray(),"front");
                if (Front<0) { Issue="missingFrontView"; return; }
                for (int row=0;row<2;row++)
                {
                    if (!Calibrated(row,Front)) { Issue="missingOrClippedEyes"; return; }
                    var axis=right[row,Front]-left[row,Front];
                    float distance=Spacing[row]=axis.magnitude;
                    if (distance<24 || distance>size*.55f) { Issue="unresolvedEyeSpacing"; return; }
                    if (Mathf.Abs(axis.y)>.4f*distance) { Issue="excessiveEyeLineTilt"; return; }
                }
                if (Mathf.Sign(left[0,Front].x-right[0,Front].x)!=Mathf.Sign(left[1,Front].x-right[1,Front].x))
                    Issue="reversedEyeOrder";
            }

            internal bool Calibrated(int row,int pane)
            {
                bool Inside(Vector2 p)=>p.x>0 && p.y>0 && p.x<Size && p.y<Size;
                return Inside(Left[row,pane]) && Inside(Right[row,pane]);
            }

            internal Vector2 Center(int row,int pane)=>(Left[row,pane]+Right[row,pane])*.5f;

            internal int Index(int row,int pane,int x,int y)=>((2-row)*Size+y)*stride+pane*Size+x;
            internal Color32 Full(int i)=>full[i];
            internal Color32 Clear(int i)=>(clear??full)[i];
            internal bool HairSignal(int i)=>clear!=null && Difference(full[i],clear[i])>=Threshold;
        }

        internal const int Threshold=12;
        internal static int Difference(Color32 a,Color32 b)=>
            Math.Max(Math.Abs(a.r-b.r),Math.Max(Math.Abs(a.g-b.g),Math.Abs(a.b-b.b)));

        // Vertical spans are measured per column. A sloping thin stroke still counts as
        // thin, unlike a single bounding box around all dark pixels.
        private static JObject Marks(int[] luma,int width,int height,float range)
        {
            var sorted=(int[])luma.Clone();
            Array.Sort(sorted);
            int bright=sorted[sorted.Length*85/100];
            int contrast=bright-sorted[sorted.Length*2/100];
            var result=new JObject { ["contrast8"]=contrast };
            if (contrast<20) { result["reason"]="lowContrast"; return result; }
            int threshold=bright-Math.Max(16,contrast*2/5);
            var spans=new List<int>();
            int count=0,edgeColumns=0;
            float center=0;
            for (int x=0;x<width;x++)
            {
                int bottom=height,top=-1;
                for (int y=0;y<height;y++)
                {
                    if (luma[y*width+x]>threshold) continue;
                    bottom=Math.Min(bottom,y);
                    top=y;
                    count++;
                    center+=y+.5f;
                }
                if (top>=bottom) spans.Add(top-bottom+1);
                if (bottom==0 || top==height-1) edgeColumns++;
            }
            if (spans.Count<width*.18f || count>luma.Length*.65f)
            {
                result["reason"]="sparseOrSaturatedMarks";
                return result;
            }
            if (edgeColumns*4>=spans.Count)
            {
                result["reason"]="clippedMarks";
                return result;
            }
            spans.Sort();
            result["height"]=range*spans[(spans.Count-1)*3/4]/height;
            result["centerY"]=range*(center/count/height-.5f);
            result["darkFraction"]=(float)count/luma.Length;
            return result;
        }

        /// <summary>Eye coordinates are anatomical left/right, [subject, view], in per-pane pixels
        /// measured from the lower left. A second sheet omits only the selected hair surfaces.</summary>
        public static JObject Measure(Color32[] sheet,int size,JArray views,Vector2[,] leftEyes,
            Vector2[,] rightEyes,Color32[] revealed=null)
        {
            var input=new Sheet(sheet,size,views,leftEyes,rightEyes,revealed);
            bool isolated=revealed!=null;
            var report=new JObject { ["available"]=false,["selectedHairExcluded"]=isolated,
                ["view"]="front",["threshold8"]=Threshold,["units"]="front eye spacing, positive Y up",
                ["limits"]="Projected eyes register approximate windows. Dark strokes can include texture and lighting. Hair signal is visible RGB change, not geometric coverage. No emotion or blink classification." };
            if (input.Issue!=null) { report["reason"]=input.Issue; return report; }
            int front=input.Front;
            float resolution=Mathf.Min(input.Spacing[0],input.Spacing[1]);
            int scale=Mathf.Min(192,Mathf.FloorToInt(resolution));
            float sensitivity=Mathf.Max(.035f,2f/scale);
            report["eyeSpacingPixels"]=new JArray(input.Spacing);
            report["markSensitivity"]=sensitivity;
            report["hairFractionSensitivity"]=.04f;
            if (isolated) report["comparisonLimits"]="At least 4 samples and 4% of the window. Signals compare rendered pixels, not physical coverage or expression intent.";
            var regions=new JObject();
            var cues=new JObject();
            int measured=0;
            void Region(string key,Vector2[,] anchor,float elevation,float spanX,float spanY,bool eye=false)
            {
                int w=Mathf.CeilToInt(scale*spanX),h=Mathf.CeilToInt(scale*spanY);
                var entry=new JObject { ["available"]=false,["size"]=new JArray(spanX,spanY) };
                regions[key]=entry;
                var boxes=new JArray();
                var samples=new Color32[w*h];
                var composite=isolated ? new Color32[w*h] : null;
                var marks=new JObject[2];
                var affected=new float[2];
                int changed=0;
                int onlyFull=0,onlyClear=0,both=0,gained=0,lost=0;
                long error=0;
                for (int row=0;row<2;row++)
                {
                    var axis=rightEyes[row,front]-leftEyes[row,front];
                    if (axis.x<0) axis=-axis;
                    var up=new Vector2(-axis.y,axis.x);
                    var center=(anchor==null ? input.Center(row,front) : anchor[row,front])+elevation*up;
                    boxes.Add(new JArray(center.x,center.y));
                    var luma=new int[w*h];
                    int hair=0,visible=0;
                    var background=input.Clear(input.Index(row,front,0,size-1));
                    bool uniform=Difference(background,input.Clear(input.Index(row,front,size-1,size-1)))<Threshold;
                    for (int y=0;y<h;y++)
                    for (int x=0;x<w;x++)
                    {
                        var p=center+axis*(((x+.5f)/w-.5f)*spanX)+up*(((y+.5f)/h-.5f)*spanY);
                        int px=Mathf.FloorToInt(p.x),py=Mathf.FloorToInt(p.y);
                        if (px<0 || px>=size || py<0 || py>=size)
                        {
                            entry["reason"]="clippedWindow";
                            return;
                        }
                        int i=input.Index(row,front,px,py),j=y*w+x;
                        bool signal=input.HairSignal(i);
                        if (signal) hair++;
                        var c=input.Clear(i);
                        if (Difference(c,background)>=Threshold) visible++;
                        luma[j]=(299*c.r+587*c.g+114*c.b)/1000;
                        if (row==0)
                        {
                            samples[j]=c;
                            if (isolated) composite[j]=input.Full(i);
                        }
                        else
                        {
                            var a=samples[j];
                            error+=Math.Abs(a.r-c.r)+Math.Abs(a.g-c.g)+Math.Abs(a.b-c.b);
                            bool revealedChange=Difference(a,c)>=Threshold;
                            if (revealedChange) changed++;
                            if (!isolated) continue;
                            bool visibleChange=Difference(composite[j],input.Full(i))>=Threshold;
                            if (visibleChange && revealedChange) both++;
                            else if (visibleChange) onlyFull++;
                            else if (revealedChange) onlyClear++;
                            bool previous=Difference(composite[j],a)>=Threshold;
                            if (!previous && signal) gained++;
                            if (previous && !signal) lost++;
                        }
                    }
                    if (isolated && uniform && visible<w*h*.05f)
                    {
                        entry["reason"]="missingRevealedFaceEvidence";
                        return;
                    }
                    affected[row]=(float)hair/(w*h);
                    if (isolated) marks[row]=Marks(luma,w,h,spanY);
                }
                measured++;
                entry["available"]=true;
                entry["centersPixelsBottomLeft"]=boxes;
                entry["meanAbsoluteRgb"]=error/(765d*w*h);
                entry["changedFraction"]=(float)changed/(w*h);
                if (!isolated) return;
                entry["baseline"]=marks[0];
                entry["candidate"]=marks[1];
                entry["hairSignalFraction"]=new JArray(affected);
                float hairDelta=affected[1]-affected[0];
                entry["hairSignalDelta"]=hairDelta;
                float Fraction(int count)=>(float)count/(w*h);
                bool Significant(int count)=>count>=4 && Fraction(count)>=.04f;
                // A fringe can move across an eye while covering the same total area.
                // Keep both directions and distinguish a change only visible under it.
                string movement=Significant(gained-lost) ? "more" : Significant(lost-gained) ? "less" :
                    Significant(gained+lost) ? "redistributed" : "stable";
                string change=Significant(onlyFull+both) ?
                    Significant(onlyClear+both) ? "bothPasses" : "compositeOnly" :
                    Significant(onlyClear+both) ? "revealedOnly" : "belowThreshold";
                entry["comparison"]=new JObject {
                    ["change"]=change,["hairSignal"]=movement,
                    ["compositeOnlyFraction"]=Fraction(onlyFull),["revealedOnlyFraction"]=Fraction(onlyClear),
                    ["bothFraction"]=Fraction(both),["gainedHairFraction"]=Fraction(gained),
                    ["lostHairFraction"]=Fraction(lost) };
                string trend="unresolved";
                if (marks.All(m=>m["height"]!=null))
                {
                    float delta=(float)marks[1]["height"]-(float)marks[0]["height"];
                    entry["heightDelta"]=delta;
                    entry["centerYDelta"]=(float)marks[1]["centerY"]-(float)marks[0]["centerY"];
                    trend=delta<=-sensitivity ? "narrower" : delta>=sensitivity ? "wider" : "stable";
                }
                if (eye) cues[key]=new JObject { ["markHeight"]=trend,["hairSignal"]=movement,["change"]=change };
            }

            foreach (bool left in new[]{true,false})
            {
                string side=left ? "left" : "right";
                var eyes=left ? leftEyes : rightEyes;
                Region(side+"Eye",eyes,-.025f,.66f,.38f,true);
                Region(side+"Brow",eyes,.275f,.72f,.22f);
            }
            Region("mouth",null,-.665f,.92f,.49f);
            report["available"]=measured>0;
            report["regions"]=regions;
            if (measured==0) report["reason"]=regions.Values().Any(r=>(string)r["reason"]=="missingRevealedFaceEvidence")
                ? "missingRevealedFaceEvidence" : "clippedWindows";
            if (isolated) report["eyeCues"]=cues;
            else report["cueUnavailable"]="supplyPairedHairExclusion";
            return report;
        }
    }
}
