using System;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityTextureRegion;

namespace SceneReplay.Unity.Editor
{
    // Project only the selected submesh: other slots retain their original material and atlas.
    internal sealed class UnityCharacterAtlas
    {
        internal readonly byte[] Coverage;
        internal readonly string Digest;
        internal readonly JObject Report;

        internal UnityCharacterAtlas(GameObject root,SkinnedMeshRenderer skin,int slot,Material view,
            Texture2D map,string key,JToken request)
        {
            string region=UnityCharacterSurfaces.RequireRegion(request);
            var mesh=skin.sharedMesh;
            if (mesh.vertexCount>300000 || mesh.GetIndexCount(slot)>300000 ||
                mesh.GetTopology(slot)!=MeshTopology.Triangles ||
                !view.GetTextureScale(key).Equals(Vector2.one) || !view.GetTextureOffset(key).Equals(Vector2.zero))
                throw Error("Region requires triangle geometry within scan limits and untransformed UV0.");
            var uv=mesh.uv;
            if (uv.Length!=mesh.vertexCount) throw Error("Missing UV0.");
            var owners=UnityCharacterSurfaces.AtlasOwners(root,skin);
            var indices=mesh.GetTriangles(slot);
            int width=map.width,height=map.height;
            Coverage=new byte[width*height];
            int faces=0;
            long budget=96000000;
            var wrapU=map.wrapModeU;
            var wrapV=map.wrapModeV;
            static (int,int) Tiles(float a,float b,float c,TextureWrapMode mode)
            {
                float low=Math.Min(a,Math.Min(b,c)),high=Math.Max(a,Math.Max(b,c));
                if (low>=0 && high<=1) return (0,0);
                if (mode!=TextureWrapMode.Repeat || !(low>=-8 && high<=8 && high-low<=1))
                    throw Error("Unsupported UV tiling or wrap mode.");
                return (Mathf.FloorToInt(low),Mathf.FloorToInt(high));
            }
            for (int i=0;i<indices.Length;i+=3)
            {
                bool selected=UnityCharacterSurfaces.Matches(owners[indices[i]],region) &&
                    UnityCharacterSurfaces.Matches(owners[indices[i+1]],region) &&
                    UnityCharacterSurfaces.Matches(owners[indices[i+2]],region);
                var a=uv[indices[i]];
                var b=uv[indices[i+1]];
                var c=uv[indices[i+2]];
                var (u0,u1)=Tiles(a.x,b.x,c.x,wrapU);
                var (v0,v1)=Tiles(a.y,b.y,c.y,wrapV);
                if (selected) faces++;
                // Shift triangles as a whole. Wrapping each vertex independently would paint across the atlas.
                for (int v=v0;v<=v1;v++)
                for (int u=u0;u<=u1;u++)
                {
                    Vector2 Point(Vector2 p)=>new((p.x-u)*width,(p.y-v)*height);
                    Raster(Point(a),Point(b),Point(c),selected);
                }
            }
            void Raster(Vector2 a,Vector2 b,Vector2 c,bool selected)
            {
                float area=(b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
                if (area<0) (b,c)=(c,b);
                if (selected && Math.Abs(area)<1e-8f) return;
                // Do not paint at atlas seams. Block texels sampled by mixed, unrelated or collapsed UVs.
                int x0=Math.Max(1,(int)Math.Min(a.x,Math.Min(b.x,c.x))-1);
                int y0=Math.Max(1,(int)Math.Min(a.y,Math.Min(b.y,c.y))-1);
                int x1=Math.Min(width-2,(int)Math.Max(a.x,Math.Max(b.x,c.x))+1);
                int y1=Math.Min(height-2,(int)Math.Max(a.y,Math.Max(b.y,c.y))+1);
                if (x1<x0 || y1<y0) return;
                if ((budget-=(long)(x1-x0+1)*(y1-y0+1))<0) throw Error("UV overlap exceeds scan budget.");
                var ab=new Edge(a,b,selected);
                var bc=new Edge(b,c,selected);
                var ca=new Edge(c,a,selected);
                byte bit=selected ? (byte)1 : (byte)2;
                for (int y=y0;y<=y1;y++)
                for (int x=x0;x<=x1;x++)
                    if (ab.Contains(x,y) && bc.Contains(x,y) && ca.Contains(x,y)) Coverage[y*width+x]|=bit;
            }
            int safe=0,blocked=0,left=width,right=-1,bottom=height,top=-1;
            for (int i=0;i<Coverage.Length;i++)
            {
                if (Coverage[i]==3) blocked++;
                if (Coverage[i]!=1) continue;
                int x=i%width,y=i/width;
                left=Math.Min(x,left); right=Math.Max(x,right);
                bottom=Math.Min(y,bottom); top=Math.Max(y,top);
                safe++;
            }
            var hash=new Hash128();
            hash.Append(region);
            hash.Append(width);
            hash.Append(height);
            hash.Append(Coverage);
            Digest=hash.ToString();
            Report=new JObject { ["region"]=region,["maskDigest"]=Digest,["triangles"]=faces,
                ["eligibleTexels"]=safe,["overlapTexels"]=blocked,
                ["rect"]=safe==0 ? null : new JArray(left,bottom,right-left+1,top-bottom+1) };
        }

        private readonly struct Edge
        {
            private readonly double dx,dy,constant;
            internal Edge(Vector2 a,Vector2 b,bool selected)
            {
                dx=b.x-a.x; dy=b.y-a.y;
                constant=dx*(.5-a.y)-dy*(.5-a.x)+(selected ? 0 : Math.Abs(dx)+Math.Abs(dy));
            }
            internal bool Contains(int x,int y)=>dx*y-dy*x+constant>=0;
        }
    }
}
