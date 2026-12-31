using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    // Work in base-map texels. An atlas region may be reused by several UV islands.
    internal static class UnityTextureRegion
    {
        internal static ArgumentException Error(string reason)=>new("shape.character.texture: "+reason);

        internal static Texture2D Map(Material view,out string key)
        {
            key=UnityCharacterSurfaces.MainTexture(view);
            if (key==null || view.GetTexture(key) is not Texture2D map || !map.isDataSRGB ||
                map.width>4096 || map.height>4096 || map.streamingMipmaps || map.activeMipmapLimit!=0)
                throw Error("Expected a resident sRGB 2D albedo up to 4096 per side at full resolution.");
            return map;
        }

        // Never toggle Read/Write or change import settings. The same path supplies inspection and edits.
        internal static Color32[] Pixels(Texture2D map)
        {
            if (map.isReadable) return map.GetPixels32(0);
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null)
                throw Error("GPU required for non-readable textures.");
            var prior=RenderTexture.active;
            bool srgb=GL.sRGBWrite;
            var rt=RenderTexture.GetTemporary(map.width,map.height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            Texture2D copy=null;
            try
            {
                GL.sRGBWrite=QualitySettings.activeColorSpace==ColorSpace.Linear;
                Graphics.Blit(map,rt);
                RenderTexture.active=rt;
                copy=new Texture2D(map.width,map.height,TextureFormat.RGBA32,false);
                copy.ReadPixels(new Rect(0,0,map.width,map.height),0,0,false);
                return copy.GetPixels32();
            }
            finally
            {
                RenderTexture.active=prior;
                GL.sRGBWrite=srgb;
                RenderTexture.ReleaseTemporary(rt);
                if (copy) Object.DestroyImmediate(copy);
            }
        }

        internal static RectInt Region(Texture2D map,JToken token)
        {
            if (token==null) return new RectInt(0,0,map.width,map.height);
            if (token is not JArray r || r.Count!=4 ||
                r.Any(v=>v.Type!=JTokenType.Integer || (double)v<0 || (double)v>4096))
                throw Error("Use [left,bottom,width,height] in whole texels.");
            var area=new RectInt((int)r[0],(int)r[1],(int)r[2],(int)r[3]);
            if (area.width==0 || area.height==0 || area.xMax>map.width || area.yMax>map.height)
                throw Error("Empty or out-of-bounds rectangle.");
            return area;
        }

        internal static string Digest(Texture2D map,Color32[] pixels)
        {
            var hash=new Hash128();
            hash.Append(map.width);
            hash.Append(map.height);
            hash.Append(pixels);
            return hash.ToString();
        }

        static string Thumbnail(Color32[] pixels,int stride,RectInt rect)
        {
            float step=Mathf.Max(1,Mathf.Max(rect.width,rect.height)/256f);
            int w=Mathf.CeilToInt(rect.width/step),h=Mathf.CeilToInt(rect.height/step);
            var image=new Texture2D(w,h,TextureFormat.RGBA32,false);
            try
            {
                var data=new Color32[w*h];
                for (int y=0;y<h;y++)
                for (int x=0;x<w;x++)
                    data[x+y*w]=pixels[rect.x+x*rect.width/w+(rect.y+y*rect.height/h)*stride];
                image.SetPixels32(data);
                return Convert.ToBase64String(image.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(image); }
        }

        internal static JObject Inspect(SkinnedMeshRenderer renderer,int slot,JObject request)
        {
            if (renderer.HasPropertyBlock() || request["includeImage"] is JToken image && image.Type!=JTokenType.Boolean)
                throw Error("Expected an unblocked slot and optional boolean includeImage.");
            var view=new Material(renderer.sharedMaterials[slot]);
            try
            {
                var map=Map(view,out string key);
                var rect=Region(map,request["rect"]);
                var pixels=Pixels(map);
                long r=0,g=0,b=0;
                int visible=0,partial=0;
                foreach (var p in rect.allPositionsWithin)
                {
                    var c=pixels[p.x+p.y*map.width];
                    if (c.a==0) continue;
                    if (c.a<255) partial++;
                    r+=c.r; g+=c.g; b+=c.b;
                    visible++;
                }
                var maps=new JObject();
                foreach (var property in view.GetTexturePropertyNames())
                    if (view.GetTexture(property) is Texture t) maps[property]=t.name;
                var result=new JObject { ["mode"]="character",["action"]="texture",["applied"]=false,
                    ["renderer"]=request["renderer"],["material"]=request["material"],["slot"]=slot,
                    ["property"]=key,["maps"]=maps,["shader"]=view.shader.name,
                    ["width"]=map.width,["height"]=map.height,["readable"]=map.isReadable,
                    ["rect"]=new JArray(rect.x,rect.y,rect.width,rect.height),
                    ["digest"]=Digest(map,pixels),["visibleTexels"]=visible,["partialAlphaTexels"]=partial,
                    ["meanRgb"]=visible==0 ? null:new JArray(r/visible,g/visible,b/visible),
                    ["scope"]="Base-map texels, origin bottom left. UV reuse can affect multiple surfaces." };
                if ((bool?)request["includeImage"]==true) result["imageBase64"]=Thumbnail(pixels,map.width,rect);
                return result;
            }
            finally { Object.DestroyImmediate(view); }
        }
    }
}
