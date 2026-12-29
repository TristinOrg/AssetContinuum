using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SceneReplay.Unity.Editor
{
    internal static class UnityCharacterSkeleton
    {
        internal static void CopyLocal(Transform source,Transform target)
        {
            target.localPosition=source.localPosition;
            target.localRotation=source.localRotation;
            target.localScale=source.localScale;
        }

        internal static Dictionary<Transform,Transform> Copy(Transform root,Scene scene,HashSet<Transform> required=null)
        {
            var copies=new Dictionary<Transform,Transform>();
            var paths=new HashSet<(Transform,string)>();
            foreach (var node in root.GetComponentsInChildren<Transform>(true))
            {
                if (required!=null && !required.Contains(node)) continue;
                if (required==null && (!paths.Add((node.parent,node.name)) || node.name.Contains("/")))
                {
                    string path=node==root ? node.name : AnimationUtility.CalculateTransformPath(node,root);
                    string reason=node.name.Contains("/") ? "slash in node name" : "duplicate sibling name";
                    throw new ArgumentException($"shape.character.motion: ambiguous animation paths. {reason}: {path}");
                }
                var clone=EditorUtility.CreateGameObjectWithHideFlags(node.name,HideFlags.HideAndDontSave);
                SceneManager.MoveGameObjectToScene(clone,scene);
                var t=clone.transform;
                copies.Add(node,t);
                if (node!=root) t.SetParent(copies[node.parent],false);
                if (node!=root || required==null) CopyLocal(node,t);
            }
            return copies;
        }
    }
}
