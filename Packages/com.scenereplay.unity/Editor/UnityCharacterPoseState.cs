using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;
#if UNITY_6000_0_OR_NEWER
using ContactMaterial=UnityEngine.PhysicsMaterial;
#else
using ContactMaterial=UnityEngine.PhysicMaterial;
#endif

namespace SceneReplay.Unity.Editor
{
    // Undo can re-apply the entire Prefab even when only one bone was edited.
    // A script may have set live pose values without recording overrides yet.
    internal sealed class UnityCharacterPoseState
    {
        private readonly List<(GameObject owner,PropertyModification[] overrides)> instances=new();
        private readonly List<(Component component,string json)> components=new();
        private readonly List<(MeshFilter filter,Mesh mesh)> filters=new();
        private readonly List<(MeshRenderer renderer,Material[] slots,Mesh streams)> renderers=new();
        private readonly List<(Collider collider,ContactMaterial material,Mesh mesh)> colliders=new();
        private readonly List<(GameObject node,string name,bool active,int layer)> nodes=new();
        private readonly List<(Animator animator,Avatar avatar,RuntimeAnimatorController controller,
            bool enabled,bool rootMotion,AnimatorCullingMode culling,AnimatorUpdateMode update)> animators=new();
        private readonly List<(Transform bone,Vector3 position,Quaternion rotation,Vector3 scale)> bones=new();
        private readonly List<(SkinnedMeshRenderer skin,bool enabled,bool receive,
            UnityEngine.Rendering.ShadowCastingMode cast,bool offscreen)> visibility=new();
        private readonly List<(SkinnedMeshRenderer skin,Mesh mesh,Material[] slots,float[] weights)> skins=new();

        internal UnityCharacterPoseState(GameObject root,bool preview,bool rebinding=false)
        {
            var outer=PrefabUtility.GetOutermostPrefabInstanceRoot(root);
            if (outer && outer!=root)
                throw new System.ArgumentException("shape.character.scope: select an independent character Prefab instance.");
            var transforms=root.GetComponentsInChildren<Transform>(true);
            foreach (var t in transforms)
                if (PrefabUtility.IsOutermostPrefabInstanceRoot(t.gameObject))
                    instances.Add((t.gameObject,Overrides(t.gameObject)));
            if (instances.Count==0 && !rebinding) return;
            foreach (var a in root.GetComponentsInChildren<Animator>(true))
                animators.Add((a,a.avatar,a.runtimeAnimatorController,a.enabled,a.applyRootMotion,a.cullingMode,a.updateMode));
            foreach (var t in transforms)
            {
                nodes.Add((t.gameObject,t.name,t.gameObject.activeSelf,t.gameObject.layer));
                if (PrefabUtility.IsPartOfPrefabInstance(t))
                    foreach (var component in t.GetComponents<Component>())
                    {
                        if (component is MeshFilter filter) filters.Add((filter,filter.sharedMesh));
                        else if (component is MeshRenderer renderer) renderers.Add((renderer,renderer.sharedMaterials,renderer.additionalVertexStreams));
                        else if (component is Collider collider)
                            colliders.Add((collider,collider.sharedMaterial,(collider as MeshCollider)?.sharedMesh));
                        else continue;
                        if (component is not MeshFilter)
                            components.Add((component,EditorJsonUtility.ToJson(component)));
                    }
                bones.Add((t,t.localPosition,t.localRotation,t.localScale));
            }
            foreach (var s in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var weights=new float[s.sharedMesh ? s.sharedMesh.blendShapeCount : 0];
                for (int i=0;i<weights.Length;i++) weights[i]=s.GetBlendShapeWeight(i);
                skins.Add((s,s.sharedMesh,s.sharedMaterials,weights));
                visibility.Add((s,s.enabled,s.receiveShadows,s.shadowCastingMode,s.updateWhenOffscreen));
            }
            if (!preview)
                Undo.RegisterCompleteObjectUndo(bones.Select(p=>(Object)p.bone).Concat(skins.Select(p=>p.skin))
                    .Concat(animators.Select(p=>p.animator))
                    .Concat(components.Select(p=>p.component))
                    .Concat(filters.Select(p=>p.filter))
                    .Concat(nodes.Select(p=>p.node)).ToArray(),
                    "Preserve character pose");
        }

        private static PropertyModification[] Overrides(GameObject owner) =>
            PrefabUtility.GetPropertyModifications(owner) ?? System.Array.Empty<PropertyModification>();

        internal void Restore()
        {
            // Keep the original override set on preview and rejected edits. Resetting
            // it also refreshes the Prefab, so restore unrecorded values afterwards.
            static bool Same(PropertyModification a,PropertyModification b)=>a.target==b.target &&
                a.propertyPath==b.propertyPath && a.value==b.value && a.objectReference==b.objectReference;
            foreach (var (owner,overrides) in instances)
            {
                var current=Overrides(owner);
                if (current.Length!=overrides.Length || !current.Zip(overrides,Same).All(equal=>equal))
                    PrefabUtility.SetPropertyModifications(owner,overrides);
            }
            foreach (var (node,name,active,layer) in nodes)
            {
                if (node.name!=name) node.name=name;
                if (node.layer!=layer) node.layer=layer;
                if (node.activeSelf!=active) node.SetActive(active);
            }
            // Reapplying original overrides also refreshes untouched prefab components.
            // Replay only changed in-memory values, without creating persistent overrides.
            foreach (var (component,json) in components)
                if (component && EditorJsonUtility.ToJson(component)!=json)
                    EditorJsonUtility.FromJsonOverwrite(json,component);
            // Editor JSON cannot round-trip transient asset references.
            foreach (var (filter,mesh) in filters)
                if (filter.sharedMesh!=mesh) filter.sharedMesh=mesh;
            foreach (var (renderer,slots,streams) in renderers)
            {
                if (!renderer.sharedMaterials.SequenceEqual(slots)) renderer.sharedMaterials=slots;
                if (renderer.additionalVertexStreams!=streams) renderer.additionalVertexStreams=streams;
            }
            foreach (var (collider,material,mesh) in colliders)
            {
                if (collider.sharedMaterial!=material) collider.sharedMaterial=material;
                if (collider is MeshCollider mc && mc.sharedMesh!=mesh) mc.sharedMesh=mesh;
            }
            foreach (var (a,avatar,controller,enabled,rootMotion,culling,update) in animators)
            {
                if (!enabled && a.enabled) a.enabled=false;
                if (a.avatar!=avatar) a.avatar=avatar;
                if (a.runtimeAnimatorController!=controller) a.runtimeAnimatorController=controller;
                if (a.applyRootMotion!=rootMotion) a.applyRootMotion=rootMotion;
                if (a.cullingMode!=culling) a.cullingMode=culling;
                if (a.updateMode!=update) a.updateMode=update;
                if (enabled && !a.enabled) a.enabled=true;
            }
            RestorePose();
            foreach (var (s,enabled,receive,cast,offscreen) in visibility)
            {
                if (s.enabled!=enabled) s.enabled=enabled;
                if (s.receiveShadows!=receive) s.receiveShadows=receive;
                if (s.shadowCastingMode!=cast) s.shadowCastingMode=cast;
                if (s.updateWhenOffscreen!=offscreen) s.updateWhenOffscreen=offscreen;
            }
        }

        // Animator.avatar can reset arm, finger and expression values immediately.
        internal void RestorePose()
        {
            foreach (var (t,position,rotation,scale) in bones)
            {
                if (!t.localPosition.Equals(position)) t.localPosition=position;
                if (!t.localRotation.Equals(rotation)) t.localRotation=rotation;
                if (!t.localScale.Equals(scale)) t.localScale=scale;
            }
            foreach (var (s,mesh,slots,weights) in skins)
            {
                if (s.sharedMesh!=mesh) s.sharedMesh=mesh;
                if (!s.sharedMaterials.SequenceEqual(slots)) s.sharedMaterials=slots;
                for (int i=0;i<weights.Length;i++)
                    if (s.GetBlendShapeWeight(i)!=weights[i]) s.SetBlendShapeWeight(i,weights[i]);
            }
        }
    }
}
