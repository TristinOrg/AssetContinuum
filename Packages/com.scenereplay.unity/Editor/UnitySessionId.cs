using System;
using System.Globalization;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
#if UNITY_6000_5_OR_NEWER
using SessionKey = System.UInt64;
#else
using SessionKey = System.Int32;
#endif

namespace SceneReplay.Unity.Editor
{
    /// <summary>Live Editor identity only. Use a bookmark to reacquire a part in a different session.</summary>
    public static class UnitySessionId
    {
        private const string Prefix = "unity:";

        public static string Selector(Transform part) =>
            Prefix + Of(part).ToString(CultureInfo.InvariantCulture);

        // Keep signed IDs for legacy consumers and the entire EntityId for newer Editors.
        public static SessionKey Of(Object obj)
        {
            if (obj == null) return 0;
#if UNITY_6000_5_OR_NEWER
            return EntityId.ToULong(obj.GetEntityId());
#else
            return obj.GetInstanceID();
#endif
        }

        internal static ulong Bits(Object obj) => unchecked((ulong)Of(obj));

        internal static void Append(ref Hash128 hash, Object obj)
        {
            var key = Of(obj);
            hash.Append(ref key);
        }

        internal static Transform Resolve(string selector)
        {
            if (!selector.StartsWith(Prefix, StringComparison.Ordinal) ||
                !SessionKey.TryParse(selector.Substring(Prefix.Length), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var key) || key == 0) return null;
#if UNITY_6000_5_OR_NEWER
            return EditorUtility.EntityIdToObject(EntityId.FromULong(key)) as Transform;
#else
            return EditorUtility.InstanceIDToObject(key) as Transform;
#endif
        }
    }
}
