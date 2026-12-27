using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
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

        private static JObject Capture(GameObject root,string view)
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

                var proxies=new Dictionary<Transform,Transform>();
                Transform Proxy(Transform source)
                {
                    if (!source) return null;
                    if (proxies.TryGetValue(source,out var t)) return t;
                    t=New("Joint").transform;
                    t.SetParent(Proxy(source.parent),false);
                    t.localPosition=source.localPosition;
                    t.localRotation=source.localRotation;
                    t.localScale=source.localScale;
                    proxies.Add(source,t);
                    return t;
                }

                bool found=false;
                var box=new Bounds();
                int remaining=1000000,limit=256;
                var block=new MaterialPropertyBlock();
                foreach (var source in root.GetComponentsInChildren<Renderer>())
                {
                    if (!source.enabled || source.forceRenderingOff) continue;
                    var skin=source as SkinnedMeshRenderer;
                    var mesh=skin ? skin.sharedMesh : source is MeshRenderer ? source.GetComponent<MeshFilter>()?.sharedMesh : null;
                    if (!mesh || mesh.vertexCount==0) continue;
                    remaining-=mesh.vertexCount;
                    if (remaining<0 || --limit<0) throw Error("select at most 1M vertices across 256 renderers.");
                    var materials=source.sharedMaterials;
                    if (materials.Length==0 || materials.Any(m=>!m || !m.shader || !m.shader.isSupported))
                        throw Error("missing or unsupported material on "+source.name);
                    if (skin)
                    {
                        mesh=new Mesh();
                        baked.Add(mesh);
                        skin.BakeMesh(mesh,true);
                        mesh.RecalculateBounds();
                    }
                    var go=New("Posed surface");
                    go.transform.SetParent(Proxy(source.transform),false);
                    go.AddComponent<MeshFilter>().sharedMesh=mesh;
                    var renderer=go.AddComponent<MeshRenderer>();
                    renderer.sharedMaterials=materials;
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
                    }
                }
                if (!found || box.size.y<1e-5f) throw Error("no visible character surfaces.");
                float span=Mathf.Max(box.size.x,box.size.y)*1.075f;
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
                cam.transform.SetPositionAndRotation(origin+frame*(center-Vector3.forward*distance),frame);
                void LightAt(Vector3 direction,Color color,float intensity)
                {
                    var light=New("Studio light").AddComponent<Light>();
                    light.type=LightType.Directional;
                    light.shadows=LightShadows.None;
                    light.renderMode=LightRenderMode.ForcePixel;
                    light.color=color;
                    light.intensity=intensity;
                    light.transform.rotation=frame*Quaternion.LookRotation(direction);
                }
                LightAt(new Vector3(.58f,-.56f,1),new Color(1,.974f,.947f),.84f);
                LightAt(new Vector3(-.85f,-.08f,.6f),new Color(.85f,.89f,1),.14f);
                LightAt(new Vector3(-.3f,-.75f,-1),new Color(.88f,.937f,1),.22f);
                rt=RenderTexture.GetTemporary(Size,Size,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Default,4);
                cam.targetTexture=rt;
                cam.Render();
                RenderTexture.active=rt;
                pixels=new Texture2D(Size,Size,TextureFormat.RGB24,false);
                pixels.ReadPixels(new Rect(0,0,Size,Size),0,0);
                pixels.Apply(false,false);
                cam.targetTexture=null;
                var data=pixels.GetPixels32();
                if (data.All(p=>p.Equals(data[0]))) throw Error("empty material render.");
                return new JObject { ["mimeType"]="image/png",["imageBase64"]=Convert.ToBase64String(pixels.EncodeToPNG()),
                    ["views"]=new JArray(view),["renderer"]="material",["width"]=Size,["height"]=Size };
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation=asyncShaders;
                RenderTexture.active=previous;
                EditorSceneManager.ClosePreviewScene(scene);
                if (rt) RenderTexture.ReleaseTemporary(rt);
                if (pixels) Object.DestroyImmediate(pixels);
                foreach(var mesh in baked) Object.DestroyImmediate(mesh);
            }
        }
    }
}
