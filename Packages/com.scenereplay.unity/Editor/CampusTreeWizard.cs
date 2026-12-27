using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Save a new tree with two meshes and a shared material, leaving previous trees intact.</summary>
    public sealed class CampusTreeWizard : ScriptableWizard
    {
        public int seed=42;
        [Range(2,24)] public float height=7;
        [Range(.6f,1.5f)] public float spread=1;
        [Range(.4f,1.6f)] public float density=1;

        [MenuItem("Tools/SceneReplay/Campus Tree")]
        static void Open() => DisplayWizard<CampusTreeWizard>("Campus Tree","Create Prefab");

        void OnWizardCreate() => CreatePrefab(seed,height,spread,density);

        public static string CreatePrefab(int seed, float height, float spread, float density)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Create a tree in Edit Mode.");
            var root=UnityTreeBuilder.Create(seed,height,spread,density);
            string folder=null;
            try
            {
                var guid=AssetDatabase.CreateFolder("Assets","SceneReplayTree");
                if (string.IsNullOrEmpty(guid)) throw new InvalidOperationException("Could not create a tree folder.");
                folder=AssetDatabase.GUIDToAssetPath(guid);
                var resources=root.GetComponentsInChildren<MeshFilter>().Select(f=>(Object)f.sharedMesh)
                    .Concat(root.GetComponentsInChildren<MeshRenderer>().Select(r=>r.sharedMaterial)).Distinct().ToArray();
                var data=folder+"/Resources.asset";
                AssetDatabase.CreateAsset(resources[0],data);
                foreach (var resource in resources.Skip(1)) AssetDatabase.AddObjectToAsset(resource,data);
                AssetDatabase.SaveAssetIfDirty(resources[0]);
                AssetDatabase.ImportAsset(data,ImportAssetOptions.ForceSynchronousImport);
                var path=folder+"/Tree.prefab";
                var prefab=PrefabUtility.SaveAsPrefabAsset(root,path,out bool saved);
                if (!saved || !prefab || prefab.GetComponentsInChildren<MeshFilter>().Length!=2 ||
                    prefab.GetComponentsInChildren<MeshFilter>().Any(f=>!f.sharedMesh || !EditorUtility.IsPersistent(f.sharedMesh)) ||
                    prefab.GetComponentsInChildren<MeshRenderer>().Any(r=>!r.sharedMaterial || !EditorUtility.IsPersistent(r.sharedMaterial)))
                    throw new InvalidOperationException("Failed to persist tree geometry or material.");
                UnityModelEdit.Commit(()=>
                {
                    var instance=(GameObject)PrefabUtility.InstantiatePrefab(prefab);
                    Undo.RegisterCreatedObjectUndo(instance,"Create SceneReplay tree");
                    Selection.activeGameObject=instance;
                });
                return path;
            }
            catch
            {
                if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
                throw;
            }
            finally { UnityTreeBuilder.Dispose(root); }
        }
    }
}
