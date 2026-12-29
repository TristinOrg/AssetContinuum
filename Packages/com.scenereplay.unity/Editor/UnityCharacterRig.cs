using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Read humanoid bindings without rebinding, posing or modifying the selected hierarchy.</summary>
    public static class UnityCharacterRig
    {
        private static readonly Bone[] Roles = Enum.GetValues(typeof(Bone)).Cast<Bone>().Where(b=>b!=Bone.LastBone).ToArray();
        private static readonly Dictionary<string,Bone> Names = Aliases();

        internal static Bone Tip(Bone role) => role switch
        {
            Bone.LeftUpperArm=>Bone.LeftLowerArm, Bone.RightUpperArm=>Bone.RightLowerArm,
            Bone.LeftLowerArm=>Bone.LeftHand, Bone.RightLowerArm=>Bone.RightHand,
            Bone.LeftUpperLeg=>Bone.LeftLowerLeg, Bone.RightUpperLeg=>Bone.RightLowerLeg,
            Bone.LeftLowerLeg=>Bone.LeftFoot, Bone.RightLowerLeg=>Bone.RightFoot,
            _=>Bone.LastBone
        };

        private static Dictionary<string,Bone> Aliases()
        {
            var names = new Dictionary<string,Bone>(StringComparer.Ordinal);
            void Add(Bone role,params string[] variants)
            {
                foreach (string key in variants) names[key]=role;
            }
            void Side(Bone role,string word,string stem)
            {
                string shortSide=word.Substring(0,1);
                Add(role,word+stem,stem+word,shortSide+stem,stem+shortSide);
            }
            foreach (var role in Roles)
            {
                string name=role.ToString().ToLowerInvariant();
                if (name.StartsWith("left",StringComparison.Ordinal)) Side(role,"left",name.Substring(4));
                else if (name.StartsWith("right",StringComparison.Ordinal)) Side(role,"right",name.Substring(5));
                else Add(role,name);
            }
            Add(Bone.Hips,"hip","pelvis");
            Add(Bone.Spine,"spine00","spine01");
            Add(Bone.Chest,"spine1","spine02","thorax");
            Add(Bone.UpperChest,"spine2","spine03");
            Add(Bone.Neck,"neck01");
            Add(Bone.Head,"head01");
            foreach (string side in new[] { "left","right" })
            {
                void Alias(string role,params string[] alternatives)
                {
                    foreach (string stem in alternatives) Side(names[side+role],side,stem);
                }
                Alias("shoulder","clavicle","collar");
                Alias("upperarm","arm");
                Alias("lowerarm","forearm","elbow");
                Alias("hand","wrist");
                Alias("upperleg","upleg","thigh");
                Alias("lowerleg","leg","shin","calf","knee");
                Alias("foot","ankle");
                Alias("toes","toebase","toe","ball");
                foreach (string digit in new[] { "thumb","index","middle","ring","little" })
                {
                    string mixamo=digit=="little" ? "pinky" : digit;
                    Alias(digit+"proximal","hand"+mixamo+"1");
                    Alias(digit+"intermediate","hand"+mixamo+"2");
                    Alias(digit+"distal","hand"+mixamo+"3");
                }
            }
            return names;
        }

        private static string Key(string name)
        {
            int prefix=Math.Max(name.LastIndexOf(':'),name.LastIndexOf('|'));
            string key=new string(name.Substring(prefix+1).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            foreach (string tag in new[] { "mixamorig","bip","jbip","ccbase","def" })
            {
                if (!key.StartsWith(tag,StringComparison.Ordinal)) continue;
                int i=tag.Length;
                while (i<key.Length && char.IsDigit(key[i])) i++;
                return key.Substring(i);
            }
            return key;
        }

        private sealed class Mapping
        {
            internal readonly Dictionary<Bone,Transform> Bones = new();
            internal readonly HashSet<Bone> Humanoid = new();
            internal Avatar Avatar;
            internal readonly JObject Ambiguous = new();
            internal readonly JArray Risks = new();
        }

        private static Mapping Map(GameObject root)
        {
            if (root==null) throw new ArgumentNullException(nameof(root));
            var transforms=root.GetComponentsInChildren<Transform>(true);
            if (transforms.Length>8192) throw new ArgumentException("shape.rig.limit: select a single character.");
            var result=new Mapping();
            var animators=root.GetComponentsInChildren<Animator>(true)
                .Where(a=>a.avatar!=null && a.avatar.isValid && a.avatar.isHuman).ToArray();
            if (animators.Length>1)
            {
                result.Risks.Add("multiple humanoid animators");
                return result;
            }
            var claimed=new HashSet<Transform>();
            var blocked=new HashSet<Bone>();
            var scope=root.transform;
            if (animators.Length==1)
            {
                var animator=animators[0];
                result.Avatar=animator.avatar;
                scope=animator.transform;
                foreach (var role in Roles)
                {
                    Transform bone;
                    try { bone=animator.GetBoneTransform(role); }
                    catch (InvalidOperationException)
                    {
                        result.Risks.Add("humanoid bindings unavailable");
                        break;
                    }
                    if (bone==null) continue;
                    if (!bone.IsChildOf(scope) || !claimed.Add(bone))
                    {
                        blocked.Add(role);
                        result.Risks.Add("invalid humanoid binding: "+role);
                        continue;
                    }
                    result.Humanoid.Add(role);
                    result.Bones.Add(role,bone);
                }
            }
            // A missing optional avatar bone may have a usable name. Never borrow a bone from
            // a sibling model, or let a name override the avatar or choose between duplicates.
            var candidates=new Dictionary<Bone,List<Transform>>();
            foreach (var t in transforms)
            {
                if (!t.IsChildOf(scope) || claimed.Contains(t) || !Names.TryGetValue(Key(t.name),out var role) ||
                    result.Bones.ContainsKey(role) || blocked.Contains(role)) continue;
                if (!candidates.TryGetValue(role,out var list)) candidates.Add(role,list=new List<Transform>());
                list.Add(t);
            }
            // Generic name matches must not combine independent animated hierarchies.
            // Inspect only actual candidates so an unrelated animated prop does not block a rig.
            if (animators.Length==0)
            {
                Transform owner=null;
                foreach (var candidate in candidates.Values.SelectMany(list=>list))
                {
                    var animator=candidate.GetComponentInParent<Animator>(true);
                    if (!animator || !animator.transform.IsChildOf(scope)) continue;
                    var current=animator.transform;
                    if (owner && !owner.IsChildOf(current) && !current.IsChildOf(owner))
                    {
                        result.Risks.Add("multiple independent animators");
                        return result;
                    }
                    if (!owner || current.IsChildOf(owner)) owner=current;
                }
            }
            // KayKit splits the anatomical wrist pivot and palm into two transforms.
            // Only collapse this exact chain, never siblings or two independent hands.
            foreach (var side in new[]{"left","right"})
            {
                var lower=Names[side+"lowerarm"];
                if (!candidates.TryGetValue(Names[side+"hand"],out var hands) || hands.Count!=2) continue;
                if (!result.Bones.TryGetValue(lower,out var arm))
                {
                    if (!candidates.TryGetValue(lower,out var arms) || arms.Count!=1) continue;
                    arm=arms[0];
                }
                var palm=hands.Find(t=>t.parent && t.parent.parent==arm && hands.Contains(t.parent) &&
                    Key(t.parent.name).Contains("wrist") && Key(t.name).Contains("hand"));
                if (palm) hands.Remove(palm);
            }
            foreach (var pair in candidates)
            {
                if (pair.Value.Count==1) result.Bones.Add(pair.Key,pair.Value[0]);
                else result.Ambiguous[pair.Key.ToString()]=new JArray(pair.Value.Select(t=>UnitySessionId.Selector(t)));
            }
            MapNumberedFingers(result,blocked);
            return result;
        }

        // Numbered joints are also used by control rigs. Accept only intact, side-specific
        // chains under a resolved hand. Require the Rigify deformation prefix explicitly.
        private static void MapNumberedFingers(Mapping map,HashSet<Bone> blocked)
        {
            foreach (var side in new[]{"left","right"})
            {
                if (!map.Bones.TryGetValue(Names[side+"hand"],out var hand)) continue;
                var nodes=hand.GetComponentsInChildren<Transform>(true).ToLookup(t=>
                {
                    int start=Math.Max(t.name.LastIndexOf(':'),t.name.LastIndexOf('|'))+1;
                    return t.name.Substring(start);
                },StringComparer.OrdinalIgnoreCase);
                foreach (var digit in new[]{"thumb","index","middle","ring","little"})
                {
                    var roles=new[]{Names[side+digit+"proximal"],Names[side+digit+"intermediate"],Names[side+digit+"distal"]};
                    if (roles.Any(r=>blocked.Contains(r) || map.Bones.ContainsKey(r) || map.Ambiguous[r.ToString()]!=null)) continue;
                    string name=digit=="little" ? "pinky" : digit;
                    string deform=digit=="thumb" ? "DEF-thumb" : "DEF-f_"+name;
                    var chain=new Transform[3];
                    for (int i=0;i<3;i++)
                    {
                        var parent=i==0 ? hand : chain[i-1];
                        var choices=nodes[$"{deform}.0{i+1}.{side[0]}"].Concat(nodes[$"{name}_0{i+1}_{side[0]}"])
                            .Where(t=>!map.Bones.ContainsValue(t) && t!=parent && t.IsChildOf(parent)).ToArray();
                        if (choices.Length>1)
                            map.Ambiguous[roles[i].ToString()]=new JArray(choices.Select(t=>UnitySessionId.Selector(t)));
                        if (choices.Length!=1) break;
                        chain[i]=choices[0];
                    }
                    if (chain[2])
                        for (int i=0;i<3;i++) map.Bones.Add(roles[i],chain[i]);
                }
            }
        }

        /// <summary>Only unique, in-scope transforms are returned. Inspect Analyze for unresolved roles.</summary>
        public static Dictionary<Bone,Transform> Resolve(GameObject root) => Map(root).Bones;

        public static JObject Analyze(GameObject root)
        {
            var map=Map(root);
            var bones=new JObject();
            var missing=new JArray();
            var lengths=new JObject();
            var directions=new JObject();
            foreach (var role in Roles)
            {
                if (!map.Bones.TryGetValue(role,out var t))
                {
                    if (HumanTrait.RequiredBone((int)role)) missing.Add(role.ToString());
                    continue;
                }
                int parent=HumanTrait.GetParentBone((int)role);
                while (parent>=0 && !map.Bones.ContainsKey((Bone)parent)) parent=HumanTrait.GetParentBone(parent);
                if (parent>=0 && !t.IsChildOf(map.Bones[(Bone)parent]))
                    map.Risks.Add("broken chain: "+(Bone)parent+" -> "+role);
                var position=t.position;
                if (!float.IsFinite(position.sqrMagnitude)) map.Risks.Add("nonfinite position: "+role);
                if (map.Bones.TryGetValue(Tip(role),out var tip) && tip.IsChildOf(t))
                {
                    var delta=Quaternion.Inverse(root.transform.rotation)*(tip.position-position);
                    float length=delta.magnitude;
                    if (float.IsFinite(length) && length>1e-6f)
                        directions[role.ToString()]=UnityMeshRegions.Vec(delta/length);
                }
                bones[role.ToString()]=new JObject {
                    ["id"]=UnitySessionId.Selector(t), ["name"]=t.name,
                    ["path"]=AnimationUtility.CalculateTransformPath(t,root.transform),
                    ["source"]=map.Humanoid.Contains(role) ? "humanoid" : "name",
                    ["worldPosition"]=float.IsFinite(position.sqrMagnitude) ? new JArray(position.x,position.y,position.z) : null
                };
            }
            // Distances follow the current pose in Unity world units. No rest pose is imposed.
            void Measure(string name,params Bone[] chain)
            {
                if (chain.Any(b=>!map.Bones.ContainsKey(b))) return;
                float value=0;
                for (int i=1;i<chain.Length;i++)
                    value+=Vector3.Distance(map.Bones[chain[i-1]].position,map.Bones[chain[i]].position);
                if (float.IsFinite(value)) lengths[name]=value;
            }
            Measure("shoulderWidth",Bone.LeftUpperArm,Bone.RightUpperArm);
            Measure("hipWidth",Bone.LeftUpperLeg,Bone.RightUpperLeg);
            Measure("handSpan",Bone.LeftHand,Bone.RightHand);
            Measure("leftArmLength",Bone.LeftUpperArm,Bone.LeftLowerArm,Bone.LeftHand);
            Measure("rightArmLength",Bone.RightUpperArm,Bone.RightLowerArm,Bone.RightHand);
            Measure("leftLegLength",Bone.LeftUpperLeg,Bone.LeftLowerLeg,Bone.LeftFoot);
            Measure("rightLegLength",Bone.RightUpperLeg,Bone.RightLowerLeg,Bone.RightFoot);
            if (map.Bones.TryGetValue(Bone.Head,out var head) && map.Bones.TryGetValue(Bone.LeftFoot,out var left) &&
                map.Bones.TryGetValue(Bone.RightFoot,out var right))
            {
                float height=Vector3.Dot(head.position-(left.position+right.position)*0.5f,root.transform.up);
                if (float.IsFinite(height)) lengths["headToFeetHeight"]=height;
            }
            if (map.Bones.TryGetValue(Bone.LeftUpperArm,out var la) && map.Bones.TryGetValue(Bone.RightUpperArm,out var ra) &&
                map.Bones.TryGetValue(Bone.LeftUpperLeg,out var ll) && map.Bones.TryGetValue(Bone.RightUpperLeg,out var rl) &&
                Vector3.Dot(la.position-ra.position,ll.position-rl.position)<0)
                map.Risks.Add("opposite left/right ordering of upper arms and thighs in current pose");
            return new JObject {
                ["valid"]=bones.Count>0 && map.Risks.Count==0 && map.Ambiguous.Count==0,
                ["complete"]=missing.Count==0, ["bones"]=bones, ["missing"]=missing,
                ["ambiguous"]=map.Ambiguous, ["risks"]=map.Risks, ["measurements"]=lengths, ["directions"]=directions,
                ["hands"]=UnityCharacterHands.Available(map.Avatar,map.Humanoid,map.Bones)
            };
        }
    }
}
