using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

// Disposable project only. Supply calibrated visual thresholds and anatomical regions in regions.json.
public static class AtlasRegionTrial
{
    public static void Run()
    {
        var rows=JArray.Parse(File.ReadAllText("regions.json"));
        int count=0;
        foreach (var row in rows)
        {
            string path=(string)row["asset"];
            var root=(GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            JObject Call(JObject q)
            {
                q["mode"]="character";
                return UnityModelAgent.Run(root,q.ToString());
            }
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            try
            {
                var query=new JObject { ["action"]="locate",["region"]=row["region"] };
                if (row["minFraction"]!=null) query["minFraction"]=row["minFraction"];
                var matches=(JArray)Call(query)["candidates"];
                if (matches.Count!=1) {Debug.Log("FAIL ambiguous "+path);continue;}
                var target=matches[0];
                var edit=new JObject { ["renderer"]=target["renderer"],["slot"]=target["slot"],["material"]=target["material"] };
                var inspect=(JObject)edit.DeepClone();
                inspect["action"]="texture";
                inspect["region"]=row["region"];
                var source=Call(inspect);
                var mask=source["region"];
                Debug.Log($"REGION {root.name} {target["renderer"]}/{target["slot"]} {target["material"]} eligible={mask["eligibleTexels"]} blocked={mask["overlapTexels"]}");
                if ((int)mask["eligibleTexels"]==0) continue;
                var patch=new JObject { ["rect"]=mask["rect"],["region"]=row["region"],["maskDigest"]=mask["maskDigest"],
                    ["includeZeroAlpha"]=(bool?)row["includeZeroAlpha"]??false,["maxPixels"]=mask["eligibleTexels"],["multiply"]="#489BDF",["digest"]=source["digest"],
                    ["viewLimits"]=new JObject { ["front"]=new JObject { ["rect"]=new JArray(0,0,512,512),["minChanged"]=(int?)row["minFront"]??8 } } };
                edit["kind"]="tint";
                edit["patch"]=patch;
                var preview=Call(new JObject { ["action"]="preview",["review"]=true,["edits"]=new JArray(edit) });
                var visual=preview["patchReview"];
                Debug.Log("CHECK "+root.name+" "+string.Join(",",visual["metrics"].Select(v=>v["changedPixels"])));
                File.WriteAllBytes("view-"+count+".png",Convert.FromBase64String((string)visual["imageBase64"]));
                if (preview["ticket"]==null || (string)Call(inspect)["digest"]!=(string)source["digest"])
                    throw new Exception("Rejected or leaking preview");
                var applied=Call(new JObject { ["action"]="apply",["ticket"]=preview["ticket"] });
                if ((string)Call(inspect)["digest"]!=(string)applied["changes"][0]["patch"]["after"]) throw new Exception("Not applied");
                Undo.PerformUndo();
                if ((string)Call(inspect)["digest"]!=(string)source["digest"]) throw new Exception("Undo");
                count++;
            }
            catch (Exception e) { Debug.Log("FAIL "+path+" "+e); }
            finally { Undo.RevertAllDownToGroup(group); Object.DestroyImmediate(root); }
        }
        if (count==0 || count!=rows.Count) throw new Exception("Regional edits passed "+count+"/"+rows.Count);
        Debug.Log("RESULT region "+count);
    }
}
