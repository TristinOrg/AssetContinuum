using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>
    /// Checks one trusted, already compiled local-space edit on a disposable MeshFilter.
    /// Not a sandbox. Callbacks must use only their arguments, register any created meshes
    /// with Undo and leave global Editor state, assets and the Undo history alone.
    /// </summary>
    public static class UnityScriptEdit
    {
        /// <summary>Independent intent for each source vertex. Return the input to pin that vertex.</summary>
        public delegate Vector3 ExpectedPosition(Bounds bounds, Vector3 point);

        public static ExpectedPosition Stretch(int axis, float factor) => Scale(axis, factor, false);
        public static ExpectedPosition Radius(int axis, float factor) => Scale(axis, factor, true);

        static ExpectedPosition Scale(int axis, float factor, bool radial)
        {
            if (axis < 0 || axis > 2 || !float.IsFinite(factor) || factor <= 0 || factor == 1)
                throw new ArgumentException("shape.script.intent: provide a local axis and a positive non-unit factor.");
            return new ScaleIntent(axis, factor, radial).Position;
        }

        // Only the built-in positive scales guarantee orientation. Custom intents
        // may legitimately rotate a surface or change the tangent handedness.
        sealed class ScaleIntent
        {
            readonly int axis;
            readonly float factor;
            readonly bool radial;

            internal ScaleIntent(int axis, float factor, bool radial)
            {
                this.axis = axis;
                this.factor = factor;
                this.radial = radial;
            }

            internal void RequireExtent(UnityMeshEdit.Target target)
            {
                var bounds = target.Mesh.bounds;
                if (radial || bounds.size[axis] != 0) return;
                // Bounds can be authored manually. Only reject a proven no-op.
                if (target.Mesh.vertices.All(p => p[axis] == bounds.min[axis]))
                    throw new ArgumentException($"shape.script.extent: {target.Filter.name} ({target.Focus}) has zero extent on local {"XYZ"[axis]}. Review the axis or selection.");
            }

            internal Vector3 Position(Bounds bounds, Vector3 point)
            {
                var anchor = radial ? bounds.center : bounds.min;
                for (int i = 0; i < 3; i++)
                    if ((i != axis) == radial)
                        point[i] = anchor[i] + factor * (point[i] - anchor[i]);
                return point;
            }
        }

        /// <summary>Return a single-use UnityEditPreview ticket. Apply replays data, never the callback.</summary>
        public static string Preview(GameObject root, JToken focus, Func<GameObject, bool> script, ExpectedPosition intent)
            => Preview(root, focus, script, intent, refitBox: false);

        /// <summary>Opt in only for a fitted, enabled solid box. A mismatched box fails before script execution
        /// with ArgumentException.ParamName equal to "refitBox". The default leaves primitive colliders alone.</summary>
        public static string Preview(GameObject root, JToken focus, Func<GameObject, bool> script, ExpectedPosition intent,
            bool refitBox)
        {
            UnityEditPreview.Clear();
            var saved = (focus as JObject)?["bookmark"] != null ? focus.DeepClone() : null;
            var target = Resolve(root, saved ?? focus);
            var box = FittedBox(target, refitBox);
            var patch = Measure(target, script, intent, box, CheckInput(target, intent));
            if (saved != null)
            {
                // Isolated local scripts cannot depend on siblings. Keep the original selection as
                // ticket owner, recheck the saved frame and watch the entire target subtree.
                var write = target.Prepare(patch.Report, patch.Write, patch.Finish, target.Filter.gameObject);
                return UnityEditPreview.Stage(root, new JArray(patch.Report), 1, () =>
                {
                    if (Resolve(root, saved).Filter != target.Filter)
                        throw new InvalidOperationException("shape.script.stale: bookmarked filter changed.");
                    write();
                    return 1;
                });
            }
            return target.Stage(patch.Report, patch.Write, patch.Finish).ToString(Formatting.None);
        }

        /// <summary>
        /// Stage disjoint descendants under one selection. A read-only check can inspect the combined
        /// scene after all local readbacks. False or an exception reverts the entire operation.
        /// </summary>
        public static string PreviewBatch(GameObject root, GameObject[] instances, JToken focus,
            Func<GameObject, bool> script, ExpectedPosition intent, Func<bool> check = null)
            => PreviewBatch(root, instances, focus, script, intent, false, check);

        /// <summary>Refit solid fitted boxes. Explicitly allow missing boxes for mixed sets.</summary>
        public static string PreviewBatch(GameObject root, GameObject[] instances, JToken focus,
            Func<GameObject, bool> script, ExpectedPosition intent, bool refitBox, Func<bool> check = null,
            bool allowMissingBox = false)
        {
            UnityEditPreview.Clear();
            UnityModelEdit.RequireScene(root);
            if (instances == null || instances.Length is < 1 or > 32 ||
                instances.Any(a => !a || !a.transform.IsChildOf(root.transform) ||
                    instances.Count(b => b && a.transform.IsChildOf(b.transform)) != 1))
                throw new ArgumentException("shape.script.batch: select 1 to 32 disjoint instances under this root.");

            var targets = instances.Select(go => Resolve(go, focus)).ToArray();
            return StageBatch(root, targets, script, intent, refitBox, check, allowMissingBox, false);
        }

        /// <summary>Edit exact static mesh components, including a mesh and its nested mesh children.
        /// No hierarchy or transform writes are permitted. Resolve the filters again after reload.</summary>
        public static string PreviewMeshBatch(GameObject root, MeshFilter[] filters,
            Func<GameObject, bool> script, ExpectedPosition intent, Func<bool> check = null,
            bool refitBox = false, bool allowMissingBox = false)
        {
            UnityEditPreview.Clear();
            UnityModelEdit.RequireScene(root);
            if (filters == null || filters.Length is < 1 or > 32 ||
                filters.Any(f => !f || !f.transform.IsChildOf(root.transform)) ||
                filters.Distinct().Count() != filters.Length)
                throw new ArgumentException("shape.script.batch: select 1 to 32 distinct mesh filters under this root.");
            var targets = filters.Select(f => Resolve(root, UnitySessionId.Selector(f.transform))).ToArray();
            if (targets.Where((t, i) => t.Filter != filters[i]).Any())
                throw new ArgumentException("shape.script.batch: ambiguous mesh filter on the selected object.");
            return StageBatch(root, targets, script, intent, refitBox, check, allowMissingBox, true);
        }

        static string StageBatch(GameObject root, UnityMeshEdit.Target[] targets,
            Func<GameObject, bool> script, ExpectedPosition intent, bool refitBox, Func<bool> check,
            bool allowMissingBox, bool exact)
        {
            if (allowMissingBox && !refitBox)
                throw new ArgumentException("shape.script.box: allowMissingBox requires refitBox.", nameof(allowMissingBox));
            if (targets.Sum(target => (long)target.Mesh.vertexCount) > 600000)
                throw new ArgumentException("shape.script.limit: split batches above 600000 vertices.");
            var boxes = targets.Select(t => FittedBox(t, refitBox, allowMissingBox)).ToArray();
            var links = targets.Select(t => CheckInput(t, intent)).ToArray();
            var stamp = UnitySelectionStamp.Capture(root);
            var changes = new JArray();
            var writes = new Action[targets.Length];
            for (int i = 0; i < targets.Length; i++)
            {
                var target = targets[i];
                var patch = Measure(target, script, intent, boxes[i], links[i]);
                var scope = exact ? target.Filter.gameObject : target.Root;
                patch.Report["instance"] = UnitySessionId.Of(scope);
                writes[i] = target.Prepare(patch.Report, patch.Write, patch.Finish, scope);
                changes.Add(patch.Report);
            }
            // Parent stamps include descendants. Check and write parents first,
            // retaining caller order for callbacks, reports and peers at equal depth.
            if (exact)
            {
                int Depth(int i) => targets.Count(t => targets[i].Filter.transform.IsChildOf(t.Filter.transform));
                writes = Enumerable.Range(0, writes.Length).OrderBy(Depth).Select(i => writes[i]).ToArray();
            }
            return UnityEditPreview.Stage(root, changes, writes.Length, () =>
            {
                UnityModelEdit.RequireScene(root);
                if (UnitySelectionStamp.Capture(root) != stamp)
                    throw new InvalidOperationException("shape.script.stale: batch selection changed.");
                UnityModelEdit.Commit(() =>
                {
                    foreach (var write in writes) write();
                    if (check != null && !check())
                        throw new InvalidOperationException("shape.script.check: combined scene failed acceptance.");
                });
                return writes.Length;
            });
        }

        static BoxCollider FittedBox(UnityMeshEdit.Target target, bool refitBox, bool allowMissingBox = false)
        {
            BoxCollider box = null;
            if (refitBox)
            {
                box = target.Filter.GetComponent<BoxCollider>();
                if (!box && allowMissingBox && target.Filter.GetComponents<Collider>().All(c => c is MeshCollider))
                    return null;
                if (!box || !box.enabled || box.isTrigger ||
                    target.Filter.GetComponents<Collider>().Any(c => c != box && !(c is MeshCollider)) ||
                    !box.center.Equals(target.Mesh.bounds.center) || !box.size.Equals(target.Mesh.bounds.size))
                    throw new ArgumentException("shape.script.box: review the target collision shape.", nameof(refitBox));
            }
            return box;
        }

        static UnityMeshEdit.Target Resolve(GameObject root, JToken focus)
        {
            UnityModelEdit.RequireScene(root);
            if (focus is JObject selector && selector["bookmark"] != null)
            {
                UnityMeshEdit.Fields(selector, "bookmark");
                var evidence = UnitySceneFleet.ResolveBookmark(root, selector, includeCandidates: false);
                if ((bool?)evidence["resolved"] != true)
                    throw new InvalidOperationException("shape.script.bookmark: " + (string)evidence["reason"]);
                focus = evidence["nodeId"];
            }
            else if (focus is JObject)
            {
                var part = new UnityRoleSelection(root).Find(focus, "script");
                focus = UnitySessionId.Selector(part);
            }
            return new UnityMeshEdit.Target(root, focus);
        }

        // Reject known-incompatible batches before any user callback or trial Undo.
        static int CheckInput(UnityMeshEdit.Target target, ExpectedPosition intent)
        {
            var colliders = target.Filter.GetComponents<MeshCollider>();
            if (colliders.Length > 1 || colliders.Any(c => c.sharedMesh != target.Mesh))
                throw new ArgumentException("shape.script.collider: require at most one linked mesh collider.");
            // Even the isolated callback opens an Undo group. Check before invoking it.
            target.RequireSafePrefabUndo();
            if (intent?.Target is ScaleIntent scale) scale.RequireExtent(target);
            return colliders.Length;
        }

        static Patch Measure(UnityMeshEdit.Target target, Func<GameObject, bool> script, ExpectedPosition intent,
            BoxCollider box, int linkedCount)
        {
            if (script == null || intent == null)
                throw new ArgumentException("shape.script.input: require a script and independent intent.");
            var scene = EditorSceneManager.NewPreviewScene();
            Mesh input = null;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                var proxy = new GameObject(target.Filter.name, typeof(MeshFilter));
                SceneManager.MoveGameObjectToScene(proxy, scene);
                var filter = proxy.GetComponent<MeshFilter>();
                input = UnityMeshEdit.EditableCopy(target.Mesh);
                filter.sharedMesh = input;
                if (linkedCount == 1) proxy.AddComponent<MeshCollider>().sharedMesh = input;
                if (!script(proxy))
                    throw new InvalidOperationException("shape.script.refused: script declined the isolated mesh.");
                if (!filter || !filter.sharedMesh || !filter.sharedMesh.isReadable ||
                    proxy.transform.parent || proxy.transform.childCount != 0 ||
                    proxy.transform.localToWorldMatrix != Matrix4x4.identity || !proxy.activeSelf ||
                    proxy.GetComponents<Component>().Length != 2 + linkedCount)
                    throw new InvalidOperationException("shape.script.scope: expected only a local mesh edit.");
                return new Patch(target, filter.sharedMesh, intent, box);
            }
            finally
            {
                try
                {
                    Undo.FlushUndoRecordObjects();
                    Undo.RevertAllDownToGroup(group);
                }
                finally
                {
                    Undo.IncrementCurrentGroup();
                    EditorSceneManager.ClosePreviewScene(scene);
                    if (input) Object.DestroyImmediate(input);
                }
            }
        }

        sealed class Patch
        {
            readonly UnityMeshEdit.Target target;
            readonly BoxCollider box;
            readonly Vector3[] points;
            readonly Vector3[] normals;
            readonly Vector4[] tangents;
            internal readonly JObject Report;

            internal Patch(UnityMeshEdit.Target target, Mesh result, ExpectedPosition intent, BoxCollider box)
            {
                this.box = box;
                this.target = target;
                var source = target.Mesh;
                if (source.vertexCount != result.vertexCount || result.blendShapeCount != 0 || result.bindposeCount != 0)
                    throw new InvalidOperationException("shape.script.layout: require unchanged static vertex layout.");
                points = result.vertices;
                normals = result.normals;
                tangents = result.tangents;
                UnityLatticeEdit.Verify(source, result, points);
                var oldNormals = source.normals;
                var oldTangents = source.tangents;
                if (normals.Length < oldNormals.Length || tangents.Length < oldTangents.Length ||
                    normals.Where((n, i) => !float.IsFinite(n.sqrMagnitude) ||
                        n.sqrMagnitude < 1e-12f && i < oldNormals.Length && oldNormals[i].sqrMagnitude >= 1e-12f).Any() ||
                    tangents.Where((t, i) => !float.IsFinite(t.sqrMagnitude) ||
                        !ValidTangent(t) && i < oldTangents.Length && ValidTangent(oldTangents[i])).Any())
                    throw new InvalidOperationException("shape.script.attributes: missing or invalid shading data.");

                if (intent.Target is ScaleIntent)
                {
                    // Positive diagonal scale and its inverse transpose both have
                    // positive dot product with every nonzero input direction.
                    for (int i = 0; i < oldNormals.Length; i++)
                        if (oldNormals[i].sqrMagnitude >= 1e-12f && !SameHemisphere(oldNormals[i], normals[i]))
                            throw new InvalidOperationException("shape.script.attributes: normal turned at least 90 degrees.");
                    for (int i = 0; i < oldTangents.Length; i++)
                        if (ValidTangent(oldTangents[i]) && (oldTangents[i].w * tangents[i].w < 0 ||
                            !SameHemisphere(oldTangents[i], tangents[i])))
                            throw new InvalidOperationException("shape.script.attributes: tangent direction or handedness changed incompatibly.");
                }

                var before = source.vertices;
                var bounds = source.bounds;
                var after = new Bounds(points[0], Vector3.zero);
                int changed = 0;
                float error = 0;
                for (int i = 0; i < points.Length; i++)
                {
                    var expected = intent(bounds, before[i]);
                    for (int k = 0; k < 3; k++)
                    {
                        float delta = Mathf.Abs(expected[k] - points[i][k]);
                        // Recomputing a pivot can perturb even a stationary coordinate.
                        // Allow one part in ten million of this axis, never of a longer axis.
                        float tolerance = bounds.size[k] * (expected[k] == before[i][k] ? 1e-7f : 1e-5f);
                        if (!float.IsFinite(delta) || delta > tolerance)
                            throw new InvalidOperationException($"shape.script.intent: vertex {i}, axis {k}, error {delta}.");
                        error = Mathf.Max(error, delta);
                    }
                    if (!points[i].Equals(before[i])) changed++;
                    after.Encapsulate(points[i]);
                }
                if (changed == 0) throw new InvalidOperationException("shape.script.noop: no vertices moved.");
                Report = new JObject
                {
                    ["changedVertices"] = changed, ["vertices"] = points.Length, ["maxError"] = error,
                    ["beforeSize"] = Size(bounds), ["afterSize"] = Size(after)
                };
                if (box)
                {
                    var size = after.size;
                    if (size.x <= 0 || size.y <= 0 || size.z <= 0 || !float.IsFinite(size.sqrMagnitude))
                        throw new InvalidOperationException("shape.script.box: collapsed or invalid volume.");
                    Report["box"] = new JObject
                    {
                        ["beforeCenter"] = new JArray(box.center.x, box.center.y, box.center.z),
                        ["afterCenter"] = new JArray(after.center.x, after.center.y, after.center.z)
                    };
                }
            }

            static bool SameHemisphere(Vector3 a, Vector3 b) =>
                (double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z > 0;

            static bool ValidTangent(Vector4 t) =>
                ((Vector3)t).sqrMagnitude >= 1e-12f && Mathf.Approximately(Mathf.Abs(t.w), 1f);

            static JArray Size(Bounds b) => new JArray(b.size.x, b.size.y, b.size.z);

            internal void Write(Mesh copy)
            {
                copy.vertices = points;
                if (normals.Length > 0) copy.normals = normals;
                if (tangents.Length > 0) copy.tangents = tangents;
                copy.RecalculateBounds();
            }

            internal void Finish()
            {
                var copy = target.Filter.sharedMesh;
                if (!copy || copy == target.Mesh || !copy.normals.SequenceEqual(normals) ||
                    !copy.tangents.SequenceEqual(tangents) ||
                    target.Filter.GetComponents<MeshCollider>().Any(c => c.sharedMesh != copy))
                    throw new InvalidOperationException("shape.script.readback: mesh or collider mismatch.");
                UnityLatticeEdit.Verify(target.Mesh, copy, points);
                if (ReferenceEquals(box, null)) return;

                // Target.Prepare guards collider identity and dimensions and owns the combined Undo.
                Undo.RegisterCompleteObjectUndo(box, "Refit box to edited mesh");
                box.center = copy.bounds.center;
                box.size = copy.bounds.size;
                PrefabUtility.RecordPrefabInstancePropertyModifications(box);
                if (!box.center.Equals(copy.bounds.center) || !box.size.Equals(copy.bounds.size))
                    throw new InvalidOperationException("shape.script.readback: fitted box mismatch.");
            }
        }
    }
}
