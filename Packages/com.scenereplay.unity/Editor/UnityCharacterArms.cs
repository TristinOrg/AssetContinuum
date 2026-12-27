using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Bone=UnityEngine.HumanBodyBones;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    // Unity's Humanoid retargeter restores limb offsets from the Avatar each frame.
    // Derive the replacement from the imported rest pose, never a posed actor.
    internal sealed class UnityCharacterArms : ScriptableSingleton<UnityCharacterArms>
    {
        // Track actual object pairs through script reload and Undo/Redo. The registry
        // is editor-session only. Never infer ownership from names or recycled IDs.
        [Serializable]
        private struct Entry
        {
            public Animator owner;
            public Avatar avatar;
        }

        [SerializeField] private List<Entry> owned=new();

        internal static bool Private(Animator owner)=>owner.avatar && !EditorUtility.IsPersistent(owner.avatar) &&
            instance.owned.Any(e=>e.owner==owner && e.avatar==owner.avatar);

        private static ArgumentException Invalid(string reason)=>new("shape.character.retargetArms: "+reason);

        internal static void CheckRequest(JToken option,JArray edits)
        {
            if (option!=null && (option.Type!=JTokenType.Boolean ||
                (bool)option && (edits.Count!=1 || edits[0] is not JObject arm || (string)arm["kind"]!="armLength")))
                throw Invalid("use a boolean and one armLength edit.");
        }

        private static Transform[] Bindings(Animator a)=>Enumerable.Range(0,(int)Bone.LastBone)
            .Select(i=>a.GetBoneTransform((Bone)i)).ToArray();

        private static Avatar Build(Animator a,Transform[] bindings,float factor)
        {
            var description=a.avatar.humanDescription;
            var bones=description.skeleton;
            if (bones==null || bones.Length<2 || description.human==null || description.human.Length==0 ||
                bones.Any(b=>string.IsNullOrEmpty(b.name)) || bones.GroupBy(b=>b.name).Any(g=>g.Count()!=1))
                throw Invalid("a complete, unambiguous Avatar rest skeleton is required.");
            var byName=a.GetComponentsInChildren<Transform>(true).Where(t=>t!=a.transform).ToLookup(t=>t.name);
            var rest=new Dictionary<Transform,int>();
            for (int i=0;i<bones.Length;i++)
            {
                // Imported root names need not match a renamed scene instance.
                var matches=byName[bones[i].name];
                if (i==0 ? matches.Any() : matches.Count()!=1)
                    throw Invalid("unresolved or ambiguous rest transform "+bones[i].name);
                rest.Add(i==0 ? a.transform : matches.Single(),i);
            }
            if (bindings.Any(t=>t && !rest.ContainsKey(t)))
                throw Invalid("a mapped bone has no rest transform.");
            void Resize(Bone upper,Bone lower,Bone hand)
            {
                var start=bindings[(int)upper];
                var mid=bindings[(int)lower];
                var end=bindings[(int)hand];
                if (!start || !mid || !end || !mid.IsChildOf(start) || !end.IsChildOf(mid))
                    throw Invalid("expected both fully mapped arm chains.");
                if (!(Vector3.Distance(bones[rest[start]].position,start.localPosition)<=.00001f))
                    throw Invalid("the upper arm differs from its Avatar rest position. Check prior shoulder edits.");
                for (var joint=end;joint!=start;joint=joint.parent)
                {
                    if (!rest.TryGetValue(joint,out int i) ||
                        !(Vector3.Distance(bones[i].position*factor,joint.localPosition)<=.00001f))
                        throw Invalid("arm offsets must match the original rest pose before this edit.");
                    bones[i].position=joint.localPosition;
                }
            }
            Resize(Bone.LeftUpperArm,Bone.LeftLowerArm,Bone.LeftHand);
            Resize(Bone.RightUpperArm,Bone.RightLowerArm,Bone.RightHand);
            var scene=EditorSceneManager.NewPreviewScene();
            Avatar candidate=null;
            try
            {
                var copies=UnityCharacterSkeleton.Copy(a.transform,scene);
                var root=copies[a.transform].gameObject;
                root.name=bones[0].name;
                foreach (var (source,index) in rest)
                {
                    var t=copies[source];
                    t.localPosition=bones[index].position;
                    t.localRotation=bones[index].rotation;
                    t.localScale=bones[index].scale;
                }
                candidate=AvatarBuilder.BuildHumanAvatar(root,description);
                if (!candidate || !candidate.isValid || !candidate.isHuman)
                    throw Invalid("Unity could not rebuild the existing Avatar.");
                var probe=root.AddComponent<Animator>();
                probe.avatar=candidate;
                if (!Bindings(probe).SequenceEqual(bindings.Select(t=>t ? copies[t] : null)))
                    throw Invalid("rebinding changed the Humanoid mapping.");
                candidate.name=a.avatar.name+" Arms";
                return candidate;
            }
            catch
            {
                if (candidate) Object.DestroyImmediate(candidate);
                throw;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        internal static JObject Apply(GameObject root,float factor)
        {
            var animators=root.GetComponentsInChildren<Animator>(true);
            if (animators.Length!=1 || !animators[0].isActiveAndEnabled ||
                !animators[0].avatar || !animators[0].avatar.isValid || !animators[0].avatar.isHuman)
                throw Invalid("select one active Humanoid.");
            var a=animators[0];
            var roles=Bindings(a);
            var pose=new UnityCharacterPoseState(root,true,true);
            var candidate=Build(a,roles,factor);
            Undo.RegisterCreatedObjectUndo(candidate,"Create private character Avatar");
            Undo.RegisterCompleteObjectUndo(a,"Retarget arm length");
            a.avatar=candidate;
            pose.RestorePose();
            PrefabUtility.RecordPrefabInstancePropertyModifications(a);
            if (a.avatar!=candidate || !Bindings(a).SequenceEqual(roles))
                throw new InvalidOperationException("shape.character.retargetArms: rebind changed the pose or bindings.");
            Undo.RegisterCompleteObjectUndo(instance,"Track private character Avatar");
            instance.owned.RemoveAll(e=>!e.owner || !e.avatar || e.owner==a);
            instance.owned.Add(new Entry { owner=a,avatar=candidate });
            return new JObject { ["mappedBones"]=roles.Count(t=>t),["factor"]=factor,["privateAvatar"]=true };
        }
    }
}
