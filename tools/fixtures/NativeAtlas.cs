using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

// Independent, one-task Unity baseline. No SceneReplay types or calls.
internal static class NativeAtlas
{
    static Color32[] Read(Texture2D image)
    {
        if (image.isReadable) return image.GetPixels32();
        var saved=RenderTexture.active;
        bool original=GL.sRGBWrite;
        var temp=RenderTexture.GetTemporary(image.width,image.height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
        var cpu=new Texture2D(image.width,image.height,TextureFormat.RGBA32,false);
        try
        {
            GL.sRGBWrite=QualitySettings.activeColorSpace==ColorSpace.Linear;
            Graphics.Blit(image,temp);
            RenderTexture.active=temp;
            cpu.ReadPixels(new Rect(0,0,image.width,image.height),0,0,false);
            return cpu.GetPixels32();
        }
        finally
        {
            RenderTexture.active=saved;
            GL.sRGBWrite=original;
            RenderTexture.ReleaseTemporary(temp);
            Object.DestroyImmediate(cpu);
        }
    }

    // Compare channels without boxing millions of Color32 structs.
    internal static bool Same(Color32[] a,Color32[] b)
    {
        if (a.Length!=b.Length) return false;
        for (int i=0;i<a.Length;i++)
            if (a[i].r!=b[i].r || a[i].g!=b[i].g || a[i].b!=b[i].b || a[i].a!=b[i].a) return false;
        return true;
    }

    public static Action Plan(GameObject root,string path,int slot,string name,RectInt rect,Color32 tint,int budget)
    {
        SkinnedMeshRenderer Resolve()=>root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Single(r=>AnimationUtility.CalculateTransformPath(r.transform,root.transform)==path);
        var renderer=Resolve();
        var materials=renderer.sharedMaterials;
        var original=materials[slot];
        if (renderer.HasPropertyBlock() || renderer.sharedMesh.subMeshCount!=materials.Length ||
            original.name!=name || original.mainTexture is not Texture2D image ||
            rect.x<0 || rect.y<0 || rect.width<=0 || rect.height<=0 ||
            rect.xMax>image.width || rect.yMax>image.height)
            throw new ArgumentException("Invalid target.");
        int crc=original.ComputeCRC();
        var data=Read(image);
        var before=(Color32[])data.Clone();
        int changes=0;
        byte Mul(byte a,byte b)=>(byte)((a*b+127)/255);
        int width=image.width;
        for (int y=rect.yMin;y<rect.yMax;y++)
        for (int i=y*width+rect.xMin,end=i+rect.width;i<end;i++)
        {
            var c=data[i];
            if (c.a==0) continue;
            data[i]=new Color32(Mul(c.r,tint.r),Mul(c.g,tint.g),Mul(c.b,tint.b),c.a);
            if (data[i].r!=c.r || data[i].g!=c.g || data[i].b!=c.b) changes++;
        }
        if (changes==0 || changes>budget) throw new ArgumentException("Change budget.");
        bool used=false;
        return ()=>
        {
            if (used) throw new InvalidOperationException("Used.");
            used=true;
            if (Resolve()!=renderer || renderer.HasPropertyBlock() ||
                !renderer.sharedMaterials.SequenceEqual(materials) || original.ComputeCRC()!=crc ||
                original.mainTexture!=image || !Same(Read(image),before))
                throw new InvalidOperationException("Stale.");
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            try
            {
                var paint=new Texture2D(image.width,image.height,TextureFormat.RGBA32,image.mipmapCount>1)
                {
                    wrapModeU=image.wrapModeU,wrapModeV=image.wrapModeV,filterMode=image.filterMode,
                    mipMapBias=image.mipMapBias,anisoLevel=image.anisoLevel
                };
                paint.SetPixels32(data);
                paint.Apply();
                Undo.RegisterCreatedObjectUndo(paint,"Atlas");
                var copy=new Material(original){ name=name, mainTexture=paint };
                Undo.RegisterCreatedObjectUndo(copy,"Atlas");
                Undo.RegisterCompleteObjectUndo(renderer,"Atlas");
                materials[slot]=copy;
                renderer.sharedMaterials=materials;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                Undo.CollapseUndoOperations(group);
            }
            catch { Undo.RevertAllDownToGroup(group); throw; }
        };
    }
}
