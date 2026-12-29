using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UniVRM10;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Use UniVRM's native center on explicitly selected chains in a scene variant.</summary>
    public static class Vrm10SpringEdit
    {
        public static int Anchor(Vrm10Instance instance,Transform center,params Transform[] roots)
        {
            if (!instance || EditorUtility.IsPersistent(instance) || !instance.gameObject.scene.IsValid() ||
                EditorApplication.isPlayingOrWillChangePlaymode || !center || !center.IsChildOf(instance.transform) ||
                roots==null || roots.Length==0 || roots.Distinct().Count()!=roots.Length)
                throw new ArgumentException("shape.spring: select distinct scene chains in edit mode.");
            var selected=roots.Select(root=>
            {
                if (!root || root==center || !root.IsChildOf(center))
                    throw new ArgumentException("shape.spring: center must be above the selected chain.");
                var matches=instance.SpringBone.Springs.Where(s=>s!=null && s.Joints.Count>0 &&
                    s.Joints[0] && s.Joints[0].transform==root).ToArray();
                if (matches.Length!=1 || matches[0].Joints.Any(j=>!j || !j.transform.IsChildOf(root)))
                    throw new ArgumentException("shape.spring: missing, ambiguous or detached chain.");
                return matches[0];
            }).Where(s=>s.Center!=center).ToArray();
            if (selected.Length==0) return 0;
            Undo.RecordObject(instance,"Anchor secondary motion");
            foreach (var spring in selected) spring.Center=center;
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance);
            return selected.Length;
        }
    }

    [InitializeOnLoad]
    internal sealed class Vrm10ExpressionProvider : ICharacterExpressionProvider
    {
        static Vrm10ExpressionProvider() => UnityCharacterExpressions.Register(new Vrm10ExpressionProvider());

        public bool Supports(GameObject root) => root && root.TryGetComponent(out Vrm10Instance instance) &&
            instance.Vrm && instance.Vrm.Expression != null;

        public string Stamp(GameObject root)
        {
            var instance = root.GetComponent<Vrm10Instance>();
            var defaults = root.GetComponent<Vrm10ExpressionDefaults>();
            var data = new StringBuilder().Append(instance.enabled).Append(instance.UpdateType)
                .Append(JsonUtility.ToJson(instance.Vrm.Expression));
            foreach (var (preset,clip) in instance.Vrm.Expression.Clips)
                data.Append(preset).Append(clip.name.Length).Append(':').Append(clip.name).Append(JsonUtility.ToJson(clip));
            if (defaults) data.Append(defaults.enabled).Append(JsonUtility.ToJson(defaults));
            return Hash128.Compute(data.ToString()).ToString();
        }

        public void RequireTint(SkinnedMeshRenderer skin,string material)
        {
            foreach (var instance in skin.GetComponentsInParent<Vrm10Instance>(true))
            {
                if (!Supports(instance.gameObject)) continue;
                foreach (var (_,clip) in instance.Vrm.Expression.Clips)
                    if (clip.MaterialColorBindings.Any(b=>b.MaterialName==material) ||
                        clip.MaterialUVBindings.Any(b=>b.MaterialName==material))
                        throw Invalid("A VRM expression controls material "+material+".");
            }
        }

        public void RequireRawEdit(SkinnedMeshRenderer skin,int index)
        {
            // A child selection can be driven by a VRM ancestor outside the selected root.
            foreach (var instance in skin.GetComponentsInParent<Vrm10Instance>(true))
            {
                if (!instance.enabled || instance.UpdateType == Vrm10Instance.UpdateTypes.None ||
                    !Supports(instance.gameObject)) continue;
                string path=AnimationUtility.CalculateTransformPath(skin.transform,instance.transform);
                foreach (var (_,clip) in instance.Vrm.Expression.Clips)
                    if (clip.MorphTargetBindings.Any(b=>b.Index==index && b.RelativePath==path))
                        throw Invalid("VRM controls this morph. Select the character root and edit " +
                            Vrm10ExpressionDefaults.Id(instance.Vrm.Expression.CreateKey(clip)));
            }
        }

        private static ArgumentException Invalid(string message) =>
            new ArgumentException("shape.character.expression: " + message);

        private static string Disabled(Vrm10Instance instance,Vrm10ExpressionDefaults defaults)
        {
            if (!instance.enabled || instance.UpdateType == Vrm10Instance.UpdateTypes.None)
                return "VRM automatic updates are disabled.";
            if (defaults && !defaults.enabled) return "Expression defaults are disabled.";
            return null;
        }

        // Match UniVRM's exact relative path and renderer. A duplicate sibling name is ambiguous.
        private static SkinnedMeshRenderer Resolve(Transform root,MorphTargetBinding binding)
        {
            if (string.IsNullOrEmpty(binding.RelativePath) || binding.Index < 0 ||
                !float.IsFinite(binding.Weight) || binding.Weight < 0 || binding.Weight > 1) return null;
            var target = root;
            foreach (string segment in binding.RelativePath.Split('/'))
            {
                Transform next = null;
                foreach (Transform child in target)
                {
                    if (child.name != segment) continue;
                    if (next) return null;
                    next = child;
                }
                if (!next) return null;
                target = next;
            }
            var skins = target.GetComponents<SkinnedMeshRenderer>();
            if (skins.Length != 1) return null;
            var mesh = skins[0].sharedMesh;
            if (!mesh || binding.Index >= mesh.blendShapeCount) return null;
            string name = mesh.GetBlendShapeName(binding.Index);
            return !string.IsNullOrEmpty(name) && mesh.GetBlendShapeIndex(name) == binding.Index ? skins[0] : null;
        }

        private sealed class Channel
        {
            public ExpressionKey Key;
            public string Id;
            public VRM10Expression Clip;
            public string Error;
            public readonly List<(SkinnedMeshRenderer skin,MorphTargetBinding binding)> Targets = new();
        }

        private static IEnumerable<Channel> Read(Vrm10Instance instance)
        {
            var expressions = instance.Vrm.Expression;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_,clip) in expressions.Clips)
            {
                var key = expressions.CreateKey(clip);
                string id = Vrm10ExpressionDefaults.Id(key);
                if (!seen.Add(id)) throw Invalid("Duplicate VRM channel " + id);
                var channel = new Channel { Key=key, Id=id, Clip=clip };
                if (clip.MaterialColorBindings.Length > 0 || clip.MaterialUVBindings.Length > 0 ||
                    clip.NodeTransformBindings.Length > 0)
                    channel.Error = "Material, UV or transform bindings cannot be previewed.";
                else if (!clip.MorphTargetBindings.Any(b => b.Weight > 0))
                    channel.Error = "Empty clip with no active morph bindings.";
                else if (key.IsLookAt) channel.Error = "Controlled by VRM LookAt.";

                var targets = new HashSet<(SkinnedMeshRenderer,int)>();
                foreach (var binding in clip.MorphTargetBindings)
                {
                    var skin = Resolve(instance.transform,binding);
                    if (!skin || !targets.Add((skin,binding.Index)))
                        channel.Error = "Invalid or ambiguous morph binding.";
                    channel.Targets.Add((skin,binding));
                }
                yield return channel;
            }
        }

        public JObject Inspect(GameObject root)
        {
            var instance = root.GetComponent<Vrm10Instance>();
            var defaults = root.GetComponent<Vrm10ExpressionDefaults>();
            string disabled = Disabled(instance,defaults);
            var weights = new JObject();
            if (defaults && defaults.weights != null)
                foreach (var entry in defaults.weights)
                    if (!string.IsNullOrEmpty(entry.channel)) weights[entry.channel] = entry.weight;
            var channels = new JArray();
            foreach (var channel in Read(instance))
            {
                string error = disabled ?? channel.Error;
                var bindings = new JArray();
                foreach (var (skin,binding) in channel.Targets)
                    bindings.Add(new JObject { ["path"]=binding.RelativePath, ["index"]=binding.Index,
                        ["name"]=skin ? skin.sharedMesh.GetBlendShapeName(binding.Index) : null, ["weight"]=binding.Weight });
                var item = new JObject { ["key"]=channel.Id, ["weight"]=(float?)weights[channel.Id] ?? 0f,
                    ["binary"]=channel.Clip.IsBinary, ["editable"]=error==null, ["bindings"]=bindings };
                if (error != null) item["reason"] = error;
                channels.Add(item);
            }
            return new JObject { ["provider"]="vrm10", ["weights"]=weights, ["channels"]=channels };
        }

        public Func<JObject> Prepare(GameObject root,JObject edit,Action<SkinnedMeshRenderer,string> claim)
        {
            if ((string)edit["kind"] != "expression" || edit["weights"] is not JObject weights || edit.Count != 2 || weights.Count == 0)
                throw Invalid("Supply only kind and a nonempty weights object. Use zero to clear a key.");
            var instance = root.GetComponent<Vrm10Instance>();
            var defaults = root.GetComponent<Vrm10ExpressionDefaults>();
            string disabled = Disabled(instance,defaults);
            if (disabled != null) throw Invalid(disabled);
            var channels = Read(instance).ToDictionary(c => c.Id,StringComparer.Ordinal);
            var inputs = channels.Values.ToDictionary(c => c.Key,c => 0f,ExpressionKey.Comparer);
            var entries = new List<Vrm10ExpressionDefaults.Entry>();
            var requested = new HashSet<(SkinnedMeshRenderer,int)>();
            if (defaults && defaults.weights != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var old in defaults.weights)
                {
                    if (string.IsNullOrWhiteSpace(old.channel) || !seen.Add(old.channel) ||
                        !channels.TryGetValue(old.channel,out var previous) || previous.Error != null ||
                        !float.IsFinite(old.weight) || old.weight < 0 || old.weight > 1)
                        throw Invalid("Inspect stale or invalid expression defaults first.");
                    inputs[previous.Key]=old.weight;
                }
            }
            var validator=Vrm10RuntimeExpression.ExpressionValidatorFactory.Create(instance.Vrm.Expression);
            var oldActual=new Dictionary<ExpressionKey,float>(ExpressionKey.Comparer);
            validator.Validate(inputs,oldActual,default,out _,out _,out _,out _);
            foreach (var property in weights.Properties())
            {
                if (!channels.TryGetValue(property.Name,out var channel)) throw Invalid("Unknown channel " + property.Name);
                if (property.Value.Type is not (JTokenType.Float or JTokenType.Integer) ||
                    !double.IsFinite((double)property.Value) || (double)property.Value < 0 || (double)property.Value > 1)
                    throw Invalid("Expected a weight from 0 to 1 for " + property.Name);
                float value = (float)property.Value;
                if (channel.Error != null) throw Invalid(channel.Id + " " + channel.Error);
                inputs[channel.Key] = value;
                foreach (var (skin,binding) in channel.Targets) requested.Add((skin,binding.Index));
            }

            // Use the same binary and blink/mouth override logic as play mode, without creating a live runtime.
            var actual = new Dictionary<ExpressionKey,float>(ExpressionKey.Comparer);
            validator.Validate(inputs,actual,default,out _,out _,out _,out _);
            var effective = new JObject();
            var totals = new Dictionary<(SkinnedMeshRenderer skin,int index),(float before,float after)>();
            foreach (var channel in channels.Values)
            {
                float value = actual[channel.Key];
                float input = inputs[channel.Key];
                if (input > 0)
                {
                    if (value <= 0 || !float.IsFinite(value))
                        throw Invalid(channel.Id + " is suppressed or rounds to zero. Clear it or adjust incompatible inputs.");
                    entries.Add(new Vrm10ExpressionDefaults.Entry { channel=channel.Id, weight=input });
                }
                if (input > 0 || weights[channel.Id] != null) effective[channel.Id]=value;
                foreach (var (skin,binding) in channel.Targets)
                {
                    if (!skin) continue;
                    var target = (skin,binding.Index);
                    totals.TryGetValue(target,out var current);
                    float scale=binding.Weight * MorphTargetBinding.VRM_TO_UNITY;
                    totals[target] = (current.before + scale * oldActual[channel.Key],current.after + scale * value);
                }
            }
            var changes = new List<(SkinnedMeshRenderer skin,string name,float weight)>();
            foreach (var pair in totals)
            {
                var (skin,index) = pair.Key;
                float before = skin.GetBlendShapeWeight(index);
                if (!float.IsFinite(before)) throw Invalid("Invalid current morph weight.");
                if (pair.Value.after == before) continue;
                if (!requested.Contains(pair.Key) && !Mathf.Approximately(pair.Value.before,before))
                    throw Invalid("Unrelated raw override on " + skin.name + " at index " + index + ". Resolve it first.");
                var mesh = skin.sharedMesh;
                string name = mesh.GetBlendShapeName(index);
                if (!float.IsFinite(pair.Value.after) || pair.Value.after < 0 || pair.Value.after > 100 ||
                    (pair.Value.after > 0 && !Enumerable.Range(0,mesh.GetBlendShapeFrameCount(index))
                        .Any(i => mesh.GetBlendShapeFrameWeight(index,i) >= pair.Value.after)))
                    throw Invalid("Combined weights exceed the authored range for " + name);
                claim(skin,name);
                changes.Add((skin,name,pair.Value.after));
            }

            return () =>
            {
                if (defaults || entries.Count > 0)
                {
                    if (!defaults) defaults = Undo.AddComponent<Vrm10ExpressionDefaults>(root);
                    Undo.RecordObject(defaults,"Character expression defaults");
                    defaults.weights = entries.ToArray();
                    PrefabUtility.RecordPrefabInstancePropertyModifications(defaults);
                }
                var linked = new JArray();
                foreach (var (skin,name,weight) in changes)
                    linked.Add(UnityCharacterEdits.Blend(root,skin,name,weight));
                return new JObject { ["kind"]="expression", ["weights"]=weights.DeepClone(),
                    ["actualWeights"]=effective, ["linked"]=linked };
            };
        }
    }
}
