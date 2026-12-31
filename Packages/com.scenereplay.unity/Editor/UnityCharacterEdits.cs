using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Character operations for both preview copies and live instances.</summary>
    public static class UnityCharacterEdits
    {
        /// <summary>Check all requests, then write and measure in order. The caller owns the Undo group and rollback.</summary>
        public static JArray Apply(GameObject root, JArray edits) => Apply(root,edits,null);

        internal static JArray Apply(GameObject root,JArray edits,Action beforeWrite)
        {
            UnityModelEdit.RequireScene(root);
            if (edits == null || edits.Count < 1 || edits.Count > 32)
                throw new ArgumentException("shape.character.limit: supply 1 to 32 edits.");
            JArray branches=null;
            var operations = new List<Func<JObject>>();
            var targets = new HashSet<string>();
            var aims = new List<Aim>();
            var poses = new List<Transform>();
            Dictionary<Bone,Transform> rig = null;
            void Claim(string key)
            {
                if (!targets.Add(key)) throw new ArgumentException("shape.character.duplicate: combine edits to " + key);
            }
            if (edits.OfType<JObject>().Any(e=>(string)e["kind"]=="expression") &&
                edits.OfType<JObject>().Any(e=>(string)e["kind"] is "blendShape" or "wardrobe"))
                throw new ArgumentException("shape.character.expression: use separate transactions for raw morphs and expression presets.");
            foreach (var token in edits)
            {
                if (token is not JObject edit) throw new ArgumentException("shape.character.edit: expected an object.");
                string kind = Text(edit,"kind");
                if (kind == "tint")
                {
                    if (edit["patch"]!=null)
                    {
                        Fields(edit,"renderer","material","slot","patch");
                        if (edits.Count!=1) throw UnityTextureRegion.Error("Review one texture patch per transaction.");
                    }
                    else
                    {
                        Fields(edit,"renderer","material","slot","color","shadeColor","rimStrength","shadingShift","toonStrength");
                        Text(edit,"color");
                    }
                    var (target,slot)=ResolveSlot(root,edit);
                    string path=Text(edit,"renderer"),expected=Text(edit,"material");
                    UnityCharacterExpressions.RequireTint(target,expected);
                    Claim("tint:"+UnitySessionId.Of(target)+":"+slot);
                    var report=new JObject { ["kind"]="tint",["renderer"]=path,["material"]=expected,["slot"]=slot };
                    var apply=UnitySurfaceStyle.PrepareStyle(target,edit,slot,report,true,root);
                    operations.Add(()=> { apply(); return report; });
                    continue;
                }
                if (kind == "expression")
                {
                    Claim("expression");
                    var provider=UnityCharacterExpressions.For(root) ??
                        throw new ArgumentException("shape.character.expression: no supported expression metadata on this root.");
                    operations.Add(provider.Prepare(root,edit,(skin,name)=>
                        Claim("blendShape:" + UnitySessionId.Of(skin) + ":" + name)));
                    continue;
                }
                if (kind == "wardrobe")
                {
                    Fields(edit,"name","weight");
                    string channel=Text(edit,"name");
                    float value=Number(edit["weight"],0,100);
                    var skins=root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                        .Where(s=>s.sharedMesh!=null && s.sharedMesh.GetBlendShapeIndex(channel)>=0).ToArray();
                    if (skins.Length<2 || skins.Length>64)
                        throw new ArgumentException("shape.character.wardrobe: expected 2 to 64 matching morph channels.");
                    foreach (var target in skins)
                    {
                        var m=target.sharedMesh;
                        int index=m.GetBlendShapeIndex(channel);
                        UnityCharacterExpressions.RequireRawEdit(target,index);
                        if (!Enumerable.Range(0,m.GetBlendShapeFrameCount(index)).Any(k=>m.GetBlendShapeFrameWeight(index,k)>=value))
                            throw new ArgumentException("shape.character.wardrobe: incompatible morph ranges.");
                        Claim("blendShape:" + UnitySessionId.Of(target) + ":" + channel);
                    }
                    operations.Add(()=>new JObject { ["kind"]="wardrobe",["name"]=channel,
                        ["linked"]=new JArray(skins.Select(s=>Blend(root,s,channel,value))) });
                    continue;
                }
                if (kind == "blendShape")
                {
                    Fields(edit,"name","weight","renderer");
                    string name = Text(edit,"name");
                    float weight = Number(edit["weight"],0,100);
                    string selector = edit["renderer"] == null ? null : Text(edit,"renderer");
                    var skin = ResolveSkin(root,name,selector);
                    var mesh = skin.sharedMesh;
                    int shape = mesh.GetBlendShapeIndex(name);
                    UnityCharacterExpressions.RequireRawEdit(skin,shape);
                    float maximum = 0;
                    for (int i = 0; i < mesh.GetBlendShapeFrameCount(shape); i++)
                    {
                        float frame = mesh.GetBlendShapeFrameWeight(shape,i);
                        if (!float.IsFinite(frame)) throw new ArgumentException("shape.character.weight: invalid frame.");
                        maximum = Mathf.Max(maximum,frame);
                    }
                    if (weight > maximum)
                        throw new ArgumentException("shape.character.weight: exceeds authored range for " + name);
                    Claim("blendShape:" + UnitySessionId.Of(skin) + ":" + name);
                    operations.Add(() => Blend(root,skin,name,weight));
                    continue;
                }
                rig ??= UnityCharacterRig.Resolve(root);
                if (kind=="neckLift")
                {
                    Fields(edit,"meters");
                    Claim(kind);
                    var neck=ResolveBone(rig,"Neck");
                    var head=ResolveBone(rig,"Head");
                    float lift=Number(edit["meters"],-.02f,.05f);
                    float span=Vector3.Dot(head.position-neck.position,root.transform.up);
                    if (!head.IsChildOf(neck) || !neck.IsChildOf(root.transform) || span+lift<.01f ||
                        Mathf.Abs(lift)>span*.75f || lift==0)
                        throw new ArgumentException("shape.character.neck: require an upright neck and a smaller offset.");
                    operations.Add(()=>
                    {
                        var delta=head.parent.InverseTransformVector(root.transform.up*lift);
                        Position(head,head.localPosition+delta);
                        return new JObject { ["kind"]=kind,["before"]=span,["after"]=span+lift };
                    });
                    continue;
                }
                if (kind=="hairOffset")
                {
                    Fields(edit,"renderer","chain","x","y","z");
                    var path=Text(edit,"renderer");
                    var chain=Text(edit,"chain");
                    var delta=new Vector3(Number(edit["x"],-.03f,.03f),Number(edit["y"],-.03f,.03f),
                        Number(edit["z"],-.03f,.03f));
                    var head=ResolveBone(rig,"Head");
                    branches??=HeadBranches(root);
                    if (!branches.Any(b=>(string)b["chain"]==chain && (string)b["renderer"]==path) ||
                        delta.sqrMagnitude>0.03f*0.03f || delta==Vector3.zero)
                        throw new ArgumentException("shape.character.hair: select an exclusive secondary chain and offset up to 30 mm.");
                    var branch=head.Cast<Transform>().Single(b=>b.name==chain);
                    Claim("hair:"+UnitySessionId.Of(branch));
                    operations.Add(()=>
                    {
                        Position(branch,branch.localPosition+head.InverseTransformVector(root.transform.rotation*delta));
                        return new JObject { ["kind"]=kind,["renderer"]=path,["chain"]=chain,
                            ["offset"]=new JArray(delta.x,delta.y,delta.z) };
                    });
                    continue;
                }
                if (kind == "hand")
                {
                    Fields(edit,"bone","curl","mirror");
                    if (edit["mirror"]!=null && edit["mirror"].Type!=JTokenType.Boolean)
                        throw new ArgumentException("shape.character.hand: expected boolean mirror.");
                    operations.Add(UnityCharacterHands.Prepare(root,rig,Text(edit,"bone"),
                        (bool?)edit["mirror"]==true,Number(edit["curl"],0,1),Claim));
                    continue;
                }
                if (kind == "headRatio")
                {
                    Fields(edit,"heads","landmarks","widthFactor");
                    float width=edit["widthFactor"]==null ? 1 : Number(edit["widthFactor"],.9f,1.1f);
                    if ((edit["heads"]==null)==(edit["landmarks"]==null))
                        throw new ArgumentException("shape.character.reference: supply either heads or landmarks.");
                    Claim(kind);
                    if (token!=edits.Last)
                        throw new ArgumentException("shape.character.head: fit proportions as the final step.");
                    var head=ResolveBone(rig,"Head");
                    float ratio=edit["heads"]!=null ? Number(edit["heads"],3,10) :
                        ReferenceHeads(edit["landmarks"] as JArray);
                    operations.Add(()=>UnityHeadProportion.Fit(root,head,ratio,rig,width));
                    continue;
                }
                if (kind is "pose" or "aim")
                {
                    string field = kind == "aim" ? "direction" : "euler";
                    Fields(edit,"bone","mirror",field);
                    string bone = Text(edit,"bone");
                    if (edit[field] is not JArray values || values.Count != 3 ||
                        (edit["mirror"] != null && edit["mirror"].Type != JTokenType.Boolean))
                        throw new ArgumentException($"shape.character.{kind}: supply {field} [x,y,z] and optional boolean mirror.");
                    var source = ResolveBone(rig,bone);
                    Claim("pose:" + bone);
                    Transform peer = null;
                    string opposite = null;
                    if ((bool?)edit["mirror"] == true)
                    {
                        opposite = bone.StartsWith("Left",StringComparison.Ordinal) ? "Right" + bone.Substring(4) :
                            bone.StartsWith("Right",StringComparison.Ordinal) ? "Left" + bone.Substring(5) :
                            throw new ArgumentException("shape.character.mirror: select a left or right bone.");
                        peer = ResolveBone(rig,opposite);
                        Independent(source,peer);
                        Claim("pose:" + opposite);
                    }
                    if (kind == "pose")
                    {
                        var delta = Quaternion.Euler(Number(values[0],-180,180),Number(values[1],-180,180),Number(values[2],-180,180));
                        poses.Add(source);
                        if (peer != null) poses.Add(peer);
                        operations.Add(() => Pose(root.transform,bone,source,opposite,peer,delta));
                        continue;
                    }
                    float Component(int i) => Number(values[i],-float.MaxValue,float.MaxValue);
                    var direction = new Vector3(Component(0),Component(1),Component(2));
                    float scale = Mathf.Max(Mathf.Abs(direction.x),Mathf.Abs(direction.y),Mathf.Abs(direction.z));
                    if (!(scale > 0)) throw new ArgumentException("shape.character.aim: expected a nonzero direction.");
                    direction = (direction/scale).normalized;
                    var first = new Aim(root.transform,rig,bone,source,direction,aims);
                    var second = peer == null ? null : new Aim(root.transform,rig,opposite,peer,
                        new Vector3(-direction.x,direction.y,direction.z),aims);
                    operations.Add(() =>
                    {
                        var rotations = new JArray(first.Write());
                        if (second != null) rotations.Add(second.Write());
                        return new JObject { ["kind"]="aim", ["bone"]=bone, ["rotations"]=rotations };
                    });
                    continue;
                }
                Fields(edit,"factor");
                float factor = Number(edit["factor"],0.5f,2);
                Claim(kind);
                operations.Add(Proportion(rig,kind,factor));
            }
            foreach (var aim in aims)
                if (poses.Any(p => p.IsChildOf(aim.Joint) || aim.Joint.IsChildOf(p)))
                    throw new ArgumentException("shape.character.aim: separate pose and aim on the same chain.");
            var changes = new JArray();
            beforeWrite?.Invoke();
            foreach (var write in operations) changes.Add(write());
            foreach (var aim in aims) aim.Verify(root.transform);
            return changes;
        }

        /// <summary>Infer head count from two or three upright crown/chin/sole landmarks in top-down image coordinates.</summary>
        public static float ReferenceHeads(JArray views)
        {
            if (views==null || views.Count is <2 or >3)
                throw new ArgumentException("shape.character.reference: supply front, side and optionally back landmarks.");
            var ratios=new List<float>();
            foreach (var item in views)
            {
                if (item is not JArray row || row.Count!=3)
                    throw new ArgumentException("shape.character.reference: expected [crown,chin,sole].");
                float top=Number(row[0],0,65536),chin=Number(row[1],0,65536),floor=Number(row[2],0,65536);
                float ratio=(floor-top)/(chin-top);
                if (chin-top<16 || !float.IsFinite(ratio) || ratio<3 || ratio>10)
                    throw new ArgumentException("shape.character.reference: invalid or undersampled head.");
                ratios.Add(ratio);
            }
            ratios.Sort();
            float median=ratios.Count==2 ? (ratios[0]+ratios[1])*.5f : ratios[1];
            if (ratios[^1]-ratios[0]>.08f*median)
                throw new ArgumentException("shape.character.reference: inconsistent views, verify landmarks.");
            return median;
        }

        /// <summary>Exclusive, weighted secondary branches. These can also represent accessories.</summary>
        public static JArray HeadBranches(GameObject root)
        {
            var rig=UnityCharacterRig.Resolve(root);
            var head=ResolveBone(rig,"Head");
            var skins=root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var owners=new Dictionary<Transform,HashSet<SkinnedMeshRenderer>>();
            foreach (var skin in skins)
            {
                if (!skin.sharedMesh) continue;
                var bones=skin.bones;
                var used=new HashSet<int>();
                foreach (var w in skin.sharedMesh.GetAllBoneWeights())
                {
                    if (!(w.weight>0) || !used.Add(w.boneIndex)) continue;
                    if (w.boneIndex>=bones.Length || !bones[w.boneIndex])
                        throw new ArgumentException("shape.character.hair: missing weighted bone.");
                    var branch=bones[w.boneIndex];
                    if (branch==head || !branch.IsChildOf(head)) continue;
                    while (branch.parent!=head) branch=branch.parent;
                    if (!owners.TryGetValue(branch,out var set)) owners[branch]=set=new();
                    set.Add(skin);
                }
            }
            var candidates=new JArray();
            foreach (Transform b in head)
            {
                if (!owners.TryGetValue(b,out var set) || set.Count!=1 ||
                    rig.Values.Any(v=>v && v.IsChildOf(b)) || b.GetComponentInChildren<Renderer>(true) ||
                    head.Cast<Transform>().Count(c=>c.name==b.name)!=1) continue;
                string path=AnimationUtility.CalculateTransformPath(set.Single().transform,root.transform);
                if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(b.name) ||
                    path.Length>512 || b.name.Length>512 ||
                    skins.Count(s=>AnimationUtility.CalculateTransformPath(s.transform,root.transform)==path)!=1) continue;
                var offset=Quaternion.Inverse(root.transform.rotation)*(b.position-head.position);
                candidates.Add(new JObject { ["renderer"]=path,["chain"]=b.name,
                    ["fromHead"]=new JArray(offset.x,offset.y,offset.z) });
            }
            return candidates;
        }

        internal static (SkinnedMeshRenderer renderer,int slot) ResolveSlot(GameObject root,JObject edit)
        {
            string path=Text(edit,"renderer"),expected=Text(edit,"material");
            var matches=root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s=>path=="." ? s.transform==root.transform :
                    AnimationUtility.CalculateTransformPath(s.transform,root.transform)==path).ToArray();
            if (matches.Length!=1 || !matches[0].sharedMesh || edit["slot"]?.Type!=JTokenType.Integer)
                throw new ArgumentException("shape.character.tint: specify a unique renderer path and integer slot.");
            var target=matches[0];
            var materials=target.sharedMaterials;
            if ((double)edit["slot"]<0 || (double)edit["slot"]>=materials.Length ||
                materials.Length!=target.sharedMesh.subMeshCount)
                throw new ArgumentException("shape.character.tint: expected one material slot per submesh.");
            int slot=(int)edit["slot"];
            if (!materials[slot] || materials[slot].name!=expected)
                throw new ArgumentException("shape.character.tint: expected material does not match the slot.");
            return (target,slot);
        }

        private static string Text(JObject edit, string key)
        {
            if (edit[key]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)edit[key]) ||
                ((string)edit[key]).Length > 512)
                throw new ArgumentException("shape.character.text: expected " + key);
            return (string)edit[key];
        }

        private static void Fields(JObject edit, params string[] allowed)
        {
            if (edit.Properties().Any(p => p.Name != "kind" && !allowed.Contains(p.Name)))
                throw new ArgumentException("shape.character.edit: unknown field.");
        }

        private static float Number(JToken value, float min, float max)
        {
            if (value == null || value.Type is not (JTokenType.Float or JTokenType.Integer) ||
                !double.IsFinite((double)value) || (double)value < min || (double)value > max)
                throw new ArgumentException($"shape.character.range: expected a finite value in [{min},{max}].");
            return (float)value;
        }

        private static Transform ResolveBone(Dictionary<Bone,Transform> rig, string name)
        {
            if (!Enum.TryParse<Bone>(name,out var key) || key == Bone.LastBone || key.ToString() != name ||
                !rig.TryGetValue(key,out var result) || result == null)
                throw new ArgumentException("shape.character.bone: missing or ambiguous " + name);
            int parent = HumanTrait.GetParentBone((int)key);
            while (parent >= 0 && !rig.ContainsKey((Bone)parent)) parent = HumanTrait.GetParentBone(parent);
            if (parent >= 0 && !result.IsChildOf(rig[(Bone)parent]))
                throw new ArgumentException("shape.character.chain: broken chain at " + name);
            return result;
        }

        private static void Independent(Transform left, Transform right)
        {
            if (left.IsChildOf(right) || right.IsChildOf(left))
                throw new ArgumentException("shape.character.chain: expected independent left and right branches.");
        }

        private static SkinnedMeshRenderer ResolveSkin(GameObject root, string name, string selector)
        {
            var matches = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s =>
                s.sharedMesh != null && s.sharedMesh.GetBlendShapeIndex(name) >= 0 &&
                (selector == null || selector == s.name || selector == UnitySessionId.Selector(s.transform) ||
                selector == AnimationUtility.CalculateTransformPath(s.transform,root.transform))).Take(2).ToArray();
            if (matches.Length != 1)
                throw new ArgumentException("shape.character.blendShape: select one renderer containing " + name);
            return matches[0];
        }

        internal static JObject Blend(GameObject root, SkinnedMeshRenderer skin, string name, float weight)
        {
            int index = skin.sharedMesh.GetBlendShapeIndex(name);
            float before = skin.GetBlendShapeWeight(index);
            if (!float.IsFinite(before)) throw new ArgumentException("shape.character.weight: invalid initial weight.");
            Undo.RecordObject(skin,"Character expression");
            skin.SetBlendShapeWeight(index,weight);
            PrefabUtility.RecordPrefabInstancePropertyModifications(skin);
            float after = skin.GetBlendShapeWeight(index);
            if (after != weight) throw new InvalidOperationException("shape.character.weight: weight mismatch.");
            var change=new JObject { ["kind"]="blendShape", ["name"]=name,
                ["renderer"]=AnimationUtility.CalculateTransformPath(skin.transform,root.transform),
                ["before"]=before, ["after"]=after };
            UnityCharacterMotion.DescribeBlendCurves(skin,name,change);
            return change;
        }

        private static JObject Rotate(string label, Transform target, Quaternion increment)
        {
            var before = target.localRotation;
            var expected = before * increment;
            Undo.RecordObject(target,"Character pose");
            target.localRotation = expected;
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            var after = target.localRotation;
            if (!(Mathf.Abs(Quaternion.Dot(after,expected)) >= 0.999999f))
                throw new InvalidOperationException("shape.character.pose: rotation mismatch.");
            return new JObject { ["bone"]=label, ["before"]=UnityMeshRegions.Vec(before.eulerAngles),
                ["after"]=UnityMeshRegions.Vec(after.eulerAngles) };
        }

        private static JObject Pose(Transform root, string bone, Transform source, string opposite, Transform peer, Quaternion delta)
        {
            var rotations = new JArray();
            if (peer != null)
            {
                // Reflect the rotation in the character's YZ plane, accounting for different bind axes.
                var a = Quaternion.Inverse(root.rotation) * source.rotation;
                var b = Quaternion.Inverse(root.rotation) * peer.rotation;
                var d = a * delta * Quaternion.Inverse(a);
                var mirrored = new Quaternion(d.x,-d.y,-d.z,d.w);
                rotations.Add(Rotate(opposite,peer,Quaternion.Inverse(b) * mirrored * b));
            }
            rotations.Add(Rotate(bone,source,delta));
            return new JObject { ["kind"]="pose", ["bone"]=bone, ["rotations"]=rotations };
        }

        // A world-space swing preserves the limb's existing roll regardless of its local bind axes.
        private sealed class Aim
        {
            internal readonly Transform Joint;
            private readonly Transform tip;
            private readonly string bone;
            private readonly Vector3 direction;
            private readonly Quaternion swing;
            private JObject result;

            internal Aim(Transform root, Dictionary<Bone,Transform> rig, string label, Transform joint,
                Vector3 target, List<Aim> planned)
            {
                Joint = joint;
                bone = label;
                direction = target;
                var end = UnityCharacterRig.Tip(Enum.Parse<Bone>(label));
                if (end == Bone.LastBone)
                    throw new ArgumentException("shape.character.aim: select an upper or lower arm or leg.");
                tip = ResolveBone(rig,end.ToString());
                if (joint == root || joint == tip || !tip.IsChildOf(joint))
                    throw new ArgumentException("shape.character.aim: invalid limb chain at " + label);
                for (var node = joint; node != null; node = node.parent)
                {
                    var s = node.localScale;
                    if (!(s.x > 0 && float.IsFinite(s.x) && Mathf.Approximately(s.x,s.y) && Mathf.Approximately(s.x,s.z)))
                        throw new ArgumentException("shape.character.aim: expected positive uniform joint and parent scales.");
                }
                var from = Segment();
                foreach (var earlier in planned)
                {
                    if (earlier.Joint.IsChildOf(joint) || (joint.IsChildOf(earlier.Joint) && earlier.tip != joint))
                        throw new ArgumentException("shape.character.aim: aim upper segments before their lower segments.");
                    // Predict the lower segment's direction after its parent moves, without touching the rig.
                    if (earlier.tip == joint) from = earlier.swing * from;
                }
                var to = root.rotation * target;
                if (!(Vector3.Dot(from,to) > -0.999999f))
                    throw new ArgumentException("shape.character.aim: ambiguous half-turn at " + label);
                swing = Quaternion.FromToRotation(from,to);
                planned.Add(this);
            }

            private Vector3 Segment()
            {
                var segment = tip.position - Joint.position;
                float length = segment.magnitude;
                if (!float.IsFinite(length) || length <= 1e-6f)
                    throw new ArgumentException("shape.character.aim: degenerate segment at " + bone);
                return segment/length;
            }

            internal JObject Write()
            {
                var frame = Joint.rotation;
                result = Rotate(bone,Joint,Quaternion.Inverse(frame) * swing * frame);
                result["direction"] = UnityMeshRegions.Vec(direction);
                return result;
            }

            internal void Verify(Transform root)
            {
                var actual = Quaternion.Inverse(root.rotation) * Segment();
                if (!((actual-direction).sqrMagnitude <= 1e-7f))
                    throw new InvalidOperationException("shape.character.aim: final direction mismatch at " + bone);
                result["afterDirection"] = UnityMeshRegions.Vec(actual);
            }
        }

        private static Func<JObject> Proportion(Dictionary<Bone,Transform> rig, string kind, float factor)
        {
            Transform Get(Bone bone) => ResolveBone(rig,bone.ToString());
            Transform[] Chain(params Bone[] bones)
            {
                var joints = bones.Select(Get).ToArray();
                for (int i = 1; i < joints.Length; i++)
                    if (joints[i] == joints[i-1] || !joints[i].IsChildOf(joints[i-1]))
                        throw new ArgumentException("shape.character.chain: broken chain at " + bones[i]);
                return joints;
            }
            Transform[][] chains;
            Transform hips = null;
            switch (kind)
            {
                case "armLength":
                    chains = new[] { Chain(Bone.LeftUpperArm,Bone.LeftLowerArm,Bone.LeftHand),
                        Chain(Bone.RightUpperArm,Bone.RightLowerArm,Bone.RightHand) };
                    break;
                case "legLength":
                    hips = Get(Bone.Hips);
                    chains = new[] { Chain(Bone.LeftUpperLeg,Bone.LeftLowerLeg,Bone.LeftFoot),
                        Chain(Bone.RightUpperLeg,Bone.RightLowerLeg,Bone.RightFoot) };
                    if (chains.Any(c => c[0] == hips || !c[0].IsChildOf(hips)))
                        throw new ArgumentException("shape.character.chain: both legs must descend from Hips.");
                    break;
                case "torsoLength":
                    var torso = new List<Bone> { Bone.Hips,Bone.Spine };
                    foreach (var optional in new[] { Bone.Chest,Bone.UpperChest,Bone.Neck })
                        if (rig.ContainsKey(optional)) torso.Add(optional);
                    chains = new[] { Chain(torso.ToArray()) };
                    break;
                case "shoulderWidth":
                    var left = Get(Bone.LeftUpperArm);
                    var right = Get(Bone.RightUpperArm);
                    Independent(left,right);
                    chains = new[] { new[] { left,right } };
                    break;
                default:
                    throw new ArgumentException("shape.character.kind: unsupported edit " + kind);
            }
            if (chains.Length == 2) Independent(chains[0][0],chains[1][0]);
            return () => Resize(chains,hips,kind,factor);
        }

        private static void Position(Transform joint, Vector3 local)
        {
            if (!float.IsFinite(local.sqrMagnitude)) throw new ArgumentException("shape.character.position: invalid joint.");
            Undo.RecordObject(joint,"Character proportions");
            joint.localPosition = local;
            PrefabUtility.RecordPrefabInstancePropertyModifications(joint);
        }

        private static void Move(Transform joint, Vector3 offset)
        {
            var parent = joint.parent;
            Position(joint,joint.localPosition + (parent == null ? offset : parent.InverseTransformVector(offset)));
        }

        private static JObject Resize(Transform[][] chains, Transform hips, string kind, float factor)
        {
            float[] Measure() => chains.SelectMany(c => c.Skip(1).Select((t,i) =>
                Vector3.Distance(t.position,c[i].position))).ToArray();
            var before = Measure();
            if (before.Any(x => !float.IsFinite(x) || x <= 1e-6f))
                throw new ArgumentException("shape.character.length: degenerate bone segment.");
            var feet = hips == null ? null : chains.Select(c => c.Last().position).ToArray();
            if (kind == "shoulderWidth")
            {
                var pair = chains[0];
                var delta = (pair[1].position-pair[0].position) * ((factor-1)*0.5f);
                Move(pair[0],-delta);
                Move(pair[1],delta);
            }
            else
            {
                // Scale offsets, including twist/helper joints, without changing bind poses or hand/foot scale.
                foreach (var chain in chains)
                    for (var joint = chain.Last(); joint != chain[0]; joint = joint.parent)
                        Position(joint,joint.localPosition * factor);
            }
            var result = new JObject { ["kind"]=kind, ["factor"]=factor, ["before"]=new JArray(before) };
            if (hips != null)
            {
                Vector3 Correction(int side) => feet[side]-chains[side].Last().position;
                // Move the pelvis once, compensating any asymmetric stance separately on each side.
                Move(hips,(Correction(0)+Correction(1))*0.5f);
                for (int i = 0; i < 2; i++) Move(chains[i][0],Correction(i));
                float drift = Mathf.Max(Correction(0).magnitude,Correction(1).magnitude);
                if (!(drift <= Mathf.Max(1e-5f,before.Max()*1e-4f)))
                    throw new InvalidOperationException("shape.character.feet: could not preserve foot positions.");
                result["footDrift"] = drift;
            }
            var after = Measure();
            for (int i = 0; i < before.Length; i++)
                if (!float.IsFinite(after[i]) || Mathf.Abs(after[i]/before[i]-factor) > 1e-4f)
                    throw new InvalidOperationException("shape.character.length: segment mismatch.");
            result["after"] = new JArray(after);
            return result;
        }
    }
}
