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

- Use a single patch per transaction. The operation multiplies RGB bytes in the selected region. The optional `near` match uses a per-channel tolerance of 0–255, default zero. Omit both fields to process all eligible texels. Alpha bytes never change. By default zero-alpha texels are skipped. Set `includeZeroAlpha:true` only after confirming that the shader uses alpha for data such as emission.
- A positive `maxPixels` bounds the number of changed base-level texels. A stale digest, empty change, unexpected slot, conflicting VRM expression or material property block prevents the write. A private copy replaces only the selected material's base map. Normal, metallic, occlusion, separate shade and other maps remain bound to their previous assets, even when a shade property shared the old base map.
- `viewLimits` requires graphics. View rectangles use **[left, top, width, height]** in each 512 × 512 turnaround pane. An empty object protects a whole view. Omitted views report metrics without enforcing a limit. For discovery, use a full-pane rectangle with a minimum of one changed pixel on the intended view. Review the heat map, then set the allowed windows and preview again. The same badge may be visible from a side view. Keep unrelated views protected.
- A pixel counts when any RGB channel changes by at least 8/255. `minChanged` counts pixels inside a window and `maxOutside` caps changes outside it. Both default to zero. Inspect `changes[0].patch` and `patchReview.metrics`. With view limits and `review:true`, `patchReview.imageBase64` contains baseline, candidate and difference rows. A failed limit returns `ready:false` without a ticket. A failure on write rolls back the operation.

## Apply and save

Keep the same selection. Send `{"mode":"character","action":"apply","ticket":"<ticket>"}` once. Undo restores the original material. On the resulting live instance use `{"mode":"character","action":"save"}` to create a separate Prefab variant and material asset. The verified texture is saved as a private subasset. Reopen and compare using `{"mode":"character","action":"compare","candidate":"Assets/…/Character.prefab","includeImage":true}`. Check the digest on both assets.

The supported target is a resident sRGB 2D base map at full resolution up to 4096 × 4096. GPU readback handles non-readable textures without changing the importer. The output is RGBA32 with regenerated mipmaps when applicable. Allow extra memory for the uncompressed copy. Base-level protection does not imply unchanged filtering at a distance. UV reuse, animation and lighting can expose other changes. The checks cover the current pose and listed views. They cannot identify arbitrary semantic regions from a screenshot or certify an arbitrary rendering pipeline.

Repeat an unchanged capture before relying on a tight view limit. A shader or pose can vary between frames even when both texture digests match. Investigate changes outside the window before approving. Never widen a window solely to make a test pass.

## Reproduce the paired trial

Use a disposable Unity 2022.3 project with the SceneReplay packages, Newtonsoft JSON and a graphics device. Import authorized source models with their materials and importers. Copy the four scripts from `tools/fixtures` named NativeAtlas, CheckedAtlas, AtlasTrial and AtlasVariantTrial to the disposable project's `Assets/Editor`. Create a private `atlas-cases.json` beside its Assets directory.

```json
[{"asset":"Assets/MyCharacter.fbx","renderer":"Body","slot":1}]
```

Run Unity in batch mode with `-quit -projectPath <copy> -executeMethod AtlasTrial.Run`. Repeat with `AtlasVariantTrial.Save` and `AtlasTrial.Reedit` in separate processes. Reedit verifies the saved variant, runs the same edit again on fresh instances of that variant in reversed planner order, undoes it and checks the original and saved files again. Use `AtlasVariantTrial.Restore` instead for a readback without edits. These steps create variant assets, local evidence and screenshots. Do not run them on production projects. The paired timing uses the central half of both axes and skips zero-alpha texels for both implementations. The separate persistence trial accepts an optional per-case `includeZeroAlpha` for packed shaders. It exercises only SceneReplay. See the [roadmap](../../ROADMAP.md#current-work) for cost boundaries.
