using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEditor;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Combines exact semantic predicates with optional local-space bulk changes.</summary>
    public static class UnityPartSelection
    {
        /// <summary>Returns matches, or stages the entire matching set for a single undoable edit.</summary>
        public static string Select(GameObject root, string json)
        {
            UnityModelEdit.RequireScene(root);
            JObject request = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (request["edit"] != null) UnityEditPreview.Clear();
            if (request["where"] is not JObject where || where.Count == 0 ||
                request.Properties().Any(p => p.Name != "where" && p.Name != "edit" && p.Name != "expectedCount" &&
                    p.Name != "captureSet" && p.Name != "expectedSet"))
                throw new ArgumentException("shape.selection.required: provide a non-empty where object.");
            var allowed = new[] { "role", "shapeType", "colorRole", "rigRole", "material", "tag", "name", "exactName", "idPrefix" };
            foreach (var field in where.Properties())
                if (!allowed.Contains(field.Name) || field.Value.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)field.Value))
                    throw new ArgumentException($"shape.selection.invalid: invalid predicate '{field.Name}'.");

            JObject edit = request["edit"] as JObject;
            if (request["edit"] != null && (edit == null || edit.Count == 0 ||
                edit.Properties().Any(p => p.Name != "translate" && p.Name != "scaleBy")))
                throw new ArgumentException("shape.selection.edit: specify translate or scaleBy.");
            var capture = request["captureSet"];
            var reviewed = request["expectedSet"];
            if (capture != null && (edit != null || capture.Type != JTokenType.Boolean) ||
                reviewed != null && (edit == null || reviewed.Type != JTokenType.Array))
                throw new ArgumentException("shape.selection.set: captureSet is a query flag. Supply expectedSet on edits.");
            bool guarded = (bool?)capture == true || reviewed != null;
            var expected = request["expectedCount"];
            if (expected != null && (edit == null || expected.Type != JTokenType.Integer ||
                !int.TryParse(expected.ToString(), out int count) || count < 1 || count > 64))
                throw new ArgumentException("shape.selection.count: expectedCount requires an edit and an integer from 1 to 64.");
            Vector3 delta = ReadVector(edit?["translate"], Vector3.zero);
            Vector3 factor = ReadVector(edit?["scaleBy"], Vector3.one);
            if (factor.x <= 0 || factor.y <= 0 || factor.z <= 0)
                throw new ArgumentException("shape.selection.scale: use positive scale factors.");

            var parts = new JArray();
            var patch = new ShapePatchDocument();
            var selected = new HashSet<Transform>();
            int hits = 0;
            var targets = new HashSet<(Transform, string)>();
            foreach (var (part, id) in Find(root, where))
            {
                hits++;
                if (parts.Count < 100) parts.Add(new JObject { ["id"] = id, ["name"] = part.name });
                if (edit == null)
                {
                    if (guarded && hits <= 64) selected.Add(part);
                    continue;
                }
                if (hits > 64) throw new ArgumentException("shape.selection.limit: narrow the selection to 64 parts.");
                for (var parent = part.parent; parent != null; parent = parent.parent)
                    if (selected.Contains(parent))
                        throw new ArgumentException("shape.selection.nested: avoid transforming both ancestor and descendant.");
                selected.Add(part);
                targets.Add((part, id));
                patch.Operations.Add(new ShapePatchOperation
                {
                    Kind = ShapePatchOperationKind.UpdateNode, NodeId = id,
                    Update = new ShapeNodeUpdate { Transform = new ShapeTransform
                    {
                        Position = (part.localPosition + delta).ToForge(),
                        EulerAngles = part.localEulerAngles.ToForge(),
                        Scale = Vector3.Scale(part.localScale, factor).ToForge()
                    } }
                });
            }
            JArray identity = null;
            if (guarded)
            {
                if (hits < 1 || hits > 64 || string.IsNullOrEmpty(root.scene.path) || root.scene.isDirty)
                    throw new InvalidOperationException("shape.selection.set: save the scene and select 1 to 64 parts.");
                identity = new JArray(PersistentId(root.transform));
                foreach (var id in selected.Select(PersistentId).OrderBy(id => id, StringComparer.Ordinal))
                    identity.Add(id);
                if (reviewed != null && !JToken.DeepEquals(identity, reviewed))
                    throw new InvalidOperationException("shape.selection.set: reviewed objects changed. Query again.");
            }
            if (edit == null)
            {
                var report = new JObject { ["total"] = hits, ["parts"] = parts, ["truncated"] = hits > parts.Count };
                if (guarded) report["selectionSet"] = identity;
                return report.ToString(Newtonsoft.Json.Formatting.None);
            }
            if (expected != null && hits != (int)expected)
                throw new ArgumentException($"shape.selection.count: expected {expected}, matched {hits}. Review the new set.");
            if (hits == 0) throw new ArgumentException("shape.selection.empty: no matching parts.");
            IEnumerable<(Transform, Transform)> Affected() => selected
                .SelectMany(t => t.GetComponentsInChildren<Transform>(true)).Select(t => (t, t.parent));
            var affected = new HashSet<(Transform, Transform)>(Affected());
            void Verify()
            {
                if (!targets.SetEquals(Find(root, where)) || !affected.SetEquals(Affected()))
                    throw new InvalidOperationException("shape.selection.stale: matching parts or affected hierarchy changed.");
            }
            return UnityEditPreview.Preview(root, new ShapeJsonSerializer().Serialize(patch), Verify);
        }

        private static IEnumerable<(Transform part, string id)> Find(GameObject root, JObject where)
        {
            var model = root.GetComponent<UnityShapeModel>();
            var ids = model?.EnumerateBindings().ToDictionary(p => p.Key, p => p.Value);
            var semantics = model?.EnumerateSemantics().ToDictionary(p => p.Key, p => p.Value);
            foreach (var part in root.GetComponentsInChildren<Transform>(true))
            {
                string id = ids != null && ids.TryGetValue(part, out var stable) ? stable : UnitySessionId.Selector(part);
                UnityPartSemantics data = null;
                semantics?.TryGetValue(part, out data);
                if (!where.Properties().All(p => Matches(part, id, data, p.Name, (string)p.Value))) continue;
                yield return (part, id);
            }
        }

        private static string PersistentId(Transform part)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(part);
            if (id.targetObjectId == 0 || GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) != part)
                throw new InvalidOperationException("shape.selection.set: object has no persistent scene identity.");
            return id.ToString();
        }

        private static bool Matches(Transform part, string id, UnityPartSemantics data, string key, string value)
        {
            return key switch
            {
                "role" => UnityPartRecognition.Identify(part, data).Role == value,
                "shapeType" => data?.ShapeType == value,
                "colorRole" => data?.ColorRole == value,
                "rigRole" => data != null && data.RigRoles.Contains(value),
                "tag" => part.tag == value,
                "exactName" => string.Equals(part.name, value, StringComparison.Ordinal),
                "name" => part.name.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0,
                "idPrefix" => id.StartsWith(value, StringComparison.Ordinal),
                "material" => part.TryGetComponent<Renderer>(out var renderer) &&
                    renderer.sharedMaterials.Any(m => m != null && m.name == value),
                _ => false
            };
        }

        private static Vector3 ReadVector(JToken token, Vector3 fallback)
        {
            if (token == null) return fallback;
            if (token is not JArray array || array.Count != 3 ||
                array.Any(n => n.Type != JTokenType.Float && n.Type != JTokenType.Integer))
                throw new ArgumentException("shape.selection.vector: use three numeric values.");
            return new Vector3((float)array[0], (float)array[1], (float)array[2]);
        }
    }
}
