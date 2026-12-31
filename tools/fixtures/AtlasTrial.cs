using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

// Run in an isolated Edit Mode project. Supply a local atlas-cases.json, never a customer fixture in Git.
public static class AtlasTrial
{
    delegate Action Planner(GameObject root,string path,int slot,string name,RectInt rect,Color32 tint,int budget);

    static void Check(bool value,string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    internal static Color32[] Pixels(Texture2D t)
    {
        if (t.isReadable) return t.GetPixels32();
        var prior=RenderTexture.active;
        var tmp=RenderTexture.GetTemporary(t.width,t.height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
        var result=new Texture2D(t.width,t.height,TextureFormat.RGBA32,false);
        bool srgb=GL.sRGBWrite;
        try
        {
            GL.sRGBWrite=QualitySettings.activeColorSpace==ColorSpace.Linear;
            Graphics.Blit(t,tmp);
            RenderTexture.active=tmp;
            result.ReadPixels(new Rect(0,0,t.width,t.height),0,0);
            return result.GetPixels32();
        }
        finally
        {
            GL.sRGBWrite=srgb;
            RenderTexture.active=prior;
            RenderTexture.ReleaseTemporary(tmp);
            Object.DestroyImmediate(result);
        }
    }

    public static void Run()=>Compare(JArray.Parse(File.ReadAllText("atlas-cases.json")),false);

    // Give both planners the exact same persisted input. Keep the reload checks outside the timers.
    public static void Reedit()
    {
        AtlasVariantTrial.Restore();
        var cases=JArray.Parse(File.ReadAllText("atlas-results.json"));
        Compare(cases,true);
        AtlasVariantTrial.Restore();
    }

    static void Compare(JArray cases,bool saved)
    {
        int failures=0;
        Check(cases.Count>0,"No cases.");
        for (int i=0;i<cases.Count;i++)
        {
            var row=cases[i];
            var asset=AssetDatabase.LoadAssetAtPath<GameObject>((string)row[saved ? "candidate":"asset"]);
            foreach (var plan in ((i%2==0)!=saved ? new Planner[]{NativeAtlas.Plan,CheckedAtlas.Plan}
                                         : new Planner[]{CheckedAtlas.Plan,NativeAtlas.Plan}))
            {
                string label=plan.Method.DeclaringType.Name+" "+i;
                try { Test(asset,(string)row["renderer"],(int)row["slot"],plan,label); }
                catch (Exception e) { failures++; Debug.Log("FIELD ERROR "+label+" "+e); }
            }
        }
        Check(failures==0,"Trial failures: "+failures);
        Debug.Log("FIELD PASS "+cases.Count);
    }

    static void Test(GameObject asset,string path,int slot,Planner plan,string label)
    {
        GameObject Spawn()=>(GameObject)PrefabUtility.InstantiatePrefab(asset);
        SkinnedMeshRenderer Target(GameObject root)=>root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Single(r=>AnimationUtility.CalculateTransformPath(r.transform,root.transform)==path);
        var instance=Spawn();
        var other=Spawn();
        Undo.IncrementCurrentGroup();
        int group=Undo.GetCurrentGroup();
        try
        {
            var r=Target(instance);
            var old=r.sharedMaterials;
            var mesh=r.sharedMesh;
            var original=old[slot];
            var image=(Texture2D)original.mainTexture;
            var maps=original.GetTexturePropertyNames().Where(k=>original.GetTexture(k)!=image).ToDictionary(k=>k,k=>original.GetTexture(k));
            var rect=new RectInt(image.width/4,image.height/4,image.width/2,image.height/2);
            int width=image.width;
            int budget=rect.width*rect.height;
            var before=Pixels(image);
            var tint=new Color32(70,155,245,255);
            int changes=0;
            void Same()
            {
                Check(old.SequenceEqual(r.sharedMaterials) && Target(other).sharedMaterials[slot]==original &&
                    r.sharedMesh==mesh && original.mainTexture==image,"Leaked write");
            }
            Action Prepare(int max)=>plan(instance,path,slot,original.name,rect,tint,max);
            var costs=new double[3];
            for (int round=-1;round<costs.Length;round++)
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                var apply=Prepare(budget);
                timer.Stop();
                Same();
                timer.Start();
                apply();
                timer.Stop();
                if (round>=0) costs[round]=timer.Elapsed.TotalMilliseconds;
                var copy=r.sharedMaterials[slot];
                Check(copy!=original && original.mainTexture==image && Target(other).sharedMaterials[slot]==original &&
                    r.sharedMesh==mesh && old.Where((m,i)=>i!=slot && r.sharedMaterials[i]!=m).Count()==0,"Scope");
                Check(copy.shader==original.shader && copy.mainTextureOffset==original.mainTextureOffset &&
                    copy.mainTextureScale==original.mainTextureScale && maps.All(p=>copy.GetTexture(p.Key)==p.Value),"Map bindings");
                var output=((Texture2D)copy.mainTexture).GetPixels32();
                changes=0;
                for (int j=0;j<before.Length;j++)
                {
                    var a=before[j]; var b=output[j];
                    bool active=a.a>0 && rect.Contains(new Vector2Int(j%width,j/width));
                    int Channel(int v,int k)=>active ? (v*k+127)/255 : v;
                    Check(a.a==b.a && b.r==Channel(a.r,tint.r) && b.g==Channel(a.g,tint.g) && b.b==Channel(a.b,tint.b),"Unexpected pixel");
                    if (a.r!=b.r || a.g!=b.g || a.b!=b.b) changes++;
                }
                Check(changes>0,"No changed texels");
                Undo.PerformUndo();
                Same();
            }
            Array.Sort(costs);
            bool limit=false,late=false;
            try { Prepare(1); }
            catch (ArgumentException) { limit=true; }
            Check(limit,"Budget not enforced");
            Same();
            var pending=Prepare(budget);
            var overrideBlock=new MaterialPropertyBlock();
            overrideBlock.SetColor("_Color",Color.cyan);
            r.SetPropertyBlock(overrideBlock);
            try { pending(); }
            catch (InvalidOperationException) { late=true; }
            finally { r.SetPropertyBlock(null); }
            Check(late,"Missed late change");
            Same();
            Check(NativeAtlas.Same(Pixels(image),before),"Original data changed");
            Debug.Log($"FIELD OK {label} pixels={changes} medianMs={costs[1]:F3}");
        }
        finally
        {
            Undo.RevertAllDownToGroup(group);
            Object.DestroyImmediate(instance);
            Object.DestroyImmediate(other);
        }
    }
}
