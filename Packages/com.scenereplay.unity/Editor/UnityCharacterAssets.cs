using System;
using System.Linq;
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
            try
            {
                var info=UnityCharacterAgent.Inspect(selected);
                if (!(bool)info["skin"]["valid"] || !info["skin"]["skins"].Any())
                    throw new ArgumentException("shape.character.asset: a valid skinned model is required.");
                var response=new JObject { ["mode"]="character",["action"]="save",["analysis"]=info,
                    ["accepted"]=true,["applied"]=false };
                if ((bool?)request["review"]==true) response["review"]=UnityVisualReview.Snapshot(selected);
                var skins=selected.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if (skins.Select(s=>(Object)s.sharedMesh)
                    .Concat(skins.SelectMany(s=>s.sharedMaterials))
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
                string path=folder+"/Character.prefab";
                var prefab=PrefabUtility.SaveAsPrefabAsset(selected,path,out bool saved);
                if (!saved || prefab==null)
                    throw new InvalidOperationException("shape.character.asset: prefab creation failed.");
                var check=prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if (check.Length!=skins.Length || check.Any(r=>r.sharedMesh==null || !EditorUtility.IsPersistent(r.sharedMesh)) ||
                    !(bool)UnityCharacterSkin.Analyze(prefab,false)["valid"])
                    throw new InvalidOperationException("shape.character.asset: incomplete saved skin.");
                response["prefab"]=path;
                response["applied"]=true;
                return response;
            }
            catch
            {
                if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
                throw;
            }
        }
    }
}
