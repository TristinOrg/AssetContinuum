using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Bone=UnityEngine.HumanBodyBones;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Discover independently addressable character surfaces. Semantic candidates are
    /// hypotheses, never a write authorization or a measurement of pixel visibility.</summary>
    public sealed class UnityCharacterSurfaces
    {
        private readonly Transform root;
        private readonly Dictionary<Bone,Transform> joints;
        private readonly Dictionary<Transform,Bone> roles;
        private readonly JObject sources;
        private readonly JArray surfaces=new(),issues=new();
        private readonly HashSet<Renderer> lod=new();
        private readonly Dictionary<Material,JObject> materials=new();
        private int remainingVertices=2000000;
        private long remainingIndices=6000000,remainingMorphSamples=10000000;

        private UnityCharacterSurfaces(GameObject value)
        {
            if (!value) throw new ArgumentNullException(nameof(value));
            root=value.transform;
            joints=UnityCharacterRig.Resolve(value);
            roles=joints.ToDictionary(p=>p.Value,p=>p.Key);
            var rig=UnityCharacterRig.Analyze(value);
            sources=(JObject)rig["bones"];
            if (((JObject)rig["ambiguous"]).Count>0) issues.Add("ambiguousBoneRoles");
            if (rig["risks"].HasValues) issues.Add("rigRisks");
            foreach (var group in root.GetComponentsInChildren<LODGroup>(true).Concat(root.GetComponentsInParent<LODGroup>(true)))
                if (group.enabled && group.lodCount>1)
                    foreach (var level in group.GetLODs())
                    foreach (var renderer in level.renderers) if (renderer) lod.Add(renderer);
        }

        public static JObject Inspect(GameObject root)=>new UnityCharacterSurfaces(root).Run();

        private static ArgumentException Limit()=>new("shape.character.surfaces: narrow the selection to one character.");

        // Only unambiguous, direct dominant bone assignments qualify. Helpers and boundary faces stay protected.
        internal static bool Matches(Bone role,string region)=>role!=Bone.LastBone && (region switch {
            "feet"=>role is Bone.LeftFoot or Bone.RightFoot or Bone.LeftToes or Bone.RightToes,
            "hands"=>role is Bone.LeftHand or Bone.RightHand ||
                role>=Bone.LeftThumbProximal && role<=Bone.RightLittleDistal,
            _=>Region(role)==region
        });

        internal static string RequireRegion(JToken value)
        {
            if (value?.Type!=JTokenType.String || (string)value is not ("head" or "eyes" or "torso" or "arms" or "legs" or "hands" or "feet"))
                throw UnityTextureRegion.Error("Use head, eyes, torso, arms, legs, hands or feet.");
            return (string)value;
        }

        internal static Bone[] AtlasOwners(GameObject root,SkinnedMeshRenderer skin)
        {
            var scan=new UnityCharacterSurfaces(root);
            var weights=new Weights(scan,skin,skin.sharedMesh);
            if (weights.Issue!=null) throw UnityTextureRegion.Error(weights.Issue);
            return weights.Owners;
        }

        internal static JObject Locate(GameObject root,JToken requested,JToken minimum)
        {
            string region=RequireRegion(requested);
            if (minimum!=null && (minimum.Type is not (JTokenType.Float or JTokenType.Integer) ||
                !((double)minimum>=0 && (double)minimum<=1)))
                throw UnityTextureRegion.Error("Use minFraction from zero to one.");
            double floor=(double?)minimum??0;
            var scan=new UnityCharacterSurfaces(root).Run(region);
            var candidates=new JArray();
            int available=0;
            foreach (var row in scan["surfaces"].Where(r=>(int?)r["matchingTriangles"]>0)
                         .OrderByDescending(r=>(int)r["matchingTriangles"]))
            {
                available++;
                double fraction=(int)row["matchingTriangles"]/(double)(int)row["triangles"];
                if (fraction<floor) continue;
                candidates.Add(new JObject {
                    ["fraction"]=fraction,["renderer"]=row["path"],["slot"]=row["slot"],["material"]=row["material"],
                    ["matchingTriangles"]=row["matchingTriangles"],["totalTriangles"]=row["triangles"],
                    ["hints"]=row["candidates"],["issues"]=row["issues"]
                });
            }
            return new JObject { ["mode"]="character",["action"]="locate",["applied"]=false,
                ["unfilteredCount"]=available,["minFraction"]=floor,
                ["region"]=region,["candidates"]=candidates,["issues"]=scan["issues"],
                ["status"]=candidates.Count==0 ? "none" : candidates.Count==1 ? "single" : "ambiguous",
                ["scope"]="Bone evidence for textured slots. Inspect UV coverage before choosing a patch." };
        }

        private JObject Run(string query=null)
        {
            string Path(Transform t)=>t==root ? "." : AnimationUtility.CalculateTransformPath(t,root);
            var paths=root.GetComponentsInChildren<Transform>(true).GroupBy(Path,StringComparer.Ordinal)
                .ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.Ordinal);
            var renderers=root.GetComponentsInChildren<Renderer>(true)
                .Where(r=>r is MeshRenderer or SkinnedMeshRenderer).OrderBy(r=>Path(r.transform),StringComparer.Ordinal).ToArray();
            if (renderers.Length>512) throw Limit();
            if (renderers.Length==0) issues.Add("noMeshRenderers");
            foreach (var r in renderers)
            {
                string path=Path(r.transform);
                var skin=r as SkinnedMeshRenderer;
                var mesh=skin ? skin.sharedMesh : r.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (!mesh || mesh.subMeshCount==0)
                {
                    issues.Add(new JObject { ["path"]=path,["issue"]=mesh ? "noSubmeshes" : "missingMesh" });
                    continue;
                }
                if ((remainingVertices-=mesh.vertexCount)<0 || surfaces.Count+mesh.subMeshCount>2048) throw Limit();
                var warnings=new JArray();
                bool visible=UnityReviewRender.VisibleSurface(r);
                // Prefab assets do not participate in a scene. Inspect the authored active flags.
                if (EditorUtility.IsPersistent(r))
                {
                    visible=r.enabled && !r.forceRenderingOff && r.shadowCastingMode!=ShadowCastingMode.ShadowsOnly;
                    for (var t=r.transform;t && visible;t=t.parent) visible=t.gameObject.activeSelf;
                }
                if (!visible) warnings.Add("inactiveOrHidden");
                if (lod.Contains(r)) warnings.Add("unresolvedLOD");
                if (r is MeshRenderer surface && surface.additionalVertexStreams) warnings.Add("additionalVertexStreams");
                if (paths[path]!=1 || string.IsNullOrWhiteSpace(path)) warnings.Add("ambiguousPath");
                var slots=r.sharedMaterials;
                if (slots.Length>1024) throw Limit();
                if (slots.Length!=mesh.subMeshCount) warnings.Add("materialSlotCountMismatch");
                if (r.HasPropertyBlock()) warnings.Add("materialOverrides");
                bool unavailable=!mesh.isReadable && Application.isPlaying;
                var weights=skin && !unavailable ? new Weights(this,skin,mesh) : null;
                if (weights?.Issue!=null) warnings.Add(weights.Issue);
                if (unavailable) warnings.Add("unreadableMesh");
                bool unique=paths[path]==1 && !string.IsNullOrWhiteSpace(path);
                bool usable=skin && visible && unique && !lod.Contains(r) && weights!=null && weights.Issue==null;
                Vector3[] positions=null;
                int vertexCount=mesh.vertexCount;
                for (int i=0;i<mesh.subMeshCount;i++)
                {
                    int count=checked((int)mesh.GetIndexCount(i));
                    if ((remainingIndices-=count)<0) throw Limit();
                    var flags=(JArray)warnings.DeepClone();
                    var row=new JObject {
                        ["path"]=path,["kind"]=skin ? "skinned" : "static",["submesh"]=i,["visible"]=visible,
                        ["selectable"]=false,["selector"]=null,["vertices"]=0,["triangles"]=0,
                        ["roles"]=new JArray(),["regions"]=new JObject(),["candidates"]=new JArray(),
                        ["evidence"]=new JArray(),["issues"]=flags
                    };
                    surfaces.Add(row);
                    var material=i<slots.Length ? slots[i] : null;
                    row["slot"]=i<slots.Length ? new JValue(i) : null;
                    row.Merge(MaterialInfo(material));
                    if (!material || !material.shader) flags.Add("missingMaterial");
                    // Unity redraws the last submesh with any excess material slots.
                    if (i==mesh.subMeshCount-1 && slots.Length>mesh.subMeshCount)
                    {
                        var extra=new JArray();
                        for (int k=i+1;k<slots.Length;k++)
                        {
                            var item=(JObject)MaterialInfo(slots[k]).DeepClone();
                            item["slot"]=k;
                            extra.Add(item);
                        }
                        row["extraPasses"]=extra;
                    }
                    if (r.HasPropertyBlock() || row["extraPasses"]!=null) row["alphaMode"]="unknown";
                    if (unavailable) continue;
                    if (mesh.GetTopology(i)!=MeshTopology.Triangles) { flags.Add("nonTriangleTopology"); continue; }
                    if (count==0) { flags.Add("emptySubmesh"); continue; }
                    var indices=mesh.GetIndices(i);
                    if (indices.Length!=count || count%3!=0 || indices.Any(id=>id<0 || id>=vertexCount))
                    { flags.Add("invalidIndices"); continue; }
                    var vertices=indices.Distinct().OrderBy(id=>id).ToArray();
                    row["vertices"]=vertices.Length;
                    row["triangles"]=count/3;
                    if (mesh.vertexCount>300000 || count>300000) flags.Add("frameBudgetExceeded");
                    else if (usable)
                    {
                        row["selectable"]=true;
                        row["selector"]=new JObject { ["path"]=path,["submesh"]=i };
                    }
                    if (weights?.Issue!=null) continue;
                    if (query!=null && (bool)row["selectable"] && row["texture"] is JObject &&
                        slots.Length==mesh.subMeshCount && !r.HasPropertyBlock() &&
                        mesh.HasVertexAttribute(VertexAttribute.TexCoord0))
                    {
                        int matches=0;
                        for (int j=0;j<indices.Length;j+=3)
                            if (Matches(weights.Owners[indices[j]],query) && Matches(weights.Owners[indices[j+1]],query)
                                && Matches(weights.Owners[indices[j+2]],query)) matches++;
                        row["matchingTriangles"]=matches;
                    }
                    Describe(row,r,weights,indices,vertices,mesh.subMeshCount==1,mesh,ref positions);
                }
            }
            return new JObject {
                ["schema"]="scenereplay.character-surfaces/v1",["rendererCount"]=renderers.Length,
                ["surfaceCount"]=surfaces.Count,["visibleCount"]=surfaces.Count(s=>(bool)s["visible"]),
                ["selectableCount"]=surfaces.Count(s=>(bool)s["selectable"]),["surfaces"]=surfaces,["issues"]=issues
            };
        }

        private JObject MaterialInfo(Material source)
        {
            if (!source || !source.shader)
                return new JObject { ["material"]=source ? source.name : null,["shader"]=null,
                    ["renderType"]=null,["alphaMode"]="unknown",["alphaEvidence"]=new JArray(),["texture"]=null };
            if (materials.TryGetValue(source,out var cached)) return cached;
            // Material getters may migrate older imported shader state. Only inspect a private copy.
            var m=new Material(source);
            try
            {
                string type=m.GetTag("RenderType",false,"");
                var evidence=new JArray();
                if (type!="") evidence.Add("RenderType="+type);
                bool Enabled(string keyword)
                {
                    if (!m.IsKeywordEnabled(keyword)) return false;
                    evidence.Add(keyword);
                    return true;
                }
                bool cut=Enabled("_ALPHATEST_ON") || type=="TransparentCutout";
                bool blend=Enabled("_ALPHABLEND_ON") | Enabled("_ALPHAPREMULTIPLY_ON") | (type=="Transparent");
                if (m.HasFloat("_AlphaClip") && m.GetFloat("_AlphaClip")>.5f)
                { cut=true; evidence.Add("_AlphaClip"); }
                string mode=cut ? "cutout" : blend ? "blend" : type=="Opaque" ? "opaque" : "unknown";
                var entry=new JObject { ["material"]=source.name,["shader"]=m.shader.name,["renderType"]=type,
                    ["renderQueue"]=m.renderQueue,["alphaMode"]=mode,["alphaEvidence"]=evidence,["texture"]=null };
                if (cut && m.HasFloat("_Cutoff") && float.IsFinite(m.GetFloat("_Cutoff"))) entry["cutoff"]=m.GetFloat("_Cutoff");
                string key=MainTexture(m);
                var texture=key!=null ? m.GetTexture(key) : null;
                if (texture)
                    entry["texture"]=new JObject {
                        ["property"]=key,["name"]=texture.name,["width"]=texture.width,["height"]=texture.height,
                        ["readable"]=texture.isReadable,
                        ["hasAlphaChannel"]=UnityEngine.Experimental.Rendering.GraphicsFormatUtility.HasAlphaChannel(texture.graphicsFormat)
                    };
                materials.Add(source,entry);
                return entry;
            }
            finally { UnityEngine.Object.DestroyImmediate(m); }
        }

        internal static string MainTexture(Material m)
        {
            string key=null;
            for (int i=0;i<m.shader.GetPropertyCount();i++)
                if (m.shader.GetPropertyType(i)==ShaderPropertyType.Texture &&
                    (m.shader.GetPropertyFlags(i)&ShaderPropertyFlags.MainTexture)!=0)
                { key=m.shader.GetPropertyName(i); break; }
            key??=new[]{"_BaseMap","_MainTex","_BaseColorMap"}.FirstOrDefault(m.HasTexture);
            return key;
        }

        // Associate helper joints with their closest mapped ancestor without promoting them
        // to directly bound Humanoid roles. Extra influences beyond the first four matter.
        private (Bone role,bool direct) Role(Transform bone)
        {
            for (var t=bone;t && t.IsChildOf(root);t=t.parent)
                if (roles.TryGetValue(t,out var role)) return (role,t==bone);
            return (Bone.LastBone,false);
        }

        private sealed class Weights
        {
            internal readonly string Issue;
            internal readonly (Bone role,bool direct)[] Palette;
            internal readonly int[] Start;
            internal readonly Bone[] Owners;
            internal readonly bool SecondaryHead;
            internal readonly global::Unity.Collections.NativeArray<BoneWeight1> Values;

            internal Weights(UnityCharacterSurfaces scan,SkinnedMeshRenderer skin,Mesh mesh)
            {
                var bones=skin.bones;
                if (bones.Length==0) { Issue="noSkinBindings"; return; }
                if (bones.Length>4096 || bones.Length!=mesh.bindposeCount ||
                    bones.Any(t=>!t || !t.IsChildOf(scan.root)))
                { Issue="invalidSkinBindings"; return; }
                Palette=bones.Select(scan.Role).ToArray();
                var counts=mesh.GetBonesPerVertex();
                Values=mesh.GetAllBoneWeights();
                if (counts.Length!=mesh.vertexCount) { Issue="missingInfluences"; return; }
                Start=new int[counts.Length+1];
                Owners=new Bone[counts.Length];
                for (int v=0;v<counts.Length;v++)
                {
                    int end=Start[v+1]=Start[v]+counts[v];
                    if (end>Values.Length) { Issue="invalidWeights"; return; }
                    double sum=0;
                    float peak=0;
                    Owners[v]=Bone.LastBone;
                    for (int j=Start[v];j<end;j++)
                    {
                        var w=Values[j];
                        if ((uint)w.boneIndex>=bones.Length || !(w.weight>0) || !float.IsFinite(w.weight))
                        { Issue="invalidWeights"; return; }
                        sum+=w.weight;
                        var (role,direct)=Palette[w.boneIndex];
                        if (!direct && role==Bone.Head && w.weight>.1f) SecondaryHead=true;
                        if (w.weight<peak) continue;
                        Owners[v]=w.weight>peak && direct ? role : Bone.LastBone;
                        peak=w.weight;
                    }
                    if (Math.Abs(1-sum)>Math.Max(.0001,counts[v]/65535d)) { Issue="invalidWeights"; return; }
                }
                if (Start[^1]!=Values.Length) Issue="invalidWeights";
            }
        }

        private static string Region(Bone role)=>role switch {
            Bone.Head or Bone.Jaw=>"head", Bone.LeftEye or Bone.RightEye=>"eyes",
            Bone.Neck or Bone.Hips or Bone.Spine or Bone.Chest or Bone.UpperChest=>"torso",
            Bone.LeftUpperLeg or Bone.RightUpperLeg or Bone.LeftLowerLeg or Bone.RightLowerLeg or
                Bone.LeftFoot or Bone.RightFoot or Bone.LeftToes or Bone.RightToes=>"legs",
            Bone.LastBone=>"other",_=>"arms"
        };

        private void Describe(JObject row,Renderer renderer,Weights weights,int[] indices,int[] vertices,bool single,Mesh mesh,ref Vector3[] positions)
        {
            var shares=new double[(int)Bone.LastBone+1];
            var direct=new double[shares.Length];
            if (weights==null)
            {
                var (role,_)=Role(renderer.transform);
                shares[(int)role]=1;
                row["basis"]="attachment";
            }
            else
            {
                row["basis"]="weights";
                foreach (int id in vertices)
                for (int j=weights.Start[id];j<weights.Start[id+1];j++)
                {
                    var w=weights.Values[j];
                    var (role,isDirect)=weights.Palette[w.boneIndex];
                    double part=w.weight/(double)vertices.Length;
                    shares[(int)role]+=part;
                    if (isDirect) direct[(int)role]+=part;
                }
            }
            var regions=(JObject)row["regions"];
            foreach (var name in new[]{"head","eyes","torso","arms","legs","other"}) regions[name]=0d;
            var distribution=(JArray)row["roles"];
            foreach (int i in Enumerable.Range(0,shares.Length).Where(i=>shares[i]>0).OrderByDescending(i=>shares[i]))
            {
                var role=(Bone)i;
                string region=Region(role);
                regions[region]=(double)regions[region]+shares[i];
                if (role!=Bone.LastBone)
                    distribution.Add(new JObject { ["role"]=role.ToString(),["source"]=sources[role.ToString()]?["source"],
                        ["share"]=shares[i],["directShare"]=direct[i] });
            }
            double head=(double)regions["head"];
            double eyes=(double)regions["eyes"];
            double body=(double)regions["torso"]+(double)regions["legs"]+(double)regions["arms"];
            var hints=(JArray)row["candidates"];
            var evidence=(JArray)row["evidence"];
            if (head+eyes>.1 && body>.1)
            {
                evidence.Add("mixedHeadAndBody");
                ((JArray)row["issues"]).Add("mixedRegions");
            }
            else if (eyes>=.5)
            {
                hints.Add("eyes");
                evidence.Add("eyeJointInfluence");
            }
            else if (head>=.65 && shares[(int)Bone.Head]>=.5)
            {
                if (shares[(int)Bone.Jaw]>.05) evidence.Add("jawInfluence");
                else
                {
                    double secondary=weights==null ? 0 : shares[(int)Bone.Head]-direct[(int)Bone.Head];
                    if (secondary>=.01) evidence.Add("secondaryHeadJoints");
                    if (HairEvidence(row,renderer,mesh,vertices,secondary,!single && weights?.SecondaryHead==true,ref positions)) hints.Add("hair");
                    else evidence.Add("headOnly");
                }
            }
            else if (body>=.7 && ((double)regions["torso"]>=.2 || (double)regions["legs"]>=.6))
            {
                hints.Add("clothing");
                evidence.Add("bodyOrClothing");
            }
            if (single && weights!=null && (bool)row["selectable"]) Partitions(row,weights,indices);
        }

        // Eyelids, teeth and face skin often use exactly the same alpha mode and Head binding
        // as a scalp. Use a posed eye-relative frame when available, never alpha alone.
        private bool HairEvidence(JObject row,Renderer renderer,Mesh mesh,int[] vertices,double secondary,bool auxiliary,ref Vector3[] points)
        {
            var evidence=(JArray)row["evidence"];
            var flags=(JArray)row["issues"];
            if (!(bool)row["visible"] || flags.Any(v=>(string)v is "unresolvedLOD" or "additionalVertexStreams"))
                return false;
            if (!joints.TryGetValue(Bone.LeftEye,out var left) || !joints.TryGetValue(Bone.RightEye,out var right) ||
                !joints.TryGetValue(Bone.Head,out var head) || !left.IsChildOf(head) || !right.IsChildOf(head))
            {
                evidence.Add("noEyeFrame");
                return secondary>=.01;
            }
            Vector3 a=left.position,b=right.position,mid=(a+b)*.5f;
            float spacing=Vector3.Distance(a,b);
            var side=(b-a).normalized;
            var forward=Vector3.Cross(side,root.up).normalized;
            if (!(spacing>1e-5f) || !float.IsFinite(spacing) || forward.sqrMagnitude<.99f ||
                Mathf.Abs(Vector3.Dot(side,root.up))>.45f)
            {
                evidence.Add("unresolvedEyeFrame");
                return secondary>=.01;
            }
            var up=Vector3.Cross(forward,side);
            float offset=Vector3.Dot(mid-head.position,forward);
            if (offset<0) forward=-forward;
            bool depth=Mathf.Abs(offset)>.1f*spacing;
            points??=UnityCharacterGeometry.Positions(renderer,mesh);
            if (points.Length!=mesh.vertexCount) { flags.Add("unavailablePositions"); return false; }
            int near=0,above=0,back=0;
            foreach (int id in vertices)
            {
                var p=points[id];
                if (Mathf.Min((p-a).sqrMagnitude,(p-b).sqrMagnitude)<spacing*spacing*.3025f) near++;
                if (Vector3.Dot(p-mid,up)>.65f*spacing) above++;
                if (depth && Vector3.Dot(p-mid,forward)<-.4f*spacing) back++;
            }
            double count=vertices.Length;
            var spatial=new JObject { ["nearEyeShare"]=near/count,["aboveEyesShare"]=above/count };
            if (depth) spatial["behindEyesShare"]=back/count;
            row["eyeFrame"]=spatial;
            if (near/count>.55 && above/count<.1)
            {
                evidence.Add("eyeNeighborhood");
                return false;
            }
            // Forehead and ears may reach both half-spaces, yet the rest of a face is
            // strongly morph-driven. Inspect this slot's deltas, not the mesh-wide channel count.
            if (secondary<.01 && above/count>.1 && back>0 && MorphDriven(mesh,vertices,row)) return false;
            bool crown=above/count>=.25 && back/count>=.25;
            bool upperLayer=auxiliary && above/count>.65 && back/count>.05;
            if (crown) evidence.Add("crownAndRear");
            if (upperLayer) evidence.Add("upperLayerWithSecondaryRig");
            return crown || upperLayer || secondary>=.35 || secondary>=.01 && (above/count>.02 || back/count>.25);
        }

        private bool MorphDriven(Mesh mesh,int[] vertices,JObject row)
        {
            if (mesh.blendShapeCount<3) return false;
            var deltas=new Vector3[mesh.vertexCount];
            int active=0;
            for (int i=0;i<mesh.blendShapeCount;i++)
            {
                for (int k=0;k<mesh.GetBlendShapeFrameCount(i);k++)
                {
                    if ((remainingMorphSamples-=deltas.Length)<0)
                    {
                        ((JArray)row["issues"]).Add("morphBudgetExceeded");
                        return true; // Do not promote a direct-bound patch without this check.
                    }
                    mesh.GetBlendShapeFrameVertices(i,k,deltas,null,null);
                    int moved=0;
                    foreach (int v in vertices) if (deltas[v].sqrMagnitude>1e-12f) moved++;
                    if (moved<vertices.Length*.01f) continue;
                    active++;
                    break;
                }
                if (active<3) continue;
                ((JArray)row["evidence"]).Add("multiMorphSurface");
                return true;
            }
            return false;
        }

        // Existing contact queries accept named bone sets on a single merged mesh.
        // A tie or a helper bone is not directly selectable using that API.
        private static void Partitions(JObject row,Weights weights,int[] triangles)
        {
            var groups=new Dictionary<string,SortedSet<string>>(StringComparer.Ordinal);
            var totals=new Dictionary<string,int>(StringComparer.Ordinal);
            for (int i=0;i<triangles.Length;i+=3)
            {
                var a=weights.Owners[triangles[i]];
                var b=weights.Owners[triangles[i+1]];
                var c=weights.Owners[triangles[i+2]];
                string region=Region(a);
                if (region=="other" || region!=Region(b) || region!=Region(c)) continue;
                if (!groups.TryGetValue(region,out var set))
                {
                    groups.Add(region,set=new SortedSet<string>(StringComparer.Ordinal));
                    totals.Add(region,0);
                }
                set.Add(a.ToString()); set.Add(b.ToString()); set.Add(c.ToString());
                totals[region]++;
            }
            var result=new JArray();
            foreach (string region in groups.Keys.OrderBy(s=>s,StringComparer.Ordinal))
                result.Add(new JObject { ["region"]=region,["triangles"]=totals[region],
                    ["selector"]=new JObject { ["path"]=row["path"],["bones"]=new JArray(groups[region]) } });
            row["contactRegions"]=result;
            row["unassignedTriangles"]=triangles.Length/3-totals.Values.Sum();
        }
    }
}
