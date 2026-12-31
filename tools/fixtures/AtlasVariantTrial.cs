using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

// Separate Editor invocations to exclude references to live scene objects from the readback.
public static class AtlasVariantTrial
{
    static JObject Call(GameObject root,JObject request)
    {
        request["mode"]="character";
        return UnityModelAgent.Run(root,request.ToString());
    }

    static JObject Inspect(GameObject obj,JToken item)
    {
        var path=(string)item["renderer"];
        var slot=(int)item["slot"];
        var skin=obj.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Single(r=>AnimationUtility.CalculateTransformPath(r.transform,obj.transform)==path);
        return Call(obj,new JObject { ["action"]="texture", ["renderer"]=path, ["slot"]=slot,
            ["material"]=skin.sharedMaterials[slot].name });
    }

    public static void Save()
    {
        var items=JArray.Parse(File.ReadAllText("atlas-cases.json"));
        int failures=0;
        for(int i=0;i<items.Count;i++)
        {
            int group=Undo.GetCurrentGroup();
            var item=items[i];
            var model=AssetDatabase.LoadAssetAtPath<GameObject>((string)item["asset"]);
            var obj=(GameObject)PrefabUtility.InstantiatePrefab(model);
            try
            {
                var t=Inspect(obj,item);
                int w=(int)t["width"],h=(int)t["height"];
                var patch=new JObject { ["digest"]=t["digest"], ["rect"]=new JArray(w/4,h/4,w/2,h/2),
                    ["maxPixels"]=w*h/4, ["multiply"]="#469BF5",
                    ["includeZeroAlpha"]=(bool?)item["includeZeroAlpha"]??false };
                var edit=new JObject { ["kind"]="tint",["renderer"]=item["renderer"],["slot"]=item["slot"],
                    ["material"]=t["material"],["patch"]=patch };
                var preview=Call(obj,new JObject { ["action"]="preview", ["edits"]=new JArray(edit) });
                var applied=Call(obj,new JObject { ["action"]="apply", ["ticket"]=preview["ticket"] });
                var change=applied["changes"][0]["patch"];
                item["before"]=t["digest"];
                item["after"]=change["after"];
                item["candidate"]=Call(obj,new JObject { ["action"]="save" })["prefab"];
                if ((string)Inspect(obj,item)["digest"]!=(string)item["after"]) throw new Exception("Lost live paint");
                Debug.Log($"VARIANT SAVED {i} changed={change["changedPixels"]}");
            }
            catch (Exception e) { Debug.Log("VARIANT ERROR "+i+" "+e); failures++; }
            finally
            {
                Undo.RevertAllDownToGroup(group);
                Object.DestroyImmediate(obj);
            }
        }
        File.WriteAllText("atlas-results.json",items.ToString());
        if (failures!=0 || items.Count==0) throw new Exception("Variant save failed");
    }

    public static void Restore()
    {
        var results=JArray.Parse(File.ReadAllText("atlas-results.json"));
        int failures=0;
        for(int i=0;i<results.Count;i++)
        {
            var item=results[i];
            try
            {
                var source=AssetDatabase.LoadAssetAtPath<GameObject>((string)item["asset"]);
                var path=(string)item["candidate"];
                AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceUpdate);
                var model=AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var current=Inspect(model,item);
                if (PrefabUtility.GetCorrespondingObjectFromSource(model)!=source ||
                    (string)current["digest"]!=(string)item["after"] ||
                    (string)Inspect(source,item)["digest"]!=(string)item["before"])
                    throw new Exception("Lost variant or changed original");
                var report=Call(source,new JObject { ["action"]="compare",["candidate"]=path,["includeImage"]=true });
                File.WriteAllBytes($"comparison-{i}.png",Convert.FromBase64String((string)report["imageBase64"]));
                var counts=report["metrics"].Select(v=>(int)v["changedPixels"]).ToArray();
                Debug.Log($"VARIANT RESTORED {i} changed="+string.Join(",",counts));
                if (!counts.Any(c=>c>0)) throw new Exception("No visible change");
            }
            catch (Exception e) { Debug.Log("VARIANT ERROR "+i+" "+e); failures++; }
        }
        if (failures!=0 || results.Count==0) throw new Exception("Variant restore failed");
    }
}
