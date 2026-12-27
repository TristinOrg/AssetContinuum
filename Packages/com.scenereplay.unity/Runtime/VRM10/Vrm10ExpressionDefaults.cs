using System;
using System.Collections.Generic;
using UniVRM10;
using UnityEngine;

namespace SceneReplay.Unity
{
    /// <summary>Set initial expression inputs once, after Vrm10Instance.Start. Animation retains control.</summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(11001)]
    public sealed class Vrm10ExpressionDefaults : MonoBehaviour
    {
        [Serializable]
        public struct Entry
        {
            public string channel;
            [Range(0f,1f)] public float weight;
        }

        public Entry[] weights = Array.Empty<Entry>();

        public static string Id(ExpressionKey key) =>
            (key.Preset == ExpressionPreset.custom ? "custom:" : "preset:") + key.Name;

        private void Start()
        {
            var instance = GetComponent<Vrm10Instance>();
            if (weights == null || weights.Length == 0 || !instance || !instance.isActiveAndEnabled ||
                !instance.Vrm || instance.UpdateType == Vrm10Instance.UpdateTypes.None) return;

            var expression = instance.Runtime.Expression;
            var keys = new Dictionary<string,ExpressionKey>(StringComparer.Ordinal);
            foreach (var key in expression.ExpressionKeys) keys.Add(Id(key),key);
            var inputs = new Dictionary<ExpressionKey,float>(ExpressionKey.Comparer);
            foreach (var entry in weights)
            {
                if (string.IsNullOrEmpty(entry.channel) || !keys.TryGetValue(entry.channel,out var key) ||
                    !float.IsFinite(entry.weight) || entry.weight < 0 || entry.weight > 1 ||
                    !inputs.TryAdd(key,entry.weight))
                {
                    Debug.LogWarning("SceneReplay ignored invalid or stale VRM expression defaults.",this);
                    return;
                }
            }
            expression.SetWeights(inputs);
        }
    }
}
