using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Bone = UnityEngine.HumanBodyBones;

namespace SceneReplay.Unity.Editor
{
    // Humanoid muscle axes depend on the Avatar. Sample a transform-only skeleton
    // so that SetHumanPose cannot move the user, run a script or reset the body.
    internal static class UnityCharacterHands
    {
        private static readonly string[] Fingers={"Index","Middle","Ring","Little","Thumb"};
        private static readonly string[] Links={"Proximal","Intermediate","Distal"};

        private static IEnumerable<Bone> Digits(string side) =>
            from finger in Fingers from link in Links select Enum.Parse<Bone>(side+finger+link);

        private static Dictionary<string,Quaternion> Rest(Avatar avatar) =>
            (avatar.humanDescription.skeleton ?? Array.Empty<SkeletonBone>())
                .Where(b=>!string.IsNullOrEmpty(b.name)).GroupBy(b=>b.name)
                .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First().rotation);

        internal static JArray Available(Avatar avatar,HashSet<Bone> mapped,Dictionary<Bone,Transform> rig)
        {
            if (!avatar) return new JArray();
            var rest=Rest(avatar);
            return new JArray(new[]{"Left","Right"}.Where(side=>mapped.Contains(Enum.Parse<Bone>(side+"Hand")) &&
                Digits(side).All(key=>mapped.Contains(key) && rest.ContainsKey(rig[key].name))).Select(side=>side+"Hand"));
        }

        internal static Func<JObject> Prepare(GameObject root, Dictionary<Bone,Transform> rig,
            string hand, bool mirror, float curl, Action<string> claim)
        {
            if (hand is not ("LeftHand" or "RightHand"))
                throw new ArgumentException("shape.character.hand: choose LeftHand or RightHand.");
            var animators=root.GetComponentsInChildren<Animator>(true)
                .Where(a=>a.avatar && a.avatar.isValid && a.avatar.isHuman).ToArray();
            if (animators.Length!=1)
                throw new ArgumentException("shape.character.hand: need one Humanoid Animator.");
            var animator=animators[0];
            string side=hand=="LeftHand" ? "Left" : "Right";
            var sides=mirror ? new[]{"Left","Right"} : new[]{side};
            var bones=sides.SelectMany(Digits).ToArray();
            foreach(var key in bones)
            {
                var wrist=animator.GetBoneTransform(key.ToString().StartsWith("Left",StringComparison.Ordinal) ?
                    Bone.LeftHand : Bone.RightHand);
                if (!wrist || !rig.TryGetValue(key,out var bone) || animator.GetBoneTransform(key)!=bone ||
                    !bone.IsChildOf(wrist) || bone==wrist)
                    throw new ArgumentException("shape.character.hand: missing or invalid Humanoid binding for "+key);
                claim("pose:"+key);
            }
            var solved=Sample(animator,rig,sides,bones,curl);
            return () =>
            {
                float peak=0;
                for(int i=0;i<bones.Length;i++)
                {
                    var target=rig[bones[i]];
                    peak=Mathf.Max(peak,Quaternion.Angle(target.localRotation,solved[i]));
                    Undo.RecordObject(target,"Set hand curl");
                    target.localRotation=solved[i];
                    PrefabUtility.RecordPrefabInstancePropertyModifications(target);
                    if (!(Mathf.Abs(Quaternion.Dot(target.localRotation,solved[i]))>=.999999f))
                        throw new InvalidOperationException("shape.character.hand: rotation mismatch at "+bones[i]);
                }
                return new JObject { ["kind"]="hand", ["bone"]=hand, ["mirror"]=mirror, ["curl"]=curl,
                    ["joints"]=bones.Length, ["maxRotationDegrees"]=peak };
            };
        }

        private static Quaternion[] Sample(Animator animator,Dictionary<Bone,Transform> rig,
            string[] sides,Bone[] bones,float curl)
        {
            var rest=Rest(animator.avatar);
            var scene=EditorSceneManager.NewPreviewScene();
            try
            {
                var required=new HashSet<Transform> { animator.transform };
                foreach(var key in rig.Keys)
                {
                    var node=animator.GetBoneTransform(key);
                    while (node && required.Add(node)) node=node.parent;
                }
                var copies=new Dictionary<Transform,Transform>();
                foreach(var node in animator.GetComponentsInChildren<Transform>(true))
                {
                    if (!required.Contains(node)) continue;
                    var clone=EditorUtility.CreateGameObjectWithHideFlags(node.name,HideFlags.HideAndDontSave);
                    SceneManager.MoveGameObjectToScene(clone,scene);
                    var t=clone.transform;
                    copies.Add(node,t);
                    if (node==animator.transform) continue;
                    t.SetParent(copies[node.parent],false);
                    t.localPosition=node.localPosition;
                    t.localRotation=node.localRotation;
                    t.localScale=node.localScale;
                }
                var digits=bones.Select(b=>copies[rig[b]]).ToArray();
                foreach(var digit in digits)
                {
                    if (!rest.TryGetValue(digit.name,out var local) ||
                        !(Mathf.Abs(Quaternion.Dot(local,local)-1)<.001f))
                        throw new ArgumentException("shape.character.hand: missing unique rest rotation for "+digit.name);
                    digit.localRotation=local;
                }
                var neutral=digits.Select(t=>t.localRotation).ToArray();
                using var handler=new HumanPoseHandler(animator.avatar,copies[animator.transform]);
                var pose=new HumanPose();
                handler.GetHumanPose(ref pose);
                handler.SetHumanPose(ref pose);
                var reference=digits.Select(t=>t.localRotation).ToArray();
                var names=HumanTrait.MuscleName;
                // Slightly stagger the fingers and keep the thumb independent.
                float[] strength={.85f,1f,1.08f,1.16f,.47f};
                float[] bend={.82f,1.05f,.65f};
                foreach(string side in sides)
                    for(int f=0;f<Fingers.Length;f++)
                        for(int link=0;link<Links.Length;link++)
                        {
                            int index=Array.IndexOf(names,$"{side} {Fingers[f]} {link+1} Stretched");
                            if (index<0 || !float.IsFinite(pose.muscles[index]))
                                throw new ArgumentException("shape.character.hand: invalid finger muscle.");
                            pose.muscles[index]=Mathf.Lerp(pose.muscles[index],-.9f,curl*strength[f]*bend[link]);
                        }
                handler.SetHumanPose(ref pose);
                // Correct the solver's neutral round-trip before transferring local rotations.
                if (curl==0) return neutral;
                var solved=digits.Select((t,i)=>t.localRotation*Quaternion.Inverse(reference[i])*neutral[i]).ToArray();
                if (solved.Any(q=>!(Mathf.Abs(Quaternion.Dot(q,q)-1)<.001f)) ||
                    curl>0.01f && !solved.Where((q,i)=>Quaternion.Angle(q,neutral[i])>0.05f).Any())
                    throw new InvalidOperationException("shape.character.hand: invalid Avatar response.");
                return solved;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }
}
