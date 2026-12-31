using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Pose=SceneReplay.Unity.Editor.UnityCharacterMotion.Pose;
using Bone=UnityEngine.HumanBodyBones;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    // The CPU silhouette review remains available without a graphics device.
    // For appearance, render the posed surfaces in isolation, without cloning scripts.
    internal static class UnityCharacterReview
    {
        private const int Size=512;

        internal static void Attach(GameObject root,JToken review,JObject result)
        {
            if (review?.Type==JTokenType.String)
                result["review"]=Capture(root,(string)review);
            else if ((bool?)review==true) result["review"]=UnityVisualReview.Snapshot(root);
        }

        private static InvalidOperationException Error(string reason) =>
            new("shape.character.review: "+reason);

        // Substitute the original material or pigments only on the baseline preview surfaces.
        internal sealed class PaintCheck
        {
            internal readonly Renderer Target;
            internal readonly Mesh OriginalMesh;
            internal readonly string FrontAxis="auto";
            internal readonly int Slot;
            internal readonly Material Original;
            internal readonly JObject Limits;

            internal PaintCheck(SkinnedMeshRenderer target,int slot,JToken limits)
            {
                Target=target;
                Slot=slot;
                Original=target.sharedMaterials[slot];
                Limits=ReadLimits(limits);
            }

            internal PaintCheck(Renderer target,Mesh original,JToken limits,JToken axis)
            {
                Target=target;
                OriginalMesh=original;
                Limits=ReadLimits(limits);
                if (axis!=null)
                {
                    if (axis.Type!=JTokenType.String || (string)axis is not ("auto" or "+x" or "-x" or "+z" or "-z"))
                        throw new ArgumentException("shape.character.palette: expected auto or a local X/Z facing axis.");
                    FrontAxis=(string)axis;
                }
            }

            private static JObject ReadLimits(JToken limits)
            {
                if (limits is not JObject spec || spec.Count==0)
                    throw UnityTextureRegion.Error("Specify at least one guarded view.");
                return spec;
            }
        }

        internal static JObject Capture(GameObject root,string view,Transform[] joints=null,
            Pose[] before=null,Pose[] after=null,GameObject candidate=null,bool includeImage=true,
            UnityCharacterLayers layers=null,PaintCheck paint=null,JObject limits=null,string lighting="studio",
            AnimationClip clip=null,float seconds=0,bool probeLighting=false,string frontAxis="auto",
            (string property,float first,float second)? shaderStates=null)
        {
            var rig=UnityCharacterRig.Resolve(root);
            Transform Joint(Bone key)=>rig.TryGetValue(key,out var t) ? t : null;
            var head=Joint(Bone.Head);
            if (view=="portrait" && !head) throw Error("portrait requires a mapped head.");
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null)
                throw Error("material views require a graphics device. Use review=true for geometry.");
            var up=root.transform.up;
            var l=Joint(Bone.LeftUpperArm);
            var r=Joint(Bone.RightUpperArm);
            var forward=l && r ? Vector3.Cross(r.position-l.position,up).normalized : root.transform.forward;
            if (forward.sqrMagnitude<.99f) forward=root.transform.forward;
            var toe=Joint(Bone.RightToes);
            var heel=Joint(Bone.RightFoot);
            if (toe && heel && Vector3.Dot(toe.position-heel.position,forward)<0) forward=-forward;
            // The authored forward direction is shared by both subjects, including the control.
            forward=frontAxis switch
            {
                "+x"=>root.transform.right, "-x"=>-root.transform.right,
                "+z"=>root.transform.forward, "-z"=>-root.transform.forward,
                _=>forward
            };
            var frame=Quaternion.LookRotation(-forward,up);
            var origin=root.transform.position;
            Vector3 InFrame(Vector3 point)=>Quaternion.Inverse(frame)*(point-origin);

            var scene=EditorSceneManager.NewPreviewScene();
            var baked=new List<Mesh>();
            var previous=RenderTexture.active;
            var asyncShaders=ShaderUtil.allowAsyncCompilation;
            RenderTexture rt=null;
            Texture2D pixels=null;
            try
            {
                ShaderUtil.allowAsyncCompilation=false;
                GameObject New(string label)
                {
                    var go=EditorUtility.CreateGameObjectWithHideFlags(label,HideFlags.HideAndDontSave);
                    SceneManager.MoveGameObjectToScene(go,scene);
                    return go;
                }

                var indices=joints?.Select((joint,index)=>(joint,index)).ToDictionary(p=>p.joint,p=>p.index);
                bool found=false;
                var box=new Bounds();
                GameObject Surfaces(GameObject subject,Pose[] pose,int row=0)
                {
                    layers?.Bind(row,subject);
                    if (candidate && UnityReviewRender.UnsupportedComparison(subject) is string reason)
                        throw Error(reason+" on "+subject.name);
                    var group=New("Surfaces");
                    // Remove placement only. Keep differences in height, scale and joint positions.
                    if (subject!=root)
                    {
                        var rotation=root.transform.rotation*Quaternion.Inverse(subject.transform.rotation);
                        group.transform.SetPositionAndRotation(origin-rotation*subject.transform.position,rotation);
                    }
                    var sample=clip ? UnityCharacterMotion.SampleSurfacePose(subject,clip,seconds) : null;
                    var proxies=new Dictionary<Transform,Transform>();
                    Transform Proxy(Transform source)
                    {
                        if (!source) return group.transform;
                        if (proxies.TryGetValue(source,out var t)) return t;
                        t=New("Joint").transform;
                        t.SetParent(Proxy(source.parent),false);
                        Pose value=default;
                        bool posed=sample!=null && sample.TryGetValue(source,out value);
                        if (pose!=null && indices.TryGetValue(source,out int index))
                        {
                            value=pose[index];
                            posed=true;
                        }
                        if (posed)
                        {
                            t.localPosition=value.position;
                            t.localRotation=value.rotation;
                            t.localScale=value.scale;
                        }
                        else UnityCharacterSkeleton.CopyLocal(source,t);
                        proxies.Add(source,t);
                        return t;
                    }

                    int remaining=1000000,limit=256;
                    var block=new MaterialPropertyBlock();
                    bool populated=false;
                    foreach (var source in subject.GetComponentsInChildren<Renderer>())
                    {
                        if (!UnityReviewRender.VisibleSurface(source)) continue;
                        var skin=source as SkinnedMeshRenderer;
                        var mesh=skin ? skin.sharedMesh : source is MeshRenderer ? source.GetComponent<MeshFilter>()?.sharedMesh : null;
                        if (!mesh || mesh.vertexCount==0) continue;
                        remaining-=mesh.vertexCount;
                        if (remaining<0 || --limit<0) throw Error("select at most 1M vertices across 256 renderers.");
                        var materials=source.sharedMaterials;
                        bool baseline=paint!=null && row==0 && source==paint.Target;
                        if (baseline && !paint.OriginalMesh) materials[paint.Slot]=paint.Original;
                        if (materials.Length==0 || materials.Any(m=>!m || !m.shader || !m.shader.isSupported))
                            throw Error("missing or unsupported material on "+source.name);
                        if (skin)
                        {
                            if (pose!=null || sample!=null)
                            {
                                // Bake the isolated skeleton, never apply a sampled pose to the live character.
                                var copy=New("Skin").AddComponent<SkinnedMeshRenderer>();
                                copy.enabled=false;
                                copy.transform.SetParent(Proxy(skin.transform),false);
                                copy.sharedMesh=mesh;
                                copy.rootBone=skin.rootBone ? Proxy(skin.rootBone) : null;
                                copy.bones=skin.bones.Select(b=>b ? Proxy(b) : null).ToArray();
                                copy.quality=skin.quality;
                                for (int k=0;k<mesh.blendShapeCount;k++)
                                    copy.SetBlendShapeWeight(k,skin.GetBlendShapeWeight(k));
                                skin=copy;
                            }
                            mesh=new Mesh();
                            baked.Add(mesh);
                            skin.BakeMesh(mesh,true);
                            mesh.RecalculateBounds();
                        }
                        if (baseline && paint.OriginalMesh)
                        {
                            // BakeMesh supplied a temporary posed copy. Rigid surfaces can reuse the source.
                            if (skin) mesh.colors32=paint.OriginalMesh.colors32;
                            else mesh=paint.OriginalMesh;
                        }
                        var go=New("Posed surface");
                        go.transform.SetParent(Proxy(source.transform),false);
                        go.AddComponent<MeshFilter>().sharedMesh=mesh;
                        var renderer=go.AddComponent<MeshRenderer>();
                        renderer.sharedMaterials=materials;
                        layers?.Register(row,subject,source,renderer,mesh);
                        renderer.shadowCastingMode=ShadowCastingMode.Off;
                        renderer.receiveShadows=false;
                        if (source.HasPropertyBlock())
                        {
                            source.GetPropertyBlock(block);
                            if (!block.isEmpty) renderer.SetPropertyBlock(block);
                            for(int i=0;i<materials.Length;i++)
                            {
                                source.GetPropertyBlock(block,i);
                                if (!block.isEmpty) renderer.SetPropertyBlock(block,i);
                            }
                        }
                        var bounds=mesh.bounds;
                        for(int i=0;i<8;i++)
                        {
                            var signs=new Vector3((i&1)==0 ? -1 : 1,(i&2)==0 ? -1 : 1,(i&4)==0 ? -1 : 1);
                            var point=InFrame(go.transform.TransformPoint(bounds.center+Vector3.Scale(bounds.extents,signs)));
                            if (!float.IsFinite(point.sqrMagnitude)) throw Error("invalid surface bounds.");
                            if (!found) box=new Bounds(point,Vector3.zero);
                            else box.Encapsulate(point);
                            found=true;
                            populated=true;
                        }
                    }
                    if (!populated) throw Error("no visible character surfaces on "+subject.name);
                    return group;
                }
                var groups=candidate ? new[]{Surfaces(root,null),Surfaces(candidate,null,1)} :
                    joints==null ? new[]{Surfaces(root,null)} : new[]{Surfaces(root,before),Surfaces(root,after)};
                if (!found || box.size.y<1e-5f) throw Error("no visible character surfaces.");
                bool turn=view=="turnaround";
                float span=Mathf.Max(box.size.x,box.size.y)*1.075f;
                if (turn) span=Mathf.Max(span,box.size.z*1.075f);
                var center=box.center;
                if (view=="portrait")
                {
                    var a=Joint(Bone.LeftEye);
                    var b=Joint(Bone.RightEye);
                    var eyes=a && b ? InFrame((a.position+b.position)*.5f) : InFrame(head.position);
                    if (!(eyes.y>box.min.y+box.size.y*.55f && eyes.y<box.max.y))
                        throw Error("cannot frame the head. Use full on this pose.");
                    span=Mathf.Max(.234f*box.size.y,2.48f*(box.max.y-eyes.y));
                    center=eyes-Vector3.up*(span*.045f);
                }

                var cam=New("Review").AddComponent<Camera>();
                cam.enabled=false;
                cam.scene=scene;
                cam.orthographic=true;
                cam.aspect=1;
                cam.orthographicSize=span*.5f;
                cam.allowHDR=false;
                cam.useOcclusionCulling=false;
                cam.clearFlags=CameraClearFlags.SolidColor;
                cam.backgroundColor=new Color(.825f,.836f,.864f,1);
                float distance=Mathf.Max(1,box.size.magnitude*2);
                cam.nearClipPlane=.01f;
                cam.farClipPlane=distance*2;
                var pivot=origin+frame*center;
                void LightAt(Vector3 direction,Color color,float intensity)
                {
                    var light=New("Studio light").AddComponent<Light>();
                    light.type=LightType.Directional;
                    light.shadows=LightShadows.None;
                    light.renderMode=LightRenderMode.ForcePixel;
                    light.color=color;
                    light.intensity=intensity;
                    light.transform.SetParent(cam.transform,false);
                    light.transform.localRotation=Quaternion.LookRotation(direction);
                }
                // Camera-relative rigs keep the light fixed for each baseline/candidate pair.
                void SetLights(string rig)
                {
                    if (rig=="warm")
                    {
                        LightAt(new Vector3(.93f,-.44f,.35f),new Color(1,.73f,.48f),1.05f);
                        LightAt(new Vector3(-.5f,-.28f,.75f),new Color(.81f,.91f,1),.22f);
                    }
                    else if (rig=="cool")
                    {
                        LightAt(new Vector3(-.86f,-.8f,.51f),new Color(.57f,.77f,1),.84f);
                        LightAt(new Vector3(.32f,-.36f,-1),new Color(.8f,.91f,1),.68f);
                    }
                    else
                    {
                        LightAt(new Vector3(.58f,-.56f,1),new Color(1,.974f,.947f),.84f);
                        LightAt(new Vector3(-.85f,-.08f,.6f),new Color(.85f,.89f,1),.14f);
                        LightAt(new Vector3(-.3f,-.75f,-1),new Color(.88f,.937f,1),.22f);
                    }
                }
                SetLights(lighting);
                // Use the same pixel centers for both subjects, patch validation and the unchanged control.
                // Multisampled edges were unstable across otherwise identical draws on the graphics test rig.
                bool guarded=paint!=null || limits!=null;
                rt=RenderTexture.GetTemporary(Size,Size,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Default,guarded ? 1 : 4);
                cam.targetTexture=rt;
                // Share one scale across projections and one frame across both animation samples.
                var views=candidate && view=="portrait" ? new JArray("front","yaw45","yaw90","yaw270") :
                    turn ? new JArray("front","yaw90","back","yaw270") :
                    joints==null ? new JArray(view) : new JArray("before","after");
                pixels=new Texture2D(Size*views.Count,Size*(candidate ? 3 : 1),TextureFormat.RGB24,false);
                int rows=candidate ? 2 : 1;
                layers?.CheckBindings();
                Color32[] RenderPass()
                {
                    for (int row=0;row<rows;row++)
                    for (int i=0;i<views.Count;i++)
                    {
                        if (groups.Length>1)
                            foreach (var group in groups) group.SetActive(group==groups[candidate ? row : i]);
                        float yaw=turn ? i*90 : candidate ? new[]{0,45,90,270}[i] : 0;
                        var angle=Quaternion.AngleAxis(yaw,up)*frame;
                        cam.transform.SetPositionAndRotation(pivot-angle*Vector3.forward*distance,angle);
                        layers?.Project(row,i,groups[row].transform,cam,Size);
                        cam.Render();
                        RenderTexture.active=rt;
                        pixels.ReadPixels(new Rect(0,0,Size,Size),i*Size,candidate ? (2-row)*Size : 0);
                    }
                    pixels.Apply(false,false);
                    return pixels.GetPixels32();
                }
                // Only touch the baked copies. A per-slot override takes precedence over the
                // renderer block, so patch existing slot blocks but never create a masking one.
                void SetState(string property,float value)
                {
                    var block=new MaterialPropertyBlock();
                    foreach (var group in groups)
                    foreach (var renderer in group.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        renderer.GetPropertyBlock(block);
                        block.SetFloat(property,value);
                        renderer.SetPropertyBlock(block);
                        int count=renderer.sharedMaterials.Length;
                        for (int slot=0;slot<count;slot++)
                        {
                            renderer.GetPropertyBlock(block,slot);
                            if (block.isEmpty) continue;
                            block.SetFloat(property,value);
                            renderer.SetPropertyBlock(block,slot);
                        }
                    }
                }
                if (shaderStates is { } initial) SetState(initial.property,initial.first);
                var data=RenderPass();
                Color32[] clear=null,relit=null;
                string alternate=lighting=="cool" ? "warm" : "cool";
                if (shaderStates is { } next)
                {
                    SetState(next.property,next.second);
                    relit=RenderPass();
                }
                else if (probeLighting)
                {
                    // Use the exact same baked geometry and camera frame. Custom shaders may
                    // ignore all directional lights, making three successful comparisons identical.
                    foreach (var light in cam.GetComponentsInChildren<Light>()) light.enabled=false;
                    SetLights(alternate);
                    relit=RenderPass();
                }
                if (layers?.HasLayers==true)
                {
                    layers.Hide();
                    clear=RenderPass();
                }
                cam.targetTexture=null;
                void CheckVisible(Color32[] pass)
                {
                    for (int row=0;row<rows;row++)
                    for (int pane=0;pane<views.Count;pane++)
                    {
                        int first=pane*Size+(candidate ? (2-row)*Size*pixels.width : 0);
                        bool visible=false;
                        for (int y=0;y<Size && !visible;y++)
                        for (int x=0;x<Size;x++)
                            if (!pass[y*pixels.width+first+x].Equals(pass[first]))
                            {
                                visible=true;
                                break;
                            }
                        if (!visible) throw Error("empty material view: "+views[pane]);
                    }
                }
                CheckVisible(data);
                if (shaderStates.HasValue) CheckVisible(relit);
                if (candidate)
                {
                    var result=UnityCharacterComparison.Measure(pixels,data,views,span,includeImage,
                        paint?.Limits??limits,relit,shaderStates.HasValue);
                    if (shaderStates is { } state)
                    {
                        result["shaderProperty"]=state.property;
                        result["value"]=state.first;
                        var other=UnityCharacterComparison.Measure(pixels,relit,views,span,includeImage,limits);
                        other["value"]=state.second;
                        result["alternate"]=other;
                    }
                    if (probeLighting) result["probeLighting"]=alternate;
                    if (guarded) result["sampling"]="pixel-center";
                    if (layers!=null)
                    {
                        result["action"]="appearance";
                        result["layers"]=layers.Describe(pixels,data,clear,views,includeImage);
                    }
                    return result;
                }
                return new JObject { ["mimeType"]="image/png",["imageBase64"]=Convert.ToBase64String(pixels.EncodeToPNG()),
                    ["views"]=views,
                    ["renderer"]="material",["width"]=pixels.width,["height"]=Size };
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation=asyncShaders;
                RenderTexture.active=previous;
                EditorSceneManager.ClosePreviewScene(scene);
                layers?.Release();
                if (rt) RenderTexture.ReleaseTemporary(rt);
                if (pixels) Object.DestroyImmediate(pixels);
                foreach(var mesh in baked) Object.DestroyImmediate(mesh);
            }
        }
    }
}
