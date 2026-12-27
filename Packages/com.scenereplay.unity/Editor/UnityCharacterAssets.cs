using System;
using System.Collections.Generic;
using System.Linq;
using static SceneReplay.Unity.Editor.UnityGeneratedModelAssetStore;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Persist an existing scene instance without replacing any source asset.</summary>
    public static class UnityCharacterAssets
    {
        public static JObject Run(GameObject selected,JObject request)
        {
            if ((string)request["action"]!="save")
                throw new ArgumentException("shape.character.asset: use save with an existing character.");
            UnityCharacterAgent.Fields(request,"review");
            UnityModelEdit.RequireScene(selected);
            string folder=null;
            var originals=new Dictionary<SkinnedMeshRenderer,Material[]>();
            try
            {
                var info=UnityCharacterAgent.Inspect(selected);
                if (!(bool)info["skin"]["valid"] || !info["skin"]["skins"].Any())
                    throw new ArgumentException("shape.character.asset: a valid skinned model is required.");
                var response=new JObject { ["mode"]="character",["action"]="save",["analysis"]=info,
                    ["accepted"]=true,["applied"]=false };
                if ((bool?)request["review"]==true) response["review"]=UnityVisualReview.Snapshot(selected);
                var skins=selected.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                var styled=skins.SelectMany(s=>s.sharedMaterials).Where(Styled).Distinct().ToArray();
                ValidateTextures(styled);
                if (skins.Select(s=>(Object)s.sharedMesh)
                    .Concat(skins.SelectMany(s=>s.sharedMaterials).Where(m=>!Styled(m)))
                    .Concat(selected.GetComponentsInChildren<Animator>(true).Select(a=>(Object)a.avatar))
                    .Any(o=>o!=null && !EditorUtility.IsPersistent(o)))
                    throw new ArgumentException("shape.character.asset: persist transient skin, material and avatar resources before saving.");
                if (PrefabUtility.IsPartOfPrefabInstance(selected) && !PrefabUtility.IsOutermostPrefabInstanceRoot(selected))
                    throw new ArgumentException("shape.character.asset: select the outermost prefab instance.");
                // One dedicated, uniquely created folder makes rollback independent of user files.
                var guid=AssetDatabase.CreateFolder("Assets","SceneReplayCharacter");
                if (string.IsNullOrEmpty(guid)) throw new InvalidOperationException("Could not create a character folder.");
                folder=AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(folder)) throw new InvalidOperationException("Could not resolve character folder.");
                // Save private albedo overrides with the variant, never into the imported
                // asset. Restore live material references even after a failed export.
                if (styled.Length>0)
                {
                    string materialPath=null;
                    var key=folder+"/"+SanitizeFileName(styled[0].name)+".mat";
                    var copies=CopyMaterials(styled,key,ref materialPath);
                    foreach (var skin in skins)
                    {
                        var slots=skin.sharedMaterials;
                        if (!slots.Any(Styled)) continue;
                        originals.Add(skin,slots);
                        skin.sharedMaterials=slots.Select(m=>m && copies.TryGetValue(m,out var savedCopy) ?
                            savedCopy : m).ToArray();
                        PrefabUtility.RecordPrefabInstancePropertyModifications(skin);
                    }
                    response["materialAsset"]=materialPath;
                }
                string path=folder+"/Character.prefab";
                var prefab=PrefabUtility.SaveAsPrefabAsset(selected,path,out bool saved);
                if (!saved || prefab==null)
                    throw new InvalidOperationException("shape.character.asset: prefab creation failed.");
                var check=prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if (check.Length!=skins.Length || check.Any(r=>r.sharedMesh==null || !EditorUtility.IsPersistent(r.sharedMesh)) ||
                    !(bool)UnityCharacterSkin.Analyze(prefab,false)["valid"])
                    throw new InvalidOperationException("shape.character.asset: incomplete saved skin.");
                if (styled.Length>0)
                    for (int i=0;i<skins.Length;i++)
                        if (!skins[i].sharedMaterials.SequenceEqual(check[i].sharedMaterials))
                            throw new InvalidOperationException("shape.character.asset: material slots changed during save.");
                response["prefab"]=path;
                response["applied"]=true;
                return response;
            }
            catch
            {
                if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
                throw;
            }
            finally
            {
                foreach (var item in originals)
                    if (item.Key)
                    {
                        item.Key.sharedMaterials=item.Value;
                        PrefabUtility.RecordPrefabInstancePropertyModifications(item.Key);
                    }
            }
        }
    }
}
