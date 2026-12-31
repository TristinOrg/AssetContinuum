using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityTextureRegion;

namespace SceneReplay.Unity.Editor
{
    // Only explicitly requested surface properties. The active shader determines their actual meaning.
    internal static class UnityLinkedMaps
    {
        private static string Channels(string property)=>property switch {
            "_ShadeTex" or "_ShadeTexture" or "_ShadeMultiplyTexture" or "_EmissionMap" or "_EmissiveColorMap"=>"rgb",
            "_MetallicGlossMap" or "_MetallicSmooth"=>"ra",
            "_OcclusionMap"=>"g", "_AO" or "_ShadingShiftTex"=>"r", "_MaskMap"=>"rga",
            "_SpecGlossMap"=>"a", _=>null
        };

        internal static string Tag(Material material,int property)
        {
            foreach (var key in material.GetTexturePropertyNames())
                if (Channels(key)!=null && Shader.PropertyToID(key)==property) return "SceneReplayLinked"+key;
            return null;
        }

        private static Texture2D Resolve(Material view,string key,Texture2D source,string main)
        {
            if (Channels(key)==null || key==main || !view.HasTexture(key) || view.GetTexture(key) is not Texture2D map ||
                source.width%map.width!=0 || source.height%map.height!=0 ||
                source.width/map.width is not (1 or 2 or 4) || source.height/map.height!=source.width/map.width ||
                map.streamingMipmaps || map.activeMipmapLimit!=0 ||
                map.wrapModeU!=source.wrapModeU || map.wrapModeV!=source.wrapModeV ||
                !view.GetTextureScale(key).Equals(view.GetTextureScale(main)) ||
                !view.GetTextureOffset(key).Equals(view.GetTextureOffset(main)))
                throw Error("Expected a supported companion map at full, half or quarter resolution with matching UV transform and wrap: "+key);
            if (Channels(key)=="rgb" && !map.isDataSRGB)
                throw Error("Color companion maps must be sRGB.");
            return map;
        }

        private static string Key(JToken token,HashSet<string> seen)
        {
            if (token?.Type!=JTokenType.String || Channels((string)token)==null || !seen.Add((string)token))
                throw Error("Use distinct supported map properties.");
            return (string)token;
        }

        private static JArray List(JToken value,Texture2D source)
        {
            if (value is not JArray items || items.Count is <1 or >3 ||
                (long)source.width*source.height*(items.Count+1)>16777216)
                throw Error("Use 1–3 companion maps and at most 16M total texels.");
            return items;
        }

        internal static JObject Inspect(Material view,Texture2D source,string main,JToken request,string digest)
        {
            var result=new JObject();
            var seen=new HashSet<string>();
            foreach (var token in List(request,source))
            {
                string key=Key(token,seen);
                var map=Resolve(view,key,source,main);
                result[key]=new JObject { ["channels"]=Channels(key),["sRGB"]=map.isDataSRGB,["texelScale"]=source.width/map.width,
                    ["sameAsBase"]=map==source,["digest"]=map==source ? digest : Digest(map,Pixels(map)) };
            }
            return result;
        }

        internal static Action<Material,Texture2D> Prepare(Material view,Texture2D source,string main,
            JToken request,byte[] changed,Color32 tint,string before,string after,JObject report)
        {
            var operations=new List<Action<Material,Texture2D>>();
            var seen=new HashSet<string>();
            var summaries=new JObject();
            foreach (var entry in List(request,source))
            {
                if (entry is not JObject spec) throw Error("Expected a linked property edit.");
                string key=Key(spec["property"],seen);
                var map=Resolve(view,key,source,main);
                bool color=Channels(key)=="rgb";
                int channel=-1;
                double factor=1;
                if (color) UnityVisualReference.Fields(spec,"property","digest");
                else
                {
                    UnityVisualReference.Fields(spec,"property","digest","channel","factor");
                    if (spec["channel"]?.Type!=JTokenType.String || (string)spec["channel"] is not {Length:1} component ||
                        !Channels(key).Contains(component) || spec["factor"]?.Type is not (JTokenType.Float or JTokenType.Integer) ||
                        !((double)spec["factor"]>=0 && (double)spec["factor"]<=2))
                        throw Error("Select one supported scalar channel and a factor from zero to two.");
                    channel="rgba".IndexOf(component,StringComparison.Ordinal);
                    factor=(double)spec["factor"];
                }
                bool shared=color && map==source;
                var data=shared ? null : Pixels(map);
                string old=shared ? before : Digest(map,data);
                if (spec["digest"]?.Type!=JTokenType.String || (string)spec["digest"]!=old)
                    throw new InvalidOperationException("shape.character.texture: stale companion "+key);
                int width=source.width,columns=map.width,scale=width/columns;
                int count=0,partial=0;
                if (shared) count=(int)report["changedPixels"];
                else for (int i=0;i<data.Length;i++)
                {
                    if (scale==1)
                    {
                        if (changed[i]==0) continue;
                    }
                    else
                    {
                        // A low-resolution texel belongs to the edit only when its entire footprint changed.
                        int start=(i/columns*width+i%columns)*scale;
                        int covered=0;
                        for (int y=0;y<scale;y++)
                        for (int x=0;x<scale;x++) covered+=changed[start+y*width+x];
                        if (covered==0) continue;
                        if (covered!=scale*scale) { partial++; continue; }
                    }
                    var c=data[i];
                    if (color)
                    {
                        var next=Multiply(c,tint);
                        if (c.r==next.r && c.g==next.g && c.b==next.b) continue;
                        data[i]=next;
                    }
                    else
                    {
                        byte value=(byte)Math.Min(255,Math.Floor(c[channel]*factor+.5));
                        if (value==c[channel]) continue;
                        c[channel]=value;
                        data[i]=c;
                    }
                    count++;
                }
                if (count==0) throw Error("No companion texels changed: "+key);
                string digest=shared ? after : Digest(map,data);
                summaries[key]=new JObject { ["before"]=old,["after"]=digest,["changedPixels"]=count,
                    ["texelScale"]=scale,["skippedPartial"]=partial,
                    ["channel"]=color ? "rgb":(string)spec["channel"],["sameAsBase"]=shared };
                operations.Add((copy,albedo)=>
                {
                    var image=shared ? albedo : PrivateCopy(map,data,digest);
                    copy.SetTexture(key,image);
                    copy.SetOverrideTag("SceneReplayLinked"+key,digest);
                });
            }
            report["linked"]=summaries;
            return (copy,albedo)=> { foreach (var apply in operations) apply(copy,albedo); };
        }
    }
}
