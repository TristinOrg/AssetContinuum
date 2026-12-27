using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityTreeBuilderTests
    {
        readonly List<GameObject> trees = new();

        GameObject Tree(int seed = 42, float height = 7, float spread = 1, float density = 1)
        {
            var tree = UnityTreeBuilder.Create(seed, height, spread, density);
            trees.Add(tree);
            return tree;
        }

        [TearDown]
        public void Release()
        {
            foreach (var tree in trees) UnityTreeBuilder.Dispose(tree);
            trees.Clear();
        }

        static Mesh Part(GameObject tree, string name) =>
            tree.transform.Find(name).GetComponent<MeshFilter>().sharedMesh;

        [Test]
        public void SameSeedRebuildsBothPartsWithoutConsumingTheGameRandomStream()
        {
            var saved = Random.state;
            try
            {
                var first = Tree();
                var other = Tree(73);
                var replay = Tree();
                Assert.AreEqual(saved, Random.state);
                foreach (var name in new[] { "Bark", "Foliage" })
                {
                    var a = Part(first, name);
                    var b = Part(replay, name);
                    Assert.AreNotSame(a, b);
                    Assert.True(a.vertices.SequenceEqual(b.vertices), name);
                    Assert.True(a.triangles.SequenceEqual(b.triangles), name);
                    Assert.True(a.normals.SequenceEqual(b.normals), name);
                    Assert.True(a.colors32.SequenceEqual(b.colors32), name);
                    Assert.False(a.vertices.SequenceEqual(Part(other, name).vertices), name);
                }
            }
            finally { Random.state = saved; }
        }

        [TestCase(42, 7f, 1f, 1f)]
        [TestCase(-29, 2f, .6f, .4f)]
        [TestCase(91, 24f, 1.5f, 1.6f)]
        public void TwoMeshesHaveGroundedBranchesAndBoundedColoredLeaves(int seed, float height, float spread, float density)
        {
            var tree = Tree(seed, height, spread, density);
            var renderers = tree.GetComponentsInChildren<MeshRenderer>();
            Assert.AreEqual(2, renderers.Length);
            Assert.True(renderers.All(r => r.sharedMaterials.Length == 1 && r.sharedMaterial != null));
            Assert.AreSame(renderers[0].sharedMaterial, renderers[1].sharedMaterial);
            var bark = Part(tree, "Bark");
            var leaves = Part(tree, "Foliage");
            Assert.AreEqual(0f, bark.bounds.min.y, height * .02f);
            Assert.That(leaves.bounds.max.y, Is.InRange(.8f * height, 1.02f * height));
            Assert.Greater(leaves.bounds.min.y, 0);
            Assert.AreEqual(8, leaves.colors32.Where(c => c.a == 255).Distinct().Take(8).Count());
            int triangles = 0;
            foreach (var mesh in new[] { bark, leaves })
            {
                var points = mesh.vertices;
                var normals = mesh.normals;
                var indices = mesh.triangles;
                Assert.AreEqual(1, mesh.subMeshCount);
                Assert.AreEqual(points.Length, normals.Length);
                Assert.AreEqual(points.Length, mesh.colors32.Length);
                Assert.True(points.All(p => float.IsFinite(p.sqrMagnitude)), mesh.name);
                Assert.True(normals.All(n => Mathf.Abs(n.sqrMagnitude - 1) < .025f), mesh.name);
                Assert.Greater(indices.Length, 0);
                Assert.AreEqual(0, indices.Length % 3);
                Assert.True(indices.All(i => i >= 0 && i < points.Length), mesh.name);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var p = points[indices[i]];
                    var area = Vector3.Cross(points[indices[i+1]] - p, points[indices[i+2]] - p).sqrMagnitude;
                    if (!(area > 0 && float.IsFinite(area))) Assert.Fail($"Collapsed triangle {i/3} in {mesh.name}");
                }
                triangles += indices.Length / 3;
            }
            Assert.LessOrEqual(leaves.GetIndexCount(0), 150000u);
            Assert.LessOrEqual(triangles, 100000);
        }

        [Test]
        public void DensityAddsLeavesWithoutRebuildingTheBranchLayout()
        {
            var sparse = Tree(density: .4f);
            var dense = Tree(density: 1.6f);
            Assert.True(Part(sparse, "Bark").vertices.SequenceEqual(Part(dense, "Bark").vertices));
            var a = Part(sparse, "Foliage");
            var b = Part(dense, "Foliage");
            Assert.Less(a.GetIndexCount(0), b.GetIndexCount(0));

            // The shader distinguishes the terminal shoots from their leaves by vertex alpha.
            static Vector3[] Shoots(Mesh mesh)
            {
                var colors = mesh.colors32;
                return mesh.vertices.Where((_, i) => colors[i].a == 0).ToArray();
            }
            var tips = Shoots(a);
            Assert.IsNotEmpty(tips);
            Assert.True(tips.SequenceEqual(Shoots(b)));
        }

        [Test]
        public void SpreadChangesHorizontalReachAtFixedHeight()
        {
            var narrow = Part(Tree(spread: .6f), "Foliage").bounds.size;
            var broad = Part(Tree(spread: 1.5f), "Foliage").bounds.size;
            Assert.Greater(broad.x * broad.z, narrow.x * narrow.z);
        }

        [TestCase(float.NaN, 1f, 1f)]
        [TestCase(1.9f, 1f, 1f)]
        [TestCase(24.1f, 1f, 1f)]
        [TestCase(7f, .59f, 1f)]
        [TestCase(7f, 1.51f, 1f)]
        [TestCase(7f, float.PositiveInfinity, 1f)]
        [TestCase(7f, 1f, .39f)]
        [TestCase(7f, 1f, 1.61f)]
        [TestCase(7f, 1f, float.NaN)]
        public void InvalidDimensionsLeaveTheSceneUntouched(float height, float spread, float density)
        {
            var scene = SceneManager.GetActiveScene();
            int count = scene.rootCount;
            Assert.Throws<ArgumentOutOfRangeException>(() => Tree(42, height, spread, density));
            Assert.AreEqual(count, scene.rootCount);
        }

        [Test]
        public void DisposalReleasesOnlyOwnedResourcesEvenAfterAReplacement()
        {
            var tree = Tree();
            var meshes = tree.GetComponentsInChildren<MeshFilter>().Select(f => f.sharedMesh).ToArray();
            var material = tree.GetComponentInChildren<MeshRenderer>().sharedMaterial;
            var replacement = new Mesh();
            var unrelated = new GameObject("Unrelated");
            try
            {
                tree.GetComponentInChildren<MeshFilter>().sharedMesh = replacement;
                UnityTreeBuilder.Dispose(unrelated);
                UnityTreeBuilder.Dispose(tree);
                UnityTreeBuilder.Dispose(tree);
                Assert.True(tree == null && meshes.All(mesh => mesh == null) && material == null);
                Assert.True(unrelated != null && replacement != null);
            }
            finally
            {
                if (unrelated) Object.DestroyImmediate(unrelated);
                if (replacement) Object.DestroyImmediate(replacement);
            }
        }
    }
}
