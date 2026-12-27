using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    // A verified Edit Mode pose may still be driven by an Animator during playback.
    internal static class UnityCharacterMotion
    {
        private const int Limit=64;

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
                    ["clipCount"]=clips.Length,["truncated"]=clips.Length>Limit,
                    ["clips"]=new JArray(clips.Take(Limit).Select(c=>new JObject {
                        ["name"]=c.name,["length"]=c.length,["humanoid"]=c.humanMotion }))
                });
            }
            if (rows.Count!=0) analysis["animators"]=rows;
        }
    }
}
