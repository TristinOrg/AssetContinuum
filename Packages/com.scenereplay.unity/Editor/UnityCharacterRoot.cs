using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    // Resolve from live bone references only. A caller-supplied ID never authorizes an arbitrary lookup.
    internal static class UnityCharacterRoot
    {
        private static Transform Find(GameObject source)
        {
            if (!source || Selection.activeGameObject!=source || Selection.objects.Length!=1 ||
                EditorUtility.IsPersistent(source) || !source.scene.IsValid() || !source.scene.isLoaded ||
                EditorSceneManager.IsPreviewScene(source.scene) || PrefabStageUtility.GetPrefabStage(source)!=null)
                return null;

            var common=source.transform;
            foreach (var skin in source.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                foreach (var bone in skin.bones)
                {
                    if (!bone) return null;
                    while (common && !bone.IsChildOf(common)) common=common.parent;
                }
                if (skin.rootBone)
                    while (common && !skin.rootBone.IsChildOf(common)) common=common.parent;
            }
            if (!common || common==source.transform) return null;

            // A nested mesh container may sit below the avatar owner. Never cross that owner.
            var owner=source.transform;
            while (owner && !owner.GetComponent<Animator>() && UnityCharacterExpressions.For(owner.gameObject)==null)
                owner=owner.parent;
            if (owner && !common.IsChildOf(owner)) return null;
            var root=owner ? owner : common;
            if (root.GetComponentsInChildren<Animator>(true).Any(a=>a.transform!=root)) return null;

            // Without a common skeleton this could be a room containing several characters.
            Transform branch=null;
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                foreach (var bone in skin.bones.Concat(skin.rootBone ? new[]{skin.rootBone} : Array.Empty<Transform>()))
                {
                    if (!bone || !bone.IsChildOf(root)) return null;
                    if (bone==root) continue;
                    var top=bone;
                    while (top.parent!=root) top=top.parent;
                    if (branch && branch!=top) return null;
                    branch=top;
                }
            }
            return root;
        }

        internal static JObject Hint(GameObject source)
        {
            var root=Find(source);
            return root ? new JObject { ["id"]=UnitySessionId.Selector(root), ["name"]=root.name,
                ["selectedPath"]=AnimationUtility.CalculateTransformPath(source.transform,root),
                ["reason"]="skin bones outside selection" } : null;
        }

        internal static JObject Select(GameObject source,JObject request)
        {
            UnityCharacterAgent.Fields(request,"rootId");
            var root=Find(source);
            if (!root || request["rootId"]?.Type!=JTokenType.String ||
                (string)request["rootId"]!=UnitySessionId.Selector(root))
                throw new ArgumentException("shape.character.root: analyze the current scene selection and use rootHint.id.");
            Selection.activeGameObject=root.gameObject;
            return new JObject { ["mode"]="character",["action"]="selectRoot",["accepted"]=true,
                ["applied"]=false,["selected"]=true,["rootId"]=UnitySessionId.Selector(root),["name"]=root.name };
        }
    }
}
