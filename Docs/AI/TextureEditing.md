# Local character texture edits

Use the existing Unity model agent in Edit Mode on a skinned character instance or its top-level asset. No Bob installation is required. Work on imported Unity materials. Keep the creation source separately.

## Inspect a slot

Start with `{"mode":"character","action":"analyze","compact":true}`. Read the renderer path, slot index and exact current material name from the chosen skin. Use `.` for the root. Substitute the values for your model in the following requests.

```json
{
  "mode":"character","action":"texture","renderer":"Body","slot":1,
  "material":"Cloth","includeBindings":true,"includeImage":true
}
```

Read the shader, property names, tiling, offset, dimensions, alpha counts, mean RGB over nonzero-alpha texels and full base-level `digest`. A crop changes only the statistics and thumbnail. Optional `rect` uses integer **[left, bottom, width, height]** in full-resolution texture pixels. The thumbnail shows at most 256 pixels per side. Scale coordinates back to the original and account for the image origin.

`bindings` lists material properties on renderers under this root that reference the same texture object. Check `bindingsTruncated` at 256 entries. These are asset references, including inactive objects. A property block may override the effective rendering. Identical data in separate textures does not count as a shared reference.

## Locate an anatomical region

```json
{"mode":"character","action":"locate","region":"feet","minFraction":0.9}
```

Choose `head`, `eyes`, `torso`, `arms`, `hands`, `legs` or `feet`. Start without the optional fraction to see every candidate. All three vertices must have a unique dominant influence directly mapped to that region. Hands include fingers, feet include toes, arms include hands and legs include feet. The fraction is the matching triangle count divided by the submesh triangle count. A high fraction can isolate a dedicated slot. It says nothing about screen area or whether the feet wear shoes.

The result lists eligible visible skinned slots with UV0 and a texture. Check `unfilteredCount`, hints and rig issues. If `status` is `ambiguous` or `none`, inspect the alternatives or stop. Never assume the first row is the intended garment. Even a single result requires review. Copy only the chosen `renderer`, `slot` and `material` into a texture query. Re-query every asset separately.

## Coordinate multiple maps

The following example assumes a confirmed metallic/smoothness texture with smoothness in alpha. Use the active shader to identify the property. Some shaders expose unused aliases or sample a different UV set. A binding alone cannot establish shader behavior.

```json
{
  "mode":"character","action":"texture","renderer":"Body","slot":1,
  "material":"Cloth","region":"feet","includeImage":true,
  "linked":["_MetallicGlossMap","_OcclusionMap"]
}
```

Inspect `region.eligibleTexels`, `region.overlapTexels` and `maskBase64`. White marks eligible texels, red marks overlap with protected triangles and black marks excluded pixels. The mask thumbnail uses the inspection crop. Region counts and bounds cover the whole map. An empty region has no usable rectangle. Use the returned `region.rect` or a smaller intersection. Supply current digests from the same inspection.

```json
{
  "mode":"character","action":"preview","review":true,
  "edits":[{"kind":"tint","renderer":"Body","slot":1,"material":"Cloth",
    "patch":{
      "region":"feet","maskDigest":"<region.maskDigest>","rect":[40,80,320,160],
      "digest":"<digest>","maxPixels":20000,"multiply":"#6198EE",
      "linked":[
        {"property":"_MetallicGlossMap","digest":"<linked._MetallicGlossMap.digest>","channel":"a","factor":0.65},
        {"property":"_OcclusionMap","digest":"<linked._OcclusionMap.digest>","channel":"g","factor":0.9}
      ],
      "viewLimits":{"front":{"rect":[0,358,512,154],"minChanged":8},"back":{"rect":[0,358,512,154],"minChanged":8}}
    }
  }]
}
```

Use actual asset coordinates, pixel budgets and visible windows. Region masks require untransformed UV0. Unit tiles and bounded Repeat are supported. Mixed triangles block changes in their footprint, including a sampling margin. Atlas borders remain protected. Tiny islands can lose all coverage. A changed mask, no eligible change or an incompatible linked operation rejects the transaction.

| Explicit property | Operation on stored bytes |
|---|---|
| `_ShadeTex`, `_ShadeTexture`, `_ShadeMultiplyTexture`, `_EmissionMap`, `_EmissiveColorMap` | Supply only property and digest. Apply the same RGB multiply, preserving alpha. A color map shared with the base keeps that shared reference on the copy. |
| `_MetallicGlossMap`, `_MetallicSmooth` | Choose one channel, `r` or `a` |
| `_MaskMap` | Choose `r`, `g` or `a` |
| `_OcclusionMap` | `g` |
| `_AO`, `_ShadingShiftTex` | `r` |
| `_SpecGlossMap` | `a` |

Use one scalar factor from 0 to 2 per data property. This scales the selected stored channel with rounding and clamping. Confirm color space and packing before editing. Factors do not imply a physical reflectance change of the same magnitude. Normal maps are excluded. Only texels whose corresponding base RGB actually changed participate. A half- or quarter-sized map requires all 4 or 16 corresponding base texels to change. Review `skippedPartial` and each before/after digest. A linked map must have the same UV transform and wrap as the base. Up to three additional properties are allowed, with a conservative budget of base width × height × property count including the base of at most 16,777,216 texels. Include only the properties you intend to replace.

## Preview a bounded edit

This example uses a hypothetical 1024 × 1024 atlas. Pick the texture rectangle and view windows from the actual model. Replace the digest with the value returned by inspection.

```json
{
  "mode":"character","action":"preview","review":true,
  "edits":[{
    "kind":"tint","renderer":"Body","slot":1,"material":"Cloth",
    "patch":{
      "digest":"<digest>","rect":[480,640,64,64],
      "multiply":"#FFAA44","near":"#E8E8E8","tolerance":48,"maxPixels":1500,
      "viewLimits":{
        "front":{"rect":[240,100,32,48],"minChanged":4,"maxOutside":0},
        "yaw90":{},"back":{},"yaw270":{}
      }
    }
  }]
}
```

- Use a single patch per transaction. The operation multiplies RGB bytes in the selected region. The optional `near` match uses a per-channel tolerance of 0–255, default zero. Omit both fields to process all eligible texels. Base-map alpha bytes never change. By default zero-alpha texels are skipped. Set `includeZeroAlpha:true` only after confirming that the shader uses alpha for data such as emission.
- A positive `maxPixels` bounds the number of changed base-level texels. A stale digest, empty change, unexpected slot, conflicting VRM expression or material property block prevents the write. Without `linked`, a private copy replaces only the selected material's base map. Normal, metallic, occlusion, separate shade and other maps remain bound to their previous assets, even when a shade property shared the old base map.
- `viewLimits` requires graphics. View rectangles use **[left, top, width, height]** in each 512 × 512 turnaround pane. An empty object protects a whole view. Omitted views report metrics without enforcing a limit. For discovery, use a full-pane rectangle with a minimum of one changed pixel on the intended view. Review the heat map, then set the allowed windows and preview again. The same badge may be visible from a side view. Keep unrelated views protected.
- A pixel counts when any RGB channel changes by at least 8/255. `minChanged` counts pixels inside a window and `maxOutside` caps changes outside it. Both default to zero. Inspect `changes[0].patch` and `patchReview.metrics`. With view limits and `review:true`, `patchReview.imageBase64` contains baseline, candidate and difference rows. A failed limit returns `ready:false` without a ticket. A failure on write rolls back the operation.

## Apply and save

Keep the same selection. Send `{"mode":"character","action":"apply","ticket":"<ticket>"}` once. Undo restores the original material. On the resulting live instance use `{"mode":"character","action":"save"}` to create a separate Prefab variant and material asset. The verified texture is saved as a private subasset. Reopen and compare using `{"mode":"character","action":"compare","candidate":"Assets/…/Character.prefab","includeImage":true}`. Check the digest on both assets.

The supported target is a resident sRGB 2D base map at full resolution up to 4096 × 4096. GPU readback handles non-readable textures without changing the importer. The output is RGBA32 with regenerated mipmaps when applicable. Allow extra memory for the uncompressed copy. Base-level protection does not imply unchanged filtering at a distance. UV reuse, animation and lighting can expose other changes. The checks cover the current pose and listed views. They cannot identify arbitrary semantic regions from a screenshot or certify an arbitrary rendering pipeline.

To check a saved result, supply the approved `viewLimits` on `action:"compare"` with the original selected. Guarded previews and comparisons use fixed pixel centers. Ordinary display captures retain 4× MSAA, so their counts need separate baselines. `passed` reports raw window budgets. `controlMetrics` measures the unchanged baseline against itself. `verified` requires both passing budgets and zero control changes at the threshold in every guarded view. No noise is subtracted. A shader or pose can vary between frames even when both texture digests match. Investigate changes outside the window before approving. Never widen a window solely to make a test pass.

## Compare poses and lighting

Select the original character. Use one request per approved time and lighting setup. Keep the same windows across light changes for that pose. Four turnaround views are rendered. Only the views named in `viewLimits` gate approval.

```json
{
  "mode": "character",
  "action": "compare",
  "candidate": "Assets/Variants/Candidate.prefab",
  "pose": {"clip": {"path": "Assets/Animations/Walk.fbx", "name": "Walk"}, "seconds": 0.3},
  "frontAxis": "+z",
  "lighting": "warm",
  "requireLightResponse": true,
  "viewLimits": {
    "front": {"rect": [0, 256, 512, 256], "minChanged": 8, "maxOutside": 0},
    "yaw90": {"rect": [0, 256, 512, 256], "minChanged": 8, "maxOutside": 0},
    "back": {"rect": [0, 256, 512, 256], "minChanged": 8, "maxOutside": 0},
    "yaw270": {"rect": [0, 256, 512, 256], "minChanged": 8, "maxOutside": 0}
  },
  "includeImage": true
}
```

- `pose` requires turnaround, one enabled Animator per subject, and a skeletal clip that binds to both. Use the exact name for multi-clip assets. Sample within the clip duration. The isolated graph ignores root travel, IK and events. Clips with material, visibility, object reference or BlendShape tracks are rejected. Each sample gets its own shared frame. Full controller playback and contact evaluation remain separate checks.
- `frontAxis` defaults to `auto`. If the rig lacks reliable shoulder or foot mappings, specify the authored local `+x`, `-x`, `+z` or `-z` once for both rows and the control. Confirm the front view before approving budgets.
- `lighting` accepts `studio` (default), `warm` and `cool`. A guarded request can require a second, contrasting light rig with `requireLightResponse`. The probe checks the same baked geometry. For each guarded view, `baselineLightPixels` and `candidateLightPixels` count pixels where any RGB channel moved by at least 8 of 255 inside the rectangle, or across the view if no rectangle was supplied. Each count must be positive for `lightResponsive`. Without response, `passed` can still be true but `verified` will be false. A response somewhere in a window cannot certify a specific shader channel. For project shaders driven by a known scalar, see [Compare project shader states](#compare-project-shader-states).
- For two procedural objects already posed by trusted project code in Edit Mode, call `UnityCharacterComparison.CompareGuarded(original, candidate, limits, lighting: "warm", includeImage: true, requireLightResponse: true, frontAxis: "+x")`. This read-only overload requires neither a generated prefab nor a controller.
- To repeat the matrix in an isolated project after `AtlasVariantTrial.Save`, copy `tools/fixtures/AtlasLightingTrial.cs` into `Assets/Editor`. Put an array in `lighting-cases.json` at the project root. Each item has `index` into `atlas-results.json`, `limits` containing the view budgets above, optional `requireLightResponse`, and `samples` containing objects with `pose` as above, optional per-sample `limits` and boolean `image`. Run `-executeMethod AtlasLightingTrial.Run` with graphics enabled. Inspect `lighting-results.json` and any requested PNGs locally. Save the evidence before repeating.

### Compare project shader states

Use this Editor C# call on two characters at the same animation time. For example, the included Character study shader can switch between tint and vertex colors. This example protects the entire front and back views. Use a reviewed rectangle and a change budget for an intentional local edit.

```csharp
var limits = Newtonsoft.Json.Linq.JObject.Parse("{'front':{},'back':{}}");
var report = SceneReplay.Unity.Editor.UnityCharacterComparison.CompareShaderStates(
    original, candidate, limits, "_Detail", 0f, 1f, includeImage: true);
bool accepted = (bool)report["verified"];
```

Supply one scalar uniform from your shader and two distinct finite values. The preview overrides the renderer block and any existing per-slot blocks on the baked copies. It keeps the camera and lights fixed and leaves the source objects, shared materials and shader globals alone. It cannot drive keywords or game logic. Compare at least one pair against actual project renders before relying on a new uniform.

- The first state uses the top-level `metrics`, `passed`, `controlMetrics` and optional `imageBase64`. Read the same fields in `alternate` for the second state.
- Require top-level `verified`. Both states must meet the same limits and have stable original-to-original controls. Both subjects and the control must respond in every guarded region. Check `shaderResponsive`, `controlResponsive`, `baselineResponsePixels` and `candidateResponsePixels`. An unused uniform on an otherwise static shader will fail this test.
- A response measures pixel differences. It cannot identify the cause of a change in a time-dependent shader. Freeze unrelated motion and confirm that the selected property represents the intended effect.

## Edit vertex colors

### Find a rigid part when a joint has the same name

On an ordinary hierarchy without AssetContinuum bindings, keep the same selected root for both queries. Replace `Lens` with the exact node name.

```json
{"mode":"parts","where":{"exactName":"Lens"}}
```

```json
{"mode":"scene","action":"inventory","kind":"static","exactName":"Lens","expectedCount":1}
```

Match the single static row's `id` to exactly one entry in `parts`. Use its `path` as `renderer` below. A parent joint and its mesh child can have identical names. Never take the first match by order. Stop on incomplete results, ambiguity or mismatched IDs. Bound models can use semantic part IDs instead of scene IDs. After a reload, repeat both queries and inspect the new palette before previewing. For a skinned mesh, use the renderer paths from character analysis.

### Inspect and preview

In Edit Mode select one scene instance. For a shader driven by mesh colors, request `{"mode":"character","action":"palette","renderer":"Coat"}`. Specify a unique renderer path relative to the selection, or `.` for the root. Inspect `revision`, `vertices`, `distinct` and the 64 most frequent entries in `colors`. Each entry gives its `rgb`, vertex `count` and mesh-local `min` and `max` positions.

If the same color appears on both sleeves, first check the coordinate ranges. To inspect only one side, add e.g. `"box":{"min":[0.1,0,-1],"max":[1,2,1]}` to the palette request. The bounds include both endpoints and use original mesh coordinates before skinning. Check `selectedVertices` and the new per-color counts. `vertices` still counts the entire mesh. Copy the same box into the `vertexTint` edit below and use the **boxed** revision and count. The revision binds the box and renderer path as well as mesh and skin content. Swapping sides requires a fresh inspection even with identical counts. Omit the box in both calls for the entire renderer.

```json
{
  "mode": "character", "action": "preview", "review": true,
  "edits": [{
    "kind": "vertexTint", "renderer": "Coat",
    "revision": "replace-with-palette-revision",
    "from": "#304513", "to": "#527893", "expectedCount": 8,
    "frontAxis": "+z",
    "viewLimits": {
      "front":  {"rect": [0,88,512,172], "minChanged": 10, "maxOutside": 0},
      "yaw90":  {"rect": [0,88,512,172], "maxOutside": 0},
      "back":   {"rect": [0,88,512,172], "maxOutside": 0},
      "yaw270": {"rect": [0,88,512,172], "maxOutside": 0}
    }
  }]
}
```

- Every exact RGB match within the requested range changes. Alpha and the shared source mesh stay intact. If the range still includes unrelated matches, narrow it or stop. A triangle can interpolate a changed vertex color beyond the box. Use the view limits to check visible spill.
- Read `meshReplacement` on preview and apply. The scene instance gets a private mesh. A facial driver can keep writing to the old mesh while the new eye color looks correct. Compare neutral, blink, speech and return frames on the displayed mesh. Verify both movement and color, then repeat on a fresh instance.
- Save the successful apply's `intent` locally. Select the rebuilt character and submit that object as a new preview. Check the target, counts and frames before approving its new ticket. If the revision changed, inspect the palette again. A C# guard cannot be serialized, so guarded calls omit the intent. For automatic persistence, integrate the change upstream of driver construction in the project's own build process. AssetContinuum does not rewrite that source.
- The optional windows above use example top-left pixel rectangles in four 512 × 512 views. Inspect the actual pose and `patchReview` before approval. Omit `frontAxis` when omitting `viewLimits`. A failed preview issues no usable ticket. Apply a ready preview to the same selection with `{"mode":"character","action":"apply","ticket":"replace-with-preview-ticket"}`. The checked apply repeats the budgets and rolls back on failure. Re-preview after changes. Use Unity Undo to revert an accepted instance edit.
- Use a single edit on a readable RGBA32 mesh with at most one million vertices, skinned or rigid. Static batches and additional rigid vertex streams are unsupported. This workflow excludes direct edits, asset saves and `motionCheck`. For a procedural actor, test runtime mesh rebuilding separately. A single pose cannot validate blinks, speech or motion.

## Reproduce the paired trial

Use a disposable Unity 2022.3 project with the AssetContinuum packages, Newtonsoft JSON and a graphics device. Import authorized source models with their materials and importers. Copy the four scripts from `tools/fixtures` named NativeAtlas, CheckedAtlas, AtlasTrial and AtlasVariantTrial to the disposable project's `Assets/Editor`. Create a private `atlas-cases.json` beside its Assets directory.

```json
[{"asset":"Assets/MyCharacter.fbx","renderer":"Body","slot":1}]
```

Run Unity in batch mode with `-quit -projectPath <copy> -executeMethod AtlasTrial.Run`. Repeat with `AtlasVariantTrial.Save` and `AtlasTrial.Reedit` in separate processes. Reedit verifies the saved variant, runs the same edit again on fresh instances of that variant in reversed planner order, undoes it and checks the original and saved files again. Use `AtlasVariantTrial.Restore` instead for a readback without edits. These steps create variant assets, local evidence and screenshots. Do not run them on production projects. The paired timing uses the central half of both axes and skips zero-alpha texels for both implementations. The separate persistence trial accepts an optional per-case `includeZeroAlpha` for packed shaders. It exercises only AssetContinuum. See the [roadmap](../../ROADMAP.md#current-work) for cost boundaries.

## Reproduce the region and maintenance checks

- For semantic selection, add `AtlasRegionTrial.cs` to the disposable project's Editor folder. Put one or more objects like `{"asset":"Assets/Character.vrm","region":"feet","minFraction":0.9}` in a JSON array in `regions.json`. Run `AtlasRegionTrial.Run`. Include the optional `includeZeroAlpha` only for verified packed data. The default minimum front change is eight pixels. This exercise checks identification, preview, commit and Undo.
- For persisted maps, put the region cases in `atlas-cases.json` instead. Add optional `linked` entries as in the preview, omitting digests. Set `compareLimits` to the approved view windows for reload validation. Run `AtlasVariantTrial.Save` and then `AtlasVariantTrial.Restore` in different Editor processes. These scripts read the current digests and require a unique selector.
- For the maintenance pair, add `NativeAtlasStore.cs` and `AtlasMaintenanceTrial.cs` alongside the four paired-trial scripts. Start from a fresh copy with exactly one explicit renderer and slot case. Run `AtlasMaintenanceTrial.Run` four times in separate Editor processes. Set `reverse:true` on the second project to swap arm order. Both paths maintain their own chain of three saved variants. The second round introduces a late material override and requires rejection before retry. The fourth reload checks every version. The paired maintenance trial concerns a simple base-map edit. It does not benchmark the extra semantic or multi-map features.
- Keep both `history-*.jsonl` journals and the project together until the last verification. After an interruption, repeat the same command. A completed arm waits for the missing one. Repeating a finished trial is rejected. Use `python tools/test_unity.py --maintenance-results <copy>` to summarize the local journals. The output excludes asset paths. Failed attempts remain in execution time. The common Editor launch and forced source import are excluded.
- The maintenance rollup splits machine time into `firstAttemptMs` and `retryMs` per arm. A successful retry still costs time. `failedMs` overlaps these buckets and must never be added again. A failed attempt that identifies another source invalidates the comparison. Observed initial, review and rework minutes are reported separately.
- Human effort stays null unless an observer provides `effort.jsonl` in the project root. Use one JSON row per arm (`native`, `checked`) per step (0–3), including the final review. Supply `arm`, `step`, non-overlapping `initialMinutes`, `reviewMinutes`, `reworkMinutes` and an integer `reworks`. Include only observed work. Never infer effort from Git dates, retries or machine duration. Use separate project copies for independent tasks and preserve the original local records.
