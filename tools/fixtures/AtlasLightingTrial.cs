using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;

// Run after AtlasVariantTrial.Save in a fresh editor. Paths and acceptance windows stay local.
public static class AtlasLightingTrial
{
    public static void Run()
    {
        var variants=JArray.Parse(File.ReadAllText("atlas-results.json"));
        var tasks=JArray.Parse(File.ReadAllText("lighting-cases.json"));
        int failed=0,attempts=0;
        var reports=new JArray();
        foreach (var task in tasks)
        {
            int index=(int)task["index"];
            var item=variants[index];
            var source=AssetDatabase.LoadAssetAtPath<GameObject>((string)item["asset"]);
            foreach (var sample in (JArray)task["samples"])
            foreach (string rig in new[]{"studio","warm","cool"})
            {
                var request=new JObject { ["mode"]="character",["action"]="compare",
                    ["candidate"]=item["candidate"],["lighting"]=rig,["pose"]=sample["pose"],
                    ["requireLightResponse"]=(bool?)task["requireLightResponse"]??false,
                    ["viewLimits"]=sample["limits"]??task["limits"],["includeImage"]=(bool?)sample["image"]??false };
                int n=attempts++;
                try
                {
                    var report=UnityModelAgent.Run(source,request.ToString());
                    if (report["imageBase64"]!=null)
                    {
                        File.WriteAllBytes("lighting-"+n+".png",Convert.FromBase64String((string)report["imageBase64"]));
                        report.Remove("imageBase64");
                    }
                    if ((bool?)report["verified"]!=true) failed++;
                    report["index"]=index;
                    reports.Add(report);
                    Debug.Log($"SHOT {n} subject={index} {rig} span={report["span"]} verified={report["verified"]} "+
                        string.Join(",",report["metrics"].Select(m=>$"{m["changedPixels"]}/{m["outside"]}")));
                }
                catch (Exception e)
                {
                    failed++;
                    reports.Add(new JObject { ["index"]=index, ["rig"]=rig, ["error"]=e.Message });
                    Debug.LogError("FAIL "+n+" "+e);
                }
            }
        }
        File.WriteAllText("lighting-results.json",reports.ToString());
        Debug.Log("RESULT lighting "+(attempts-failed)+"/"+attempts);
        if (attempts==0 || failed!=0) throw new Exception("Material check failed.");
    }
}
