using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Subject=SceneReplay.Unity.Editor.UnityCharacterPlayback.Subject;

namespace SceneReplay.Unity.Editor
{
    // Explicit Play Mode only. The request cannot load scenes, save assets or enter Play Mode.
    internal static class UnityCharacterPlaybackRequest
    {
        private static UnityCharacterPlayback scan;
        private static JObject status;

        private static ArgumentException Invalid(string reason)=>new("shape.character.regression: "+reason);

        private static int Index(JToken value)
        {
            if (value?.Type!=JTokenType.Integer || (double)value<0 || (double)value>int.MaxValue)
                throw Invalid("expected a nonnegative index.");
            return (int)value;
        }

        private static Subject Resolve(JToken value,bool wholeBody)
        {
            if (wholeBody)
            {
                if (value is not JObject entry || entry.Count!=1)
                    throw Invalid("wholeBody requires only an asset path on each subject.");
                return new Subject(AssetDatabase.LoadAssetAtPath<GameObject>(UnityCharacterComparison.AssetPath(entry["asset"])));
            }
            if (value is not JObject o || o.Properties().Any(p=>p.Name is not
                ("asset" or "target" or "slot" or "blocker" or "blockerSlot" or "tips")) ||
                o["target"]?.Type!=JTokenType.String || o["blocker"]?.Type!=JTokenType.String ||
                o["tips"]!=null && o["tips"] is not JArray { Count: >=1 and <=4096 })
                throw Invalid("expected asset, target, slot, blocker, blockerSlot and optional tip indices.");
            var asset=AssetDatabase.LoadAssetAtPath<GameObject>(UnityCharacterComparison.AssetPath(o["asset"]));
            return new Subject(asset,(string)o["target"],Index(o["slot"]),(string)o["blocker"],
                Index(o["blockerSlot"]),o["tips"]?.Select(Index).ToArray());
        }

        private static AnimationClip ResolveClip(JToken value)
        {
            if (value is not JObject o || o.Properties().Any(p=>p.Name is not ("path" or "name")) ||
                o["name"]!=null && o["name"].Type!=JTokenType.String)
                throw Invalid("expected clip path and optional exact name.");
            var clips=AssetDatabase.LoadAllAssetsAtPath(UnityCharacterComparison.AssetPath(o["path"]))
                .OfType<AnimationClip>().Where(c=>!c.name.StartsWith("__preview__",StringComparison.Ordinal) &&
                    (o["name"]==null || (string)o["name"]==c.name)).ToArray();
            if (clips.Length!=1) throw Invalid("missing or ambiguous Humanoid clip, specify its exact name.");
            return clips[0];
        }

        internal static JObject Run(JObject request)
        {
            if (request["run"] is JToken id)
            {
                UnityCharacterAgent.Fields(request,"run","cancel");
                if (scan==null || id.Type!=JTokenType.String || (string)id!=(string)status["run"])
                    throw Invalid("unknown or expired Play Mode run.");
                if (request["cancel"] is JToken cancel)
                {
                    if (cancel.Type!=JTokenType.Boolean) throw Invalid("expected boolean cancel.");
                    if ((bool)cancel) scan.Dispose();
                }
            }
            else
            {
                UnityCharacterAgent.Fields(request,"baseline","candidate","clips","fps","coverage","maxCoverageIncrease","maxTipStep","requireClear","wholeBody");
                if (request["wholeBody"] is JToken mode && mode.Type!=JTokenType.Boolean)
                    throw Invalid("expected boolean wholeBody.");
                bool wholeBody=(bool?)request["wholeBody"]==true;
                if (wholeBody && (request["coverage"]!=null || request["maxCoverageIncrease"]!=null || request["maxTipStep"]!=null))
                    throw Invalid("coverage and tip thresholds require an explicit surface pair.");
                if (request["clips"] is not JArray { Count: >=1 and <=32 } clips ||
                    request["requireClear"]!=null && request["requireClear"].Type!=JTokenType.Boolean ||
                    request["coverage"]!=null && request["coverage"].Type!=JTokenType.Boolean)
                    throw Invalid("expected 1..32 clips and optional boolean coverage and requireClear.");
                float Limit(string key,float fallback)
                {
                    if (request[key]==null) return fallback;
                    if (request[key].Type is not (JTokenType.Float or JTokenType.Integer)) throw Invalid("expected numeric "+key);
                    return (float)request[key];
                }
                var result=new JObject { ["mode"]="character",["action"]="regression",["applied"]=false,
                    ["run"]=Guid.NewGuid().ToString("N"),["state"]="running" };
                result["wholeBody"]=wholeBody;
                scan=UnityCharacterPlayback.Start(Resolve(request["baseline"],wholeBody),Resolve(request["candidate"],wholeBody),
                    clips.Select(ResolveClip).ToArray(),reports=>
                    {
                        result["state"]="complete";
                        result["reports"]=reports;
                        result["passed"]=reports.Count==clips.Count && reports.All(r=>(bool)r["passed"]);
                    },e=>{ result["state"]="failed"; result["reason"]=e.Message; },
                    request["fps"]==null ? 30 : Index(request["fps"]),(bool?)request["coverage"]??true,
                    Limit("maxCoverageIncrease",.05f),Limit("maxTipStep",.05f),requireClear:(bool?)request["requireClear"]??false);
                status=result;
            }
            if (!scan.IsRunning && (string)status["state"]=="running") status["state"]="cancelled";
            status["completedClips"]=scan.CompletedClips;
            status["completedFrames"]=scan.CompletedFrames;
            return (JObject)status.DeepClone();
        }
    }
}
