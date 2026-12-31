using System;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

// Standalone companion to NativeAtlas.Plan for disposable project copies.
internal static class NativeAtlasStore
{
    public static string Save(GameObject instance,SkinnedMeshRenderer renderer,int slot)
    {
        var slots=renderer.sharedMaterials;
        var original=slots[slot];
        var texture=(Texture2D)original.mainTexture;
        if (AssetDatabase.Contains(texture) || AssetDatabase.Contains(original) ||
            !PrefabUtility.IsAnyPrefabInstanceRoot(instance)) throw new InvalidOperationException("Expected a private edit.");
        var directory=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","AtlasNative"));
        if (string.IsNullOrEmpty(directory)) throw new InvalidOperationException("No output folder.");
        var copy=new Material(original) { name=original.name };
        var image=Object.Instantiate(texture);
        try
        {
            string material=directory+"/Surface.mat",path=directory+"/Character.prefab";
            AssetDatabase.CreateAsset(copy,material);
            AssetDatabase.AddObjectToAsset(image,material);
            copy.mainTexture=image;
            EditorUtility.SetDirty(copy);
            AssetDatabase.SaveAssetIfDirty(copy);
            slots[slot]=copy;
            renderer.sharedMaterials=slots;
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            if (!PrefabUtility.SaveAsPrefabAsset(instance,path)) throw new InvalidOperationException("No variant.");
            return path;
        }
        catch
        {
            AssetDatabase.DeleteAsset(directory);
            if (image && !AssetDatabase.Contains(image)) Object.DestroyImmediate(image);
            if (copy && !AssetDatabase.Contains(copy)) Object.DestroyImmediate(copy);
            throw;
        }
        finally
        {
            slots[slot]=original;
            renderer.sharedMaterials=slots;
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        }
    }
}
