using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityVisualReference;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Explicit, local-only rigid generation. The only mutable scene operation is a reviewed apply.</summary>
    public static class UnityBob
    {
        static string ticket,stamp;
        static long generation;

        static void Consume(JObject request)
        {
            if (ticket==null || ticket!=(string)request["ticket"] || generation!=UnityEditPreview.Generation)
                throw new InvalidOperationException("shape.preview.stale: preview the Bob recipe again.");
            ticket=null;
        }

        static int Integer(JToken t,int fallback,int min,int max)
        {
            if (t==null) return fallback;
            if (t.Type!=JTokenType.Integer || (int)t<min || (int)t>max) throw new ArgumentException("Integer outside budget.");
            return (int)t;
        }
        static JObject Parse(string text)=>JObject.Parse(text,new JsonLoadSettings {
            DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error });

        public static JObject Run(GameObject selection,JObject request,CancellationToken cancellation=default)
        {
            string action=(string)request["action"];
            var binding=selection ? selection.GetComponent<GeneratedModelBinding>() : null;
            if (action=="inspect")
            {
                if (!binding) throw new ArgumentException("Select a generated assembly.");
                var revision=Parse(binding.revision);
                BobAssembly.Guard(binding,revision);
                return revision;
            }
            if (action=="cancel")
            {
                Fields(request,"mode","action","ticket");
                Consume(request);
                return new JObject { ["cancelled"]=true };
            }
            if (action=="preview")
            {
                ticket=null;
                UnityEditPreview.Clear();
            }
            if (action=="apply") Consume(request);
            var watch=Stopwatch.StartNew();
            int timeout=Integer(request["timeout"],20,1,120);
            if (action=="discover")
            {
                Fields(request,"mode","action","target","recipe");
                var current=binding ? Parse(binding.revision):null;
                string sourceId=(string)request["recipe"]??(string)current?["source"];
                var metadata=Parse(Encoding.UTF8.GetString(BobCli.Source(sourceId,".json")).TrimStart('\uFEFF'));
                var definitions=(JObject)metadata["parameters"];
                var matches=BobControls.Discover(definitions,(string)request["target"]);
                return new JObject { ["matches"]=matches,["controls"]=definitions,
                    ["values"]=current!=null && sourceId==(string)current["source"] ? current["values"]:null };
            }
            var cli=new BobCli(timeout,cancellation);
            if (action=="capabilities") return new JObject { ["version"]=cli.Version,["format"]="rigid scene OBJ",
                ["parameters"]="numeric --set",["units"]="metres",["axes"]="X,Z,Y",["skinning"]=false,["views"]=new JArray("front","right","top","iso"),["additionalHoldout"]="back",
                ["edits"]="rigid scene and linked instance overrides",["detail"]="opaque base colors",
                ["recipeDirectoryConfigured"]=System.IO.Directory.Exists(Environment.GetEnvironmentVariable("SCENEREPLAY_BOB_RECIPES")) };
            if (action is not ("preview" or "apply")) throw new ArgumentException("Use capabilities, discover, inspect, preview, cancel or apply.");
            Fields(request,"mode","action","recipe","values","timeout","ticket","locked","reference","holdout","budget","resolution","review","search","region","target","change","detail");
            if (selection && !binding || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Clear selection for creation or select a generated root in Edit Mode.");
            var previous=binding ? Parse(binding.revision):null;
            string guard=BobAssembly.Guard(binding,previous);
            string id=(string)request["recipe"]??(string)previous?["source"];
            if (previous!=null && id!=(string)previous["source"]) throw new ArgumentException("Different recipe.");
            byte[] source=BobCli.Source(id,".pipe"), meta=BobCli.Source(id,".json");
            var spec=Parse(Encoding.UTF8.GetString(meta).TrimStart('\uFEFF'));
            Fields(spec,"parameters","colors","additions");
            var defs=(JObject)spec["parameters"]??throw new ArgumentException("Missing parameters.");
            var values=new JObject();
            var keysInScope=BobControls.Discover(defs,(string)request["target"]);
            var edits=BobControls.Edit(defs,request,previous,keysInScope);
            var locked=new HashSet<string>(((JArray)request["locked"]??new JArray()).Values<string>());
            var allowed=new HashSet<string>();
            if (previous==null && locked.Count!=0) throw new ArgumentException("Locks require a prior revision.");
            if (previous!=null && locked.Any(idOrKey=>!((JObject)previous["objects"]).Properties().Any(
                p=>p.Name==idOrKey || BobGeometry.Part(p.Name)==idOrKey)))
                throw new ArgumentException("Unknown locked ID.");
            if (edits.Properties().Any(p=>!keysInScope.Values<string>().Contains(p.Name))) throw new ArgumentException("Unknown override.");
            string[] Scope(string key)=>((JArray)defs[key]["objects"]).Values<string>().ToArray();
            if (defs.Count>128) throw new ArgumentException("At most 128 controls per recipe.");
            foreach (var p in defs.Properties())
            {
                var def=(JObject)p.Value;
                if (!BobCli.Identifier(p.Name) || Scope(p.Name).Length==0) throw new ArgumentException("Invalid control.");
                float low=Number(def["min"],-100000,100000), high=Number(def["max"],low,100000);
                Number(def["default"],low,high);
                var old=previous?["values"]?[p.Name]??def["default"];
                float value=Number(edits[p.Name]??old,low,high);
                values[p.Name]=value;
                if (value!=(float)old)
                {
                    if (Scope(p.Name).Any(Locked)) throw new InvalidOperationException("Locked parameter: "+p.Name);
                    allowed.UnionWith(Scope(p.Name));
                }
            }
            if (spec["additions"] is JArray additions)
                allowed.UnionWith(additions.Values<string>().Where(k=>previous?["objects"]?[k]==null));
            bool Locked(string key)=>locked.Contains(key)||locked.Contains(BobGeometry.Part(key));
            if (request["search"]!=null && request["search"].Type!=JTokenType.Boolean)
                throw new ArgumentException("search must be boolean.");
            bool search=(bool?)request["search"]??false;
            // Adding a source element is a separate operation from a scoped edit or a fit.
            // A revised sidecar can list the addition in both "objects" and "additions".
            if (previous!=null && (request["target"]!=null || search))
                allowed.RemoveWhere(k=>previous["objects"][k]==null);
            allowed.RemoveWhere(Locked);
            int resolution=Integer(request["resolution"],Size,128,512);
            int budget=Integer(request["budget"],6,1,24);
            if (search && edits.Count!=0) throw new ArgumentException("Search starts from current or default values. Preview explicit edits separately.");
            if (request["region"]!=null && request["region"] is not JObject) throw new ArgumentException("Invalid region.");
            if ((search || request["detail"]!=null || request["region"]!=null || request["holdout"]!=null) && request["reference"]==null) throw new ArgumentException("Missing reference.");
            var trials=new JArray();
            int attempts=0;
            BobAssembly Generate(JObject parameters,HashSet<string> scope,JObject baseline)
            {
                cancellation.ThrowIfCancellationRequested();
                attempts++;
                byte[] data=cli.Generate(source,parameters,out var literals);
                var geometry=new BobGeometry(data,spec["colors"] as JObject);
                if (defs.Properties().Any(p=>Scope(p.Name).Any(k=>!geometry.Objects.ContainsKey(k))))
                    throw new ArgumentException("A parameter points to a missing OBJ element.");
                var revision=new JObject { ["backend"]="bob",["source"]=id,["version"]=cli.Version,
                    ["sourceHash"]=BobCli.Hash(source),["definitionHash"]=BobCli.Hash(meta),
                    ["resultHash"]=BobCli.Hash(data),["setLiterals"]=literals,["values"]=parameters,["parameters"]=defs };
                return new BobAssembly(geometry,revision,baseline,scope,binding);
            }

            var best=Generate(values,allowed,previous);
            try
            {
                var report=new JObject();
                if (request["reference"]!=null)
                {
                    var scoring=(JObject)request.DeepClone();
                    var back=BobRegion.BackEvaluator(scoring,resolution);
                    var beforeBack=back?.Invoke(best.Root);
                    var validation=new UnityVisualLoop.Validation(best.Root,scoring,0,resolution);
                    var frame=validation.Training;
                    var detail=request["detail"]==null ? null:new BobDetail(frame,(JObject)request["detail"]);
                    Evaluation Score(BobAssembly c)=>detail?.Evaluate(c,frame)??frame.Evaluate(new UnityReviewRender(c.Root,resolution,true));
                    var measured=Score(best);
                    var baseline=best.Revision;
                    if ((bool)measured.Report["clipped"]) throw new InvalidOperationException("Clipped candidate.");
                    report["initial"]=measured.Report;
                    float Quality(Evaluation value)
                    {
                        float global=BobRegion.Measure(frame,value,request["region"] as JObject);
                        return detail==null ? global:(global+(float)value.Report["detail"]["score"])*.5f;
                    }
                    float quality=Quality(measured);
                    var visited=new HashSet<string>{values.ToString(Formatting.None)};
                    while (search && attempts<budget && quality<1)
                    {
                        var residual=UnityVisualPlanner.Residual(frame,measured);
                        float Priority(string key)=>Scope(key).Sum(k=>(float?)measured.Report["detail"]?["elementErrors"]?[k]??0)
                            +Scope(key).Select(BobGeometry.Part).Distinct()
                            .Sum(part=>best.Parts.TryGetValue(part,out var f)?residual(f.GetComponent<MeshRenderer>().bounds):0);
                        var keys=defs.Properties().Where(p=>keysInScope.Values<string>().Contains(p.Name) && p.Value["step"]!=null && !Scope(p.Name).Any(Locked))
                            .Select(p=>p.Name).OrderByDescending(Priority).ToArray();
                        bool improved=false;
                        foreach (string key in keys)
                        {
                            var def=defs[key];
                            float step=Number(def["step"],1e-7f,100000);
                            float start=(float)best.Revision["values"][key];
                            // Detached interior features may have no overlap at either adjacent step.
                            var probes=new[]{start-step,start+step,(float)def["default"]}.AsEnumerable();
                            if (detail!=null) probes=probes.Concat(new[]{(float)def["min"],(float)def["max"]});
                            foreach (float value in probes.Distinct())
                            {
                                if (attempts>=budget || value<(float)def["min"] || value>(float)def["max"]) continue;
                                var trial=(JObject)best.Revision["values"].DeepClone();
                                trial[key]=value;
                                if (!visited.Add(trial.ToString(Formatting.None))) continue;
                                var candidate=Generate(trial,new HashSet<string>(Scope(key)),best.Revision);
                                try
                                {
                                    var next=Score(candidate);
                                    float score=Quality(next);
                                    string reason=BobDetail.Regression(measured.Report,next.Report);
                                    if (reason==null && (bool)next.Report["clipped"]) reason="clipped";
                                    if (reason==null && !next.Render.Hidden.IsSubsetOf(measured.Render.Hidden)) reason="occlusion";
                                    if (reason==null && ((float?)next.Report["regionIoU"]<(float?)measured.Report["regionIoU"] ||
                                        next.IoU.Where((iou,i)=>frame.Masks[i]!=null && iou<measured.IoU[i]).Any()))
                                        reason="silhouette";
                                    if (reason==null && !(score>quality)) reason="no gain";
                                    if (reason==null && (!PreservesVolume(candidate.Revision,baseline) ||
                                        candidate.Parts.Any(p=>!Solid(p.Value.sharedMesh,best.Parts[p.Key].sharedMesh))))
                                        reason="geometry";
                                    trials.Add(new JObject { ["key"]=key,["value"]=value,["score"]=next.Score,
                                        ["quality"]=score,["accepted"]=reason==null,["reason"]=reason });
                                    if (reason!=null) continue;
                                    best.Dispose();
                                    best=candidate;
                                    candidate=null;
                                    quality=score;
                                    measured=next;
                                    improved=true;
                                }
                                finally { candidate?.Dispose(); }
                            }
                        }
                        if (!improved) break;
                    }
                    var evidence=validation.Evaluate(measured);
                    if (back!=null)
                    {
                        var after=back(best.Root);
                        evidence=new JObject { ["view"]="back",["before"]=beforeBack,["after"]=after,
                            ["passed"]=!(bool)beforeBack["clipped"] && !(bool)after["clipped"] &&
                                (float)after["iou"]>=(float)beforeBack["iou"] };
                    }
                    if (evidence!=null && !(bool)evidence["passed"])
                        throw new InvalidOperationException("shape.bob.holdout: held-out view regressed, no changes applied.");
                    report["holdout"]=evidence;
                    report["trials"]=trials;
                    report["evaluations"]=attempts;
                    report["elapsedMs"]=watch.ElapsedMilliseconds;
                    report["training"]=measured.Report;
                    if ((bool?)request["review"]==true) report["review"]=frame.Review(measured);
                }
                // Rebase the winning delta on the live assembly, not on the previous trial.
                best.Rebase(previous);
                best.CheckTargets(binding);
                if (request["change"]!=null && best.Changes.Count==0)
                    throw new InvalidOperationException("Control produced no measurable geometry change.");
                report["revision"]=best.Revision;
                report["intent"]=UnityModelRecipe.Generated("bob",id,(JObject)best.Revision["values"]);
                report["changed"]=best.Changes;
                report["parts"]=new JArray(best.Parts.Keys);
                var bounds=new Bounds();
                bool first=true;
                foreach (var f in best.Parts.Values)
                {
                    if (first) bounds=f.GetComponent<MeshRenderer>().bounds; else bounds.Encapsulate(f.GetComponent<MeshRenderer>().bounds);
                    first=false;
                }
                report["size"]=Vec(bounds.size);
                if ((bool?)request["review"]==true && request["reference"]==null)
                    report["imageBase64"]=Convert.ToBase64String(new UnityReviewRender(best.Root,resolution).Png());
                var intent=(JObject)request.DeepClone();
                intent.Remove("ticket"); intent.Remove("action");
                string token=BobCli.Hash(guard+UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle+
                    intent.ToString(Formatting.None)+best.Revision.ToString(Formatting.None));
                cancellation.ThrowIfCancellationRequested();
                if (action=="preview")
                {
                    generation=UnityEditPreview.Generation;
                    stamp=token;
                    report["ticket"]=ticket=Guid.NewGuid().ToString("N");
                }
                else
                {
                    if (stamp!=token || generation!=UnityEditPreview.Generation || guard!=BobAssembly.Guard(binding,previous)
                        || !source.SequenceEqual(BobCli.Source(id,".pipe")) || !meta.SequenceEqual(BobCli.Source(id,".json")))
                        throw new InvalidOperationException("shape.preview.stale: model or source changed during generation.");
                    report["instanceId"]=UnitySessionId.Of(best.Apply(binding));
                }
                return report;
            }
            finally { best.Dispose(); }
        }

        // Check every changed element against the initial model so many small steps cannot flatten a part.
        static bool PreservesVolume(JObject candidate,JObject baseline)
        {
            var start=(JObject)baseline["signedVolumes"];
            var end=(JObject)candidate["signedVolumes"];
            if (start.Count!=end.Count) return false;
            foreach (var entry in start.Properties())
            {
                if (end[entry.Name]==null) return false;
                if ((string)baseline["objects"][entry.Name]==(string)candidate["objects"][entry.Name]) continue;
                double ratio=(double)end[entry.Name]/(double)entry.Value;
                if (!(ratio>=0.5 && ratio<=2)) return false;
            }
            return true;
        }

        static bool Solid(Mesh mesh,Mesh prior)
        {
            var a=mesh.bounds.size;var b=prior.bounds.size;
            for (int i=0;i<3;i++) if (a[i]<=1e-6f || a[i]<b[i]*0.5f || a[i]>b[i]*2f) return false;
            return true;
        }
    }
}
