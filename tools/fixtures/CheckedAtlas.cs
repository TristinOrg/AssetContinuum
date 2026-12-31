using System;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEngine;

internal static class CheckedAtlas
{
    public static string Save(GameObject instance)=>
        (string)UnityModelAgent.Run(instance,"{'mode':'character','action':'save'}")["prefab"];

    public static Action Plan(GameObject root,string path,int slot,string name,RectInt rect,Color32 tint,int budget)
    {
        JObject Run(JObject body)=>UnityModelAgent.Run(root,body.ToString());
        var slotSpec=new JObject { ["renderer"]=path, ["slot"]=slot, ["material"]=name };
        var inspect=(JObject)slotSpec.DeepClone();
        inspect["mode"]="character";
        inspect["action"]="texture";
        var source=Run(inspect);
        slotSpec["kind"]="tint";
        slotSpec["patch"]=new JObject { ["digest"]=source["digest"],["maxPixels"]=budget,
            ["rect"]=new JArray(rect.x,rect.y,rect.width,rect.height),
            ["multiply"]="#"+ColorUtility.ToHtmlStringRGB(tint) };
        var preview=Run(new JObject { ["mode"]="character",["action"]="preview",["edits"]=new JArray(slotSpec) });
        return ()=>Run(new JObject { ["mode"]="character",["action"]="apply",["ticket"]=preview["ticket"] });
    }
}
