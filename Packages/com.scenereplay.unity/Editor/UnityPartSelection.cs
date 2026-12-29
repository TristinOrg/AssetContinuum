using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEditor;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Combines exact semantic predicates with optional local or world-space bulk changes.</summary>
    public static class UnityPartSelection
    {
        private static readonly string Session = "live:" + Guid.NewGuid().ToString("N") + ":";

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
            var allowed = new[] { "role", "shapeType", "colorRole", "rigRole", "material", "tag", "name", "exactName", "exactId", "idPrefix" };
            foreach (var field in where.Properties())
                if (!allowed.Contains(field.Name) || field.Value.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)field.Value))
                    throw new ArgumentException($"shape.selection.invalid: invalid predicate '{field.Name}'.");

            JObject edit = request["edit"] as JObject;
            if (request["edit"] != null && (edit == null || edit.Count == 0 ||
                edit.Properties().Any(p => p.Name != "translate" && p.Name != "translateWorld" && p.Name != "scaleBy")))
                throw new ArgumentException("shape.selection.edit: specify translate, translateWorld or scaleBy.");
            var capture = request["captureSet"];
            var reviewed = request["expectedSet"];
            bool live = capture?.Type == JTokenType.String && (string)capture == "live" ||
                reviewed is JArray items && items.Count > 0 && items[0].Type == JTokenType.String &&
                ((string)items[0]).StartsWith("live:", StringComparison.Ordinal);
            if (capture != null && (edit != null || capture.Type != JTokenType.Boolean && !live) ||
                reviewed != null && (edit == null || reviewed.Type != JTokenType.Array))
                throw new ArgumentException("shape.selection.set: captureSet requires a boolean or live on queries. Supply expectedSet on edits.");
            bool guarded = live || (bool?)capture == true || reviewed != null;
            var expected = request["expectedCount"];
            if (expected != null && (edit == null || expected.Type != JTokenType.Integer ||
                !int.TryParse(expected.ToString(), out int count) || count < 1 || count > 64))
                throw new ArgumentException("shape.selection.count: expectedCount requires an edit and an integer from 1 to 64.");
            bool world = edit?["translateWorld"] != null;
            if (world && edit["translate"] != null)
                throw new ArgumentException("shape.selection.space: choose either translate or translateWorld.");
            Vector3 delta = ReadVector(edit?[world ? "translateWorld" : "translate"], Vector3.zero);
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
                if (edit == null && parts.Count < 100)
                    parts.Add(new JObject { ["id"] = id, ["name"] = part.name,
                        ["path"] = AnimationUtility.CalculateTransformPath(part, root.transform),
                        ["directChild"] = part.parent == root.transform });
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
                        Position = (world ? WorldPosition(part, delta) : part.localPosition + delta).ToForge(),
                        EulerAngles = part.localEulerAngles.ToForge(),
                        Scale = Vector3.Scale(part.localScale, factor).ToForge()
                    } }
                });
            }
            JArray identity = null;
            if (guarded)
            {
                if (hits < 1 || hits > 64)
                    throw new InvalidOperationException("shape.selection.set: select 1 to 64 parts.");
                // Only mint persistent sets from clean scenes. Rechecking an existing
                // set uses round-tripped IDs and must not require saving unrelated work.
                if (!live && (string.IsNullOrEmpty(root.scene.path) || reviewed == null && root.scene.isDirty))
                    throw new InvalidOperationException("shape.selection.set: save the scene or capture a live set.");
                string Key(Transform t) => live ? Session + UnitySessionId.Selector(t) : PersistentId(t);
                identity = new JArray(Key(root.transform));
                foreach (var id in selected.Select(Key).OrderBy(id => id, StringComparer.Ordinal))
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
            IEnumerable<(Transform, Transform, Matrix4x4)> Affected() => selected
                .SelectMany(t => t.GetComponentsInChildren<Transform>(true)).Select(t => (t, t.parent, t.localToWorldMatrix));
            var affected = new HashSet<(Transform, Transform, Matrix4x4)>(Affected());
            void Verify()
            {
                if (!targets.SetEquals(Find(root, where)) || !affected.SetEquals(Affected()))
                    throw new InvalidOperationException("shape.selection.stale: matching parts, hierarchy or world pose changed.");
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
                "exactId" => string.Equals(id, value, StringComparison.Ordinal),
                "idPrefix" => id.StartsWith(value, StringComparison.Ordinal),
                "material" => part.TryGetComponent<Renderer>(out var renderer) &&
                    renderer.sharedMaterials.Any(m => m != null && m.name == value),
                _ => false
            };
        }

        private static Vector3 WorldPosition(Transform part, Vector3 delta)
        {
            var parent = part.parent;
            var local = part.localPosition + (parent ? parent.InverseTransformVector(delta) : delta);
            var reached = parent ? parent.TransformPoint(local) : local;
            float error = (reached - part.position - delta).magnitude;
            if (!float.IsFinite(error) || error > Mathf.Max(1e-5f, delta.magnitude * 1e-4f) ||
                (delta.sqrMagnitude > 0 && reached.Equals(part.position)))
                throw new ArgumentException("shape.selection.space: parent transform or precision prevents world motion.");
            return local;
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
