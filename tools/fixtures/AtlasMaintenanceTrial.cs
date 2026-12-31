using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;
using Timer=System.Diagnostics.Stopwatch;

// One pair per Editor launch. Keep journals, generated variants and local asset paths in a disposable project.
public static class AtlasMaintenanceTrial
{
    static void Require(bool value,string error)
    {
        if (!value) throw new InvalidOperationException(error);
    }

    public static void Run()
    {
        var row=(JObject)JArray.Parse(File.ReadAllText("atlas-cases.json")).Single();
        string key=(string)row["asset"];
        AssetDatabase.ImportAsset(key,ImportAssetOptions.ForceUpdate);
        bool reverse=(bool?)row["reverse"]??false;
        int failures=0;
        string Log(bool agent)=>agent ? "history-checked.jsonl" : "history-native.jsonl";
        var journals=new[]{false,true}.ToDictionary(a=>a,a=>File.Exists(Log(a))
            ? File.ReadLines(Log(a)).Select(JObject.Parse).ToArray() : Array.Empty<JObject>());
        int next=journals.Values.Min(rows=>rows.Count(e=>(bool)e["ok"]));
        Require(next<=3,"Both arms have completed verification. Use another disposable copy.");
        foreach (bool agent in new[]{reverse,!reverse})
        {
            string arm=agent ? "checked":"native";
            var time=Timer.StartNew();
            string log=Log(agent);
            var events=journals[agent];
            var history=events.Where(e=>(bool)e["ok"]).ToArray();
            int step=history.Length;
            if (step!=next) { Debug.Log("MAINT already completed "+arm+" step="+next); continue; }
            var record=new JObject { ["beganUtc"]=DateTime.UtcNow.ToString("O"),["arm"]=arm,["step"]=step,
                ["ok"]=false,["retry"]=events.Length-history.Length,["staleRejections"]=0 };
            try
            {
                RunArm(row,agent,history,record);
                record["ok"]=true;
            }
            catch (Exception e)
            {
                record["error"]=e.Message;
                Debug.Log("FAIL "+arm+" "+e);
                failures++;
            }
            record["totalMs"]=Math.Round(time.Elapsed.TotalMilliseconds,3);
            File.AppendAllText(log,record.ToString(Newtonsoft.Json.Formatting.None)+Environment.NewLine);
            Debug.Log("MAINT "+arm+" step="+step+" ok="+record["ok"]+" ms="+record["totalMs"]);
        }
        Require(failures==0,"Maintenance round failed. Inspect the local journals.");
    }

    static void RunArm(JObject row,bool agent,JObject[] history,JObject record)
    {
        int step=history.Length;
        int slot=(int)row["slot"];
        string key=(string)row["asset"];
        SkinnedMeshRenderer Resolve(GameObject go)=>go.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Single(r=>AnimationUtility.CalculateTransformPath(r.transform,go.transform)==(string)row["renderer"]);
        Material Mat(GameObject go)=>Resolve(go).sharedMaterials[slot];
        Texture2D Texture(GameObject go)=>(Texture2D)Mat(go).mainTexture;
        var source=AssetDatabase.LoadAssetAtPath<GameObject>(key);
        var original=Mat(source);
        var texture=Texture(source);
        int width=texture.width,height=texture.height;
        var initial=AtlasTrial.Pixels(texture);
        var expected=(Color32[])initial.Clone();
        string Signature(Color32[] pixels)
        {
            var h=new Hash128();
            h.Append(width); h.Append(height); h.Append(pixels);
            return h.ToString();
        }
        string sourceDigest=Signature(initial);
        record["source"]=key;
        record["sourceDigest"]=sourceDigest;
        var rect=new RectInt(width/4,height/4,width/2,height/2);
        var factors=new[]{new Color32(215,245,235,255),new Color32(245,205,235,255),new Color32(235,245,185,255)};
        void Advance(int i)
        {
            var tint=factors[i%factors.Length];
            for(int y=rect.yMin;y<rect.yMax;y++)
            for(int j=y*width+rect.xMin,end=j+rect.width;j<end;j++)
            {
                var c=expected[j];
                if (c.a==0) continue;
                byte Scale(byte a,byte b)=>(byte)Math.Round(a*b/255d);
                expected[j]=new Color32(Scale(c.r,tint.r),Scale(c.g,tint.g),Scale(c.b,tint.b),c.a);
            }
        }
        GameObject parent=source;
        void Verify(string path)
        {
            var asset=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Require(asset && PrefabUtility.GetCorrespondingObjectFromSource(asset)==parent,"Lost variant ancestry");
            var target=Mat(asset);
            Require(target!=Mat(parent) && target.shader==original.shader && Resolve(asset).sharedMesh==Resolve(source).sharedMesh,
                "Lost shader, mesh or material identity");
            Require(Texture(asset)!=Texture(parent) && NativeAtlas.Same(AtlasTrial.Pixels(Texture(asset)),expected),
                "Incorrect saved pixels");
            Require(Resolve(asset).sharedMaterials.Where((m,i)=>slot!=i && m!=Resolve(source).sharedMaterials[i]).Count()==0,
                "Other slot changed");
            foreach (var k in original.GetTexturePropertyNames())
                if (original.GetTexture(k)!=texture) Require(target.GetTexture(k)==original.GetTexture(k),"Lost "+k);
            parent=asset;
        }
        for (int i=0;i<step;i++)
        {
            Require((string)history[i]["source"]==key && (string)history[i]["sourceDigest"]==sourceDigest,"Source drift");
            Advance(i);
            Verify((string)history[i]["candidate"]);
        }
        if (step==3)
        {
            record["verified"]=step;
            return;
        }
        Require(step<3,"Already verified all rounds.");
        var instance=(GameObject)PrefabUtility.InstantiatePrefab(parent);
        Undo.IncrementCurrentGroup();
        int group=Undo.GetCurrentGroup();
        try
        {
            var renderer=Resolve(instance);
            var old=Mat(instance);
            var timer=Timer.StartNew();
            Action Plan()=> agent ? CheckedAtlas.Plan(instance,(string)row["renderer"],slot,old.name,rect,factors[step],rect.width*rect.height)
                                 : NativeAtlas.Plan(instance,(string)row["renderer"],slot,old.name,rect,factors[step],rect.width*rect.height);
            if (step==1)
            {
                var pending=Plan();
                var block=new MaterialPropertyBlock();
                block.SetColor("_Color",Color.magenta);
                renderer.SetPropertyBlock(block);
                bool rejected=false;
                try { pending(); }
                catch (InvalidOperationException) { rejected=true; }
                finally { renderer.SetPropertyBlock(null); }
                Require(rejected && Mat(instance)==old,"Late override not protected");
                record["staleRejections"]=1;
            }
            var apply=Plan();
            Require(Mat(instance)==old,"Preview leak");
            apply();
            record["editMs"]=timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            string candidate=agent ? CheckedAtlas.Save(instance) : NativeAtlasStore.Save(instance,renderer,slot);
            record["saveMs"]=timer.Elapsed.TotalMilliseconds;
            record["candidate"]=candidate;
            Advance(step);
            Require(NativeAtlas.Same(AtlasTrial.Pixels(Texture(instance)),expected),"Incorrect live pixels");
            Undo.PerformUndo();
            Require(Mat(instance)==old,"Undo lost prior material");
            Verify(candidate);
            Require(NativeAtlas.Same(AtlasTrial.Pixels(texture),initial),"Source texture changed");
        }
        finally
        {
            Undo.RevertAllDownToGroup(group);
            Object.DestroyImmediate(instance);
        }
    }
}
