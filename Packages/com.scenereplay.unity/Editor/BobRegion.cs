using System;
using Newtonsoft.Json.Linq;
using static SceneReplay.Unity.Editor.UnityVisualReference;

namespace SceneReplay.Unity.Editor
{
    // A fixed normalized image window, independent of candidate bounds. Missing foreground cannot win.
    internal static class BobRegion
    {
        // A back mask is useful as an independent veto. It never participates in the residual map.
        internal static Func<UnityEngine.GameObject,JObject> BackEvaluator(JObject request,int resolution)
        {
            var reference=(JObject)request["reference"];
            if (reference?["views"]?["back"]==null) return null;
            if ((string)request["holdout"]!="back" || reference["views"]["right"]==null)
                throw new ArgumentException("Supply right and reserve back as the holdout.");
            var validation=(JObject)reference.DeepClone();
            validation["views"]=new JObject { ["front"]=reference["views"]["back"],["right"]=reference["views"]["right"] };
            var frame=new Target(validation,resolution);
            ((JObject)reference["views"]).Remove("back");
            request.Remove("holdout");
            return root=>{
                var observation=frame.Evaluate(new UnityReviewRender(root,resolution,true,positiveZFront:true));
                return (JObject)observation.Report["views"]["front"];
            };
        }

        internal static float Measure(Target target,Evaluation value,JObject region)
        {
            if (region==null) return value.Score;
            Fields(region,"view","rect");
            int view=Array.IndexOf(Names,(string)region["view"]);
            if (view<0 || target.Masks[view]==null || region["rect"] is not JArray box || box.Count!=4)
                throw new ArgumentException("Use a training view and [left,bottom,right,top].");
            int n=target.resolution;
            int Axis(int i)=>(int)(Number(box[i],0,1)*n);
            int left=Axis(0),bottom=Axis(1),right=Axis(2),top=Axis(3);
            int total=0,hits=0,expected=0;
            var reference=target.Masks[view];
            var observed=value.Masks[view];
            for (int y=bottom;y<top;y++)
            for (int x=left;x<right;x++)
            {
                int at=x+n*y;
                if (reference[at]) expected++;
                if (observed[at] || reference[at]) total++;
                if (observed[at] && reference[at]) hits++;
            }
            if (expected<8) throw new ArgumentException("Region needs at least eight target pixels.");
            float iou=(float)hits/total;
            value.Report["regionIoU"]=iou;
            return (value.Score+iou)*0.5f;
        }
    }
}
