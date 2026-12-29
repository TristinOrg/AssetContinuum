using NUnit.Framework;
using Newtonsoft.Json.Linq;
using UnityEngine;
using SceneReplay.Unity.Editor;

namespace SceneReplay.Unity.Tests
{
    public sealed class PartSelectionTests
    {
        private GameObject root;
        [System.Serializable] private class Result { public int total = 0; public string ticket = ""; }

        [SetUp]
        public void SetUp()
        {
            var group = new ShapeNode("root", "House", ShapeTypes.Group);
            for (int i = 0; i < 3; i++)
            {
                var node = new ShapeNode("tile" + i, "Tile", ShapeTypes.Group);
                node.Appearance.ColorRole = i == 2 ? "wall" : "roof";
                group.Add(node);
            }
            var definition = new ShapeDefinition("House", group) { Rig = new ShapeRigDefinition { Type = "example" } };
            definition.Rig.Joints.Add(new ShapeRigJoint("top", "tile0"));
            root = new UnityShapeModelGenerator(System.Array.Empty<IUnityShapeGenerator>()).Generate(definition);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root);

        [Test]
        public void OrdinaryModelsNeverReceiveATruncatedBatch()
        {
            for (int i = 0; i < 65; i++) new GameObject("Cladding").transform.SetParent(root.transform);
            string matches = UnityPartSelection.Select(root, "{'where':{'name':'cladding'}}");
            Assert.AreEqual(65, JsonUtility.FromJson<Result>(matches).total);
            var error = Assert.Throws<System.ArgumentException>(() =>
                UnityPartSelection.Select(root, "{'where':{'name':'Cladding'},'edit':{'translate':[1,0,0]}}"));
            StringAssert.Contains("shape.selection.limit", error.Message);
        }

        [Test]
        public void ExactNameDoesNotMoveSubstringOrDifferentCase()
        {
            var neighbor = new GameObject("Tile (1)").transform;
            neighbor.SetParent(root.transform);
            var lower = new GameObject("tile").transform;
            lower.SetParent(root.transform);
            var query = UnityPartSelection.Select(root, "{'where':{'name':'tile'}}");
            Assert.AreEqual(5, JsonUtility.FromJson<Result>(query).total);
            var preview = UnityPartSelection.Select(root, "{'where':{'exactName':'Tile'},'edit':{'translate':[0,1,0]}}");
            Assert.AreEqual(3, UnityEditPreview.Apply(root, JsonUtility.FromJson<Result>(preview).ticket));
            Assert.AreEqual(Vector3.zero, neighbor.localPosition);
            Assert.AreEqual(Vector3.zero, lower.localPosition);
            UnityEditor.Undo.PerformUndo();
        }

        [Test]
        public void SameNameParentAndChildCanBeDisambiguatedWithoutRenaming()
        {
            var parent = root.transform.GetChild(0);
            var child = new GameObject("Tile").transform;
            child.SetParent(parent);
            var report = JObject.Parse(UnityPartSelection.Select(root, "{'where':{'exactName':'Tile'}}"));
            var first = report["parts"][0];
            Assert.IsTrue((bool)first["directChild"]);
            Assert.AreEqual("Tile/Tile", (string)report["parts"][1]["path"]);
            Assert.IsFalse((bool)report["parts"][1]["directChild"]);
            var request = JObject.Parse("{'where':{'exactName':'Tile'},'edit':{'translate':[0,1,0]}}");
            Assert.Throws<System.ArgumentException>(() => UnityPartSelection.Select(root, request.ToString()));
            request["where"]["exactId"] = first["id"];
            var preview = JObject.Parse(UnityPartSelection.Select(root, request.ToString()));
            Assert.AreEqual(2, (int)preview["affectedTransforms"]);
            Assert.AreEqual(1, UnityEditPreview.Apply(root, (string)preview["ticket"]));
            Assert.AreEqual(Vector3.up, parent.localPosition);
            Assert.AreEqual(Vector3.zero, child.localPosition);
            UnityEditor.Undo.PerformUndo();
        }

        [Test]
        public void CombinesExactRoleWithPrefixAndName()
        {
            var result = UnityPartSelection.Select(root, "{'where':{'rigRole':'top','colorRole':'roof','idPrefix':'tile','name':'TILE'}}");
            Assert.AreEqual(1, JsonUtility.FromJson<Result>(result).total);
            StringAssert.Contains("tile0", result);
            StringAssert.Contains("roof", UnityModelInventory.Query(root));
        }

        [Test]
        public void LiveSelectionRejectsReplacementEvenWithSameNameAndBindingCount()
        {
            var query = JObject.Parse("{'where':{'exactName':'Tile'},'captureSet':'live'}");
            var report = JObject.Parse(UnityPartSelection.Select(root, query.ToString()));
            var request = JObject.Parse("{'where':{'exactName':'Tile'},'expectedCount':3,'edit':{'translate':[0,1,0]}}");
            request["expectedSet"] = report["selectionSet"];
            Assert.IsNotNull(JObject.Parse(UnityPartSelection.Select(root, request.ToString()))["ticket"]);
            root.transform.GetChild(0).name = "Retired";
            new GameObject("Tile").transform.SetParent(root.transform);
            var error = Assert.Throws<System.InvalidOperationException>(() => UnityPartSelection.Select(root, request.ToString()));
            StringAssert.Contains("reviewed objects changed", error.Message);
        }

        [Test]
        public void UnsavedTargetsCannotIssueOrReusePersistentIdentity()
        {
            const string query = "{'where':{'exactName':'Tile'},'captureSet':true}";
            const string edit = "{'where':{'exactName':'Tile'},'edit':{'translate':[0,1,0]},'expectedSet':[]}";
            Assert.Throws<System.InvalidOperationException>(() => UnityPartSelection.Select(root, query));
            Assert.Throws<System.InvalidOperationException>(() => UnityPartSelection.Select(root, edit));
        }

        [TestCase("{'where':{'name':'Tile'},'expectedSet':[]}")]
        [TestCase("{'where':{'name':'Tile'},'captureSet':1}")]
        [TestCase("{'where':{'name':'Tile'},'captureSet':true,'edit':{'translate':[0,1,0]}}")]
        [TestCase("{'where':{'name':'Tile'},'expectedSet':true,'edit':{'translate':[0,1,0]}}")]
        public void InvalidSetGuardIsRejected(string request) =>
            Assert.Throws<System.ArgumentException>(() => UnityPartSelection.Select(root, request));

        [Test]
        public void ChangedCountRejectsBatchAndClearsOldApproval()
        {
            const string edit = "{'where':{'exactName':'Tile'},'expectedCount':3,'edit':{'translate':[0,1,0]}}";
            var ticket = JsonUtility.FromJson<Result>(UnityPartSelection.Select(root, edit)).ticket;
            var duplicate = new GameObject("Tile");
            duplicate.transform.SetParent(root.transform);
            var error = Assert.Throws<System.ArgumentException>(() => UnityPartSelection.Select(root, edit));
            StringAssert.Contains("expected 3, matched 4", error.Message);
            Object.DestroyImmediate(duplicate);
            Assert.Throws<System.InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            Assert.AreEqual(Vector3.zero, root.transform.GetChild(0).localPosition);
        }

        [TestCase("0")]
        [TestCase("65")]
        [TestCase("3.0")]
        [TestCase("true")]
        [TestCase("'3'")]
        public void InvalidCountCannotStage(string value) =>
            Assert.Throws<System.ArgumentException>(() => UnityPartSelection.Select(root,
                "{'where':{'exactName':'Tile'},'edit':{'translate':[0,1,0]},'expectedCount':" + value + "}"));

        [Test]
        public void WorldTranslationSurvivesMirroredAndRotatedParents()
        {
            root.transform.rotation = Quaternion.Euler(13, 41, 90);
            root.transform.localScale = new Vector3(-2, .05f, 4);
            var preview = UnityPartSelection.Select(root, "{'where':{'exactName':'Tile'},'edit':{'translateWorld':[0,0.2,0]}}");
            UnityEditPreview.Apply(root, JsonUtility.FromJson<Result>(preview).ticket);
            foreach (Transform t in root.transform)
                Assert.Less((t.position - Vector3.up * .2f).magnitude, .00001f);
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero, root.transform.GetChild(0).position);
        }

        [Test]
        public void WorldTranslationRejectsUnreachableOrAmbiguousMotion()
        {
            root.transform.localScale = new Vector3(1,0,1);
            Assert.Throws<System.ArgumentException>(() => UnityPartSelection.Select(root,
                "{'where':{'exactName':'Tile'},'edit':{'translateWorld':[0,1,0]}}"));
            Assert.Throws<System.ArgumentException>(() => UnityPartSelection.Select(root,
                "{'where':{'exactName':'Tile'},'edit':{'translateWorld':[0,1,0],'translate':[0,1,0]}}"));
        }

        [Test]
        public void TranslationDoesNotRoundTripUntouchedRotationThroughEulerAngles()
        {
            var child = root.transform.GetChild(0);
            child.localRotation = Quaternion.Euler(35.12f, 11.333f, 92.7f);
            var before = child.localRotation;
            var preview = UnityPartSelection.Select(root, "{'where':{'exactName':'Tile'},'edit':{'translateWorld':[0,0.2,0]}}");
            UnityEditPreview.Apply(root, JsonUtility.FromJson<Result>(preview).ticket);
            Assert.IsTrue(before.Equals(child.localRotation));
            Assert.AreEqual(.2f, child.position.y, .00001f);
            UnityEditor.Undo.PerformUndo();
            Assert.IsTrue(before.Equals(child.localRotation));
        }

        [Test]
        public void AConstraintAddedAfterPreviewCannotRedirectTheBatch()
        {
            const string request = "{'where':{'colorRole':'roof'},'edit':{'translateWorld':[0,1,0]}}";
            var ticket = JsonUtility.FromJson<Result>(UnityPartSelection.Select(root, request)).ticket;
            var follower = root.transform.GetChild(2).gameObject.AddComponent<UnityEngine.Animations.PositionConstraint>();
            follower.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform=root.transform.GetChild(0), weight=1 });
            follower.constraintActive=true;
            follower.weight=1;
            var error=Assert.Throws<System.ArgumentException>(()=>UnityEditPreview.Apply(root,ticket));
            StringAssert.Contains("shape.scene.constraint",error.Message);
            Assert.AreEqual(Vector3.zero, root.transform.GetChild(0).localPosition);
            Assert.Throws<System.ArgumentException>(()=>UnityPartSelection.Select(root, request));
        }

        [Test]
        public void AncestorRotationCannotRedirectApprovedMotion()
        {
            var preview = UnityPartSelection.Select(root, "{'where':{'exactName':'Tile'},'edit':{'translate':[0,1,0]}}");
            root.transform.rotation = Quaternion.Euler(0, 0, 90);
            var error = Assert.Throws<System.InvalidOperationException>(() =>
                UnityEditPreview.Apply(root, JsonUtility.FromJson<Result>(preview).ticket));
            StringAssert.Contains("shape.selection.stale", error.Message);
            Assert.AreEqual(Vector3.zero, root.transform.GetChild(0).localPosition);
        }

        [Test]
        public void ChangedTagCannotRedirectApprovedBatch()
        {
            var child = root.transform.GetChild(0);
            child.tag = "Player";
            var preview = UnityPartSelection.Select(root, "{'where':{'tag':'Player'},'edit':{'translate':[0,1,0]}}");
            child.tag = "Untagged";
            root.transform.GetChild(1).tag = "Player";
            Assert.Throws<System.InvalidOperationException>(() =>
                UnityEditPreview.Apply(root, JsonUtility.FromJson<Result>(preview).ticket));
            Assert.AreEqual(Vector3.zero, child.localPosition);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RejectsNewMatchOrNewDescendantBeforeApply(bool sibling)
        {
            var preview = UnityPartSelection.Select(root, "{'where':{'exactName':'Tile'},'edit':{'translate':[0,1,0]}}");
            var extra = new GameObject(sibling ? "Tile" : "Protected");
            extra.transform.SetParent(sibling ? root.transform : root.transform.GetChild(0));
            var error = Assert.Throws<System.InvalidOperationException>(() =>
                UnityEditPreview.Apply(root, JsonUtility.FromJson<Result>(preview).ticket));
            StringAssert.Contains("shape.selection.stale", error.Message);
            Assert.AreEqual(Vector3.zero, root.transform.GetChild(0).localPosition);
            Assert.AreEqual(Vector3.zero, extra.transform.position);
        }

        [Test]
        public void BatchIsPreviewedAndReversibleAsOneGroup()
        {
            var result = UnityPartSelection.Select(root, "{'where':{'colorRole':'roof'},'edit':{'translate':[0,2,0],'scaleBy':[1,3,1]}}");
            Assert.AreEqual(Vector3.zero, root.transform.GetChild(0).localPosition);
            Assert.AreEqual(2, UnityEditPreview.Apply(root, JsonUtility.FromJson<Result>(result).ticket));
            Assert.AreEqual(2, root.transform.GetChild(1).localPosition.y);
            Assert.AreEqual(3, root.transform.GetChild(0).localScale.y);
            Assert.AreEqual(Vector3.one, root.transform.GetChild(2).localScale);
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero, root.transform.GetChild(1).localPosition);
            Assert.AreEqual(Vector3.one, root.transform.GetChild(0).localScale);
        }

        [TestCase("{'where':{}}")]
        [TestCase("{'where':{'unknown':'roof'}}")]
        [TestCase("{'where':{'tag':'Untagged'},'edit':{'translate':[0,1,0]}}")]
        [TestCase("{'where':{'rigRole':'missing'},'edit':{'translate':[0,1,0]}}")]
        public void RejectsAmbiguousOrUnsafeSelections(string json) =>
            Assert.Throws<System.ArgumentException>(() => UnityPartSelection.Select(root, json));
    }
}
