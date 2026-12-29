using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Compare two snapshots without touching import settings, posing the rig or creating asset instances.
    /// Root placement is intentionally ignored. The comparison does not establish playback or visual equivalence.</summary>
    public sealed class UnityCharacterFidelity
    {
        private const int DetailLimit=64;
        private const float Epsilon=1e-5f;
        private readonly JArray changes=new(),unverified=new();
        private readonly JObject categoryCounts=new();
        private int changeCount,unverifiedCount,rendererCount;
        private long frameBudget=16000000;
        private readonly Dictionary<Texture,string> images=new();
        private readonly Hierarchy left,right;
        private string path;

        // Use explicit, escaped root-relative paths. A duplicate invalidates the entire branch.
        private sealed class Hierarchy
        {
            internal readonly Dictionary<string,Transform> Nodes=new(StringComparer.Ordinal);
            internal readonly Dictionary<Transform,string> Paths=new();

            internal Hierarchy(GameObject root)
            {
                if (!root) throw new ArgumentException("Select two character roots.");
                var pending=new Stack<(Transform node,string key)>();
                pending.Push((root.transform,"."));
                while (pending.Count>0)
                {
                    var (node,key)=pending.Pop();
                    if (Nodes.Count+pending.Count+node.childCount>8192 || key.Length>4096)
                        throw new ArgumentException("shape.fidelity.limit: select a single character.");
                    Nodes.Add(key,node);
                    Paths.Add(node,key);
                    foreach (var group in node.Cast<Transform>().GroupBy(t=>t.name,StringComparer.Ordinal))
                    {
                        string segment=group.Key switch {
                            ""=>"%00","."=>"%2E",_=>group.Key.Replace("%","%25").Replace("/","%2F")
                        };
                        string child=key=="." ? segment : key+"/"+segment;
                        if (group.Count()==1) pending.Push((group.First(),child));
                        else Nodes.Add(child,null);
                    }
                }
            }
        }

        private UnityCharacterFidelity(GameObject baseline,GameObject candidate)
        {
            left=new Hierarchy(baseline);
            right=new Hierarchy(candidate);
        }

        public static JObject Compare(GameObject baseline,GameObject candidate) =>
            new UnityCharacterFidelity(baseline,candidate).Run();

        private static IEnumerable<string> Keys<T>(Dictionary<string,T> a,Dictionary<string,T> b) =>
            a.Keys.Union(b.Keys,StringComparer.Ordinal).OrderBy(k=>k,StringComparer.Ordinal);

        private JObject Run()
        {
            foreach (string key in Keys(left.Nodes,right.Nodes))
            {
                path=key;
                bool first=left.Nodes.TryGetValue(key,out var a);
                bool second=right.Nodes.TryGetValue(key,out var b);
                if ((first && !a) || (second && !b))
                {
                    Unknown("hierarchy","path","ambiguous sibling names");
                    continue;
                }
                if (!first || !second)
                {
                    Check("hierarchy","present",first,second);
                    if ((a ? a : b).GetComponent<Renderer>())
                        Unknown("renderer","binding","unmatched renderer path");
                    continue;
                }
                Check("hierarchy","activeSelf",a.gameObject.activeSelf,b.gameObject.activeSelf);
                Check("rig","localScale",a.localScale,b.localScale);
                if (key!=".")
                {
                    Check("rig","localPosition",a.localPosition,b.localPosition);
                    var x=a.localRotation;
                    var y=b.localRotation;
                    Check("rig","localRotation",new Vector4(x.x,x.y,x.z,x.w),
                        new Vector4(y.x,y.y,y.z,y.w)*(Quaternion.Dot(x,y)<0 ? -1 : 1));
                }
                Avatar(a.GetComponent<Animator>(),b.GetComponent<Animator>());
                RendererPair(a.GetComponent<SkinnedMeshRenderer>(),b.GetComponent<SkinnedMeshRenderer>(),"SkinnedMeshRenderer");
                RendererPair(a.GetComponent<MeshRenderer>(),b.GetComponent<MeshRenderer>(),"MeshRenderer");
            }
            path=".";
            if (rendererCount==0) Unknown("renderer","binding","no paired mesh renderers");
            return new JObject {
                ["schema"]="scenereplay.character-fidelity/v1",
                ["status"]=changeCount>0 ? "changed" : unverifiedCount>0 ? "inconclusive" : "unchanged",
                ["comparedRenderers"]=rendererCount,["absoluteTolerance"]=Epsilon,
                ["changeCount"]=changeCount,["unverifiedCount"]=unverifiedCount,["categoryCounts"]=categoryCounts,
                ["changes"]=changes,["unverified"]=unverified,
                ["truncated"]=changes.Count<changeCount || unverified.Count<unverifiedCount
            };
        }

        private void Unknown(string category,string field,string reason)
        {
            if (++unverifiedCount<=DetailLimit)
                unverified.Add(new JObject { ["category"]=category,["path"]=path,["field"]=field,["reason"]=reason });
        }

        private static JToken Value(object value) => value switch {
            Vector2 v=>new JArray(v.x,v.y),Vector3 v=>new JArray(v.x,v.y,v.z),Vector4 v=>new JArray(v.x,v.y,v.z,v.w),
            null=>JValue.CreateNull(),_=>new JValue(value)
        };

        private void Changed(string category,string field,object a,object b,int count=0)
        {
            categoryCounts[category]=((int?)categoryCounts[category]??0)+1;
            if (++changeCount>DetailLimit) return;
            var item=new JObject { ["category"]=category,["path"]=path,["field"]=field,["before"]=Value(a),["after"]=Value(b) };
            if (count>0) item["changedVertices"]=count;
            changes.Add(item);
        }

        private static float Max(Vector4 v)=>Math.Max(Math.Max(Math.Abs(v.x),Math.Abs(v.y)),Math.Max(Math.Abs(v.z),Math.Abs(v.w)));

        private void Check(string category,string field,object a,object b)
        {
            float delta=(a,b) switch {
                (float x,float y)=>Mathf.Abs(x-y),
                (Vector2 x,Vector2 y)=>Max(x-y),
                (Vector3 x,Vector3 y)=>Max(x-y),
                (Vector4 x,Vector4 y)=>Max(x-y),
                _=>Equals(a,b) ? 0 : 1
            };
            if (!float.IsFinite(delta)) Unknown(category,field,"non-finite value");
            else if (delta>Epsilon) Changed(category,field,a,b);
        }

        private void Binding(string category,string field,Transform a,Transform b)
        {
            string x=null,y=null;
            if ((a && !left.Paths.TryGetValue(a,out x)) || (b && !right.Paths.TryGetValue(b,out y)))
                Unknown(category,field,"binding outside root or ambiguous");
            else Check(category,field,x,y);
        }

        private void Avatar(Animator a,Animator b)
        {
            if (!a || !b) { Check("rig","animator",a!=null,b!=null); return; }
            bool x=a.avatar && a.avatar.isValid && a.avatar.isHuman;
            bool y=b.avatar && b.avatar.isValid && b.avatar.isHuman;
            Check("rig","humanoid",x,y);
            if (!x || !y) return;
            try
            {
                for (int i=0;i<(int)HumanBodyBones.LastBone;i++)
                {
                    var role=(HumanBodyBones)i;
                    Binding("rig",role.ToString(),a.GetBoneTransform(role),b.GetBoneTransform(role));
                }
            }
            catch (InvalidOperationException) { Unknown("rig","humanoid","avatar bindings unavailable"); }
        }

        private static Mesh Source(Renderer r)=>r is SkinnedMeshRenderer skin ? skin.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;

        private void RendererPair(Renderer a,Renderer b,string type)
        {
            if (!a || !b) { Check("renderer",type,a!=null,b!=null); return; }
            rendererCount++;
            Check("renderer","enabled",a.enabled,b.enabled);
            Check("renderer","forceRenderingOff",a.forceRenderingOff,b.forceRenderingOff);
            Check("renderer","shadows",a.shadowCastingMode.ToString(),b.shadowCastingMode.ToString());
            if (a.HasPropertyBlock() || b.HasPropertyBlock())
                Unknown("material","overrides","renderer property blocks are not compared");
            if (a is MeshRenderer sa && b is MeshRenderer sb && (sa.additionalVertexStreams || sb.additionalVertexStreams))
                Unknown("geometry","additionalVertexStreams","renderer overrides are not compared");
            var first=a.sharedMaterials;
            var second=b.sharedMaterials;
            Check("material","slots",first.Length,second.Length);
            for (int i=0;i<Math.Min(first.Length,second.Length);i++)
                Materials(first[i],second[i],"slot["+i+"].");
            var x=Source(a);
            var y=Source(b);
            if (!x || !y)
            {
                Check("geometry","mesh",x!=null,y!=null);
                Unknown("geometry","mesh","missing mesh");
                return;
            }
            try
            {
                // EditMode can read non-readable FBX meshes, but PlayMode cannot assume CPU data still exists.
                if (Application.isPlaying && (!x.isReadable || !y.isReadable))
                {
                    Unknown("geometry","mesh","non-readable mesh in PlayMode, compare after stopping playback");
                    return;
                }
                bool compatible=Geometry(x,y);
                if (a is SkinnedMeshRenderer u && b is SkinnedMeshRenderer v)
                {
                    Binding("skin","rootBone",u.rootBone,v.rootBone);
                    Check("skin","quality",u.quality.ToString(),v.quality.ToString());
                    Skin(u,v,compatible);
                    Shapes(u,v,compatible);
                }
            }
            catch (Exception ex) when (ex is UnityException || ex is InvalidOperationException)
            {
                Unknown("geometry","mesh","mesh or skin data unavailable");
            }
        }

        private void Materials(Material a,Material b,string prefix)
        {
            if (!a || !b || !a.shader || !b.shader)
            {
                Check("material",prefix+"present",a!=null,b!=null);
                Unknown("material",prefix+"shader","missing material or shader");
                return;
            }
            Check("material",prefix+"shader",a.shader.name,b.shader.name);
            // Some legacy shaders migrate stored texture properties on first access.
            Material x=null,y=null;
            try
            {
                x=new Material(a);
                y=new Material(b);
                Check("material",prefix+"queue",x.renderQueue,y.renderQueue);
                Check("material",prefix+"keywords",string.Join(" ",x.shaderKeywords.OrderBy(k=>k,StringComparer.Ordinal)),
                    string.Join(" ",y.shaderKeywords.OrderBy(k=>k,StringComparer.Ordinal)));
                if (x.shader.name!=y.shader.name)
                    Unknown("material",prefix+"properties","different shader contracts, only common properties compared");
                var shader=x.shader;
                for (int i=0;i<shader.GetPropertyCount();i++)
                {
                    string key=shader.GetPropertyName(i),field=prefix+key;
                    int j=y.shader.FindPropertyIndex(key);
                    var kind=shader.GetPropertyType(i);
                    if (j<0 || kind!=y.shader.GetPropertyType(j))
                    {
                        Changed("material",field+".type",kind.ToString(),j<0 ? null : y.shader.GetPropertyType(j).ToString());
                        continue;
                    }
                    switch (kind)
                    {
                        case ShaderPropertyType.Texture:
                            Check("material",field+".offset",x.GetTextureOffset(key),y.GetTextureOffset(key));
                            Check("material",field+".scale",x.GetTextureScale(key),y.GetTextureScale(key));
                            Textures(x.GetTexture(key),y.GetTexture(key),field);
                            break;
                        case ShaderPropertyType.Color: Check("material",field,(Vector4)x.GetColor(key),(Vector4)y.GetColor(key)); break;
                        case ShaderPropertyType.Vector: Check("material",field,x.GetVector(key),y.GetVector(key)); break;
                        case ShaderPropertyType.Int: Check("material",field,x.GetInteger(key),y.GetInteger(key)); break;
                        default: Check("material",field,x.GetFloat(key),y.GetFloat(key)); break;
                    }
                }
                for (int i=0;i<y.shader.GetPropertyCount();i++)
                {
                    string key=y.shader.GetPropertyName(i);
                    if (shader.FindPropertyIndex(key)<0)
                        Changed("material",prefix+key+".type",null,y.shader.GetPropertyType(i).ToString());
                }
            }
            finally
            {
                if (x) UnityEngine.Object.DestroyImmediate(x);
                if (y) UnityEngine.Object.DestroyImmediate(y);
            }
        }

        private string Content(Texture2D t)
        {
            if (!images.TryGetValue(t,out var hash))
            {
                Hash128 data=default;
                data.Append(t.GetRawTextureData<byte>());
                images.Add(t,hash=data.ToString());
            }
            return hash;
        }

        private void Textures(Texture a,Texture b,string key)
        {
            if (!a || !b) { Check("texture",key+".present",a!=null,b!=null); return; }
            Check("texture",key+".size",new Vector3(a.width,a.height,a.mipmapCount),new Vector3(b.width,b.height,b.mipmapCount));
            Check("texture",key+".format",a.graphicsFormat.ToString(),b.graphicsFormat.ToString());
            Check("texture",key+".filter",a.filterMode.ToString(),b.filterMode.ToString());
            Check("texture",key+".wrap",a.wrapModeU+"/"+a.wrapModeV,b.wrapModeU+"/"+b.wrapModeV);
            if (a is Texture2D x && b is Texture2D y && x.isReadable && y.isReadable)
                Check("texture",key+".content",Content(x),Content(y));
            else if (a.imageContentsHash.isValid && b.imageContentsHash.isValid)
                Check("texture",key+".content",a.imageContentsHash.ToString(),b.imageContentsHash.ToString());
            else Unknown("texture",key+".content","no comparable pixels or imported texture hashes");
        }

        // Equal vertex counts alone do not establish correspondence. A different face order also
        // invalidates this conservative test. Never infer a mapping from nearest vertices.
        private bool Geometry(Mesh a,Mesh b)
        {
            Check("geometry","vertices",a.vertexCount,b.vertexCount);
            Check("geometry","submeshes",a.subMeshCount,b.subMeshCount);
            if (a.vertexCount==0 || b.vertexCount==0 || a.vertexCount>1000000 || b.vertexCount>1000000)
            {
                Unknown("geometry","correspondence","empty mesh or more than one million vertices");
                return false;
            }
            bool same=a.vertexCount==b.vertexCount && a.subMeshCount==b.subMeshCount;
            for (int i=0;i<Math.Min(a.subMeshCount,b.subMeshCount);i++)
            {
                var x=a.GetTopology(i);
                var y=b.GetTopology(i);
                string field="submesh["+i+"].";
                Check("geometry",field+"topology",x.ToString(),y.ToString());
                same &= x==y;
                int n=(int)a.GetIndexCount(i),m=(int)b.GetIndexCount(i);
                if (n!=m) { Changed("geometry",field+"indices",n,m); same=false; continue; }
                if (n>6000000) { Unknown("geometry",field+"indices","index budget exceeded"); same=false; continue; }
                var u=a.GetIndices(i);
                var v=b.GetIndices(i);
                if (u.Length!=n || v.Length!=m)
                {
                    Unknown("geometry",field+"indices","index data unavailable");
                    same=false;
                    continue;
                }
                for (int j=0;j<n;j++)
                {
                    if (u[j]==v[j]) continue;
                    Changed("geometry",field+"indices["+j+"]",u[j],v[j]);
                    same=false;
                    break;
                }
            }
            if (!same)
            {
                Unknown("geometry","correspondence","topology or index order differs, vertex streams not paired");
                return false;
            }
            var positions=a.vertices;
            var other=b.vertices;
            if (positions.Length!=a.vertexCount || other.Length!=b.vertexCount)
            {
                Unknown("geometry","positions","vertex data unavailable");
                return false;
            }
            Stream("geometry","positions",positions,other,v=>v);
            Stream("geometry","normals",a.normals,b.normals,v=>v);
            Stream("geometry","tangents",a.tangents,b.tangents,v=>v);
            Stream("geometry","colors",a.colors,b.colors,v=>v);
            var first=new List<Vector4>();
            var second=new List<Vector4>();
            for (int i=0;i<8;i++)
            {
                var attribute=VertexAttribute.TexCoord0+i;
                int x=a.HasVertexAttribute(attribute) ? a.GetVertexAttributeDimension(attribute) : 0;
                int y=b.HasVertexAttribute(attribute) ? b.GetVertexAttributeDimension(attribute) : 0;
                Check("geometry","uv"+i+".dimension",x,y);
                if (x==0 || y==0) continue;
                a.GetUVs(i,first);
                b.GetUVs(i,second);
                Stream("geometry","uv"+i,first,second,v=>v);
            }
            return true;
        }

        private void Stream<T>(string category,string field,IList<T> a,IList<T> b,Func<T,Vector4> vector)
        {
            if (a.Count!=b.Count) { Changed(category,field+".count",a.Count,b.Count); return; }
            int changed=0,worst=0;
            float largest=Epsilon;
            for (int i=0;i<a.Count;i++)
            {
                float delta=Max(vector(a[i])-vector(b[i]));
                if (!float.IsFinite(delta)) { Unknown(category,field,"non-finite value"); return; }
                if (delta<=Epsilon) continue;
                changed++;
                if (delta>largest) { largest=delta; worst=i; }
            }
            if (changed>0) Changed(category,field+"["+worst+"]",vector(a[worst]),vector(b[worst]),changed);
        }

        private static Dictionary<string,int> Palette(Transform[] bones,Hierarchy hierarchy)
        {
            var result=new Dictionary<string,int>(StringComparer.Ordinal);
            for (int i=0;i<bones.Length;i++)
                if (!bones[i] || !hierarchy.Paths.TryGetValue(bones[i],out string key) || !result.TryAdd(key,i))
                    return null;
            return result;
        }

        private void Skin(SkinnedMeshRenderer a,SkinnedMeshRenderer b,bool compatible)
        {
            var x=a.sharedMesh;
            var y=b.sharedMesh;
            var first=a.bones;
            var second=b.bones;
            Check("skin","bones",first.Length,second.Length);
            var poses=x.bindposes;
            var other=y.bindposes;
            Check("skin","bindPoses",poses.Length,other.Length);
            var u=Palette(first,left);
            var v=Palette(second,right);
            if (u==null || v==null || first.Length!=poses.Length || second.Length!=other.Length)
            {
                Unknown("skin","bindings","missing, external, ambiguous or repeated bones, or unmatched bind poses");
                return;
            }
            foreach (string key in Keys(u,v))
            {
                bool one=u.TryGetValue(key,out int i);
                bool two=v.TryGetValue(key,out int j);
                if (!one || !two) { Check("skin","binding."+key,one,two); continue; }
                for (int row=0;row<4;row++)
                    Check("skin","bindPose."+key+"["+row+"]",poses[i].GetRow(row),other[j].GetRow(row));
            }
            if (first.Length==0 && second.Length==0)
            {
                if (x.HasVertexAttribute(VertexAttribute.BlendWeight) || y.HasVertexAttribute(VertexAttribute.BlendWeight))
                    Unknown("skin","weights","influences without a palette");
                return; // Morph-only renderer.
            }
            if (!compatible) { Unknown("skin","weights","vertex correspondence unavailable"); return; }
            var weights=x.GetAllBoneWeights();
            var otherWeights=y.GetAllBoneWeights();
            var counts=x.GetBonesPerVertex();
            var otherCounts=y.GetBonesPerVertex();
            int cursor=0,next=0;
            var before=new Dictionary<string,float>(StringComparer.Ordinal);
            var after=new Dictionary<string,float>(StringComparer.Ordinal);
            var p=first.Select(t=>left.Paths[t]).ToArray();
            var q=second.Select(t=>right.Paths[t]).ToArray();
            int changed=0;
            string field=null;
            float old=0,current=0;
            for (int i=0;i<x.vertexCount;i++)
            {
                if (i>=counts.Length || i>=otherCounts.Length || !ReadWeights(before,p,weights,ref cursor,counts[i]) ||
                    !ReadWeights(after,q,otherWeights,ref next,otherCounts[i]))
                {
                    Unknown("skin","weights","invalid influence data at vertex "+i);
                    return;
                }
                string witness=null;
                foreach (var item in before)
                    if ((!after.TryGetValue(item.Key,out var w) || Mathf.Abs(item.Value-w)>Epsilon) &&
                        (witness==null || string.CompareOrdinal(item.Key,witness)<0)) witness=item.Key;
                foreach (string key in after.Keys)
                    if (!before.ContainsKey(key) && (witness==null || string.CompareOrdinal(key,witness)<0)) witness=key;
                if (witness==null) continue;
                changed++;
                if (changed>1) continue;
                before.TryGetValue(witness,out old);
                after.TryGetValue(witness,out current);
                field="weights["+i+"]."+witness;
            }
            if (cursor!=weights.Length || next!=otherWeights.Length) Unknown("skin","weights","unpaired influences");
            if (changed>0) Changed("skin",field,old,current,changed);
        }

        private static bool ReadWeights(Dictionary<string,float> row,string[] palette,
            global::Unity.Collections.NativeArray<BoneWeight1> weights,ref int cursor,int length)
        {
            row.Clear();
            if (cursor+length>weights.Length) return false;
            double sum=0;
            for (int i=0;i<length;i++)
            {
                var w=weights[cursor++];
                if (w.boneIndex<0 || w.boneIndex>=palette.Length || !float.IsFinite(w.weight) || w.weight<=0 ||
                    !row.TryAdd(palette[w.boneIndex],w.weight)) return false;
                sum+=w.weight;
            }
            return Math.Abs(1-sum)<=Math.Max(0.0001,length/65535.0);
        }

        private static Dictionary<string,int> Channels(Mesh mesh)
        {
            var channels=new Dictionary<string,int>(StringComparer.Ordinal);
            for (int i=0;i<mesh.blendShapeCount;i++)
                if (!channels.TryAdd(mesh.GetBlendShapeName(i),i)) return null;
            return channels;
        }

        private void Shapes(SkinnedMeshRenderer a,SkinnedMeshRenderer b,bool compatible)
        {
            var x=a.sharedMesh;
            var y=b.sharedMesh;
            if (x.blendShapeCount==0 && y.blendShapeCount==0) return;
            var u=Channels(x);
            var v=Channels(y);
            if (u==null || v==null) { Unknown("blendShape","channels","ambiguous shape names"); return; }
            if (!compatible) Unknown("blendShape","deltas","vertex correspondence unavailable");
            int n=compatible ? x.vertexCount : 0;
            var p=new Vector3[n]; var q=new Vector3[n];
            var r=new Vector3[n]; var s=new Vector3[n];
            var t=new Vector3[n]; var w=new Vector3[n];
            foreach (string key in Keys(u,v))
            {
                bool first=u.TryGetValue(key,out int i);
                bool second=v.TryGetValue(key,out int j);
                if (!first || !second) { Check("blendShape",key+".present",first,second); continue; }
                Check("blendShape",key+".weight",a.GetBlendShapeWeight(i),b.GetBlendShapeWeight(j));
                int one=x.GetBlendShapeFrameCount(i),two=y.GetBlendShapeFrameCount(j);
                Check("blendShape",key+".frames",one,two);
                for (int k=0;k<Math.Min(one,two);k++)
                {
                    string field=key+".frame["+k+"].";
                    Check("blendShape",field+"weight",x.GetBlendShapeFrameWeight(i,k),y.GetBlendShapeFrameWeight(j,k));
                    if (!compatible) continue;
                    if ((frameBudget-=n)<0)
                    {
                        Unknown("blendShape","deltas","frame budget exceeded");
                        compatible=false;
                        continue;
                    }
                    x.GetBlendShapeFrameVertices(i,k,p,r,t);
                    y.GetBlendShapeFrameVertices(j,k,q,s,w);
                    Stream("blendShape",field+"positions",p,q,d=>d);
                    Stream("blendShape",field+"normals",r,s,d=>d);
                    Stream("blendShape",field+"tangents",t,w,d=>d);
                }
            }
        }
    }
}
