using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEditor.SceneManagement;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace SceneReplay.Unity.Editor
{
    // A verified Edit Mode pose may still be driven by an Animator during playback.
    internal static class UnityCharacterMotion
    {
        private const int Limit=64;

        // A binding is evidence of a possible override, not an active state or layer.
        internal static void DescribeBlendCurves(SkinnedMeshRenderer skin,string name,JObject change)
        {
            var hits=new JArray();
            foreach (var binding in BlendBindings(skin,new[]{name}))
            {
                if (hits.Count==Limit)
                {
                    change["controllerCurvesTruncated"]=true;
                    break;
                }
                hits.Add(new JObject { ["controller"]=binding.controller, ["clip"]=binding.clip,
                    ["path"]=binding.path, ["enabled"]=binding.enabled });
            }
            if (hits.Count>0) change["controllerCurves"]=hits;
        }

        internal static System.Collections.Generic.IEnumerable<(string controller,string clip,string path,bool enabled,string channel)>
            BlendBindings(SkinnedMeshRenderer skin,string[] names)
        {
            var properties=names.ToDictionary(n=>"blendShape."+n,n=>n,StringComparer.Ordinal);
            foreach (var animator in skin.GetComponentsInParent<Animator>(true))
            {
                var controller=animator.runtimeAnimatorController;
                if (!controller) continue;
                string path=AnimationUtility.CalculateTransformPath(skin.transform,animator.transform);
                foreach (var clip in controller.animationClips.Where(c=>c).Distinct().OrderBy(c=>c.name,StringComparer.Ordinal))
                {
                    foreach (var curve in AnimationUtility.GetCurveBindings(clip))
                    {
                        if (curve.type!=typeof(SkinnedMeshRenderer) || curve.path!=path ||
                            !properties.TryGetValue(curve.propertyName,out var channel)) continue;
                        yield return (controller.name,clip.name,path,animator.isActiveAndEnabled,channel);
                    }
                }
            }
        }

        // The clip graph never evaluates layer blending or OnAnimatorIK.
        private static JObject LayerInfo(RuntimeAnimatorController source)
        {
            while (source is AnimatorOverrideController wrapper)
                source=wrapper.runtimeAnimatorController;
            var layers=(source as AnimatorController)?.layers;
            return new JObject {
                ["count"]=layers?.Length,
                ["ikPass"]=layers?.Any(layer=>layer.iKPass),
                ["singleWithoutIKPass"]=layers is { Length:1 } && !layers[0].iKPass
            };
        }

        internal static void Inspect(GameObject root,JObject analysis)
        {
            var rows=new JArray();
            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
            {
                var controller=animator.runtimeAnimatorController;
                if (!controller) continue;
                if (rows.Count>=Limit) throw new ArgumentException("shape.character.motion: select one character.");
                var clips=controller.animationClips.Where(c=>c).Distinct().OrderBy(c=>c.name,StringComparer.Ordinal).ToArray();
                rows.Add(new JObject {
                    ["path"]=AnimationUtility.CalculateTransformPath(animator.transform,root.transform),
                    ["controller"]=controller.name,["enabled"]=animator.isActiveAndEnabled,
                    ["humanoid"]=animator.avatar && animator.avatar.isValid && animator.avatar.isHuman,
                    ["layers"]=LayerInfo(controller),["clipCount"]=clips.Length,["truncated"]=clips.Length>Limit,
                    ["clips"]=new JArray(clips.Take(Limit).Select(c=>new JObject {
                        ["name"]=c.name,["length"]=c.length,["humanoid"]=c.humanMotion }))
                });
            }
            if (rows.Count!=0) analysis["animators"]=rows;
        }

        private static ArgumentException Invalid(string reason)=>new("shape.character.motion: "+reason);

        private static (Animator animator,AnimationClip clip) Resolve(GameObject root,JToken options)
        {
            if (options is not JObject obj || obj.Properties().Any(p=>p.Name is not ("clip" or "controller" or "seconds" or "requireRetained" or "requireSingleLayer" or "maxOtherDisplacement" or "review" or "contacts" or "requireClear" or "requireNoNewContact" or "maxContactGrowth")) ||
                obj["requireNoNewContact"]!=null && (obj["requireNoNewContact"].Type!=JTokenType.Boolean || obj["contacts"]==null) ||
                obj["requireClear"]!=null && (obj["requireClear"].Type!=JTokenType.Boolean || obj["contacts"]==null) ||
                obj["controller"]!=null && obj["controller"].Type!=JTokenType.Boolean ||
                obj["requireSingleLayer"]!=null && obj["requireSingleLayer"].Type!=JTokenType.Boolean ||
                obj["review"]!=null && obj["review"].Type!=JTokenType.Boolean ||
                obj["clip"]?.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)obj["clip"]) ||
                obj["seconds"]?.Type is not (JTokenType.Float or JTokenType.Integer) ||
                obj["requireRetained"]!=null && obj["requireRetained"].Type!=JTokenType.Boolean)
                throw Invalid("supply clip and seconds, with optional booleans controller, requireRetained, requireSingleLayer and review.");
            if (obj["maxContactGrowth"] is JToken growth && (obj["contacts"]==null ||
                growth.Type is not (JTokenType.Float or JTokenType.Integer) || !float.IsFinite((float)growth) || (double)growth<0))
                throw Invalid("maxContactGrowth requires contacts and a finite non-negative distance.");
            var controllers=root.GetComponentsInChildren<Animator>(true).Where(a=>a.runtimeAnimatorController).ToArray();
            if (controllers.Length!=1 || !controllers[0].enabled)
                throw Invalid("select a character with one enabled controller.");
            var animator=controllers[0];
            if ((bool?)obj["requireSingleLayer"]==true &&
                !(bool)LayerInfo(animator.runtimeAnimatorController)["singleWithoutIKPass"])
                throw Invalid("expected a single Animator layer with IK Pass disabled.");
            var matches=animator.runtimeAnimatorController.animationClips
                .Where(c=>c && c.name==(string)obj["clip"]).Distinct().ToArray();
            if (matches.Length!=1) throw Invalid("expected a unique controller clip.");
            var clip=matches[0];
            double time=(double)obj["seconds"];
            bool playback=(bool?)obj["controller"]==true;
            if (clip.legacy || clip.length<=0 || !double.IsFinite(time) || time<0 || time>(playback ? 30 : clip.length))
                throw Invalid(playback ? "use a non-legacy clip and 0 to 30 seconds from controller entry." :
                    "use a non-legacy clip and a time within its duration.");
            RequireBindings(animator,clip);
            return (animator,clip);
        }

        private static void RequireBindings(Animator animator,AnimationClip clip)
        {
            if (clip.humanMotion && !(animator.avatar && animator.avatar.isValid && animator.avatar.isHuman))
                throw Invalid("a humanoid clip requires a valid Humanoid avatar.");
            // A Playable can advance normally while every curve targets a missing hierarchy.
            // A no-op sample would otherwise report every requested change as retained.
            var tracks=AnimationUtility.GetCurveBindings(clip).Where(b=>b.type==typeof(Transform))
                .Select(b=>b.path).Distinct().ToArray();
            if (!clip.humanMotion && tracks.Length==0)
                throw Invalid("the generic clip has no Transform tracks for the sampled skeleton.");
            foreach (var path in tracks)
                if (!string.IsNullOrEmpty(path) && !animator.transform.Find(path))
                    throw Invalid("missing Transform track target: "+path);
        }

        // Animation is evaluated only on the private skeleton. Material, visibility and
        // BlendShape curves cannot be silently ignored in a material comparison.
        internal static System.Collections.Generic.Dictionary<Transform,Pose> SampleSurfacePose(
            GameObject subject,AnimationClip clip,float seconds)
        {
            var animators=subject.GetComponentsInChildren<Animator>().Where(a=>a.enabled).ToArray();
            if (animators.Length!=1) throw Invalid("expected one enabled Animator for a posed comparison.");
            var animator=animators[0];
            RequireBindings(animator,clip);
            if (AnimationUtility.GetObjectReferenceCurveBindings(clip).Length!=0 ||
                AnimationUtility.GetCurveBindings(clip).Any(b=>b.type!=typeof(Transform) && b.type!=typeof(Animator)))
                throw Invalid("posed comparison requires a skeletal clip.");
            var joints=animator.GetComponentsInChildren<Transform>(true);
            var poses=Sample(animator,clip,seconds,joints,null);
            var map=joints.Select((joint,i)=>(joint,i)).ToDictionary(x=>x.joint,x=>poses[x.i]);
            // Keep the original root placement and scale in the shared camera frame.
            map.Remove(animator.transform);
            return map;
        }

        private static JToken[] Samples(GameObject root,JToken options)
        {
            if (options is JObject request && request["fps"] is JToken fps)
            {
                if (fps.Type!=JTokenType.Integer || (double)fps<1 || (double)fps>120 ||
                    request["seconds"]!=null || request["review"]!=null)
                    throw Invalid("use fps 1..120 instead of seconds and review for a clip scan.");
                var frame=(JObject)request.DeepClone();
                frame.Remove("fps");
                frame["seconds"]=0;
                var (actor,clip)=Resolve(root,frame);
                int rate=(int)fps;
                double end=clip.length;
                double intervals=Math.Max(1,Math.Ceiling(end*rate-0.00005));
                if (!double.IsFinite(end) || intervals>600 ||
                    (intervals+1)*actor.GetComponentsInChildren<Transform>(true).Length>150000)
                    throw Invalid("lower fps to stay within 601 samples and 150000 joint poses.");
                // Each time point replays from entry. Bound the sum of rounded-up 60 Hz steps per side.
                if ((bool?)frame["controller"]==true &&
                    (end>30 || 30*intervals*(intervals-1)/rate+60*end+intervals>300000))
                    throw Invalid("controller scans allow 30 seconds and 300000 playback steps per side; lower fps or use a shorter clip.");
                int last=(int)intervals;
                return Enumerable.Range(0,last+1).Select(i=>
                {
                    var row=(JObject)frame.DeepClone();
                    row["seconds"]=i==last ? end : (double)i/rate;
                    return (JToken)row;
                }).ToArray();
            }
            if (options is not JArray samples) return new[]{options};
            if (samples.Count is <1 or >8) throw Invalid("supply one to eight samples.");
            return samples.ToArray();
        }

        // Also watch previously unbound channels: an unsaved curve can be added
        // between preview and apply without changing the controller asset on disk.
        private static string BlendStamp(GameObject source,JObject request)
        {
            var names=request["edits"]?.OfType<JObject>()
                .Where(e=>(string)e["kind"] is "blendShape" or "wardrobe")
                .Select(e=>(string)e["name"]).Distinct().ToArray();
            if (names==null || names.Length==0) return "";
            var targets=source.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s=>s.sharedMesh && names.Any(n=>s.sharedMesh.GetBlendShapeIndex(n)>=0));
            var bindings=targets.SelectMany(s=>s.GetComponentsInParent<Animator>(true)
                .Where(a=>a.runtimeAnimatorController)
                .Select(a=>(animator:a,path:AnimationUtility.CalculateTransformPath(s.transform,a.transform))));
            var result=new System.Text.StringBuilder();
            foreach (var group in bindings.GroupBy(x=>x.animator))
            {
                var animator=group.Key;
                var controller=animator.runtimeAnimatorController;
                var paths=new System.Collections.Generic.HashSet<string>(group.Select(x=>x.path));
                foreach (var clip in controller.animationClips.Where(c=>c).Distinct().OrderBy(c=>c.name,StringComparer.Ordinal))
                {
                    if (!AnimationUtility.GetCurveBindings(clip).Any(b=>b.type==typeof(SkinnedMeshRenderer) &&
                        paths.Contains(b.path) && names.Any(n=>b.propertyName=="blendShape."+n))) continue;
                    result.Append('|').Append(UnitySessionId.Of(animator)).Append(':').Append(animator.isActiveAndEnabled)
                        .Append(':').Append(UnitySessionId.Of(controller)).Append(':').Append(UnitySelectionStamp.MotionContent(clip));
                }
            }
            return result.ToString();
        }

        internal static string Stamp(GameObject source,JObject request)
        {
            var stamp=UnityCharacterExpressions.Stamp(source)+BlendStamp(source,request);
            if (request["motionCheck"] is not JToken options) return stamp;
            try
            {
                var samples=Samples(source,options);
                var resolved=samples.Select(o=>Resolve(source,o)).ToArray();
                if (samples.Any(o=>(bool?)o["controller"]==true))
                {
                    var runtime=resolved[0].animator.runtimeAnimatorController;
                    var graph=ControllerGraph(runtime).OrderBy(o=>UnitySessionId.Of(o));
                    // Include unsaved transitions, masks, layer weights and overrides as well as the named clip.
                    return stamp+"|"+string.Join("|",graph.Select(o=>o is AnimationClip c ?
                        UnitySelectionStamp.MotionContent(c) : EditorJsonUtility.ToJson(o)));
                }
                return stamp+"|"+string.Join("|",resolved.Select(r=>r.clip).Distinct().Select(UnitySelectionStamp.MotionContent));
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException("shape.character.changed: preview the updated controller.",ex);
            }
        }

        internal readonly struct Pose
        {
            internal readonly Vector3 position,scale,inRoot;
            internal readonly Quaternion rotation;
            internal Pose(Transform node,Transform root=null)
            {
                inRoot=root ? root.InverseTransformPoint(node.position) : default;
                position=node.localPosition;
                scale=node.localScale;
                rotation=node.localRotation;
            }
        }

        private static UnityEngine.Object[] ControllerGraph(RuntimeAnimatorController runtime)
        {
            var graph=EditorUtility.CollectDependencies(new UnityEngine.Object[]{runtime});
            if (graph.Any(o=>o is StateMachineBehaviour))
                throw Invalid("controller playback cannot run StateMachineBehaviours.");
            if (runtime.animationClips.Length>Limit)
                throw Invalid("controller playback supports up to 64 clips.");
            return graph.Where(o=>o is AnimatorController or AnimatorOverrideController or AnimatorState or
                AnimatorStateMachine or AnimatorTransitionBase or BlendTree or AvatarMask or AnimationClip).ToArray();
        }

        // Run only the default Animator state machine on a private hierarchy. Never enter
        // Play Mode, invoke clip events, copy user components, or move the live actor.
        private static void Play(Animator target,AnimationClip expected,float seconds,JArray active)
        {
            target.Update(0);
            const float step=1f/60;
            int frames=Mathf.FloorToInt(seconds*60);
            for (int i=0;i<frames;i++) target.Update(step);
            float tail=seconds-frames*step;
            if (tail>0) target.Update(tail);
            bool found=false;
            for (int i=0;i<target.layerCount;i++)
            {
                float weight=i==0 ? 1 : target.GetLayerWeight(i);
                if (weight<=0) continue;
                void Add(AnimatorClipInfo[] clips,bool next)
                {
                    foreach(var info in clips)
                    {
                        if (!info.clip || info.weight<=0) continue;
                        found|=info.clip==expected;
                        active.Add(new JObject { ["layer"]=i,["next"]=next,["clip"]=info.clip.name,
                            ["layerWeight"]=weight,["weight"]=info.weight });
                    }
                }
                Add(target.GetCurrentAnimatorClipInfo(i),false);
                if (target.IsInTransition(i)) Add(target.GetNextAnimatorClipInfo(i),true);
            }
            if (!found) throw Invalid("the requested clip is not active at this controller time.");
        }

        private static Pose[] Sample(Animator source,AnimationClip clip,float seconds,Transform[] joints,JArray active)
        {
            var scene=EditorSceneManager.NewPreviewScene();
            var graph=default(PlayableGraph);
            try
            {
                var copies=UnityCharacterSkeleton.Copy(source.transform,scene);
                var target=copies[source.transform].gameObject.AddComponent<Animator>();
                target.fireEvents=false;
                target.applyRootMotion=false;
                target.cullingMode=AnimatorCullingMode.AlwaysAnimate;
                target.avatar=source.avatar;
                if (active!=null)
                {
                    target.runtimeAnimatorController=source.runtimeAnimatorController;
                    target.Rebind();
                }
                foreach (var (original,copy) in copies)
                    UnityCharacterSkeleton.CopyLocal(original,copy);
                if (active!=null) Play(target,clip,seconds,active);
                else
                {
                    graph=PlayableGraph.Create("SceneReplay single clip");
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var player=AnimationClipPlayable.Create(graph,clip);
                    player.SetApplyFootIK(false);
                    player.SetApplyPlayableIK(false);
                    AnimationPlayableOutput.Create(graph,"Probe",target).SetSourcePlayable(player);
                    graph.Play();
                    player.SetTime(seconds);
                    graph.Evaluate(0);
                    if (!player.IsValid() || !(Math.Abs(player.GetTime()-seconds)<.0001))
                        throw new InvalidOperationException("shape.character.motion: cannot evaluate the selected time.");
                }
                return joints.Select(t=>new Pose(copies[t],target.transform)).ToArray();
            }
            finally
            {
                if (graph.IsValid()) graph.Destroy();
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        // Every required sample gates the same ticket. Return all failures together
        // so callers can see which clip or time invalidated the proposed edit.
        internal static Func<(JToken result,bool passed)> Prepare(GameObject root,JToken options,JArray edits,bool retarget)
        {
            var samples=Samples(root,options);
            if (samples.OfType<JObject>().Count(o=>o["review"]?.Type==JTokenType.Boolean && (bool)o["review"])>1)
                throw Invalid("choose at most one sample for material review.");
            var checks=samples.Select(o=>PrepareOne(root,o,edits,retarget)).ToArray();
            return ()=>
            {
                var outcomes=checks.Select(probe=>probe()).ToArray();
                bool passed=true;
                for (int i=0;i<outcomes.Length;i++)
                {
                    var row=outcomes[i];
                    bool require=(bool?)samples[i]["requireRetained"]==true;
                    bool ok=(!require || (bool)row["retained"]) && (bool?)row["withinLimit"]!=false;
                    if ((bool?)samples[i]["requireClear"]==true && (bool)row["contacts"]["intersects"]) ok=false;
                    if ((bool?)samples[i]["requireNoNewContact"]==true && (bool)row["contacts"]["introduced"]) ok=false;
                    if ((bool?)row["contacts"]?["withinGrowthLimit"]==false) ok=false;
                    row["passed"]=ok;
                    passed&=ok;
                }
                if (options is JObject scan && scan["fps"]!=null)
                {
                    var failed=outcomes.Where(row=>!(bool)row["passed"]).ToArray();
                    var hits=outcomes.Where(row=>(bool?)row["contacts"]?["intersects"]==true).ToArray();
                    var summary=new JObject {
                        ["clip"]=scan["clip"],["scope"]=outcomes[0]["scope"],["fps"]=scan["fps"],
                        ["samples"]=outcomes.Length,["duration"]=outcomes[outcomes.Length-1]["seconds"],
                        ["passed"]=passed,["failedSamples"]=failed.Length,
                        ["retained"]=outcomes.All(row=>(bool)row["retained"])
                    };
                    if (failed.Length>0) summary["firstFailure"]=failed[0];
                    if (scan["contacts"]!=null)
                    {
                        summary["contactSamples"]=hits.Length;
                        summary["originalContactSamples"]=outcomes.Count(row=>(bool)row["contacts"]["before"]);
                        var added=hits.Where(row=>(bool)row["contacts"]["introduced"]).ToArray();
                        summary["newContactSamples"]=added.Length;
                        if (added.Length>0) summary["firstNewContactSeconds"]=added[0]["seconds"];
                        if (scan["maxContactGrowth"]!=null)
                        {
                            var excess=outcomes.Where(row=>!(bool)row["contacts"]["withinGrowthLimit"]).ToArray();
                            // Preserve the earliest worst frame, even when a different guard failed first.
                            var peak=outcomes.Aggregate((best,row)=>
                                (float)row["contacts"]["separationGrowth"]>(float)best["contacts"]["separationGrowth"] ? row : best);
                            summary["peakContactGrowth"]=peak["contacts"]["separationGrowth"];
                            if ((float)summary["peakContactGrowth"]>0)
                            {
                                summary["peakContactGrowthSeconds"]=peak["seconds"];
                                summary["peakContactTriangles"]=peak["contacts"]["peakTriangles"];
                            }
                            summary["excessGrowthSamples"]=excess.Length;
                            if (excess.Length>0) summary["firstExcessGrowthSeconds"]=excess[0]["seconds"];
                        }
                    }
                    if (hits.Length>0) summary["firstContactSeconds"]=hits[0]["seconds"];
                    if (retarget) summary["maxOtherDisplacement"]=outcomes.Max(row=>(float)row["maxOtherDisplacement"]);
                    return (summary,passed);
                }
                JToken result=options is JArray ? new JArray(outcomes) : outcomes[0];
                return (result,passed);
            };
        }

        // Compare two versions of the same pose at the same clip time. Motion of
        // an otherwise untouched bone is not evidence that an edit was preserved.
        private static Func<JObject> PrepareOne(GameObject root,JToken options,JArray edits,bool retarget)
        {
            var (animator,clip)=Resolve(root,options);
            if (options["maxOtherDisplacement"] is JToken limit && (!retarget ||
                limit.Type is not (JTokenType.Float or JTokenType.Integer) || !float.IsFinite((float)limit) || (float)limit<0))
                throw Invalid("maxOtherDisplacement requires retargetArms and a non-negative finite distance.");
            if (!animator.isActiveAndEnabled || edits.OfType<JObject>().Any(e=>
                    (string)e["kind"] is "tint" or "expression" or "blendShape" or "wardrobe"))
                throw Invalid("use an active Animator and skeletal edits only.");
            float seconds=(float)options["seconds"];
            var roles=UnityCharacterRig.Resolve(root).ToDictionary(p=>p.Value,p=>p.Key.ToString());
            if (roles.Keys.Any(t=>!t.IsChildOf(animator.transform)))
                throw Invalid("the controller must own the selected skeleton.");
            // Limb lengths can also move intermediate twist joints with no Humanoid role.
            var joints=animator.GetComponentsInChildren<Transform>(true);
            var original=joints.Select(t=>new Pose(t)).ToArray();
            bool playback=(bool?)options["controller"]==true;
            if (playback) ControllerGraph(animator.runtimeAnimatorController);
            var active=playback ? new JArray() : null;
            var baseline=Sample(animator,clip,seconds,joints,active);
            return () =>
            {
                var rows=new JArray();
                var after=playback ? new JArray() : null;
                var sampled=Sample(animator,clip,seconds,joints,after);
                if (playback && !JToken.DeepEquals(active,after))
                    throw Invalid("controller states changed between samples.");
                for(int i=0;i<joints.Length;i++)
                {
                    var current=new Pose(joints[i]);
                    void Report(string property,float edit,float observed,float error,float tolerance)
                    {
                        if (!float.IsFinite(edit) || !float.IsFinite(observed) || !float.IsFinite(error))
                            throw Invalid("invalid sampled transform.");
                        if (edit<=tolerance) return;
                        string status=observed<=tolerance ? "overwritten" : error<=tolerance ? "retained" : "altered";
                        roles.TryGetValue(joints[i],out var role);
                        rows.Add(new JObject { ["bone"]=role,["property"]=property,
                            ["path"]=AnimationUtility.CalculateTransformPath(joints[i],animator.transform),
                            ["editDelta"]=edit,["sampleDelta"]=observed,["status"]=status });
                    }
                    void Vector(string prop,Vector3 requested,Vector3 actual)=>
                        Report(prop,requested.magnitude,actual.magnitude,(actual-requested).magnitude,.00001f);
                    Vector("localPosition",current.position-original[i].position,sampled[i].position-baseline[i].position);
                    Vector("localScale",current.scale-original[i].scale,sampled[i].scale-baseline[i].scale);
                    var a=Quaternion.Inverse(original[i].rotation)*current.rotation;
                    var b=Quaternion.Inverse(baseline[i].rotation)*sampled[i].rotation;
                    Report("localRotation",Quaternion.Angle(a,Quaternion.identity),Quaternion.Angle(b,Quaternion.identity),
                        Quaternion.Angle(a,b),.08f);
                }
                if (rows.Count==0) throw Invalid("no measurable joint edits to compare.");
                var result=new JObject { ["clip"]=clip.name,["seconds"]=seconds,["joints"]=rows,
                    ["layers"]=LayerInfo(animator.runtimeAnimatorController),
                    ["scope"]=playback ? "controllerDefaults" : "singleClip",["retained"]=rows.All(row=>(string)row["status"]=="retained") };
                if (playback) result["activeClips"]=active;
                if (retarget)
                {
                    var left=animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                    var right=animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
                    float max=0;
                    for (int i=0;i<joints.Length;i++)
                    {
                        var joint=joints[i];
                        if (!roles.ContainsKey(joint) || joint.IsChildOf(left) || joint.IsChildOf(right)) continue;
                        float moved=Vector3.Distance(baseline[i].inRoot,sampled[i].inRoot);
                        if (!float.IsFinite(moved)) throw Invalid("invalid sampled position.");
                        max=Mathf.Max(max,moved);
                    }
                    result["maxOtherDisplacement"]=max;
                    if (options["maxOtherDisplacement"]!=null)
                        result["withinLimit"]=max<=(float)options["maxOtherDisplacement"];
                }
                if (options["contacts"] is JToken contacts)
                {
                    bool measure=options["maxContactGrowth"]!=null;
                    var before=UnityCharacterContacts.Check(root,contacts,joints,baseline,measure);
                    var hit=UnityCharacterContacts.Check(root,contacts,joints,sampled,measure);
                    hit["before"]=before["intersects"];
                    hit["introduced"]=!(bool)before["intersects"] && (bool)hit["intersects"];
                    if (measure)
                    {
                        float growth=Mathf.Max(0,(float)hit["peakSeparation"]-(float)before["peakSeparation"]);
                        hit["originalPeakSeparation"]=before["peakSeparation"];
                        hit["separationGrowth"]=growth;
                        hit["withinGrowthLimit"]=growth<=(float)options["maxContactGrowth"];
                    }
                    result["contacts"]=hit;
                }
                if ((bool?)options["review"]==true)
                    result["review"]=UnityCharacterReview.Capture(root,"full",joints,baseline,sampled);
                return result;
            };
        }
    }
}
