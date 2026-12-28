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
            if (options is not JObject obj || obj.Properties().Any(p=>p.Name is not ("clip" or "seconds" or "requireRetained" or "requireSingleLayer" or "maxOtherDisplacement" or "review")) ||
                obj["requireSingleLayer"]!=null && obj["requireSingleLayer"].Type!=JTokenType.Boolean ||
                obj["review"]!=null && obj["review"].Type!=JTokenType.Boolean ||
                obj["clip"]?.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)obj["clip"]) ||
                obj["seconds"]?.Type is not (JTokenType.Float or JTokenType.Integer) ||
                obj["requireRetained"]!=null && obj["requireRetained"].Type!=JTokenType.Boolean)
                throw Invalid("supply clip and seconds, with optional booleans requireRetained, requireSingleLayer and review.");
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
            if (clip.legacy || clip.length<=0 || !double.IsFinite(time) || time<0 || time>clip.length)
                throw Invalid("use a non-legacy clip and a time within its duration.");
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
            return (animator,clip);
        }

        private static JToken[] Samples(JToken options)
        {
            if (options is not JArray samples) return new[]{options};
            if (samples.Count is <1 or >8) throw Invalid("supply one to eight samples.");
            return samples.ToArray();
        }

        internal static string Stamp(GameObject source,JObject request)
        {
            var stamp=UnityCharacterExpressions.Stamp(source);
            if (request["motionCheck"] is not JToken options) return stamp;
            try
            {
                var clips=Samples(options).Select(o=>Resolve(source,o).clip).Distinct();
                return stamp+"|"+string.Join("|",clips.Select(UnitySelectionStamp.MotionContent));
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

        private static Pose[] Sample(Animator source,AnimationClip clip,float seconds,Transform[] joints)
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
                foreach (var (original,copy) in copies)
                    UnityCharacterSkeleton.CopyLocal(original,copy);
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
            var samples=Samples(options);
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
                    row["passed"]=ok;
                    passed&=ok;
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
            var baseline=Sample(animator,clip,seconds,joints);
            return () =>
            {
                var rows=new JArray();
                var sampled=Sample(animator,clip,seconds,joints);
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
                    ["scope"]="singleClip",["retained"]=rows.All(row=>(string)row["status"]=="retained") };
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
                if ((bool?)options["review"]==true)
                    result["review"]=UnityCharacterReview.Capture(root,"full",joints,baseline,sampled);
                return result;
            };
        }
    }
}
