using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    // Only a caller-authorized local control or edit set may compete for a ticket.
    // All trials use the same world cameras, character constraints and motion checks.
    internal static class UnityCharacterRepair
    {
        private const float Epsilon=1e-6f;

        // Never retain baked triangles, renderers or a temporary prefab instance in a ticket.
        private sealed class Observation
        {
            internal readonly float Score;
            internal readonly float[] IoU;
            internal readonly JObject Report,Review;
            internal readonly bool[][] Masks;
            internal readonly HashSet<string> Hidden;
            internal readonly string Unsupported;
            private readonly bool[] visible;
            private readonly HashSet<string> skinPaths=new(StringComparer.Ordinal);

            internal Observation(GameObject root,UnityVisualReference.Target target,bool review,string focus)
            {
                Unsupported=UnityReviewRender.UnsupportedComparison(root);
                if (Unsupported!=null) return;
                // Prefab instances get fresh IDs. Compare renderer order including disabled
                // children so that disappearing parts cannot improve a candidate's score.
                var surfaces=root.GetComponentsInChildren<Renderer>(true);
                visible=surfaces.Select(UnityReviewRender.VisibleSurface).ToArray();
                for (int i=0;i<surfaces.Length;i++)
                    if (visible[i] && surfaces[i] is SkinnedMeshRenderer)
                        skinPaths.Add(AnimationUtility.CalculateTransformPath(surfaces[i].transform,root.transform));
                // A whole-body mask can quantize a fine strand adjustment to zero pixels.
                // Re-use the camera calibrated by vision/capture on the requested skin alone.
                var subject=root;
                if (focus!=null)
                {
                    var matches=surfaces.OfType<SkinnedMeshRenderer>().Where(s=>
                        AnimationUtility.CalculateTransformPath(s.transform,root.transform)==focus).ToArray();
                    if (matches.Length!=1 || !skinPaths.Contains(focus) ||
                        matches[0].GetComponentsInChildren<Renderer>().Count(UnityReviewRender.VisibleSurface)!=1)
                        throw Invalid("focus requires one visible leaf skin at an exact relative path.");
                    subject=matches[0].gameObject;
                }
                var render=new UnityReviewRender(subject,UnityVisualReference.Size,true) { MasksOnly=!review };
                var value=target.Evaluate(render);
                Score=value.Score;
                Report=value.Report;
                IoU=value.IoU;
                Masks=value.Masks;
                Hidden=render.Hidden;
                if (review) Review=target.Review(value);
            }

            internal bool Matches(Observation other)=>Unsupported==null && visible.SequenceEqual(other.visible) &&
                Masks.Select((mask,i)=>mask.SequenceEqual(other.Masks[i])).All(v=>v);

            internal bool TargetsHiddenHair(JArray edits)=>edits.Any(e=>
                (string)e["kind"]=="hairOffset" && !skinPaths.Contains((string)e["renderer"]));

            internal string Rejection(Observation before,float minimum)
            {
                if (Unsupported!=null) return Unsupported;
                if (!visible.SequenceEqual(before.visible)) return "visibilityChanged";
                if ((bool)Report["clipped"]) return "clipped";
                if (!Hidden.IsSubsetOf(before.Hidden)) return "newlyHidden";
                if (IoU.Where((score,i)=>score+Epsilon<before.IoU[i]).Any()) return "viewRegression";
                if (Score<=before.Score+Epsilon || Score-before.Score<minimum) return "insufficientGain";
                return null;
            }
        }

        private static ArgumentException Invalid(string message)=>new("shape.character.repair: "+message);

        private static JArray Propose(JObject probe,JObject views,float pixel,Quaternion rotation)
        {
            string kind=(string)probe["kind"];
            bool lift=kind=="neckLift";
            var fields=lift ? new[]{"kind","meters"} : new[]{"kind","meters","renderer","chain"};
            if ((!lift && kind!="hairOffset") || probe.Properties().Any(p=>!fields.Contains(p.Name)) ||
                (!lift && fields.Skip(2).Any(k=>probe[k]?.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)probe[k]))))
                throw Invalid("probe requires neckLift or a specific hairOffset renderer and chain.");
            float limit=UnityVisualReference.Number(probe["meters"],.0001f,.03f);
            // The top edge measures crown height even when the feet stay fixed.
            // Horizontal image axes follow UnityReviewRender's front, top and right projections.
            var sum=Vector3.zero;
            var count=Vector3.zero;
            void Add(int axis,float delta) { sum[axis]+=delta; count[axis]++; }
            foreach (string key in new[]{"front","right","top"})
            {
                if (views[key] is not JObject view) continue;
                Add(key=="right" ? 2 : 0,(float)view["offsetPixels"][0]);
                if (key=="top") Add(2,(float)view["offsetPixels"][1]);
                else
                {
                    float Top(string box)=>(float)view[box][1]+(float)view[box][3];
                    Add(1,Top("targetBox")-Top("observedBox"));
                }
            }
            for (int i=0;i<3;i++) sum[i]*=pixel/Mathf.Max(1,count[i]);
            var estimate=Quaternion.Inverse(rotation)*sum;
            var options=new JArray();
            void Suggest(Vector3 delta)
            {
                var edit=new JObject { ["kind"]=kind };
                if (lift)
                {
                    float y=Mathf.Clamp(delta.y,-Mathf.Min(limit,.02f),limit);
                    if (Mathf.Abs(y)<Epsilon) return;
                    edit["meters"]=y;
                }
                else
                {
                    delta=Vector3.ClampMagnitude(delta,limit);
                    if (delta.sqrMagnitude<Epsilon*Epsilon) return;
                    edit["renderer"]=probe["renderer"];
                    edit["chain"]=probe["chain"];
                    edit["x"]=delta.x;
                    edit["y"]=delta.y;
                    edit["z"]=delta.z;
                }
                if (!options.Any(row=>JToken.DeepEquals(row[0],edit))) options.Add(new JArray(edit));
            }
            Suggest(estimate);
            Suggest(estimate*.5f);
            // A small secondary branch may move without changing any bounding box.
            foreach (var axis in lift ? new[]{Vector3.up,Vector3.up*.5f} : new[]{Vector3.right,Vector3.up,Vector3.forward})
            {
                Suggest(axis*limit);
                Suggest(-axis*limit);
            }
            return options;
        }

        internal static JObject Run(GameObject source,JObject request)
        {
            UnityCharacterAgent.Fields(request,"reference","candidates","probe","minGain","maxDisplacement","motionCheck","review","focus");
            if (request["review"]!=null && request["review"].Type!=JTokenType.Boolean)
                throw Invalid("use boolean review for calibrated mask differences.");
            bool review=(bool?)request["review"]==true;
            float minimum=request["minGain"]==null ? .001f : UnityVisualReference.Number(request["minGain"],0,1);
            var options=request["candidates"] as JArray;
            var probe=request["probe"] as JObject;
            if (options==null && probe==null || request["probe"]!=null && request["candidates"]!=null ||
                options!=null && (options.Count is <1 or >8 || options.Any(row=>row is not JArray edits ||
                    edits.Count is <1 or >4 || edits.Any(e=>e is not JObject ||
                    (string)e["kind"] is not ("neckLift" or "hairOffset" or "headRatio" or "shoulderWidth" or
                        "armLength" or "legLength" or "torsoLength" or "blendShape" or "wardrobe")))))
                throw Invalid("supply one probe or 1–8 candidates of 1–4 local shape edits each.");

            string focus=null;
            if (request["focus"] is JToken scope)
            {
                if (scope.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)scope))
                    throw Invalid("expected a relative skin path for focus.");
                focus=(string)scope;
                bool Outside(JToken edit)=>(string)edit["kind"]!="hairOffset" || (string)edit["renderer"]!=focus;
                if (probe!=null ? Outside(probe) : options.Any(row=>row.Any(Outside)))
                    throw Invalid("focused trials can only adjust hair branches on the requested skin.");
            }
            var target=new UnityVisualReference.Target(request["reference"] as JObject);
            Observation initial=null;
            UnityCharacterAgent.Run(source,new JObject { ["mode"]="character",["action"]="analyze" },(root,_)=>
            {
                initial=new Observation(root,target,review,focus);
                if (probe!=null && initial.Unsupported==null) options=Propose(probe,(JObject)initial.Report["views"],
                    target.Span/UnityVisualReference.Size,root.transform.rotation);
            });
            var trials=new JArray();
            var result=new JObject { ["mode"]="character",["action"]="repair",["applied"]=false,["ready"]=false,
                ["before"]=initial.Report,["after"]=initial.Report,["trials"]=trials };
            if (focus!=null) result["focus"]=focus;
            if (initial.Unsupported!=null)
            {
                result["reason"]=initial.Unsupported;
                return result;
            }
            if (review) result["review"]=initial.Review;
            if ((float)target.Constraints["maxDisagreementPixels"]>2 || (bool)initial.Report["clipped"] ||
                initial.Masks.Where((mask,i)=>target.Masks[i]!=null && mask.Count(v=>v)<8).Any())
            {
                result["reason"]="inconsistent or clipped calibration";
                return result;
            }

            JObject Preview(JArray edits,Action<GameObject,JObject> check)
            {
                var preview=new JObject { ["mode"]="character",["action"]="preview",["edits"]=edits,["compact"]=true };
                foreach (string key in new[]{"maxDisplacement","motionCheck"})
                    if (request[key]!=null) preview[key]=request[key];
                return UnityCharacterAgent.Run(source,preview,check);
            }

            Observation best=null;
            int selected=-1;
            float distance=float.PositiveInfinity;
            for (int i=0;i<options.Count;i++)
            {
                var edits=(JArray)options[i];
                var trial=new JObject { ["index"]=i,["edits"]=edits };
                trials.Add(trial);
                Observation before=null;
                void Test(GameObject root,JObject response)
                {
                    var seen=new Observation(root,target,false,focus);
                    if (response["after"]==null)
                    {
                        before=seen;
                        if (!before.Matches(initial)) throw new InvalidOperationException("shape.character.repair.stale: baseline changed.");
                        if (before.TargetsHiddenHair(edits))
                            throw new ArgumentException("shape.character.hidden: choose a visible hair renderer.");
                        return;
                    }
                    string reason=(bool?)response["ready"]==false ? "motionCheck" : seen.Rejection(before,minimum);
                    response["ready"]=false; // No exploratory ticket may survive a rejected search.
                    float peak=(float)response["verification"]["maxDisplacement"];
                    trial["maxDisplacement"]=peak;
                    trial["gain"]=seen.Score-initial.Score;
                    trial["views"]=seen.Report?["views"];
                    if (reason!=null) trial["reason"]=reason;
                    else if (best==null || seen.Score>best.Score+Epsilon || Mathf.Abs(seen.Score-best.Score)<=Epsilon && peak<distance)
                    {
                        selected=i;
                        distance=peak;
                        best=seen;
                    }
                }
                try { Preview(edits,Test); }
                catch (Exception ex) when ((ex is ArgumentException or InvalidOperationException) &&
                    ex.Message.StartsWith("shape.character.",StringComparison.Ordinal) &&
                    !ex.Message.StartsWith("shape.character.repair.",StringComparison.Ordinal))
                {
                    trial["reason"]=ex.Message;
                }
            }
            if (best==null)
            {
                result["reason"]="no safe improvement";
                return result;
            }

            // Re-run the winner as a normal preview. The agent keeps this check alongside
            // its single-use ticket and executes it again before committing the Undo group.
            Observation baseline=null;
            void Verify(GameObject root,JObject response)
            {
                bool after=response["after"]!=null;
                var seen=new Observation(root,target,after && review && (string)response["action"]=="preview",focus);
                if (!seen.Matches(after ? best : initial) || after && (seen.Rejection(baseline,minimum)!=null ||
                    (bool?)response["ready"]==false))
                    throw new InvalidOperationException("shape.character.repair.verify: the measured views no longer match the proposal.");
                if (!after) baseline=seen;
                else
                {
                    response["repair"]=seen.Report;
                    if (seen.Review!=null) response["review"]=seen.Review;
                }
            }
            var chosen=(JArray)options[selected];
            var staged=Preview(chosen,Verify);
            result["ready"]=true;
            result["selected"]=selected;
            result["edits"]=chosen;
            result["gain"]=best.Score-initial.Score;
            result["after"]=best.Report;
            foreach (string key in new[]{"ticket","verification","changes","motionCheck","review"})
                if (staged[key]!=null) result[key]=staged[key];
            return result;
        }
    }
}
