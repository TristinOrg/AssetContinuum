using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Calibrated world-space silhouettes. Mask rows follow Unity's bottom-up texture convention.</summary>
    public static class UnityVisualReference
    {
        internal const int Size=160;
        internal const int ChannelThreshold=8;

        internal static bool RgbChanged(Color32 a,Color32 b)=>
            Math.Abs(a.r-b.r)>=ChannelThreshold || Math.Abs(a.g-b.g)>=ChannelThreshold ||
            Math.Abs(a.b-b.b)>=ChannelThreshold;

        internal static readonly string[] Names={"iso","front","top","right"};
        private static readonly byte[] Signature={137,80,78,71,13,10,26,10};
        private static readonly int[] Horizontal={-1,0,0,2}, Vertical={-1,1,2,1};

        internal static float Number(JToken value,float min,float max)
        {
            if (value?.Type is not (JTokenType.Float or JTokenType.Integer) ||
                !float.IsFinite((float)value) || (float)value<min || (float)value>max)
                throw new ArgumentException($"shape.vision.range: expected a finite number in [{min},{max}].");
            return (float)value;
        }

        internal static void Fields(JObject doc,params string[] names)
        {
            if (doc==null || doc.Properties().Any(p=>!names.Contains(p.Name)) ||
                doc["review"]!=null && doc["review"].Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.vision.request: unexpected fields or review type.");
        }

        private static string Encode(Color32[] pixels,int size)
        {
            var texture=new Texture2D(size,size,TextureFormat.RGBA32,false);
            try
            {
                texture.SetPixels32(pixels);
                return Convert.ToBase64String(texture.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(texture); }
        }

        internal static Color32[] ReadPixels(JToken token)
        {
            if (token?.Type!=JTokenType.String || ((string)token).Length>480000)
                throw new ArgumentException("shape.vision.png: use a base64 PNG.");
            byte[] bytes;
            try { bytes=Convert.FromBase64String((string)token); }
            catch (FormatException) { throw new ArgumentException("shape.vision.png: invalid base64."); }
            int Read(int at)=>(bytes[at]<<24)|(bytes[at+1]<<16)|(bytes[at+2]<<8)|bytes[at+3];
            if (bytes.Length<33 || !bytes.Take(8).SequenceEqual(Signature) || Read(8)!=13 ||
                Read(12)!=0x49484452 || Read(16)!=Read(20) || Read(16)<64 || Read(16)>1024)
                throw new ArgumentException("shape.vision.png: supply square 64 to 1024 px PNG masks.");
            int n=Read(16);
            var texture=new Texture2D(2,2,TextureFormat.RGBA32,false);
            try
            {
                if (!texture.LoadImage(bytes) || texture.width!=n || texture.height!=n)
                    throw new ArgumentException("shape.vision.png: invalid image.");
                return texture.GetPixels32();
            }
            finally { Object.DestroyImmediate(texture); }
        }

        internal static int Sample(int i,int n,int resolution)=>(2*i+1)*n/(2*resolution);

        private static bool[] Decode(JToken token,string foreground,int resolution)
        {
            var pixels=ReadPixels(token);
            int n=(int)Math.Sqrt(pixels.Length);
            bool alpha=foreground=="alpha" || foreground=="auto" && pixels.Any(p=>p.a<128);
            var mask=new bool[resolution*resolution];
            for (int i=0;i<mask.Length;i++)
            {
                var p=pixels[Sample(i%resolution,n,resolution)+n*Sample(i/resolution,n,resolution)];
                bool light=299*p.r+587*p.g+114*p.b>=128000;
                mask[i]=p.a>=128 && (alpha || light!=(foreground=="dark"));
            }
            CheckMask(mask,resolution);
            return mask;
        }

        private static void CheckMask(bool[] mask,int resolution=Size)
        {
            if (mask.Count(v=>v)<8)
                throw new ArgumentException("shape.vision.empty: use masks with at least eight foreground samples.");
            for (int i=0;i<resolution;i++)
                if (mask[i] || mask[(resolution*resolution)-resolution+i] || mask[i*resolution] || mask[i*resolution+resolution-1])
                    throw new ArgumentException("shape.vision.border: keep a background margin around each view.");
        }

        internal sealed class Target
        {
            internal readonly Vector3 Center;
            internal readonly float Span;
            internal readonly bool[][] Masks=new bool[Names.Length][];
            internal readonly JObject Constraints;

            internal readonly int resolution;
            internal Target(JObject doc,int resolution=Size)
            {
                if (resolution<128 || resolution>512) throw new ArgumentOutOfRangeException(nameof(resolution));
                this.resolution=resolution;
                Fields(doc,"center","span","views","foreground");
                if (doc["center"] is not JArray xyz || xyz.Count!=3 || doc["views"] is not JObject views ||
                    views.Properties().Count(p=>Names.Skip(1).Contains(p.Name))<2)
                    throw new ArgumentException("shape.vision.views: supply a world center and at least two of front, top, right.");
                Fields(views,Names);
                string fg=(string)doc["foreground"]??"auto";
                if (fg is not ("auto" or "white" or "dark" or "alpha"))
                    throw new ArgumentException("shape.vision.foreground: use auto, white, dark or alpha.");
                float Axis(int i)=>Number(xyz[i],-1000000,1000000);
                Center=new Vector3(Axis(0),Axis(1),Axis(2));
                Span=Number(doc["span"],0.0001f,1000000);
                for (int k=0;k<Names.Length;k++)
                    if (views[Names[k]]!=null) Masks[k]=Decode(views[Names[k]],fg,resolution);
                Constraints=Reconstruct(Masks);
            }

            // Orthographic extrema provide two independent observations of each axis with all three views.
            private JObject Reconstruct(bool[][] masks)
            {
                var sum=Vector3.zero;
                var count=Vector3.zero;
                var lengths=Vector3.zero;
                var firstMin=Vector3.zero;
                var firstMax=Vector3.zero;
                float mismatch=0;
                void Add(int axis,int left,int right)
                {
                    if (count[axis]>0)
                        mismatch=Mathf.Max(mismatch,Mathf.Abs(firstMin[axis]-left),Mathf.Abs(firstMax[axis]-right));
                    firstMin[axis]=left;
                    firstMax[axis]=right;
                    sum[axis]+=(left+right+1-resolution)*0.5f;
                    lengths[axis]+=right-left+1;
                    count[axis]++;
                }
                for (int k=1;k<Names.Length;k++)
                {
                    if (masks[k]==null) continue;
                    var rect=Box(masks[k],resolution);
                    Add(Horizontal[k],rect.xMin,rect.xMax-1);
                    Add(Vertical[k],rect.yMin,rect.yMax-1);
                }
                var limited=new JArray();
                for (int i=0;i<3;i++)
                {
                    // One pixel spans at least a quarter of this silhouette dimension.
                    if (lengths[i]<=4*count[i]) limited.Add("xyz"[i].ToString());
                    sum[i]=Center[i]+sum[i]*Span/(resolution*count[i]);
                    lengths[i]*=Span/(resolution*count[i]);
                }
                var result=new JObject { ["center"]=Vec(sum),["size"]=Vec(lengths),["observations"]=Vec(count),
                    ["worldUnitsPerPixel"]=Span/resolution,["maxDisagreementPixels"]=mismatch };
                if (limited.Count>0) result["lowResolutionAxes"]=limited;
                return result;
            }

            internal Evaluation Evaluate(UnityReviewRender render)=>Score(render,render.Calibrated(Center,Span));

            // Re-use the measured projection only for another subset of views in the same camera frame.
            internal Evaluation Rescore(Evaluation observed,Target frame)
            {
                if (resolution!=frame.resolution || !Center.Equals(frame.Center) || Span!=frame.Span)
                    throw new ArgumentException("shape.vision.frame: calibration changed.");
                return Score(observed.Render,observed.Masks);
            }

            private Evaluation Score(UnityReviewRender render,bool[][] masks)
            {
                var byView=new JObject();
                var scores=new float[4];
                int active=0;
                float total=0,minimum=1;
                bool clipped=false;
                for (int k=0;k<Names.Length;k++)
                {
                    if (Masks[k]==null) continue;
                    active++;
                    int overlap=0,extra=0,missing=0;
                    for (int i=0;i<(resolution*resolution);i++)
                    {
                        if (masks[k][i])
                        {
                            if (Masks[k][i]) overlap++;
                            else extra++;
                        }
                        else if (Masks[k][i]) missing++;
                    }
                    float score=(float)overlap/(overlap+extra+missing);
                    total+=score;
                    minimum=Mathf.Min(minimum,score);
                    scores[k]=score;
                    clipped|=render.Clipped[k];
                    var expected=Box(Masks[k],resolution);
                    var visible=Box(masks[k],resolution);
                    byView[Names[k]]=new JObject { ["iou"]=score,["missingPixels"]=missing,["extraPixels"]=extra,
                        ["clipped"]=render.Clipped[k],["targetBox"]=Rect(expected),["observedBox"]=Rect(visible),
                        ["offsetPixels"]=new JArray(expected.center.x-visible.center.x,expected.center.y-visible.center.y) };
                }
                float mean=total/active;
                var report=new JObject { ["meanIoU"]=mean,["minIoU"]=minimum,["score"]=0.7f*mean+0.3f*minimum,
                    ["clipped"]=clipped,["views"]=byView,["constraints"]=Constraints,["resolution"]=resolution };
                return new Evaluation(report,scores,render,masks);
            }

            internal JObject Review(Evaluation value)
            {
                var diff=new Color32[4*(resolution*resolution)];
                for (int k=0;k<4;k++)
                for (int i=0;i<(resolution*resolution);i++)
                {
                    int x=i%resolution+resolution*(k%2), y=i/resolution+resolution*(1-k/2);
                    bool actual=value.Masks[k][i];
                    diff[x+2*resolution*y]=Masks[k]==null ? new Color32(48,55,65,255) :
                        Masks[k][i] ? actual ? new Color32(169,182,193,255) : new Color32(46,126,216,255) :
                        actual ? new Color32(228,80,55,255) : new Color32(243,246,248,255);
                }
                return new JObject { ["imageBase64"]=Convert.ToBase64String(value.Render.Png()),
                    ["diffBase64"]=Encode(diff,2*resolution),["mimeType"]="image/png",["views"]=new JArray(Names),
                    ["legend"]="blue missing, red excess, gray overlap, dark unused" };
            }
        }

        private static RectInt Box(bool[] mask,int resolution)
        {
            int x0=resolution,x1=-1,y0=resolution,y1=-1;
            for (int i=0;i<(resolution*resolution);i++)
            {
                if (!mask[i]) continue;
                int x=i%resolution,y=i/resolution;
                x0=Math.Min(x,x0); x1=Math.Max(x,x1); y0=Math.Min(y,y0); y1=Math.Max(y,y1);
            }
            return x1<0 ? new RectInt() : new RectInt(x0,y0,x1-x0+1,y1-y0+1);
        }

        internal sealed class Evaluation
        {
            internal readonly JObject Report;
            internal readonly float[] IoU;
            internal readonly UnityReviewRender Render;
            internal readonly bool[][] Masks;
            internal float Score=>(float)Report["score"];
            internal Evaluation(JObject report,float[] scores,UnityReviewRender render,bool[][] masks)
            {
                Report=report;
                IoU=scores;
                Render=render;
                Masks=masks;
            }
        }

        private static JArray Rect(RectInt r)=>new(r.x,r.y,r.width,r.height);
        internal static JArray Vec(Vector3 p)=>new(p.x,p.y,p.z);

        public static JObject Run(GameObject root,JObject request)
        {
            UnityModelEdit.RequireScene(root);
            bool capture=(string)request?["action"]=="capture";
            var skipped=new JObject();
            if (capture)
            {
                Fields(request,"mode","action","review","allowSparseViews");
                if (request["allowSparseViews"]!=null && request["allowSparseViews"].Type!=JTokenType.Boolean)
                    throw new ArgumentException("shape.vision.request: allowSparseViews must be boolean.");
            }
            else
            {
                Fields(request,"mode","action","reference","review");
                if ((string)request["action"]!="compare")
                    throw new ArgumentException("shape.vision.action: expected capture or compare.");
            }
            var render=new UnityReviewRender(root,Size,true);
            JObject reference;
            if (capture)
            {
                var bounds=render.SceneBounds;
                float span=2.6f*bounds.extents.magnitude;
                var masks=render.Calibrated(bounds.center,span);
                var views=new JObject();
                for (int k=0;k<Names.Length;k++)
                {
                    int hits=masks[k].Count(hit=>hit);
                    if (hits<8 && (bool?)request["allowSparseViews"]==true)
                    {
                        skipped[Names[k]]=hits;
                        continue;
                    }
                    CheckMask(masks[k]);
                    views[Names[k]]=Encode(masks[k].Select(hit=>hit ? new Color32(255,255,255,255) :
                        new Color32(0,0,0,255)).ToArray(),Size);
                }
                reference=new JObject { ["center"]=Vec(bounds.center),["span"]=span,["views"]=views };
                render=new UnityReviewRender(root,Size,true);
            }
            else reference=request["reference"] as JObject;
            var target=new Target(reference);
            var result=target.Evaluate(render);
            if (capture) result.Report["reference"]=reference;
            if (skipped.HasValues) result.Report["skippedForegroundSamples"]=skipped;
            if ((bool?)request["review"]==true) result.Report["review"]=target.Review(result);
            return result.Report;
        }
    }
}
