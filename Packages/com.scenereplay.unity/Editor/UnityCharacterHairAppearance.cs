using System;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityCharacterAppearance;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Observable crown extent, gaps and small fragments in registered portrait views.</summary>
    public static class UnityCharacterHairAppearance
    {
        private const float LowerEdge=-.35f;

        // Flood the private binary mask once. Diagonal neighbours belong to one
        // component so an anti-aliased diagonal tuft is not counted as many islands.
        private static int TinyIslands(bool[] mask,int size,int area,int threshold)
        {
            int small=0;
            var queue=new int[area];
            for (int i=0;i<mask.Length;i++)
            {
                if (!mask[i]) continue;
                mask[i]=false;
                queue[0]=i;
                int tail=1;
                for (int head=0;head<tail;head++)
                {
                    int x=queue[head]%size,y=queue[head]/size;
                    for (int yy=Math.Max(0,y-1);yy<=Math.Min(size-1,y+1);yy++)
                    for (int xx=Math.Max(0,x-1);xx<=Math.Min(size-1,x+1);xx++)
                    {
                        int index=yy*size+xx;
                        if (!mask[index]) continue;
                        mask[index]=false;
                        queue[tail++]=index;
                    }
                }
                if (tail<=threshold) small++;
            }
            return small;
        }

        private static JObject Profile(Sheet input,int row,int pane,bool selected)
        {
            JObject Skip(string reason)=>new() { ["reason"]=reason };
            if (!input.Calibrated(row,pane)) return Skip("missingOrClippedEyes");
            int size=input.Size;
            var center=input.Center(row,pane);
            float spacing=input.Spacing[row];
            int bottom=Mathf.FloorToInt(center.y+LowerEdge*spacing);
            if (bottom<0) return Skip("clippedEyeBand");
            var background=input.Full(input.Index(row,pane,0,size-1));
            if (!selected && Difference(background,input.Full(input.Index(row,pane,size-1,size-1)))>=Threshold)
                return Skip("uncertainBackground");

            var mask=new bool[size*size];
            var columns=new int[size];
            var rows=new int[size];
            var widths=new int[size];
            int shortLimit=Math.Max(1,Mathf.RoundToInt(.035f*spacing));
            int area=0,occupied=0,split=0,segments=0,thin=0;
            for (int y=bottom;y<size;y++)
            {
                int first=size,last=-1,runs=0,length=0;
                for (int x=0;x<size;x++)
                {
                    int i=input.Index(row,pane,x,y);
                    bool active=selected ? input.HairSignal(i) : Difference(input.Full(i),background)>=Threshold;
                    if (!active)
                    {
                        if (length>0 && length<=shortLimit) thin++;
                        length=0;
                        continue;
                    }
                    if (y==size-1 || x==0 || x==size-1) return Skip("clippedCrown");
                    if (length++==0) runs++;
                    first=Math.Min(first,x);
                    last=x;
                    rows[y]++;
                    columns[x]++;
                    area++;
                    mask[y*size+x]=true;
                }
                if (runs==0) continue;
                segments+=runs;
                occupied++;
                if (runs>1) split++;
                widths[y]=last-first+1;
            }
            if (area<Math.Max(16,.025f*spacing*spacing) || occupied<4)
                return Skip(selected ? "insufficientHairSignal" : "insufficientHeadSignal");

            // Ignore the outermost 1% of signal mass for extent only. Flecks are
            // still counted separately and do not inflate the reported crown height.
            int Edge(int[] histogram,int start,int step)
            {
                int remaining=area/100;
                for (int i=start;i>=0 && i<size;i+=step)
                    if ((remaining-=histogram[i])<0) return i;
                return start;
            }
            int left=Edge(columns,0,1),right=Edge(columns,size-1,-1);
            int top=Edge(rows,size-1,-1);
            var profile=new JArray();
            for (int k=0;k<6;k++)
            {
                int y=Mathf.FloorToInt(center.y+.25f*k*spacing);
                if (y>=size || widths[y]==0) profile.Add(JValue.CreateNull());
                else profile.Add(widths[y]/spacing);
            }
            int tinyLimit=Math.Max(2,Mathf.RoundToInt(.002f*spacing*spacing));
            return new JObject { ["pixels"]=area,["area"]=area/(spacing*spacing),
                ["crownHeight"]=(top+1-center.y)/spacing,["width"]=(right+1-left)/spacing,
                ["centerX"]=((left+right+1)*.5f-center.x)/spacing,["profileWidths"]=profile,
                ["splitRowFraction"]=(float)split/occupied,["shortRunFraction"]=(float)thin/segments,
                ["tinyIslands"]=TinyIslands(mask,size,area,tinyLimit),
                ["shortRunPixels"]=shortLimit,["tinyIslandPixels"]=tinyLimit,["crossesLowerEdge"]=rows[bottom]>0 };
        }

        /// <summary>Same sheet and calibrated eye inputs as UnityCharacterAppearance.Measure.
        /// Without a paired exclusion image only the visible head envelope can be observed.</summary>
        public static JObject Measure(Color32[] sheet,int size,JArray views,Vector2[,] leftEyes,
            Vector2[,] rightEyes,Color32[] revealed=null)
        {
            var input=new Sheet(sheet,size,views,leftEyes,rightEyes,revealed);
            bool selected=revealed!=null;
            var results=new JArray();
            var report=new JObject { ["available"]=false,["views"]=results,["threshold8"]=Threshold,
                ["signal"]=selected ? "selectedHairRgbDifference" : "headEnvelope",
                ["units"]="front eye spacing, pane X right, Y up",["lowerEdge"]=LowerEdge,
                ["profileY"]=new JArray(0,.25,.5,.75,1,1.25),
                ["limits"]="Upper portrait only. Extents use 1% mass trimming. Surface colour, transparency, lighting and resolution affect gaps and fragments. No strand count or aesthetic rating." };
            if (input.Issue!=null) { report["reason"]=input.Issue; return report; }
            float tolerance=2f/Mathf.Min(input.Spacing[0],input.Spacing[1]);
            report["extentSensitivity"]=tolerance;
            for (int pane=0;pane<views.Count;pane++)
            {
                var a=Profile(input,0,pane,selected);
                var b=Profile(input,1,pane,selected);
                var row=new JObject { ["view"]=views[pane],["available"]=false,["baseline"]=a,["candidate"]=b };
                results.Add(row);
                if (a["reason"]!=null || b["reason"]!=null) continue;
                report["available"]=row["available"]=true;
                var delta=new JObject();
                foreach (string key in new[]{"area","width","centerX","crownHeight","splitRowFraction","shortRunFraction","tinyIslands"})
                    delta[key]=(float)b[key]-(float)a[key];
                row["delta"]=delta;
                string Trend(string key,string less,string more)=>
                    (float)delta[key]<=-tolerance ? less : (float)delta[key]>=tolerance ? more : "stable";
                row["heightTrend"]=Trend("crownHeight","lower","higher");
                row["widthTrend"]=Trend("width","narrower","wider");
            }
            if (!(bool)report["available"]) report["reason"]="noComparableViews";
            return report;
        }
    }
}
