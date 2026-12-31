using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Compare two existing characters in the baseline's frame, without changing either.</summary>
    public static class UnityCharacterComparison
    {
        internal static JObject Run(GameObject source,JObject request)
        {
            bool audit=(string)request["action"]=="fidelity";
            bool appearance=(string)request["action"]=="appearance";
            if (audit) UnityCharacterAgent.Fields(request,"candidate");
            else if (appearance) UnityCharacterAgent.Fields(request,"candidate","includeImage",
                "baselineHair","candidateHair","baselineEyes","candidateEyes");
            else UnityCharacterAgent.Fields(request,"candidate","view","includeImage","viewLimits","lighting","pose","requireLightResponse","frontAxis");
            if (request["frontAxis"] is JToken axis && axis.Type!=JTokenType.String)
                throw new ArgumentException("shape.character.compare: frontAxis must be a local axis.");
            if (request["requireLightResponse"] is JToken probe && probe.Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.character.compare: expected boolean requireLightResponse.");
            if (request["lighting"] is JToken rig && (rig.Type!=JTokenType.String ||
                (string)rig is not ("studio" or "warm" or "cool")))
                throw new ArgumentException("shape.character.compare: expected studio, warm or cool lighting.");
            if (request["viewLimits"]!=null && (request["viewLimits"] is not JObject spec || spec.Count==0))
                throw UnityTextureRegion.Error("Expected at least one guarded comparison view.");
            if (request["candidate"]?.Type!=JTokenType.String ||
                request["view"] is JToken view && view.Type!=JTokenType.String ||
                request["includeImage"] is JToken image && image.Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.character.compare: expected candidate asset path, optional view and boolean includeImage.");
            string path=AssetPath(request["candidate"]);
            var candidate=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (audit)
            {
                if (!source || !candidate || EditorApplication.isPlayingOrWillChangePlaymode)
                    throw new ArgumentException("shape.character.fidelity: provide two characters in Edit Mode.");
                var report=UnityCharacterFidelity.Compare(source,candidate);
                report["mode"]="character";
                report["action"]="fidelity";
                report["applied"]=false;
                return report;
            }
            return Capture(source,candidate,appearance ? "portrait" : (string)request["view"]??"turnaround",
                (bool?)request["includeImage"]??false,appearance ? new UnityCharacterLayers(request) : null,(JObject)request["viewLimits"],
                (string)request["lighting"]??"studio",request["pose"],(bool?)request["requireLightResponse"]??false,
                (string)request["frontAxis"]??"auto");
        }

        internal static string AssetPath(JToken token)
        {
            if (token?.Type!=JTokenType.String || !((string)token).StartsWith("Assets/",StringComparison.Ordinal) ||
                ((string)token).Contains('\\') || ((string)token).Split('/').Any(part=>part is "" or "." or ".."))
                throw new ArgumentException("shape.character.asset: use an Assets/ path.");
            return (string)token;
        }

        /// <summary>Rows show baseline, candidate and amplified absolute RGB difference.</summary>
        public static JObject Compare(GameObject baseline,GameObject candidate,string view="turnaround",bool includeImage=false)
            =>Capture(baseline,candidate,view,includeImage,null);

        /// <summary>Check an already posed pair, including procedural actors with no persistent prefab.</summary>
        public static JObject CompareGuarded(GameObject baseline,GameObject candidate,JObject viewLimits,
            string lighting="studio",bool includeImage=false,bool requireLightResponse=false,string frontAxis="auto")
        {
            CheckBudgets(viewLimits,lighting);
            return Capture(baseline,candidate,"turnaround",includeImage,null,viewLimits,lighting,null,requireLightResponse,frontAxis);
        }

        /// <summary>Compare two values of a project-defined scalar on isolated preview renderers.</summary>
        public static JObject CompareShaderStates(GameObject baseline,GameObject candidate,JObject viewLimits,
            string property,float first,float second,string lighting="studio",bool includeImage=false,string frontAxis="auto")
        {
            CheckBudgets(viewLimits,lighting);
            if (string.IsNullOrEmpty(property) || property.Length>128 || property[0]!='_' ||
                property.Any(c=>c!='_' && !char.IsLetterOrDigit(c)) ||
                !float.IsFinite(first) || !float.IsFinite(second) || first==second)
                throw new ArgumentException("Expected a shader identifier starting with _ and two distinct finite values.");
            return Capture(baseline,candidate,"turnaround",includeImage,null,viewLimits,lighting,
                frontAxis:frontAxis,shaderStates:(property,first,second));
        }

        private static void CheckBudgets(JObject viewLimits,string lighting)
        {
            if (viewLimits==null || viewLimits.Count==0 || lighting is not ("studio" or "warm" or "cool"))
                throw new ArgumentException("Expected view budgets and studio, warm or cool lighting.");
        }

        /// <summary>Render material portraits with optional, explicit hair and eye surface selectors per subject.</summary>
        public static JObject Appearance(GameObject baseline,GameObject candidate,JObject selectors,bool includeImage=false)
        {
            if (selectors==null || selectors.Properties().Any(p=>p.Name is not
                ("baselineHair" or "candidateHair" or "baselineEyes" or "candidateEyes")))
                throw new ArgumentException("shape.character.appearance: expected per-subject surface selectors.");
            return Capture(baseline,candidate,"portrait",includeImage,new UnityCharacterLayers(selectors));
        }

        private static JObject Capture(GameObject baseline,GameObject candidate,string view,bool includeImage,
            UnityCharacterLayers layers,JObject limits=null,string lighting="studio",JToken pose=null,bool requireLightResponse=false,string frontAxis="auto",
            (string property,float first,float second)? shaderStates=null)
        {
            if (view is not ("turnaround" or "portrait"))
                throw new ArgumentException("shape.character.compare: expected turnaround or portrait.");
            if (!baseline || !candidate || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new ArgumentException("shape.character.compare: provide two characters in Edit Mode.");
            if (frontAxis is not ("auto" or "+x" or "-x" or "+z" or "-z"))
                throw new ArgumentException("shape.character.compare: expected auto, +x, -x, +z or -z.");
            if (requireLightResponse && limits==null)
                throw new ArgumentException("shape.character.compare: requireLightResponse needs viewLimits.");
            AnimationClip clip=null;
            float seconds=0;
            if (pose!=null)
            {
                if (pose is not JObject options || options.Count!=2 ||
                    options["seconds"]?.Type is not (JTokenType.Float or JTokenType.Integer) || view!="turnaround")
                    throw new ArgumentException("shape.character.compare: pose requires turnaround, clip and seconds.");
                clip=UnityCharacterPlaybackRequest.ResolveClip(options["clip"]);
                double time=(double)options["seconds"];
                if (clip.legacy || clip.length<=0 || !double.IsFinite(time) || time<0 || time>clip.length)
                    throw new ArgumentException("shape.character.compare: use a non-legacy clip and time within its duration.");
                seconds=(float)time;
            }
            var scene=EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject Resolve(GameObject value)
                {
                    if (!EditorUtility.IsPersistent(value)) return value;
                    if (value.transform.parent || !PrefabUtility.IsPartOfPrefabAsset(value))
                        throw new ArgumentException("shape.character.compare: expected a top-level prefab or model.");
                    return (GameObject)PrefabUtility.InstantiatePrefab(value,scene);
                }
                var source=Resolve(baseline);
                var report=UnityCharacterReview.Capture(source,view,candidate:Resolve(candidate),
                    includeImage:includeImage,layers:layers,limits:limits,lighting:lighting,clip:clip,seconds:seconds,
                    probeLighting:requireLightResponse,frontAxis:frontAxis,shaderStates:shaderStates);
                if (layers==null) report["frontAxis"]=frontAxis;
                if (clip) report["pose"]=new JObject { ["path"]=AssetDatabase.GetAssetPath(clip),
                    ["name"]=clip.name,["seconds"]=seconds,["humanoid"]=clip.humanMotion };
                if (layers==null) report["lighting"]=lighting;
                if (limits==null) return report;
                // An A/A pair measures noise. Never subtract it from the raw difference or relax the caller's budget.
                var control=UnityCharacterReview.Capture(source,view,candidate:Resolve(baseline),
                    includeImage:false,limits:limits,lighting:lighting,clip:clip,seconds:seconds,frontAxis:frontAxis,
                    shaderStates:shaderStates);
                bool CheckControl(JToken target,JToken sample)
                {
                    target["controlMetrics"]=sample["metrics"];
                    return sample["metrics"].All(m=>limits[(string)m["view"]]==null || (int)m["changedPixels"]==0);
                }
                bool stable=CheckControl(report,control);
                if (shaderStates.HasValue)
                {
                    stable&=CheckControl(report["alternate"],control["alternate"]);
                    report["controlResponsive"]=control["shaderResponsive"];
                }
                report["controlStable"]=stable;
                report["verified"]=stable && (bool)report["passed"] &&
                    (!requireLightResponse || (bool)report["lightResponsive"]) &&
                    (!shaderStates.HasValue || ((bool)report["shaderResponsive"] && (bool)report["controlResponsive"] &&
                        (bool)report["alternate"]["passed"]));
                return report;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        internal static JObject Measure(Texture2D sheet,Color32[] data,JArray views,float span,bool includeImage,JObject limits=null,
            Color32[] relit=null,bool shaderProbe=false)
        {
            var metrics=new JArray();
            int size=sheet.height/3,stride=sheet.width*size;
            const int threshold=8;
            bool passed=true,responsive=true;
            if (limits!=null) UnityVisualReference.Fields(limits,views.Values<string>().ToArray());
            int Budget(JToken token)
            {
                if (token==null) return 0;
                if (token.Type!=JTokenType.Integer || (double)token<0 || (double)token>size*size)
                    throw UnityTextureRegion.Error("Invalid view pixel budget.");
                return (int)token;
            }
            for (int pane=0;pane<views.Count;pane++)
            {
                int inside=0,minimum=0,maximum=0,baseLit=0,candidateLit=0;
                static bool Responds(Color32 a,Color32 b)=>
                    Math.Abs(a.r-b.r)>=threshold || Math.Abs(a.g-b.g)>=threshold || Math.Abs(a.b-b.b)>=threshold;
                RectInt window=default;
                var limit=limits?[(string)views[pane]];
                if (limit!=null)
                {
                    if (limit is not JObject spec) throw UnityTextureRegion.Error("Expected a view limit object.");
                    UnityVisualReference.Fields(spec,"rect","minChanged","maxOutside");
                    // A view without an allowed rectangle is protected in its entirety.
                    if (spec["rect"]!=null) window=UnityTextureRegion.Rectangle(size,size,spec["rect"]);
                    minimum=Budget(spec["minChanged"]);
                    maximum=Budget(spec["maxOutside"]);
                    if (minimum>window.width*window.height) throw UnityTextureRegion.Error("minChanged exceeds view region.");
                }
                long error=0;
                int changed=0,minX=size,minY=size,maxX=-1,maxY=-1;
                for (int y=0;y<size;y++)
                for (int x=0;x<size;x++)
                {
                    int i=y*sheet.width+pane*size+x;
                    var a=data[i+2*stride];
                    var b=data[i+stride];
                    int r=Math.Abs(a.r-b.r),g=Math.Abs(a.g-b.g),blue=Math.Abs(a.b-b.b);
                    int diff=Math.Max(r,Math.Max(g,blue));
                    error+=r+g+blue;
                    byte heat=(byte)Math.Min(255,diff*4);
                    data[i]=new Color32(heat,heat,heat,255);
                    if (relit!=null && limit!=null && (limit["rect"]==null || window.Contains(new Vector2Int(x,size-y-1))))
                    {
                        if (Responds(a,relit[i+2*stride])) baseLit++;
                        if (Responds(b,relit[i+stride])) candidateLit++;
                    }
                    if (diff<threshold) continue;
                    changed++;
                    if (limit!=null && window.Contains(new Vector2Int(x,size-y-1))) inside++;
                    minX=Math.Min(x,minX);
                    maxX=Math.Max(x,maxX);
                    minY=Math.Min(size-y-1,minY);
                    maxY=Math.Max(size-y-1,maxY);
                }
                var metric=new JObject { ["view"]=views[pane],["changedPixels"]=changed,
                    ["meanAbsoluteRgb"]=error/(765d*size*size),
                    ["boundsXYWH"]=changed==0 ? null : new JArray(minX,minY,maxX-minX+1,maxY-minY+1) };
                if (limit!=null)
                {
                    if (relit!=null)
                    {
                        metric[shaderProbe?"baselineResponsePixels":"baselineLightPixels"]=baseLit;
                        metric[shaderProbe?"candidateResponsePixels":"candidateLightPixels"]=candidateLit;
                        responsive&=baseLit>0 && candidateLit>0;
                    }
                    metric["inside"]=inside;
                    metric["outside"]=changed-inside;
                    bool ok=inside>=minimum && changed-inside<=maximum;
                    metric["passed"]=ok;
                    passed&=ok;
                }
                metrics.Add(metric);
            }
            var result=new JObject { ["mode"]="character",["action"]="compare",["applied"]=false,
                ["views"]=views,["span"]=span,["channelThreshold"]=threshold,["metrics"]=metrics,
                ["width"]=sheet.width,["height"]=sheet.height,["rows"]=new JArray("baseline","candidate","difference") };
            if (limits!=null) result["passed"]=passed;
            if (relit!=null) result[shaderProbe?"shaderResponsive":"lightResponsive"]=responsive;
            if (includeImage)
            {
                sheet.SetPixels32(data);
                sheet.Apply(false,false);
                result["mimeType"]="image/png";
                result["imageBase64"]=Convert.ToBase64String(sheet.EncodeToPNG());
            }
            return result;
        }
    }
}
