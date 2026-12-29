using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEditor;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Resolve bounded bilingual editing requests against the actual merged mesh.</summary>
    public static class UnityModelPlanner
    {
        private static string InstanceKey(MeshFilter filter)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(filter);
            if (id.targetObjectId != 0 && GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) == filter &&
                (EditorUtility.IsPersistent(filter) || !string.IsNullOrEmpty(filter.gameObject.scene.path)))
                return Hash128.Compute(id.ToString()).ToString();

            const string key = "SceneReplay.RegionSession";
            string session = SessionState.GetString(key, "");
            if (session.Length == 0)
            {
                session = Guid.NewGuid().ToString("N");
                SessionState.SetString(key, session);
            }
            return Hash128.Compute(session + "/" + UnitySessionId.Of(filter)).ToString();
        }

        internal static string RegionSuffix(UnityMeshRegions scan) =>
            "@" + UnitySelectionStamp.MeshContent(scan.Mesh) + "@" + InstanceKey(scan.Filter);

        /// <summary>Inspect region bounds and selectors scoped to this mesh instance.</summary>
        public static JObject InspectGuarded(GameObject root, string focus = null)
        {
            var scan = new UnityMeshRegions(root, focus);
            string suffix = RegionSuffix(scan);
            var result = scan.Report(false);
            result["taskBinding"] = EditorUtility.IsPersistent(root) ? "instantiate" :
                root.GetComponent<UnityShapeModel>() ? "present" : "bind";
            var matrix = scan.Filter.transform.localToWorldMatrix;
            for (int i = 0; i < scan.Parts.Count; i++)
            {
                var region = scan.Parts[i];
                var row = (JObject)result["regions"][i];
                row["guardedId"] = region.Id + suffix;
                AddWorldBounds(row, scan, region, matrix);
            }
            return result;
        }

        private static void AddWorldBounds(JObject row, UnityMeshRegions scan, UnityMeshRegions.Region region, Matrix4x4 matrix)
        {
            var bounds = new Bounds(matrix.MultiplyPoint3x4(scan.Points[region.Vertices[0]]), Vector3.zero);
            foreach (int vertex in region.Vertices)
                bounds.Encapsulate(matrix.MultiplyPoint3x4(scan.Points[vertex]));
            row["worldCenter"] = UnityMeshRegions.Vec(bounds.center);
            row["worldSize"] = UnityMeshRegions.Vec(bounds.size);
        }

        // Only a synchronous instruction-only transaction may reuse its starting signature.
        internal sealed class RegionBatch
        {
            private readonly UnityMeshRegions initial;
            private readonly string geometry;
            internal RegionBatch(GameObject root)
            {
                initial = new UnityMeshRegions(root, null);
                geometry = UnitySelectionStamp.MeshContent(initial.Mesh);
            }

            internal void VerifyFinal(GameObject root)
            {
                if (!Matches(new UnityMeshRegions(root, null), geometry))
                    throw new ArgumentException("shape.region.stale: Final step changed mesh regions. Batch rolled back.");
            }

            internal bool Matches(UnityMeshRegions current, string expected)
            {
                if (expected != geometry || initial.Filter != current.Filter ||
                    initial.Parts.Count != current.Parts.Count) return false;
                for (int i = 0; i < initial.Parts.Count; i++)
                {
                    var a = initial.Parts[i];
                    var b = current.Parts[i];
                    if (a.Id != b.Id || a.Degenerate != b.Degenerate ||
                        !a.Vertices.SequenceEqual(b.Vertices) || !a.Faces.SequenceEqual(b.Faces)) return false;
                }
                return true;
            }
        }

        /// <summary>Return an inspectable plan and single-use preview. Never apply automatically.</summary>
        public static JObject Plan(GameObject root, string text, string focus = null) =>
            Plan(root, text, focus, null);

        internal static JObject Plan(GameObject root, string text, string focus, RegionBatch batch)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 256) throw new ArgumentException("Supply one short instruction.");
            string prompt = Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", "");
            const string part = @"(?<part>r[0-9]+(?:@(?<geometry>[0-9a-f]{32})(?:@(?<instance>[0-9a-f]{32}))?)?|椅面|座面|靠背|桌面|椅腿|桌腿|seat|backrest|tabletop|leg)";
            var move = Regex.Match(prompt, @"^(?:move|把|将)?" + part +
                @"(?:向)?(?<dir>上|下|左|右|up|down|left|right)(?:移动|移)?(?<value>[0-9]+(?:\.[0-9]+)?)(?<unit>厘米|毫米|米|cm|mm|m)$");
            var scale = Regex.Match(prompt, @"^(?:scale|把|将)?" + part +
                @"(?<axis>加宽|加高|加深|wider|taller|deeper)(?<value>[0-9]+(?:\.[0-9]+)?)%$");
            var match = move.Success ? move : scale;
            if (!match.Success) throw new ArgumentException("Expected e.g. move seat up 5cm or 把靠背加宽10%.");
            string key = match.Groups["part"].Value.Split('@')[0];
            string target = key switch
            {
                "椅面" or "座面" or "seat" => "furniture.seat",
                "靠背" or "backrest" => "furniture.back",
                "桌面" or "tabletop" => "furniture.top",
                "椅腿" or "桌腿" or "leg" => "furniture.leg",
                _ => key
            };
            var scan = new UnityMeshRegions(root, focus);
            string geometry = UnitySelectionStamp.MeshContent(scan.Mesh);
            string expected = match.Groups["geometry"].Value;
            if (batch != null && (!match.Groups["instance"].Success || !batch.Matches(scan, expected)))
                throw new ArgumentException("shape.region.stale: Batch input or mesh regions changed. Inspect again.");
            if (batch == null && match.Groups["geometry"].Success && expected != geometry)
                throw new ArgumentException("shape.region.stale: Mesh data changed. Inspect scene-regions and confirm a new selection.");
            string instance = InstanceKey(scan.Filter);
            if (match.Groups["instance"].Success && match.Groups["instance"].Value != instance)
                throw new ArgumentException("shape.region.instance: Select the original mesh instance and inspect its regions again.");
            string Guard(string id) => id + "@" + geometry + "@" + instance;
            var matches = scan.Parts.Where(p => p.Id == target || p.Role == target).ToArray();
            if (matches.Length != 1)
            {
                bool missing = matches.Length == 0;
                var code = missing ? "shape.region.unresolved" : "shape.region.ambiguous";
                var message = missing ? $"No region identified as {target} among {scan.Parts.Count} regions." :
                    $"{matches.Length} matches for {target}: " + string.Join(",", matches.Take(8).Select(p => p.Id));
                var error = new ArgumentException($"{code}: {message} Inspect scene-regions before selecting an explicit ID.");
                var pool = missing ? scan.Parts.AsEnumerable() : matches.AsEnumerable();
                var regions = pool.Where(r => !r.Degenerate).OrderByDescending(r => r.Faces.Count).Take(8);
                var matrix = scan.Filter.transform.localToWorldMatrix;
                var candidates = new JArray();
                foreach (var region in regions)
                {
                    var row = new JObject {
                        ["id"] = region.Id, ["guardedId"] = Guard(region.Id), ["role"] = region.Role,
                        ["triangles"] = region.Faces.Count
                    };
                    AddWorldBounds(row, scan, region, matrix);
                    candidates.Add(row);
                }
                error.Data["regionSelection"] = new JObject {
                    ["target"] = target, ["matches"] = matches.Length, ["total"] = scan.Parts.Count,
                    ["basis"] = missing ? "largest by triangle count, not matches" : "matching regions",
                    ["regions"] = candidates
                };
                throw error;
            }
            float value = float.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture);
            if (!float.IsFinite(value) || value <= 0) throw new ArgumentException("Expected a positive finite amount.");
            var edit = new JObject { ["region"] = matches[0].Id };
            if (focus != null) edit["focus"] = focus;
            if (move.Success)
            {
                float units = match.Groups["unit"].Value switch
                {
                    "cm" or "厘米" => 0.01f, "mm" or "毫米" => 0.001f, _ => 1f
                };
                var direction = match.Groups["dir"].Value switch
                {
                    "上" or "up" => Vector3.up, "下" or "down" => Vector3.down,
                    "左" or "left" => Vector3.left, _ => Vector3.right
                };
                var world = direction * (value * units);
                var transform = scan.Filter.transform;
                var local = transform.InverseTransformVector(world);
                var error = (transform.TransformVector(local) - world).magnitude;
                if (!(world.magnitude > 0) || !(error <= world.magnitude * 1e-4f))
                    throw new ArgumentException("Cannot map world movement through this mesh transform.");
                edit["translate"] = UnityMeshRegions.Vec(local);
            }
            else
            {
                int axis = match.Groups["axis"].Value switch
                {
                    "加宽" or "wider" => 0, "加高" or "taller" => 1, _ => 2
                };
                var factor = Vector3.one;
                // A diagonal local scale can implement a world-axis stretch only if
                // one basis vector is parallel and both others lie in its normal plane.
                var transform = scan.Filter.transform;
                var basis = new[] { Vector3.right, Vector3.up, Vector3.forward };
                int aligned = -1;
                for (int i = 0; i < 3; i++)
                {
                    var vector = transform.TransformVector(basis[i]);
                    float length = vector.magnitude;
                    if (!(length > 0) || float.IsInfinity(length))
                        throw new ArgumentException("Degenerate mesh transform.");
                    var unit = vector / length;
                    if (Mathf.Abs(unit[axis]) <= 1e-5f) continue;
                    if (aligned >= 0 || Vector3.Cross(unit, basis[axis]).magnitude > 1e-5f)
                        throw new ArgumentException("World axis is oblique to the mesh. Inspect local axes before using a local scale.");
                    aligned = i;
                }
                if (aligned < 0) throw new ArgumentException("Missing world axis in mesh transform.");
                factor[aligned] += value/100;
                edit["scale"] = UnityMeshRegions.Vec(factor);
            }
            var result = UnityRegionEdit.Preview(root, edit.ToString());
            result["guardedId"] = Guard(matches[0].Id);
            result["edit"] = edit;
            result["evidence"] = matches[0].Evidence;
            result["steps"] = new JArray("scene-regions","scene-vertices","scene-apply","scene-review");
            return result;
        }
    }
}
