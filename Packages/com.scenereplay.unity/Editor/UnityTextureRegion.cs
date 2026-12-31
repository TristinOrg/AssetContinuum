using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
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
            var rt=RenderTexture.GetTemporary(map.width,map.height,0,RenderTextureFormat.ARGB32,map.isDataSRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            Texture2D copy=null;
            try
            {
                GL.sRGBWrite=map.isDataSRGB && QualitySettings.activeColorSpace==ColorSpace.Linear;
                Graphics.Blit(map,rt);
                RenderTexture.active=rt;
                copy=new Texture2D(map.width,map.height,TextureFormat.RGBA32,false,!map.isDataSRGB);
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

        internal static RectInt Region(Texture2D map,JToken token)=>
            token==null ? new RectInt(0,0,map.width,map.height) : Rectangle(map.width,map.height,token);

        internal static RectInt Rectangle(int width,int height,JToken token)
        {
            if (token is not JArray r || r.Count!=4 ||
                r.Any(v=>v.Type!=JTokenType.Integer || (double)v<0 || (double)v>4096))
                throw Error("Use [x,y,width,height] in whole pixels.");
            var area=new RectInt((int)r[0],(int)r[1],(int)r[2],(int)r[3]);
            if (area.width==0 || area.height==0 || area.xMax>width || area.yMax>height)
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

        internal static Action<Material> Prepare(Material view,JToken token,JObject report,GameObject root,SkinnedMeshRenderer renderer,int slot)
        {
            if (token is not JObject patch || patch["rect"]==null || patch["digest"]?.Type!=JTokenType.String ||
                patch["maxPixels"]?.Type!=JTokenType.Integer || (double)patch["maxPixels"]<1 ||
                (double)patch["maxPixels"]>16777216)
                throw Error("Specify rect, digest and a positive maxPixels budget.");
            UnityVisualReference.Fields(patch,"rect","digest","maxPixels","multiply","near","tolerance","includeZeroAlpha","viewLimits","region","maskDigest","linked");
            if (patch["includeZeroAlpha"]!=null && patch["includeZeroAlpha"].Type!=JTokenType.Boolean)
                throw Error("includeZeroAlpha must be a boolean.");
            // Some opaque and cutout shaders pack emission or smoothness in the albedo alpha.
            bool includeZero=(bool?)patch["includeZeroAlpha"]??false;
            var map=Map(view,out string key);
            var area=Region(map,patch["rect"]);
            UnityCharacterAtlas atlas=null;
            if (patch["region"]!=null || patch["maskDigest"]!=null)
            {
                atlas=new UnityCharacterAtlas(root,renderer,slot,view,map,key,patch["region"]);
                if (patch["maskDigest"]?.Type!=JTokenType.String || (string)patch["maskDigest"]!=atlas.Digest)
                    throw new InvalidOperationException("shape.character.texture: inspect the current region mask again.");
                report["region"]=atlas.Report;
            }
            var pixels=Pixels(map);
            if (Digest(map,pixels)!=(string)patch["digest"])
                throw new InvalidOperationException("shape.character.texture: stale atlas, inspect the texture again.");
            Color32 Hex(string field)
            {
                if (patch[field]?.Type==JTokenType.String && (string)patch[field] is {Length:7} s &&
                    s[0]=='#' && ColorUtility.TryParseHtmlString(s,out var c)) return c;
                throw Error(field+" must be #RRGGBB.");
            }
            Color32 tint=Hex("multiply");
            int tolerance=0;
            bool selective=patch["near"]!=null;
            Color32 near=selective ? Hex("near"):default;
            if (patch["tolerance"]!=null)
            {
                if (!selective || patch["tolerance"].Type!=JTokenType.Integer ||
                    (double)patch["tolerance"]<0 || (double)patch["tolerance"]>255)
                    throw Error("Use near with an integer tolerance from 0 to 255.");
                tolerance=(int)patch["tolerance"];
            }
            var changed=patch["linked"]==null ? null : new byte[pixels.Length];
            int count=0,budget=(int)patch["maxPixels"];
            long distance=0;
            int stride=map.width;
            for (int y=area.yMin;y<area.yMax;y++)
            for (int i=y*stride+area.xMin,end=i+area.width;i<end;i++)
            {
                if (atlas!=null && atlas.Coverage[i]!=1) continue;
                var c=pixels[i];
                if (!includeZero && c.a==0 || selective && (Math.Abs(c.r-near.r)>tolerance ||
                    Math.Abs(c.g-near.g)>tolerance || Math.Abs(c.b-near.b)>tolerance)) continue;
                var next=Multiply(c,tint);
                int delta=Math.Abs(next.r-c.r)+Math.Abs(next.g-c.g)+Math.Abs(next.b-c.b);
                if (delta==0) continue;
                if (++count>budget) throw Error("Change exceeds maxPixels.");
                distance+=delta;
                pixels[i]=next;
                if (changed!=null) changed[i]=1;
            }
            if (count==0) throw Error("No eligible albedo texels changed.");
            string digest=Digest(map,pixels);
            report["patch"]=new JObject { ["changedPixels"]=count,["includeZeroAlpha"]=includeZero,["rect"]=patch["rect"],["property"]=key,
                ["before"]=patch["digest"],["after"]=digest,["rgbMaeChanged"]=distance/(3.0*count),
                ["scope"]="Base level only. Repeated UVs share texels. Mipmaps are regenerated." };
            var linked=changed==null ? null : UnityLinkedMaps.Prepare(view,map,key,patch["linked"],changed,
                tint,(string)patch["digest"],digest,(JObject)report["patch"]);
            return copy=>
            {
                var image=PrivateCopy(map,pixels,digest);
                copy.SetTexture(key,image);
                copy.SetOverrideTag(PatchTag,digest);
                linked?.Invoke(copy,image);
            };
        }

        internal static Color32 Multiply(Color32 c,Color32 tint)
        {
            static byte Mul(byte a,byte b)=>(byte)((a*b+127)/255);
            return new Color32(Mul(c.r,tint.r),Mul(c.g,tint.g),Mul(c.b,tint.b),c.a);
        }

        internal static Texture2D PrivateCopy(Texture2D map,Color32[] pixels,string digest)
        {
            var image=UnitySurfaceStyle.ColorCopy(map,pixels);
            Undo.RegisterCreatedObjectUndo(image,"Create private texture");
            image.name=map.name+" (SceneReplay)";
            if (image.isDataSRGB!=map.isDataSRGB || Digest(image,image.GetPixels32())!=digest)
                throw Error("Texture readback mismatch.");
            return image;
        }

        const string PatchTag="SceneReplayAlbedoDigest";

        // Only reviewed properties with unchanged pixels may cross the transient-asset guard.
        internal static bool IsPatch(Material material,int property,Texture texture)
        {
            bool main=UnityCharacterSurfaces.MainTexture(material) is string key && Shader.PropertyToID(key)==property;
            string tag=main ? PatchTag : UnityLinkedMaps.Tag(material,property);
            if (tag==null) return false;
            string digest=material.GetTag(tag,false,"");
            return digest.Length>0 && texture is Texture2D image && image.isReadable &&
                image.format==TextureFormat.RGBA32 && (!main || image.isDataSRGB) &&
                image.width<=4096 && image.height<=4096 && Digest(image,image.GetPixels32())==digest;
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

        static void Bindings(GameObject root,Texture2D map,JObject result)
        {
            var links=new JArray();
            result["bindings"]=links;
            result["bindingsTruncated"]=false;
            foreach (var surface in root.GetComponentsInChildren<Renderer>(true))
            {
                var materials=surface.sharedMaterials;
                for (int i=0;i<materials.Length;i++)
                {
                    var source=materials[i];
                    if (!source || !source.shader) continue;
                    using var read=new UnitySurfaceStyle.MaterialRead(source);
                    foreach (var property in read.View.GetTexturePropertyNames())
                    {
                        if (read.View.GetTexture(property)!=map) continue;
                        if (links.Count==256) { result["bindingsTruncated"]=true; return; }
                        var path=surface.transform==root.transform ? "." :
                            AnimationUtility.CalculateTransformPath(surface.transform,root.transform);
                        links.Add(new JObject { ["renderer"]=path,["slot"]=i,["property"]=property,
                            ["material"]=source.name,["hasOverrides"]=surface.HasPropertyBlock() });
                    }
                }
            }
        }

        internal static JObject Inspect(GameObject root,SkinnedMeshRenderer renderer,int slot,JObject request)
        {
            if (renderer.HasPropertyBlock() || request["includeImage"] is JToken image && image.Type!=JTokenType.Boolean)
                throw Error("Expected an unblocked slot and optional boolean includeImage.");
            if (request["includeBindings"] is JToken bindings && bindings.Type!=JTokenType.Boolean)
                throw Error("includeBindings must be a boolean.");
            var view=new Material(renderer.sharedMaterials[slot]);
            try
            {
                var map=Map(view,out string key);
                var rect=Region(map,request["rect"]);
                var pixels=Pixels(map);
                long r=0,g=0,b=0;
                int visible=0,partial=0;
                int stride=map.width;
                for (int y=rect.yMin;y<rect.yMax;y++)
                for (int i=y*stride+rect.xMin,end=i+rect.width;i<end;i++)
                {
                    var c=pixels[i];
                    if (c.a==0) continue;
                    if (c.a<255) partial++;
                    r+=c.r; g+=c.g; b+=c.b;
                    visible++;
                }
                var maps=new JObject();
                foreach (var property in view.GetTexturePropertyNames())
                    if (view.GetTexture(property) is Texture t) maps[property]=t.name;
                var scale=view.GetTextureScale(key);
                var offset=view.GetTextureOffset(key);
                var result=new JObject { ["mode"]="character",["action"]="texture",["applied"]=false,
                    ["renderer"]=request["renderer"],["material"]=request["material"],["slot"]=slot,
                    ["tiling"]=new JArray(scale.x,scale.y),["offset"]=new JArray(offset.x,offset.y),
                    ["property"]=key,["maps"]=maps,["shader"]=view.shader.name,
                    ["width"]=map.width,["height"]=map.height,["readable"]=map.isReadable,
                    ["rect"]=new JArray(rect.x,rect.y,rect.width,rect.height),
                    ["digest"]=Digest(map,pixels),["nonzeroAlphaTexels"]=visible,["partialAlphaTexels"]=partial,
                    ["meanRgbNonzeroAlpha"]=visible==0 ? null:new JArray(r/visible,g/visible,b/visible),
                    ["zeroAlphaTexels"]=rect.width*rect.height-visible,
                    ["scope"]="Bottom-left texture origin. Alpha may encode data. UV reuse can affect multiple surfaces." };
                if (request["linked"]!=null)
                    result["linked"]=UnityLinkedMaps.Inspect(view,map,key,request["linked"],(string)result["digest"]);
                if (request["region"]!=null)
                {
                    var atlas=new UnityCharacterAtlas(root,renderer,slot,view,map,key,request["region"]);
                    result["region"]=atlas.Report;
                    if ((bool?)request["includeImage"]==true)
                    {
                        var colors=new Color32[pixels.Length];
                        for (int i=0;i<colors.Length;i++)
                            colors[i]=atlas.Coverage[i]==1 ? new Color32(255,255,255,255) :
                                atlas.Coverage[i]==3 ? new Color32(255,0,0,255) : new Color32(0,0,0,255);
                        result["maskBase64"]=Thumbnail(colors,stride,rect);
                    }
                }
                if ((bool?)request["includeBindings"]==true) Bindings(root,map,result);
                if ((bool?)request["includeImage"]==true) result["imageBase64"]=Thumbnail(pixels,map.width,rect);
                return result;
            }
            finally { Object.DestroyImmediate(view); }
        }
    }
}
