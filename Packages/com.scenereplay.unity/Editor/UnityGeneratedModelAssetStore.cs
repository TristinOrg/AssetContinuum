using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>
    /// Persists transient meshes from a generated model as shared Unity assets suitable for Prefabs.
    /// </summary>
    public static class UnityGeneratedModelAssetStore
    {
        internal static bool Styled(Material material) => material!=null && !AssetDatabase.Contains(material) &&
            material.GetTag(UnitySurfaceStyle.StyleTag,false,"")=="1";

        internal static void ValidateTextures(Material[] materials)
        {
            foreach (var material in materials)
            foreach (int key in material.GetTexturePropertyNameIDs())
            {
                var image=material.GetTexture(key);
                if (image!=null && !AssetDatabase.Contains(image) && !UnityTextureRegion.IsPatch(material,key,image))
                    throw new ArgumentException("Persist transient texture assets before saving styled materials.");
            }
        }

        internal static Dictionary<Material,Material> CopyMaterials(Material[] materials,string key,ref string materialPath)
        {
            var copies=new Dictionary<Material,Material>();
            var patches=new List<(Material material,int property)>();
            foreach (var source in materials)
            {
                var copy=UnityEngine.Object.Instantiate(source);
                copy.name=source.name;
                copy.hideFlags=HideFlags.None;
                try
                {
                    if (materialPath==null)
                    {
                        AssetDatabase.CreateAsset(copy,key);
                        materialPath=key;
                    }
                    else AssetDatabase.AddObjectToAsset(copy,key);
                    var textures=new Dictionary<Texture,Texture>();
                    foreach (int property in source.GetTexturePropertyNameIDs())
                    {
                        var image=source.GetTexture(property);
                        if (!image || AssetDatabase.Contains(image)) continue;
                        if (!UnityTextureRegion.IsPatch(source,property,image))
                            throw new ArgumentException("Unsupported or modified transient texture.");
                        if (!textures.TryGetValue(image,out var stored))
                        {
                            stored=UnityEngine.Object.Instantiate(image);
                            stored.name=image.name;
                            try { AssetDatabase.AddObjectToAsset(stored,key); }
                            catch
                            {
                                if (!AssetDatabase.Contains(stored)) UnityEngine.Object.DestroyImmediate(stored);
                                throw;
                            }
                            textures.Add(image,stored);
                        }
                        copy.SetTexture(property,stored);
                        EditorUtility.SetDirty(copy);
                        patches.Add((copy,property));
                    }
                }
                catch
                {
                    if (!AssetDatabase.Contains(copy)) UnityEngine.Object.DestroyImmediate(copy);
                    throw;
                }
                copies.Add(source,copy);
            }
            AssetDatabase.SaveAssetIfDirty(copies[materials[0]]);
            AssetDatabase.ImportAsset(materialPath,ImportAssetOptions.ForceSynchronousImport);
            foreach (var (material,property) in patches)
            {
                var persisted=material.GetTexture(property);
                if (!persisted || AssetDatabase.GetAssetPath(persisted)!=key ||
                    !UnityTextureRegion.IsPatch(material,property,persisted))
                    throw new InvalidOperationException("Saved texture failed content verification.");
            }
            return copies;
        }

        /// <summary>Persist mesh edits and split parts without writing the scene or replacing source assets.</summary>
        public static JObject PersistSelection(GameObject root)
        {
            UnityModelEdit.RequireScene(root);
            var filters = root.GetComponentsInChildren<MeshFilter>(true)
                .Where(f => f.sharedMesh != null && !AssetDatabase.Contains(f.sharedMesh)).ToArray();
            var renderers=root.GetComponentsInChildren<MeshRenderer>(true)
                .Where(r=>r.sharedMaterials.Any(Styled)).ToArray();
            var materials=renderers.SelectMany(r=>r.sharedMaterials).Where(Styled).Distinct().ToArray();
            ValidateTextures(materials);
            if (filters.Length==0 && materials.Length==0) return new JObject { ["changed"] = 0 };
            var sources = filters.Select(f => f.sharedMesh).ToArray();
            var colliders = root.GetComponentsInChildren<MeshCollider>(true)
                .Where(c => c.sharedMesh != null && sources.Contains(c.sharedMesh)).ToArray();
            string path = null, materialPath=null;
            try
            {
                UnityModelEdit.Commit(() =>
                {
                    if (filters.Length>0) Undo.RegisterCompleteObjectUndo(filters, "Persist mesh edits");
                    if (colliders.Length > 0) Undo.RegisterCompleteObjectUndo(colliders, "Persist collision geometry");
                    if (materials.Length>0)
                    {
                        EnsureFolder(DefaultFolder);
                        string key=AssetDatabase.GenerateUniqueAssetPath(
                            $"{DefaultFolder}/{SanitizeFileName(root.name)} Materials.mat");
                        var copies=CopyMaterials(materials,key,ref materialPath);
                        Undo.RegisterCompleteObjectUndo(renderers,"Persist styled materials");
                        foreach (var r in renderers)
                        {
                            r.sharedMaterials=r.sharedMaterials.Select(m=>m!=null && copies.TryGetValue(m,out var saved)?saved:m).ToArray();
                            PrefabUtility.RecordPrefabInstancePropertyModifications(r);
                        }
                    }
                    path = PersistMeshes(root);
                    var mapping = new Dictionary<Mesh,Mesh>();
                    for (int i = 0; i < filters.Length; i++)
                    {
                        mapping[sources[i]] = filters[i].sharedMesh;
                        PrefabUtility.RecordPrefabInstancePropertyModifications(filters[i]);
                    }
                    foreach (var c in colliders)
                    {
                        c.sharedMesh = mapping[c.sharedMesh];
                        PrefabUtility.RecordPrefabInstancePropertyModifications(c);
                    }
                });
            }
            catch
            {
                if (path != null) AssetDatabase.DeleteAsset(path);
                if (materialPath!=null) AssetDatabase.DeleteAsset(materialPath);
                throw;
            }
            return new JObject { ["asset"] = path, ["changed"] = filters.Length+renderers.Length,
                ["colliders"] = colliders.Length, ["materialAsset"]=materialPath, ["materials"]=materials.Length };
        }

        private const string DefaultFolder = "Assets/SceneReplay/Generated";

        /// <summary>
        /// Stores each unique transient mesh once and rewires the generated hierarchy to the persistent copies.
        /// </summary>
        public static string PersistMeshes(GameObject root, string folder = DefaultFolder)
        {
            if (root == null)
                throw new ArgumentNullException(nameof(root));

            if (string.IsNullOrWhiteSpace(folder) ||
                (!folder.Equals("Assets", StringComparison.Ordinal) &&
                 !folder.StartsWith("Assets/", StringComparison.Ordinal)))
            {
                throw new ArgumentException("Generated mesh assets must be stored inside Assets.", nameof(folder));
            }

            MeshFilter[] filters = root.GetComponentsInChildren<MeshFilter>(true);
            Dictionary<Mesh, Mesh> persistentMeshes = new();
            for (int index = 0; index < filters.Length; index++)
            {
                Mesh source = filters[index].sharedMesh;
                if (source != null && !AssetDatabase.Contains(source))
                    persistentMeshes.TryAdd(source, null);
            }

            if (persistentMeshes.Count == 0)
                return null;

            EnsureFolder(folder);
            string assetPath = AssetDatabase.GenerateUniqueAssetPath(
                $"{folder}/{SanitizeFileName(root.name)} Meshes.asset");
            bool assetCreated = false;

            try
            {
                List<Mesh> sources = new(persistentMeshes.Keys);
                for (int index = 0; index < sources.Count; index++)
                {
                    Mesh source     = sources[index];
                    Mesh persistent = UnityEngine.Object.Instantiate(source);
                    persistent.hideFlags = HideFlags.None;
                    persistent.name      = source.name;

                    if (!assetCreated)
                    {
                        AssetDatabase.CreateAsset(persistent, assetPath);
                        assetCreated = true;
                    }
                    else
                    {
                        AssetDatabase.AddObjectToAsset(persistent, assetPath);
                    }

                    persistentMeshes[source] = persistent;
                }

                for (int index = 0; index < filters.Length; index++)
                {
                    Mesh source = filters[index].sharedMesh;
                    if (source != null && persistentMeshes.TryGetValue(source, out Mesh persistent))
                        filters[index].sharedMesh = persistent;
                }

                AssetDatabase.SaveAssetIfDirty(persistentMeshes[sources[0]]);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                return assetPath;
            }
            catch
            {
                if (assetCreated)
                    AssetDatabase.DeleteAsset(assetPath);

                throw;
            }
        }

        private static void EnsureFolder(string folder)
        {
            string[] segments = folder.Split('/');
            string   current  = segments[0];
            for (int index = 1; index < segments.Length; index++)
            {
                string next = $"{current}/{segments[index]}";
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, segments[index]);

                current = next;
            }
        }

        internal static string SanitizeFileName(string value)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            for (int index = 0; index < invalid.Length; index++)
                value = value.Replace(invalid[index], '_');

            return string.IsNullOrWhiteSpace(value) ? "Generated Model" : value;
        }
    }
}
