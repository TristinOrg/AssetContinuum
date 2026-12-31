using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static SceneReplay.Unity.Editor.UnityMeshEdit;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Edit UV coordinates and per-slot albedo on private copies, preserving shared source assets.</summary>
    public static class UnitySurfaceStyle
    {
        internal const string StyleTag="SceneReplayStyled";

        /// <summary>Caller-owned sRGB copy. Bottom-up UV rectangles, painted highlights.</summary>
        public static Texture2D IrisCopy(Texture2D source,Rect[] regions,Color tone,Vector2 glint,float strength)
        {
            if (!source || !source.isReadable || (long)source.width*source.height>16777216 ||
                regions==null || regions.Length is <1 or >2 || !float.IsFinite(glint.sqrMagnitude) ||
                glint.magnitude>.8f || !float.IsFinite(strength) || strength<=0 || strength>1 ||
                !float.IsFinite(tone.r+tone.g+tone.b) || tone.maxColorComponent>1 ||
                Mathf.Min(tone.r,tone.g,tone.b)<0)
                throw new ArgumentException("shape.iris: invalid texture, color or controls.");
            int w=source.width,h=source.height;
            foreach (var r in regions)
                if (!float.IsFinite(r.xMax+r.yMax) || r.xMin<0 || r.yMin<0 || r.xMax>1 || r.yMax>1 ||
                    r.width*w<8 || r.height*h<8)
                    throw new ArgumentException("shape.iris: supply normalized UV rectangles.");
            if (regions.Length==2 && regions[0].Overlaps(regions[1]))
                throw new ArgumentException("shape.iris: overlapping regions.");
            var pixels=source.GetPixels32();
            float Ramp(float a,float b,float x)=>Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,x));
            foreach (var r in regions)
            for (int y=Mathf.FloorToInt(r.yMin*h);y<Mathf.CeilToInt(r.yMax*h);y++)
            for (int x=Mathf.FloorToInt(r.xMin*w);x<Mathf.CeilToInt(r.xMax*w);x++)
            {
                var p=2*(Rect.PointToNormalized(r,new Vector2((x+.5f)/w,(y+.5f)/h))-Vector2.one*.5f);
                float d=p.magnitude;
                int index=y*w+x;
                Color old=pixels[index];
                if (d>=1 || old.a==0) continue;
                var color=tone*(.34f+.86f*Ramp(.5f,-.8f,p.y))*Ramp(1,.78f,d);
                color=Color.Lerp(tone*.16f,color,Ramp(.29f,.4f,d));
                color=Color.Lerp(color,Color.white,Ramp(.16f,.08f,(p-glint).magnitude));
                var result=Color.Lerp(old,color,strength*Ramp(1,.84f,d));
                result.a=old.a;
                pixels[index]=result;
            }
            return ColorCopy(source,pixels);
        }

        internal static Texture2D ColorCopy(Texture2D source,Color32[] pixels)
        {
            var copy=new Texture2D(source.width,source.height,TextureFormat.RGBA32,source.mipmapCount>1,!source.isDataSRGB);
            try
            {
                copy.wrapModeU=source.wrapModeU;
                copy.wrapModeV=source.wrapModeV;
                copy.filterMode=source.filterMode;
                copy.anisoLevel=source.anisoLevel;
                copy.mipMapBias=source.mipMapBias;
                copy.SetPixels32(pixels);
                copy.Apply();
                return copy;
            }
            catch { UnityEngine.Object.DestroyImmediate(copy); throw; }
        }

        private static int Index(JToken token,int max)
        {
            if (token?.Type!=JTokenType.Integer || (double)token<0 || (double)token>max)
                throw new ArgumentException("shape.style.index: expected an existing slot or channel.");
            return (int)token;
        }

        private static Vector2 Pair(JToken token,Vector2 fallback)
        {
            if (token==null) return fallback;
            if (token is not JArray a || a.Count!=2)
                throw new ArgumentException("shape.style.vector: expected two coordinates.");
            return new Vector2(Number(a[0],-1e4f,1e4f),Number(a[1],-1e4f,1e4f));
        }

        private static Vector2 Scale(JToken token)
        {
            var s=Pair(token,Vector2.one);
            if (Mathf.Abs(s.x)<1e-5f || Mathf.Abs(s.y)<1e-5f)
                throw new ArgumentException("shape.style.scale: UV axes cannot collapse.");
            return s;
        }

        private static Action<Mesh> PrepareUV(Target target,JObject uv,int? slot,JObject report)
        {
            Fields(uv,"channel","scale","offset","rotation","pivot");
            int channel=uv["channel"]==null?0:Index(uv["channel"],7);
            var mesh=target.Mesh;
            var attribute=(VertexAttribute)((int)VertexAttribute.TexCoord0+channel);
            if (!mesh.HasVertexAttribute(attribute) || mesh.GetVertexAttributeDimension(attribute)<2)
                throw new ArgumentException("shape.style.channel: need an existing 2D, 3D or 4D UV set.");
            var renderer=target.Filter.GetComponent<MeshRenderer>();
            if (channel==1 && renderer!=null && renderer.lightmapIndex>=0 && renderer.lightmapIndex<65534)
                throw new ArgumentException("shape.style.lightmap: baked lightmap UVs must remain unchanged.");
            var scale=Scale(uv["scale"]);
            var offset=Pair(uv["offset"],Vector2.zero);
            var pivot=Pair(uv["pivot"],Vector2.one*0.5f);
            float radians=uv["rotation"]==null?0:Number(uv["rotation"],-360,360)*Mathf.Deg2Rad;
            float c=Mathf.Cos(radians),s=Mathf.Sin(radians);
            var points=new List<Vector4>();
            mesh.GetUVs(channel,points);
            var affected=new HashSet<int>();
            if (slot.HasValue)
            {
                affected.UnionWith(mesh.GetTriangles(slot.Value));
                for (int k=0;k<mesh.subMeshCount;k++)
                    if (slot.Value!=k && affected.Overlaps(mesh.GetTriangles(k)))
                        throw new ArgumentException("shape.style.seam: another slot shares draw vertices. Omit slot or split the seam.");
            }
            int changed=0;
            for (int i=0;i<points.Count;i++)
            {
                if (slot.HasValue && !affected.Contains(i)) continue;
                var p=points[i];
                var v=Vector2.Scale(new Vector2(p.x,p.y)-pivot,scale);
                var q=new Vector2(v.x*c-v.y*s,v.x*s+v.y*c)+pivot+offset;
                if (!float.IsFinite(q.sqrMagnitude)) throw new ArgumentException("shape.style.uv: invalid coordinates.");
                if (p.x!=q.x || p.y!=q.y) changed++;
                points[i]=new Vector4(q.x,q.y,p.z,p.w);
            }
            if (changed==0) throw new ArgumentException("shape.style.empty: UV operation has no effect.");
            report["channel"]=channel;
            report["changedUVs"]=changed;
            int dimension=mesh.GetVertexAttributeDimension(attribute);
            return copy=>
            {
                if (dimension==2) copy.SetUVs(channel,points.Select(v=>(Vector2)v).ToList());
                else if (dimension==3) copy.SetUVs(channel,points.Select(v=>(Vector3)v).ToList());
                else copy.SetUVs(channel,points);
                if (channel==0 && copy.tangents.Length>0 && copy.normals.Length>0) copy.RecalculateTangents();
            };
        }

        private static string Property(Material material,params string[] names)=>
            names.FirstOrDefault(k=>material.HasProperty(k)) ??
                throw new ArgumentException("shape.style.shader: shader lacks a supported albedo property.");

        // Legacy shaders can change an asset's in-memory CRC on the first property read.
        internal readonly struct MaterialRead : IDisposable
        {
            internal readonly Material View;
            private readonly bool owned;
            internal MaterialRead(Material material)
            {
                owned=EditorUtility.IsPersistent(material);
                View=owned ? new Material(material) : material;
            }

            public void Dispose()
            {
                if (owned) UnityEngine.Object.DestroyImmediate(View);
            }
        }

        internal static string Albedo(Material material)
        {
            if (!material || !material.shader) return null;
            using var read=new MaterialRead(material);
            var view=read.View;
            string property=view.HasColor("_BaseColor") ? "_BaseColor" :
                view.HasColor("_Color") ? "_Color" : null;
            return property==null ? null : "#"+ColorUtility.ToHtmlStringRGB(view.GetColor(property));
        }

        internal static Action PrepareStyle(Renderer renderer,JObject request,int slot,JObject report,bool keepName=false,GameObject root=null)
        {
            if (renderer==null || renderer.HasPropertyBlock())
                throw new ArgumentException("shape.style.renderer: select a renderer without overriding property blocks.");
            var materials=renderer.sharedMaterials;
            if (slot>=materials.Length || materials[slot]==null)
                throw new ArgumentException("shape.style.slot: material missing.");
            var source=materials[slot];
            using var read=new MaterialRead(source);
            var view=read.View;
            string tint=null,map=null;
            Color color=default;
            bool changed=false;
            if (request["color"]!=null)
            {
                tint=Property(view,"_BaseColor","_Color");
                if (!view.HasColor(tint))
                    throw new ArgumentException("shape.style.shader: expected a color property.");
                if (request["color"].Type!=JTokenType.String || (string)request["color"] is not {Length:7} text ||
                    text[0]!='#' || !ColorUtility.TryParseHtmlString(text,out color))
                    throw new ArgumentException("shape.style.color: use #RRGGBB.");
                var prior=view.GetColor(tint);
                color.a=prior.a;
                changed=color!=prior;
                report["previousColor"]="#"+ColorUtility.ToHtmlStringRGB(prior);
                report["color"]="#"+ColorUtility.ToHtmlStringRGB(color);
            }
            bool shade=request["shadeColor"]!=null;
            Color shadow=default;
            if (shade)
            {
                if (!view.HasColor("_ShadeColor"))
                    throw new ArgumentException("shape.style.shader: no _ShadeColor property.");
                if (request["shadeColor"].Type!=JTokenType.String ||
                    (string)request["shadeColor"] is not {Length:7} hex || hex[0]!='#' ||
                    !ColorUtility.TryParseHtmlString(hex,out shadow))
                    throw new ArgumentException("shape.style.shadeColor: use #RRGGBB.");
                var prior=view.GetColor("_ShadeColor");
                shadow.a=prior.a;
                changed|=shadow!=prior;
                report["previousShadeColor"]="#"+ColorUtility.ToHtmlStringRGB(prior);
                report["shadeColor"]=hex;
            }
            float? Control(string key,string property,float minimum)
            {
                var token=request[key];
                if (token==null) return null;
                if (token.Type is not (JTokenType.Integer or JTokenType.Float) ||
                    !double.IsFinite((double)token) || (double)token<minimum || (double)token>1)
                    throw new ArgumentException("shape.style.range: invalid "+key);
                bool rim=property=="_RimColor";
                if (rim ? !view.HasColor(property) : !view.HasFloat(property))
                    throw new ArgumentException("shape.style.shader: missing "+property);
                float value=(float)token;
                changed|=rim ? value!=1 && view.GetColor(property).maxColorComponent>0 :
                    view.GetFloat(property)!=value;
                report[key]=value;
                return value;
            }
            var rimStrength=Control("rimStrength","_RimColor",0);
            var shift=Control("shadingShift","_ShadingShiftFactor",-1);
            var toon=Control("toonStrength","_ShadingToonyFactor",0);
            Texture texture=null;
            Vector2 tiling=default,offset=default;
            if (request["texture"]!=null)
            {
                var options=request["texture"] as JObject;
                Fields(options,"fromSlot","tiling","offset");
                map=Property(view,"_BaseMap","_BaseColorMap","_MainTex");
                texture=view.GetTexture(map);
                if (options["fromSlot"]!=null)
                {
                    int k=Index(options["fromSlot"],materials.Length-1);
                    var donor=materials[k];
                    if (donor==null) throw new ArgumentException("shape.style.texture: missing donor material.");
                    using var donorRead=new MaterialRead(donor);
                    texture=donorRead.View.GetTexture(Property(donorRead.View,"_BaseMap","_BaseColorMap","_MainTex"));
                }
                if (texture is not Texture2D) throw new ArgumentException("shape.style.texture: select an existing 2D texture.");
                tiling=options["tiling"]==null ? view.GetTextureScale(map) : Scale(options["tiling"]);
                offset=Pair(options["offset"],view.GetTextureOffset(map));
                changed |= texture!=view.GetTexture(map) || tiling!=view.GetTextureScale(map) || offset!=view.GetTextureOffset(map);
                report["texture"]=texture.name;
                report["tiling"]=new JArray(tiling.x,tiling.y);
                report["offset"]=new JArray(offset.x,offset.y);
            }
            Action<Material> patch=null;
            if (request["patch"]!=null && keepName)
            {
                patch=UnityTextureRegion.Prepare(view,request["patch"],report,root,(SkinnedMeshRenderer)renderer,slot);
                changed=true;
            }
            if (!changed) throw new ArgumentException("shape.style.empty: material operation has no effect.");
            report["materialSlot"]=slot;
            return ()=>
            {
                // Another edit in this transaction may already have replaced a different slot.
                var current=renderer.sharedMaterials;
                if (current.Length!=materials.Length || current[slot]!=source)
                    throw new InvalidOperationException("shape.style.changed: material assignment changed.");
                var copy=new Material(source) { name=keepName ? source.name : source.name+" Styled",hideFlags=HideFlags.None };
                Undo.RegisterCreatedObjectUndo(copy,"Create styled material");
                copy.SetOverrideTag(StyleTag,"1");
                patch?.Invoke(copy);
                if (rimStrength.HasValue)
                {
                    var rim=copy.GetColor("_RimColor");
                    var reduced=rim*rimStrength.Value;
                    reduced.a=rim.a;
                    copy.SetColor("_RimColor",reduced);
                }
                if (shift.HasValue) copy.SetFloat("_ShadingShiftFactor",shift.Value);
                if (toon.HasValue) copy.SetFloat("_ShadingToonyFactor",toon.Value);
                if (shade) copy.SetColor("_ShadeColor",shadow);
                if (tint!=null) copy.SetColor(tint,color);
                if (map!=null)
                {
                    copy.SetTexture(map,texture);
                    copy.SetTextureScale(map,tiling);
                    copy.SetTextureOffset(map,offset);
                }
                current[slot]=copy;
                Undo.RegisterCompleteObjectUndo(renderer,"Assign styled material");
                renderer.sharedMaterials=current;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                if (renderer.sharedMaterials[slot]!=copy || shade && copy.GetColor("_ShadeColor")!=shadow || tint!=null && copy.GetColor(tint)!=color)
                    throw new InvalidOperationException("shape.style.changed: material verification failed.");
            };
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityEditPreview.Clear();
            Fields(request,"focus","slot","color","uv","texture");
            var target=new Target(root,request["focus"]);
            var report=new JObject();
            int? slot=request["slot"]==null ? null : Index(request["slot"],target.Mesh.subMeshCount-1);
            var uv=request["uv"]==null ? null : PrepareUV(target,request["uv"] as JObject,slot,report);
            var style=request["color"]==null && request["texture"]==null ? null :
                PrepareStyle(target.Filter.GetComponent<MeshRenderer>(),request,slot??0,report);
            if (uv==null && style==null) throw new ArgumentException("shape.style.empty: choose uv, color or texture.");
            return target.Stage(report,uv,style);
        }
    }
}
