using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Selection-bound character transactions. Imports are edited on fresh scene instances.</summary>
    public static class UnityCharacterAgent
    {
        private static string ticket,stamp;
        private static GameObject selection;
        private static JObject pending;
        private static Action<GameObject,JObject> pendingGuard;

        private static void ClearPreview()
        {
            ticket=stamp=null;
            selection=null;
            pending=null;
            pendingGuard=null;
        }

        internal static void Fields(JObject request,params string[] names)
        {
            if ((string)request["mode"]!="character" ||
                request.Properties().Any(p=>p.Name is not ("mode" or "action") && !names.Contains(p.Name)) ||
                request["review"] is JToken review && review.Type!=JTokenType.Boolean &&
                (review.Type!=JTokenType.String || (string)review is not ("full" or "portrait" or "turnaround")))
                throw new ArgumentException("shape.character.request: unsupported character field.");
        }

        internal static JObject Inspect(GameObject root,bool includeBindings=false)
        {
            var rig=UnityCharacterRig.Analyze(root);
            var skin=UnityCharacterSkin.Analyze(root,includeBindings);
            var analysis=new JObject { ["rig"]=rig,["skin"]=skin };
            UnityCharacterMotion.Inspect(root,analysis);
            var expressions=UnityCharacterExpressions.For(root);
            if (expressions!=null) analysis["expressions"]=expressions.Inspect(root);
            return analysis;
        }

        // Compact replies are projections of the full checks. Only stable names and
        // paths survive the teardown of an imported asset's temporary instance.
        private static void Compact(JObject analysis)
        {
            if (analysis["expressions"]?["channels"] is JArray channels)
                foreach (JObject channel in channels) channel.Remove("bindings");
            var rig=(JObject)analysis["rig"];
            rig["roles"]=new JArray(((JObject)rig["bones"]).Properties().Select(p=>p.Name));
            rig.Remove("bones");
            foreach (JObject skin in analysis["skin"]["skins"])
            {
                var shapes=(JArray)skin["blendShapes"];
                skin["channels"]=new JArray(shapes.Select(s=>s["name"]));
                skin["active"]=new JArray(shapes.Where(s=>(float?)s["weight"]!=0)
                    .Select(s=>new JObject { ["name"]=s["name"], ["weight"]=s["weight"] }));
                var limits=shapes.Where(s=>(float)s["min"]!=0 || (float)s["max"]!=100)
                    .Select(s=>new JObject { ["name"]=s["name"], ["min"]=s["min"], ["max"]=s["max"] });
                skin["ranges"]=new JArray(limits);
                foreach (string key in new[]{"blendShapes","id","weights","rootBone"}) skin.Remove(key);
            }
        }

        /// <summary>Preview and commit symmetric body ratios, mirrored poses and morph targets together.</summary>
        public static JObject Run(GameObject source,JObject request)=>Run(source,request,null);

        // Internal evidence checks execute inside the same Undo group for trial and commit.
        internal static JObject Run(GameObject source,JObject request,Action<GameObject,JObject> guard)
        {
            if (source==null || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new ArgumentException("shape.character.selection: select a character in Edit Mode.");
            string action=(string)request["action"] ?? "analyze";
            if (action=="palette")
            {
                Fields(request,"renderer","box");
                return new UnityCharacterPigments(source,request).Inspect();
            }
            if (action=="locate")
            {
                Fields(request,"region","minFraction");
                return UnityCharacterSurfaces.Locate(source,request["region"],request["minFraction"]);
            }
            if (action=="texture")
            {
                Fields(request,"renderer","slot","material","rect","includeImage","includeBindings","region","linked");
                var (renderer,slot)=UnityCharacterEdits.ResolveSlot(source,request);
                return UnityTextureRegion.Inspect(source,renderer,slot,request);
            }
            if (action=="selectRoot")
            {
                var picked=UnityCharacterRoot.Select(source,request);
                ClearPreview();
                return picked;
            }
            if (action=="repair")
            {
                ClearPreview();
                return UnityCharacterRepair.Run(source,request);
            }
            if (action=="apply")
            {
                Fields(request,"ticket");
                if (ticket==null || request["ticket"]?.Type!=JTokenType.String ||
                    (string)request["ticket"]!=ticket || source!=selection)
                    throw new InvalidOperationException("shape.character.stale: preview this character again.");
                request=pending;
                guard=pendingGuard;
                string expected=stamp;
                ClearPreview();
                if (expected!=UnityCharacterMotion.Stamp(source,request))
                    throw new InvalidOperationException("shape.character.changed: preview the updated selection.");
            }
            else if (action=="analyze")
            {
                Fields(request,"review","includeBindings","compact","headBranches");
                if (request["headBranches"]!=null && request["headBranches"].Type!=JTokenType.Boolean)
                    throw new ArgumentException("shape.character.hair: expected boolean headBranches.");
                if (request["includeBindings"]!=null && request["includeBindings"].Type!=JTokenType.Boolean)
                    throw new ArgumentException("shape.character.bindings: use a boolean includeBindings.");
            }
            else if (action=="edit" || action=="preview")
            {
                Fields(request,"edits","review","maxDisplacement","compact","motionCheck","retargetArms");
                ClearPreview();
            }
            else throw new ArgumentException("shape.character.action: expected analyze, locate, palette, texture, selectRoot, preview, repair, edit, apply or save on an existing character.");
            if (request["compact"]!=null && request["compact"].Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.character.compact: use a boolean compact.");
            bool compact=(bool?)request["compact"]==true;
            if (compact && (bool?)request["includeBindings"]==true)
                throw new ArgumentException("shape.character.compact: detailed bindings require a full response.");
            bool edit=action!="analyze",trial=action=="preview";
            if (edit && AnimationMode.InAnimationMode())
                throw new InvalidOperationException("shape.character.animation: exit animation preview before editing.");
            float? maximum=null;
            if (request["maxDisplacement"] is JToken limit)
            {
                if (limit.Type is not (JTokenType.Float or JTokenType.Integer) ||
                    !float.IsFinite((float)limit) || (float)limit<=0)
                    throw new ArgumentException("shape.character.limit: use a positive finite distance.");
                maximum=(float)limit;
            }
            bool asset=EditorUtility.IsPersistent(source);
            if (asset && (!PrefabUtility.IsPartOfPrefabAsset(source) || source.transform.parent!=null))
                throw new ArgumentException("shape.character.asset: select the top-level model or prefab.");
            if (!asset) UnityModelEdit.RequireScene(source);
            var oldSelection=Selection.objects;
            var result=new JObject { ["mode"]="character",["action"]=action,["source"]=source.name,
                ["asset"]=asset,["accepted"]=true,["applied"]=false };
            bool keep=false;
            UnityCharacterPoseState pose=null;
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            try
            {
                var root=source;
                if (asset)
                {
                    root=(GameObject)PrefabUtility.InstantiatePrefab(source);
                    Undo.RegisterCreatedObjectUndo(root,"Instantiate character");
                }
                var analysis=Inspect(root,(bool?)request["includeBindings"]==true);
                if (!edit && (bool?)request["headBranches"]==true)
                    analysis["headBranches"]=UnityCharacterEdits.HeadBranches(root);
                result["analysis"]=analysis;
                if (!edit && !asset && UnityCharacterRoot.Hint(source) is JObject hint) result["rootHint"]=hint;
                guard?.Invoke(root,result);
                if (edit)
                {
                    if (!(bool)analysis["skin"]["valid"])
                        throw new ArgumentException("shape.character.skin: inspect invalid bone bindings or weights first.");
                    if (request["edits"] is not JArray edits || edits.Count<1 || edits.Count>32)
                        throw new ArgumentException("shape.character.limit: supply 1 to 32 character edits.");
                    UnityCharacterArms.CheckRequest(request["retargetArms"],edits);
                    bool retarget=(bool?)request["retargetArms"]==true;
                    bool pigment=edits.Count==1 && edits[0] is JObject item && (string)item["kind"]=="vertexTint";
                    if (pigment && (asset || action=="edit" || request["motionCheck"]!=null))
                        throw new ArgumentException("shape.character.palette: preview one scene instance without motionCheck, then apply its ticket.");
                    bool skeletal=!pigment && edits.Any(e=>e is not JObject || (string)e["kind"] is not ("blendShape" or "wardrobe" or "expression" or "tint"));
                    if (skeletal && !(bool)analysis["rig"]["valid"])
                        throw new ArgumentException("shape.character.rig: resolve conflicting or missing bone mappings first.");
                    var geometry=new UnityCharacterGeometry(root);
                    var check=request["motionCheck"] is JToken options ? UnityCharacterMotion.Prepare(root,options,edits,retarget) : null;
                    UnityCharacterReview.PaintCheck paint=null;
                    if (edits.Count==1 && edits[0] is JObject change &&
                        (string)change["kind"]=="tint" && change["patch"] is JObject patch && patch["viewLimits"]!=null)
                    {
                        var (target,slot)=UnityCharacterEdits.ResolveSlot(root,change);
                        paint=new UnityCharacterReview.PaintCheck(target,slot,patch["viewLimits"]);
                    }
                    void BeforeWrite()
                    {
                        if (!asset) pose=new UnityCharacterPoseState(root,trial,retarget);
                    }
                    if (pigment)
                    {
                        var tint=(JObject)edits[0];
                        var palette=new UnityCharacterPigments(root,tint);
                        paint=palette.Review(tint);
                        BeforeWrite();
                        result["changes"]=new JArray(palette.Apply(tint,geometry));
                        // A procedural driver may still own the previous Mesh and its color array.
                        result["meshReplacement"]=new JObject {
                            ["scope"]="sceneInstance", ["checkCachedReferences"]=true,
                            ["survivesRebuild"]=false, ["runtimeVerified"]=false
                        };
                        // Reuse only the original preview request. Never transfer approval or
                        // silently drop a caller's non-serializable postcondition.
                        if (!trial && guard==null) result["intent"]=request.DeepClone();
                    }
                    else result["changes"]=UnityCharacterEdits.Apply(root,edits,BeforeWrite);
                    if (retarget)
                        result["retargetArms"]=UnityCharacterArms.Apply(root,(float)edits[0]["factor"]);
                    result["verification"]=geometry.Verify(maximum,pigment || edits.All(e=>(string)e["kind"]=="tint"));
                    if (paint!=null)
                    {
                        var comparison=UnityCharacterReview.Capture(root,"turnaround",candidate:root,
                            includeImage:trial && request["review"]?.Type==JTokenType.Boolean && (bool)request["review"],paint:paint,
                            frontAxis:paint.FrontAxis);
                        if (pigment) comparison["frontAxis"]=paint.FrontAxis;
                        result["patchReview"]=comparison;
                        if (!(bool)comparison["passed"])
                        {
                            if (!trial) throw new InvalidOperationException(pigment
                                ? "shape.character.palette: rendered changes failed the approved view limits."
                                : "shape.character.texture: visible change outside approved limits.");
                            result["ready"]=false;
                        }
                    }
                    if (analysis["animators"]!=null)
                        result["verification"]["animation"]="editorPoseOnly";
                    if (check!=null)
                    {
                        var (outcome,passed)=check();
                        result["motionCheck"]=outcome;
                        if (!passed)
                        {
                            if (!trial)
                                throw new InvalidOperationException("shape.character.motion: failed retention, displacement or contact check.");
                            result["ready"]=false;
                        }
                    }
                    var after=Inspect(root);
                    if (skeletal && !(bool)after["rig"]["valid"])
                        throw new InvalidOperationException("shape.character.rig: edit introduced a skeleton conflict.");
                    if (!(bool)after["skin"]["valid"])
                        throw new InvalidOperationException("shape.character.skin: edit invalidated skinning.");
                    result["after"]=after;
                    guard?.Invoke(root,result);
                }
                if (compact)
                {
                    result["compact"]=true;
                    Compact(analysis);
                    if (result["after"] is JObject updated) Compact(updated);
                }
                if (result["patchReview"]==null || request["review"]?.Type!=JTokenType.Boolean)
                    UnityCharacterReview.Attach(root,request["review"],result);
                if (edit && !trial)
                {
                    Undo.SetCurrentGroupName("SceneReplay character edit");
                    Selection.activeGameObject=root;
                    result["applied"]=true;
                    keep=true;
                }
            }
            finally
            {
                try
                {
                    Undo.FlushUndoRecordObjects();
                    if (keep) Undo.CollapseUndoOperations(group);
                    else
                    {
                        Undo.RevertAllDownToGroup(group);
                        pose?.Restore();
                    }
                }
                finally
                {
                    if (!keep && !Selection.objects.SequenceEqual(oldSelection)) Selection.objects=oldSelection;
                    Undo.IncrementCurrentGroup();
                }
            }
            if (trial && (bool?)result["ready"]!=false)
            {
                stamp=UnityCharacterMotion.Stamp(source,request);
                pending=(JObject)request.DeepClone();
                pendingGuard=guard;
                selection=source;
                result["ticket"]=ticket=Guid.NewGuid().ToString("N");
            }
            return result;
        }
    }
}
