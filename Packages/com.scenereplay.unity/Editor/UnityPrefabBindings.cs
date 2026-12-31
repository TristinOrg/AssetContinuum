using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Check that prefab serialization kept the working hierarchy's asset and rig references.</summary>
    internal static class UnityPrefabBindings
    {
        // The iterator is valid only until the next MoveNext. Do not retain the property.
        internal static IEnumerable<SerializedProperty> ObjectReferences(Component component)
        {
            using var serialized=new SerializedObject(component);
            using var property=serialized.GetIterator();
            var visited=new HashSet<long>();
            bool enter=true;
            while (property.Next(enter))
            {
                enter=property.propertyType==SerializedPropertyType.Generic ||
                    property.propertyType==SerializedPropertyType.ManagedReference && visited.Add(property.managedReferenceId);
                if (property.propertyType!=SerializedPropertyType.ObjectReference) continue;
                yield return property;
            }
        }

        // Prefabs cannot retain scene objects outside their root. Inspect serialized fields
        // (including inactive scripts and constraints), without following referenced assets.
        internal static void CheckSceneLinks(GameObject root)
        {
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (!component) throw new ArgumentException("shape.prefab.script: resolve missing scripts before saving.");
                if (component is Transform) continue; // The root's scene parent is intentionally detached.
                foreach (var property in ObjectReferences(component))
                {
                    var value=property.objectReferenceValue;
                    if (!value)
                    {
                        // A missing asset and an intentionally empty field both read as null.
#if UNITY_6000_5_OR_NEWER
                        bool missing=EntityId.ToULong(property.objectReferenceEntityIdValue)!=0;
#else
                        bool missing=property.objectReferenceInstanceIDValue!=0;
#endif
                        if (missing)
                            throw new ArgumentException($"shape.prefab.missing: repair {component.name} " +
                                $"{component.GetType().Name}.{property.propertyPath} before saving.");
                        continue;
                    }
                    if (EditorUtility.IsPersistent(value)) continue;
                    var target=value switch { GameObject go=>go.transform, Component c=>c.transform, _=>null };
                    if (!target || target.IsChildOf(root.transform)) continue;
                    var path=AnimationUtility.CalculateTransformPath(component.transform,root.transform);
                    throw new ArgumentException($"shape.prefab.external: {(path.Length==0 ? "." : path)} " +
                        $"{component.GetType().Name}.{property.propertyPath} references scene object {target.name} outside the selected root.");
                }
            }
        }

        internal static void Verify(GameObject original,GameObject saved)=>Compare(original,saved,null);

        internal static void Compare(GameObject original,GameObject saved,SkinnedMeshRenderer reduced)
        {
            InvalidOperationException Changed(string field,Component source=null)
            {
                string where=source==null ? "" : " on "+source.name;
                return new InvalidOperationException($"shape.prefab.bindings: {field} changed during save{where}.");
            }

            if (!original || !saved) throw Changed("prefab root");
            // Preorder plus child counts identifies each sibling index path, even for duplicate names.
            // The saved root alone may acquire the prefab file name.
            var before=original.GetComponentsInChildren<Transform>(true);
            var after=saved.GetComponentsInChildren<Transform>(true);
            if (before.Length!=after.Length) throw Changed("hierarchy");
            var nodes=new Dictionary<Transform,Transform>(before.Length);
            for (int i=0;i<before.Length;i++)
            {
                if (before[i].childCount!=after[i].childCount || (i!=0 && before[i].name!=after[i].name))
                    throw Changed("hierarchy",before[i]);
                if (reduced && ((before[i].localPosition-after[i].localPosition).sqrMagnitude>1e-10f ||
                    (before[i].localScale-after[i].localScale).sqrMagnitude>1e-10f ||
                    Mathf.Abs(Quaternion.Dot(before[i].localRotation,after[i].localRotation))<.9999999f))
                    throw Changed("rest transform",before[i]);
                if (before[i].gameObject.activeSelf!=after[i].gameObject.activeSelf)
                    throw Changed("active state",before[i]);
                if (before[i].gameObject.layer!=after[i].gameObject.layer)
                    throw Changed("layer",before[i]);
                nodes.Add(before[i],after[i]);
            }

            bool Matches(Transform a,Transform b) =>
                a==null ? b==null : nodes.TryGetValue(a,out var mapped) && mapped==b;

            IEnumerable<(T,T)> Pairs<T>() where T:Component
            {
                var left=original.GetComponentsInChildren<T>(true);
                var right=saved.GetComponentsInChildren<T>(true);
                if (left.Length!=right.Length) throw Changed(typeof(T).Name+" count");
                for (int i=0;i<left.Length;i++)
                {
                    if (left[i].GetType()!=right[i].GetType() || !Matches(left[i].transform,right[i].transform))
                        throw Changed(typeof(T).Name+" location",left[i]);
                    yield return (left[i],right[i]);
                }
            }

            foreach (var (a,b) in Pairs<MeshFilter>())
                if (a.sharedMesh!=b.sharedMesh) throw Changed("filter mesh",a);
            foreach (var (a,b) in Pairs<MeshRenderer>())
                if (a.additionalVertexStreams!=b.additionalVertexStreams) throw Changed("additional vertex streams",a);
            foreach (var (a,b) in Pairs<Collider>())
            {
                if (a.sharedMaterial!=b.sharedMaterial) throw Changed("physics material",a);
                if (a.enabled!=b.enabled || a.isTrigger!=b.isTrigger) throw Changed("collider state",a);
            }
            foreach (var (a,b) in Pairs<MeshCollider>())
                if (a.sharedMesh!=b.sharedMesh) throw Changed("collider mesh",a);

            var renderers=new Dictionary<Renderer,Renderer>();
            foreach (var (a,b) in Pairs<Renderer>())
            {
                renderers.Add(a,b);
                if (a.enabled!=b.enabled || a.gameObject.layer!=b.gameObject.layer ||
                    a.renderingLayerMask!=b.renderingLayerMask) throw Changed("renderer visibility",a);
                if (a.shadowCastingMode!=b.shadowCastingMode || a.receiveShadows!=b.receiveShadows)
                    throw Changed("renderer shadows",a);
                if (!a.sharedMaterials.SequenceEqual(b.sharedMaterials)) throw Changed("material slots",a);
                if (!Matches(a.probeAnchor,b.probeAnchor)) throw Changed("probe anchor",a);
                if (a is not SkinnedMeshRenderer skin) continue;
                var copy=(SkinnedMeshRenderer)b;
                if (skin!=reduced && skin.sharedMesh!=copy.sharedMesh) throw Changed("skinned mesh",a);
                if (reduced)
                {
                    if (skin.quality!=copy.quality) throw Changed("skinning quality",a);
                    if (skin.updateWhenOffscreen!=copy.updateWhenOffscreen) throw Changed("offscreen skinning",a);
                    if (skin!=reduced && skin.localBounds!=copy.localBounds) throw Changed("sibling skin bounds",a);
                }
                if (!Matches(skin.rootBone,copy.rootBone)) throw Changed("root bone",a);
                var bones=skin.bones;
                var targets=copy.bones;
                if (bones.Length!=targets.Length) throw Changed("bone count",a);
                for (int i=0;i<bones.Length;i++)
                    if (!Matches(bones[i],targets[i])) throw Changed("bone "+i,a);
                var mesh=skin.sharedMesh;
                if (mesh==null) continue;
                for (int i=0;i<mesh.blendShapeCount;i++)
                    if (skin.GetBlendShapeWeight(i)!=copy.GetBlendShapeWeight(i))
                        throw Changed("blend shape "+mesh.GetBlendShapeName(i),a);
            }

            foreach (var (a,b) in Pairs<LODGroup>())
            {
                var levels=a.GetLODs();
                var copies=b.GetLODs();
                if (levels.Length!=copies.Length) throw Changed("LOD count",a);
                for (int i=0;i<levels.Length;i++)
                {
                    var left=levels[i].renderers;
                    var right=copies[i].renderers;
                    if (left.Length!=right.Length) throw Changed("LOD renderer count",a);
                    for (int j=0;j<left.Length;j++)
                        if (left[j]==null ? right[j]!=null :
                            !renderers.TryGetValue(left[j],out var mapped) || mapped!=right[j])
                            throw Changed("LOD "+i+" renderer",a);
                }
            }
            foreach (var (a,b) in Pairs<Animator>())
            {
                if (a.avatar!=b.avatar || a.runtimeAnimatorController!=b.runtimeAnimatorController)
                    throw Changed("Avatar or controller",a);
                if (a.enabled!=b.enabled) throw Changed("Animator enabled",a);
                if (a.applyRootMotion!=b.applyRootMotion) throw Changed("root motion",a);
                if (a.cullingMode!=b.cullingMode || a.updateMode!=b.updateMode)
                    throw Changed("Animator playback mode",a);
            }
            foreach (var (a,b) in Pairs<Animation>())
                if (a.clip!=b.clip || !AnimationUtility.GetAnimationClips(a.gameObject)
                        .SequenceEqual(AnimationUtility.GetAnimationClips(b.gameObject)))
                    throw Changed("legacy animation clips",a);
        }
    }
}
