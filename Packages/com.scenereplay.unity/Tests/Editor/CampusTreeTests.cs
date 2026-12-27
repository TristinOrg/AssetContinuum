using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CampusTreeTests
    {
        [Test]
        public void CreatingVariantsKeepsEachPrefabAndItsOwnResources()
        {
            var selection=Selection.objects;
            var instances=new List<GameObject>();
            var folders=new List<string>();
            try
            {
                foreach (int seed in new[] {23,41})
                {
                    string path=CampusTreeWizard.CreatePrefab(seed,6,.9f,.6f);
                    instances.Add(Selection.activeGameObject);
                    string folder=Path.GetDirectoryName(path).Replace((char)92,'/');
                    CollectionAssert.DoesNotContain(folders,folder);
                    folders.Add(folder);
                    Assert.AreEqual(path,PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(instances.Last()));
                    AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
                    var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    var renderers=prefab.GetComponentsInChildren<MeshRenderer>();
                    Assert.AreEqual(2,renderers.Length);
                    Assert.AreSame(renderers[0].sharedMaterial,renderers[1].sharedMaterial);
                    Assert.AreEqual("SceneReplay/Canopy",renderers[0].sharedMaterial.shader.name);
                    foreach (var renderer in renderers)
                    {
                        var mesh=renderer.GetComponent<MeshFilter>().sharedMesh;
                        Assert.Greater(mesh.vertexCount,100);
                        Assert.AreEqual(folder+"/Resources.asset",AssetDatabase.GetAssetPath(mesh));
                        Assert.AreEqual(AssetDatabase.GetAssetPath(mesh),AssetDatabase.GetAssetPath(renderer.sharedMaterial));
                    }
                }
                Assert.AreNotSame(instances[0].GetComponentInChildren<MeshFilter>().sharedMesh,
                                  instances[1].GetComponentInChildren<MeshFilter>().sharedMesh);
                Undo.PerformUndo();
                Assert.IsTrue(!instances[1] && instances[0]);
            }
            finally
            {
                foreach (var instance in instances) if (instance) Object.DestroyImmediate(instance);
                Selection.objects=selection;
                foreach (var folder in folders) AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
