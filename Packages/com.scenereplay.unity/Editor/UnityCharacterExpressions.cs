using System;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using UnityEngine;

[assembly: InternalsVisibleTo("SceneReplay.Unity.VRM10.Editor")]

namespace SceneReplay.Unity.Editor
{
    // Importers supply metadata and edits. The existing agent owns rollback and verification.
    internal interface ICharacterExpressionProvider
    {
        bool Supports(GameObject root);
        JObject Inspect(GameObject root);
        string Stamp(GameObject root);
        void RequireTint(SkinnedMeshRenderer skin,string material);
        void RequireRawEdit(SkinnedMeshRenderer skin,int index);
        Func<JObject> Prepare(GameObject root,JObject edit,Action<SkinnedMeshRenderer,string> claim);
    }

    internal static class UnityCharacterExpressions
    {
        private static ICharacterExpressionProvider provider;

        internal static void Register(ICharacterExpressionProvider adapter) => provider=adapter;

        internal static ICharacterExpressionProvider For(GameObject root) =>
            provider?.Supports(root)==true ? provider : null;

        internal static void RequireTint(SkinnedMeshRenderer skin,string material) =>
            provider?.RequireTint(skin,material);

        internal static void RequireRawEdit(SkinnedMeshRenderer skin,int index) =>
            provider?.RequireRawEdit(skin,index);

        internal static string Stamp(GameObject source) =>
            UnitySelectionStamp.Capture(source)+"|"+For(source)?.Stamp(source);
    }
}
