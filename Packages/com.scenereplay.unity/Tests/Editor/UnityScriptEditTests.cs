using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
#if !UNITY_6000_0_OR_NEWER
using PhysicsMaterial = UnityEngine.PhysicMaterial;
#endif

namespace SceneReplay.Unity.Tests
{
    public class UnityScriptEditTests
    {
        GameObject root;
        MeshFilter filter;
        Mesh source;
        string stamp;

        [SetUp]
        public void SetUp()
        {
            root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            filter = root.GetComponent<MeshFilter>();
            source = filter.sharedMesh;
            root.AddComponent<MeshCollider>().sharedMesh = source;
            stamp = UnitySelectionStamp.Capture(root);
        }

        [TearDown]
        public void TearDown()
        {
            Undo.ClearAll();
            Object.DestroyImmediate(root);
        }

        static readonly UnityScriptEdit.ExpectedPosition Stretch = UnityScriptEdit.Stretch(1, 1.2f);

        static bool Edit(GameObject local)
        {
            var mesh = local.GetComponent<MeshFilter>().sharedMesh;
            var v = mesh.vertices;
            for (int i = 0; i < v.Length; i++) if (v[i].y > 0) v[i].y += .2f;
            mesh.vertices = v;
            return true;
        }

        static string Ticket(string json) => (string)JObject.Parse(json)["ticket"];

        [Test]
        public void ScriptRunsOnlyOnCopyAndReplaysCheckedDataWithLinkedCollider()
        {
            int calls = 0;
            GameObject trial = null;
            var preview = UnityScriptEdit.Preview(root, null, go =>
            {
                calls++;
                trial = go;
                Assert.AreNotSame(source, go.GetComponent<MeshFilter>().sharedMesh);
                Assert.True(EditorSceneManager.IsPreviewScene(go.scene));
                return Edit(go);
            }, Stretch);
            Assert.True(trial == null);
            Assert.AreEqual(12, (int)JObject.Parse(preview)["changes"][0]["changedVertices"]);
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            string ticket = Ticket(preview);
            UnityEditPreview.Apply(root, ticket);
            void Check()
            {
                Assert.AreEqual(1, calls);
                Assert.AreEqual(1.2f, filter.sharedMesh.bounds.size.y, 1e-6f);
                Assert.AreSame(filter.sharedMesh, root.GetComponent<MeshCollider>().sharedMesh);
                Assert.AreEqual(1, source.bounds.size.y);
            }
            Check();
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            Undo.PerformUndo();
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            Undo.PerformRedo();
            Check();
            Undo.PerformUndo();
        }

        [Test]
        public void TopAnchoredFloorAndFittedBoxShareOneUserUndo()
        {
            var box = root.GetComponent<BoxCollider>();
            Assert.AreEqual(source.bounds, new Bounds(box.center, box.size));
            bool Thicken(GameObject local)
            {
                var mesh = local.GetComponent<MeshFilter>().sharedMesh;
                var points = mesh.vertices;
                for (int i = 0; i < points.Length; i++)
                    if (points[i].y < 0) points[i].y -= .2f;
                mesh.vertices = points;
                return true;
            }
            var preview = UnityScriptEdit.Preview(root, null, Thicken, (bounds, point) =>
            {
                point.y = bounds.max.y + (point.y - bounds.max.y) * 1.2f;
                return point;
            }, refitBox: true);
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            var change = JObject.Parse(preview)["changes"][0];
            Assert.AreEqual(-.1f, (float)change["box"]["afterCenter"][1], 1e-6f);
            Assert.AreEqual(1, UnityEditPreview.Apply(root, Ticket(preview)));

            void Check()
            {
                var bounds = filter.sharedMesh.bounds;
                Assert.AreEqual(.5f, bounds.max.y, 1e-6f);
                Assert.AreEqual(-.7f, bounds.min.y, 1e-6f);
                Assert.AreEqual(bounds, new Bounds(box.center, box.size));
                Assert.AreSame(filter.sharedMesh, root.GetComponent<MeshCollider>().sharedMesh);
            }
            Check();
            Undo.PerformUndo();
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            Undo.PerformRedo();
            Check();
            Undo.PerformUndo();
        }

        [Test]
        public void DefaultKeepsPrimitiveBoxAndOptInRejectsLateChanges()
        {
            var box = root.GetComponent<BoxCollider>();
            var preview = UnityScriptEdit.Preview(root, null, Edit, Stretch);
            Assert.IsNull(JObject.Parse(preview)["changes"][0]["box"]);
            UnityEditPreview.Apply(root, Ticket(preview));
            Assert.AreEqual(source.bounds, new Bounds(box.center, box.size));
            Undo.PerformUndo();

            string ticket = Ticket(UnityScriptEdit.Preview(root, null, Edit, Stretch, refitBox: true));
            box.center = Vector3.left;
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            Assert.AreEqual(Vector3.left, box.center);
            Assert.AreSame(source, filter.sharedMesh);
            box.center = Vector3.zero;
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LatePhysicsChangesSpendTheTicketWithoutRefitting(bool changeMaterial)
        {
            var box = root.GetComponent<BoxCollider>();
            var material = new PhysicsMaterial("User choice");
            try
            {
                string ticket = Ticket(UnityScriptEdit.Preview(root, null, Edit, Stretch, refitBox: true));
                if (changeMaterial) box.sharedMaterial = material;
                else box.contactOffset += .025f;
                float offset = box.contactOffset;
                Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
                Assert.AreSame(source, filter.sharedMesh);
                Assert.AreEqual(source.bounds, new Bounds(box.center, box.size));
                Assert.AreEqual(offset, box.contactOffset);
                if (changeMaterial) Assert.AreSame(material, box.sharedMaterial);
                Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void BoxRefitRequiresVolume()
        {
            bool Flatten(GameObject go)
            {
                var mesh = go.GetComponent<MeshFilter>().sharedMesh;
                mesh.vertices = mesh.vertices.Select(p => new Vector3(p.x, 0, p.z)).ToArray();
                return true;
            }
            Assert.Throws<InvalidOperationException>(() => UnityScriptEdit.Preview(root, null, Flatten,
                (_, p) => new Vector3(p.x, 0, p.z), refitBox: true));
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
        }

        [TestCase("missing")]
        [TestCase("size")]
        [TestCase("offset")]
        [TestCase("trigger")]
        [TestCase("disabled")]
        [TestCase("compound")]
        public void UnsafeRefitRequestsStopBeforeRunningTheScript(string reason)
        {
            var box = root.GetComponent<BoxCollider>();
            switch (reason)
            {
                case "missing": Object.DestroyImmediate(box); break;
                case "size": box.size *= .9f; break;
                case "offset": box.center = Vector3.up * 1e-6f; break;
                case "trigger": box.isTrigger = true; break;
                case "disabled": box.enabled = false; break;
                case "compound": root.AddComponent<BoxCollider>(); break;
            }
            string before = UnitySelectionStamp.Capture(root);
            int calls = 0;
            var error = Assert.Throws<ArgumentException>(() =>
                UnityScriptEdit.Preview(root, null, go => { calls++; return Edit(go); }, Stretch, refitBox: true));
            Assert.AreEqual("refitBox", error.ParamName);
            Assert.AreEqual(0, calls);
            Assert.AreEqual(before, UnitySelectionStamp.Capture(root));
        }

        [TestCase(5.96e-8f, true)]
        [TestCase(1e-6f, false)]
        public void PivotRoundoffDoesNotPermitDriftOnPinnedAxis(float delta, bool accepted)
        {
            bool Trial(GameObject go)
            {
                Edit(go);
                var mesh = go.GetComponent<MeshFilter>().sharedMesh;
                var v = mesh.vertices;
                v[0].x += delta;
                mesh.vertices = v;
                return true;
            }
            string Preview() => UnityScriptEdit.Preview(root, null, Trial, Stretch);
            if (accepted) Assert.IsNotEmpty(Ticket(Preview()));
            else Assert.Throws<InvalidOperationException>(() => Preview());
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void ScreenCanvasOutsideSelectionIsRecheckedBeforePrefabUndoRegistration()
        {
            var seed=new GameObject("Machine");
            var path=AssetDatabase.GenerateUniqueAssetPath("Assets/CanvasMachine.prefab");
            GameObject instance=null;
            try
            {
                var body=GameObject.CreatePrimitive(PrimitiveType.Cube);
                body.transform.SetParent(seed.transform,false);
                var hud=new GameObject("HUD",typeof(RectTransform),typeof(Canvas));
                hud.transform.SetParent(seed.transform,false);
                hud.transform.localScale=Vector3.zero;
                var prefab=PrefabUtility.SaveAsPrefabAsset(seed,path);
                instance=(GameObject)PrefabUtility.InstantiatePrefab(prefab);
                var target=instance.transform.Find("Cube").gameObject;
                var original=target.GetComponent<MeshFilter>().sharedMesh;
                var canvas=instance.GetComponentInChildren<Canvas>();
                canvas.renderMode=RenderMode.WorldSpace;
                canvas.transform.localScale=Vector3.one;
                var ticket=Ticket(UnityScriptEdit.Preview(target,null,Edit,Stretch));
                canvas.renderMode=RenderMode.ScreenSpaceOverlay;
                canvas.transform.localScale=Vector3.one;
                var late=Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(target,ticket));
                StringAssert.Contains("shape.mesh.canvas",late.Message);
                int calls=0;
                var early=Assert.Throws<InvalidOperationException>(()=>UnityScriptEdit.Preview(target,null,
                    go=>{ calls++; return Edit(go); },Stretch));
                Assert.Zero(calls);
                StringAssert.Contains("shape.mesh.canvas",early.Message);
                Assert.AreSame(original,target.GetComponent<MeshFilter>().sharedMesh);
                Assert.IsTrue(canvas.enabled);
            }
            finally
            {
                if (instance) Object.DestroyImmediate(instance);
                Object.DestroyImmediate(seed);
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void NonReadableImportedMeshKeepsImporterAndSourceAcrossUndo()
        {
            string path=AssetDatabase.GenerateUniqueAssetPath("Assets/ScriptPlate.obj");
            try
            {
                System.IO.File.WriteAllLines(path,new[] {
                    "o Plate","v 0 0 0","v 1 0 0","v 1 1 0","v 0 1 0",
                    "vt 0 0","vt 1 0","vt 1 1","vt 0 1","f 1/1 2/2 3/3","f 1/1 3/3 4/4" });
                AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
                var importer=(ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable=false;
                importer.SaveAndReimport();
                var imported=AssetDatabase.LoadAssetAtPath<GameObject>(path)
                    .GetComponentInChildren<MeshFilter>().sharedMesh;
                Assert.IsFalse(imported.isReadable);
                filter.sharedMesh=root.GetComponent<MeshCollider>().sharedMesh=imported;
                var hash=AssetDatabase.GetAssetDependencyHash(path);
                bool Change(GameObject go)
                {
                    var local=go.GetComponent<MeshFilter>().sharedMesh;
                    Assert.IsTrue(local.isReadable);
                    Assert.AreNotSame(imported,local);
                    local.vertices=local.vertices.Select(v=>Stretch(local.bounds,v)).ToArray();
                    return true;
                }
                var ticket=Ticket(UnityScriptEdit.Preview(root,null,Change,Stretch));
                Assert.AreSame(imported,filter.sharedMesh);
                UnityEditPreview.Apply(root,ticket);
                var edited=filter.sharedMesh;
                Assert.IsTrue(edited.isReadable);
                Assert.AreSame(edited,root.GetComponent<MeshCollider>().sharedMesh);
                Assert.AreEqual(imported.bounds.size.y*1.2f,edited.bounds.size.y,1e-5);
                CollectionAssert.AreEqual(imported.uv,edited.uv);
                var points=edited.vertices;
                var indices=edited.triangles;
                Undo.PerformUndo();
                Assert.AreSame(imported,filter.sharedMesh);
                Undo.PerformRedo();
                // Unity can recreate a managed wrapper for the redone mesh.
                Assert.AreNotSame(imported,filter.sharedMesh);
                Assert.AreSame(filter.sharedMesh,root.GetComponent<MeshCollider>().sharedMesh);
                CollectionAssert.AreEqual(points,filter.sharedMesh.vertices);
                CollectionAssert.AreEqual(indices,filter.sharedMesh.triangles);
                CollectionAssert.AreEqual(imported.uv,filter.sharedMesh.uv);
                Assert.IsFalse(imported.isReadable);
                Assert.IsFalse(((ModelImporter)AssetImporter.GetAtPath(path)).isReadable);
                Assert.AreEqual(hash,AssetDatabase.GetAssetDependencyHash(path));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [TestCase("partial")]
        [TestCase("uv")]
        [TestCase("faces")]
        [TestCase("orthogonalNormal")]
        [TestCase("orthogonalTangent")]
        [TestCase("reversedNormal")]
        [TestCase("reversedTangent")]
        [TestCase("handedness")]
        [TestCase("normals")]
        [TestCase("tangents")]
        [TestCase("pose")]
        [TestCase("refuse")]
        [TestCase("abort")]
        [TestCase("noop")]
        public void BadTrialCannotProduceTicketOrChangeSource(string fault)
        {
            string old = Ticket(UnityScriptEdit.Preview(root, null, Edit, Stretch));
            Mesh input = null;
            bool Broken(GameObject go)
            {
                input = go.GetComponent<MeshFilter>().sharedMesh;
                if (fault == "noop") return true;
                Edit(go);
                switch (fault)
                {
                    case "partial":
                        var v = input.vertices;
                        v[0] = Vector3.zero;
                        input.vertices = v;
                        break;
                    case "orthogonalNormal":
                        input.normals = input.normals.Select(n => Mathf.Abs(n.x) > .5f ? Vector3.up : Vector3.right).ToArray();
                        break;
                    case "orthogonalTangent":
                        input.tangents = input.tangents.Select(t => Mathf.Abs(t.x) > .5f ? new Vector4(0,1,0,t.w) : new Vector4(1,0,0,t.w)).ToArray();
                        break;
                    case "reversedNormal": input.normals = input.normals.Select(n => -n).ToArray(); break;
                    case "reversedTangent":
                        input.tangents = input.tangents.Select(t => new Vector4(-t.x,-t.y,-t.z,t.w)).ToArray();
                        break;
                    case "handedness":
                        input.tangents = input.tangents.Select(t => new Vector4(t.x,t.y,t.z,-t.w)).ToArray();
                        break;
                    case "normals": input.normals = new Vector3[input.vertexCount]; break;
                    case "tangents": input.tangents = new Vector4[input.vertexCount]; break;
                    case "uv": input.uv = null; break;
                    case "faces": input.triangles = input.triangles.Reverse().ToArray(); break;
                    case "pose": go.transform.position = Vector3.one; break;
                    case "refuse": return false;
                    case "abort": throw new InvalidOperationException("interrupted");
                }
                return true;
            }
            Assert.Throws<InvalidOperationException>(() => UnityScriptEdit.Preview(root, null, Broken, Stretch));
            Assert.True(input == null);
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, old));
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            Assert.AreSame(source, filter.sharedMesh);
        }

        [Test]
        public void RoleFollowsRenamedReorderedPartButRefusesChangedBinding()
        {
            var wanted = Object.Instantiate(root, root.transform);
            wanted.name = root.name;
            UnityNativeBinding.Bind(root);
            var model = root.GetComponent<UnityShapeModel>();
            Assert.True(model.TryGetNodeId(wanted.transform, out var child));
            Assert.True(model.TryGetNodeId(root.transform, out var parent));
            var role = new JObject { ["role"] = "support" };
            string Preview() => Ticket(UnityScriptEdit.Preview(root, role, Edit, Stretch));
            Assert.Throws<ArgumentException>(() => Preview());
            void Mark(string id) => UnityPartRecognition.Annotate(root, new JObject { [id] = "support" }.ToString());
            Mark(child);
            wanted.name = "Renamed";
            var decoy = GameObject.CreatePrimitive(PrimitiveType.Cube);
            decoy.transform.SetParent(root.transform);
            decoy.transform.SetAsFirstSibling();
            var protect = UnitySelectionStamp.Capture(decoy);
            UnityEditPreview.Apply(root, Preview());
            Assert.AreNotSame(source, wanted.GetComponent<MeshFilter>().sharedMesh);
            Assert.AreSame(source, filter.sharedMesh);
            Assert.AreEqual(protect, UnitySelectionStamp.Capture(decoy));
            Undo.PerformUndo();
            string old = Preview();
            Mark(parent);
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, old));
            Assert.Throws<ArgumentException>(() => Preview());
            Assert.Throws<ArgumentException>(() => UnityScriptEdit.Preview(root, null, Edit, Stretch));
            Assert.AreSame(source, filter.sharedMesh);
        }

        [TestCase("success")]
        [TestCase("rollback")]
        [TestCase("late")]
        public void ExactMeshBatchCanEditChildBeforeParentInTheRequest(string scenario)
        {
            var child = Object.Instantiate(root, root.transform);
            var protectedPart = Object.Instantiate(child, child.transform);
            var nested = child.GetComponent<MeshFilter>();
            var untouched = protectedPart.GetComponent<MeshFilter>();
            int calls = 0;
            bool Trial(GameObject go) { calls++; return Edit(go); }
            Assert.Throws<ArgumentException>(() => UnityScriptEdit.PreviewMeshBatch(root,
                new[] { filter, filter }, Trial, Stretch));
            Assert.Zero(calls);
            var report = JObject.Parse(UnityScriptEdit.PreviewMeshBatch(root,
                new[] { nested, filter }, Trial, Stretch, () => scenario != "rollback", refitBox: true));
            Assert.AreEqual(UnitySessionId.Selector(child.transform), (string)report["changes"][0]["focus"]);
            var ticket = (string)report["ticket"];
            if (scenario == "late") protectedPart.transform.localPosition = Vector3.up;
            var before = UnitySelectionStamp.Capture(root);
            if (scenario == "success")
            {
                Assert.AreEqual(2, UnityEditPreview.Apply(root, ticket));
                Assert.AreNotSame(source, filter.sharedMesh);
                Assert.AreNotSame(source, nested.sharedMesh);
                Assert.AreNotSame(filter.sharedMesh, nested.sharedMesh);
                Assert.AreSame(source, untouched.sharedMesh);
                Assert.AreEqual(nested.sharedMesh.bounds.size, child.GetComponent<BoxCollider>().size);
                Undo.PerformUndo();
            }
            else Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            Assert.AreEqual(2, calls);
            Assert.AreEqual(before, UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void ZeroHeightAtEndOfBatchIdentifiesPartBeforeAnyCallback()
        {
            var group = new GameObject("Kitchen");
            root.transform.SetParent(group.transform);
            // Unity's built-in plane has a small but nonzero height.
            var flat = new GameObject("Broth", typeof(MeshFilter), typeof(MeshRenderer));
            var surface = new Mesh { vertices = new[] { Vector3.zero, Vector3.forward, Vector3.right },
                triangles = new[] { 0, 1, 2 } };
            surface.RecalculateBounds();
            flat.GetComponent<MeshFilter>().sharedMesh = surface;
            flat.transform.SetParent(group.transform);
            try
            {
                var before = UnitySelectionStamp.Capture(group);
                int calls = 0;
                var error = Assert.Throws<ArgumentException>(() => UnityScriptEdit.PreviewBatch(
                    group, new[] { root, flat }, null, go => { calls++; return Edit(go); }, Stretch));
                StringAssert.Contains("shape.script.extent", error.Message);
                StringAssert.Contains("Broth", error.Message);
                StringAssert.Contains("local Y", error.Message);
                Assert.Zero(calls);
                Assert.AreEqual(before, UnitySelectionStamp.Capture(group));
                var custom = (UnityScriptEdit.ExpectedPosition)((bounds, v) => v + Vector3.up);
                Assert.DoesNotThrow(() => UnityScriptEdit.Preview(flat, null, go =>
                {
                    var m = go.GetComponent<MeshFilter>().sharedMesh;
                    m.vertices = m.vertices.Select(v => v + Vector3.up).ToArray();
                    return true;
                }, custom));
            }
            finally
            {
                root.transform.SetParent(null);
                Object.DestroyImmediate(group);
                Object.DestroyImmediate(surface);
            }
        }

        [Test]
        public void MixedBoxesRequireOptInAndNeverReplaceAnUnrelatedCollider()
        {
            var group = new GameObject("Assembly");
            root.transform.SetParent(group.transform);
            var other = Object.Instantiate(root, group.transform);
            Object.DestroyImmediate(other.GetComponent<BoxCollider>());
            var instances = new[] { root, other };
            int calls = 0;
            string Preview(bool allow) => UnityScriptEdit.PreviewBatch(group, instances, null,
                go => { calls++; return Edit(go); }, Stretch, refitBox: true, allowMissingBox: allow);
            try
            {
                Assert.Throws<ArgumentException>(() => Preview(false));
                var sphere = other.AddComponent<SphereCollider>();
                Assert.Throws<ArgumentException>(() => Preview(true));
                Assert.Zero(calls);
                Object.DestroyImmediate(sphere);
                var before = UnitySelectionStamp.Capture(group);
                var preview = JObject.Parse(Preview(true));
                Assert.IsNotNull(preview["changes"][0]["box"]);
                Assert.IsNull(preview["changes"][1]["box"]);
                Assert.AreEqual(2, UnityEditPreview.Apply(group, (string)preview["ticket"]));
                Assert.AreEqual(2, calls);
                Assert.AreEqual(filter.sharedMesh.bounds.size, root.GetComponent<BoxCollider>().size);
                Assert.IsNull(other.GetComponent<BoxCollider>());
                Assert.AreSame(other.GetComponent<MeshFilter>().sharedMesh, other.GetComponent<MeshCollider>().sharedMesh);
                Undo.PerformUndo();
                Assert.AreEqual(before, UnitySelectionStamp.Capture(group));
            }
            finally
            {
                root.transform.SetParent(null);
                Object.DestroyImmediate(group);
            }
        }

        [TestCase("accept")]
        [TestCase("reject")]
        [TestCase("trigger")]
        [TestCase("late")]
        [TestCase("brokenLink")]
        public void BatchBoxFitChecksEveryTargetAndRollsBackTogether(string scenario)
        {
            var group = new GameObject("Pair");
            root.transform.SetParent(group.transform);
            var second = Object.Instantiate(root, group.transform);
            var instances = new[] { root, second };
            var last = second.GetComponent<BoxCollider>();
            int calls = 0;
            bool AllFit() => instances.All(go =>
            {
                var m = go.GetComponent<MeshFilter>().sharedMesh;
                var b = go.GetComponent<BoxCollider>();
                return m != source && b.size == m.bounds.size && b.center == m.bounds.center &&
                    go.GetComponent<MeshCollider>().sharedMesh == m;
            });
            string Preview() => UnityScriptEdit.PreviewBatch(group, instances, null,
                go => { calls++; return Edit(go); }, Stretch, refitBox: true,
                check: () => AllFit() && scenario != "reject");
            try
            {
                if (scenario == "brokenLink")
                {
                    second.GetComponent<MeshCollider>().sharedMesh = null;
                    var stale = UnitySelectionStamp.Capture(group);
                    var error = Assert.Throws<ArgumentException>(() => Preview());
                    StringAssert.Contains("shape.script.collider", error.Message);
                    Assert.Zero(calls);
                    Assert.AreEqual(stale, UnitySelectionStamp.Capture(group));
                    return;
                }
                if (scenario == "trigger")
                {
                    last.isTrigger = true;
                    Assert.AreEqual("refitBox", Assert.Throws<ArgumentException>(() => Preview()).ParamName);
                    Assert.Zero(calls);
                    return;
                }
                var ticket = Ticket(Preview());
                if (scenario == "late") last.center = Vector3.left;
                var stamp = UnitySelectionStamp.Capture(group);
                if (scenario == "accept")
                {
                    Assert.AreEqual(2, UnityEditPreview.Apply(group, ticket));
                    Assert.IsTrue(AllFit());
                    Undo.PerformUndo();
                }
                else Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(group, ticket));
                Assert.AreEqual(2, calls);
                Assert.AreEqual(stamp, UnitySelectionStamp.Capture(group));
            }
            finally
            {
                root.transform.SetParent(null);
                Object.DestroyImmediate(group);
            }
        }

        [TestCase("ok")]
        [TestCase("reject")]
        [TestCase("exception")]
        [TestCase("lateCollider")]
        [TestCase("stale")]
        public void AtomicBatchHasOneUndoOrRestoresAllWrites(string outcome)
        {
            var group = new GameObject("Assembly");
            root.transform.SetParent(group.transform);
            var other = Object.Instantiate(root, group.transform);
            var second = other.GetComponent<MeshFilter>();
            var linked = other.GetComponent<MeshCollider>();
            var before = UnitySelectionStamp.Capture(group);
            int calls = 0;
            bool Verify()
            {
                calls++;
                Assert.AreNotSame(source, filter.sharedMesh);
                Assert.AreNotSame(source, second.sharedMesh);
                Assert.AreNotSame(second.sharedMesh, filter.sharedMesh);
                if (outcome == "exception") throw new InvalidOperationException("joint constraint");
                return outcome == "ok";
            }
            try
            {
                var instances = new[] { root, other };
                string ticket = Ticket(UnityScriptEdit.PreviewBatch(group, instances, null, Edit, Stretch, Verify));
                Assert.AreEqual(0, calls);
                if (outcome == "lateCollider") linked.sharedMesh = null;
                if (outcome == "stale") other.name += "2";
                string current = UnitySelectionStamp.Capture(group);
                if (outcome == "ok")
                {
                    Assert.AreEqual(2, UnityEditPreview.Apply(group, ticket));
                    Undo.PerformUndo();
                    Assert.AreEqual(before, UnitySelectionStamp.Capture(group));
                    Undo.PerformRedo();
                    Assert.AreEqual(1.2f, filter.sharedMesh.bounds.size.y, 1e-6);
                    Assert.AreEqual(1.2f, second.sharedMesh.bounds.size.y, 1e-6);
                    Undo.PerformUndo();
                }
                else Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(group, ticket));
                Assert.AreEqual(outcome == "stale" || outcome == "lateCollider" ? 0 : 1, calls);
                Assert.AreEqual(current, UnitySelectionStamp.Capture(group));
                Assert.AreSame(source, root.GetComponent<MeshCollider>().sharedMesh);
                Assert.AreSame(outcome == "lateCollider" ? null : source, linked.sharedMesh);
                Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(group, ticket));
            }
            finally
            {
                root.transform.SetParent(null);
                Object.DestroyImmediate(group);
            }
        }

        [Test]
        public void InvalidBatchFailsBeforeInvokingAnyScript()
        {
            int calls = 0;
            bool Trial(GameObject local) { calls++; return Edit(local); }
            var nested = Object.Instantiate(root, root.transform);
            foreach (var parts in new[] { new[] { root, root }, new[] { root, nested }, Array.Empty<GameObject>() })
                Assert.Throws<ArgumentException>(() => UnityScriptEdit.PreviewBatch(root, parts, null, Trial, Stretch));
            Assert.AreEqual(0, calls);
        }

        [Test]
        public void PriorUserUndoSurvivesARevertedScriptTrial()
        {
            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(root, "User rename");
            var before = root.name;
            root.name = "User choice";
            Mesh temporary = null;
            bool Native(GameObject go)
            {
                var f = go.GetComponent<MeshFilter>();
                temporary = Object.Instantiate(f.sharedMesh);
                Undo.IncrementCurrentGroup();
                Undo.RegisterCreatedObjectUndo(temporary, "Script copy");
                Undo.RegisterCompleteObjectUndo(f, "Script edit");
                f.sharedMesh = temporary;
                return Edit(go);
            }
            string ticket = Ticket(UnityScriptEdit.Preview(root, null, Native, Stretch));
            Assert.True(temporary == null);
            Assert.AreEqual("User choice", root.name);
            Undo.PerformUndo();
            Assert.AreEqual(before, root.name);
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
        }

        [TestCase("trigger")]
        [TestCase("center")]
        [TestCase("size")]
        [TestCase("enabled")]
        [TestCase("type")]
        [TestCase("sphere")]
        [TestCase("capsule")]
        [TestCase("replacement")]
        public void AChangedCollisionVolumeInvalidatesTheTicket(string change)
        {
            var box = root.GetComponent<BoxCollider>();
            var sphere = root.AddComponent<SphereCollider>();
            var capsule = root.AddComponent<CapsuleCollider>();
            string ticket = Ticket(UnityScriptEdit.Preview(root, null, Edit, Stretch));
            switch (change)
            {
                case "trigger": box.isTrigger = true; break;
                case "center": box.center = .1f * Vector3.back; break;
                case "size": box.size = new Vector3(1.3f, 1, 1.3f); break;
                case "enabled": sphere.enabled = false; break;
                case "sphere": sphere.radius *= 2; break;
                case "capsule": capsule.direction = 2; break;
                case "replacement":
                    Object.DestroyImmediate(capsule);
                    root.AddComponent<CapsuleCollider>();
                    break;
                case "type":
                    Object.DestroyImmediate(sphere);
                    root.AddComponent<BoxCollider>();
                    break;
            }
            string revised = UnitySelectionStamp.Capture(root);
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            Assert.AreSame(source, filter.sharedMesh);
            Assert.AreEqual(revised, UnitySelectionStamp.Capture(root));
        }
    }
}
