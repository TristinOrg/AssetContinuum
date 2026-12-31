# Edit a rigid Bob assembly in Unity

Use this when a trusted Bob recipe can regenerate an assembly and a Unity scene already contains work you want to keep. Ordinary FBX, VRM and mesh editing do not need Bob. No scripts run on import.

## Configure once

Install Bob 1.3.3 separately. Start Unity 2022.3 with these environment variables inherited from the launching shell. A running Hub may have an older environment. Use an approved local folder outside Assets. Restrict its write permissions to trusted authors. A pipe is executable input. SceneReplay does not sandbox Bob.

```powershell
$env:SCENEREPLAY_BOB = 'D:\Softwares\Bob\bob.exe'
$env:SCENEREPLAY_BOB_RECIPES = (Resolve-Path .\Samples\bob).Path
```

An absolute PATH entry also works for the executable. Only approved standalone pairs such as [bench.pipe](../../Samples/bob/bench.pipe) and [bench.json](../../Samples/bob/bench.json) are supported. No Python, includes, remote dependencies, arbitrary command lines or output paths are required. Generate self-contained recipes from your own tools separately. Archive the exact pair in your source control. The binding records hashes and settings, not a backup of the sources.

## Use the existing agent

Send these JSON bodies through the existing model agent (the JSON argument of `scenereplay_agent`) or `UnityModelAgent.Run(selection,json)`. Clear the selection to create. Use Edit Mode in a saved, ordinary scene.

```json
{"mode":"bob","action":"capabilities"}
```

```json
{"mode":"bob","action":"preview","recipe":"bench","review":true}
```

Check `parts`, `changed`, `size`, `revision` and the PNG preview. Copy the same request with `action` changed to `apply` and append `ticket` from the latest preview. Preserve all other fields and their order. The process regenerates the candidate, rechecks the output and selection, then mutates the scene in one Undo group. Inspect the returned `instanceId` or select the generated root in the Hierarchy. A new preview replaces the prior ticket. Restarting the editor invalidates tickets.

```json
{"mode":"bob","action":"inspect"}
```

```json
{"mode":"bob","action":"preview","values":{"legWidth":0.10},"locked":["seat","leftBack","rightFront","rightBack"]}
```

Expect only `leftFront` in the delta. Apply and save the scene. Change the seat's material manually, restart Unity and select the assembly. Preview `{"mode":"bob","action":"preview","values":{"length":3}}`. The existing material and leg width should survive. To add supports in a private copy, append these declarations and add `"additions":["midFront","midBack"]` to the sidecar before previewing the length change.

```text
midFront = box(0.06,0.06,0.42,at=(0,-0.15,0.21))
midBack = box(0.06,0.06,0.42,at=(0,0.15,0.21))
```

## Recipe contract

- Use stable, unique ASCII identifiers. Emit one named solid per independently addressable element. Avoid arrays merged into a single OBJ object. Plain names use six-digit sRGB from `colors`, default `aaaaaa`. For multiple elements on one rigid part, use `part__RRGGBB__element`. Keep the entire label stable. Color changes in these names count as renames. RGB is stored in vertex colors and material slots sorted by RGB. The built-in review renderer uses the first material for each renderer. Inspect scene materials with a Unity camera.
- Supply `parameters` (empty object for a fixed recipe). Each numeric Bob control declares `min`, `max`, `default` and `objects` containing exact OBJ labels. `description` may describe semantics and units. Only controls with a positive `step` participate in search. Author symmetric relationships by driving both sides from one scalar and declaring both labels. Bounds constrain the scalar. A list of affected labels does not prove symmetry.
- One scene child per part, identity local transforms, metres. The adapter maps Bob (X,Y,Z) to Unity (X,Z,Y), reverses triangle winding, skips zero-area triangles and calculates flat normals. It expects Bob's plain position-only OBJ faces with positive indices and fan-compatible polygons. No arbitrary OBJ, smoothing groups, PBR or texture round trip.
- Regeneration checks named element geometry and paint even inside a changed part. Existing IDs cannot disappear. Any undeclared change fails. Exclude external children, rigging, colliders, UVs, blend shapes, Prefab instances and edited geometry. Continue to use the existing character or mesh workflow for those assets. Save the scene to persist the passive binding. `inspect` works without Bob. `intent` is a portable preview request and carries no approval.
- Timeout is 20 seconds per process by default (1–120). Interactive waits support cancellation. C# callers can pass a cancellation token to `UnityBob.Run`. No import hooks or long-running service. Failed trials dispose temporary meshes and process folders. A failed apply reverts its Undo group.

## Fit a candidate

Use the existing `vision/capture` reference of a separate target, or provide calibrated square foreground PNGs in base64. All views share the same centre in model coordinates and square span in metres. Never recapture or align the target to each candidate. The following is a template. Replace the placeholders with masks.

```json
{
  "mode":"bob","action":"preview","recipe":"bench","search":true,
  "resolution":160,"budget":9,"review":true,
  "reference":{"center":[0,0.24,0],"span":3.6,
    "views":{"front":"<png>","right":"<png>","top":"<png>"}},
  "holdout":"top","region":{"view":"front","rect":[0.05,0.54,0.95,0.59]}
}
```

Keep at least two of front, right and top in training. The built-in oblique view is `iso`. An additional `back` mask requires `holdout:"back"` and a right view. Back uses the reverse front camera and cannot steer the search. Use 128–512 pixels for scoring. The optional fixed region uses normalized left, bottom, right and top, with at least eight target pixels. Remove it when not needed.

Search starts from saved values or defaults. Do not include `values` during search. The budget includes the initial generation (1–24). Residuals on projected part bounds prioritize eligible controls. Try both step directions and the original default, keep only improvements and stop when a round cannot improve. A local region cannot buy a lower global training score. Changed elements must stay within a factor of two of their starting signed volume. This heuristic assumes closed solids and cannot prove manifoldness or detect every deceptive shape. A clipped or regressed holdout rejects the result. Preview never writes the proposed winner to the live model.

Scores describe projected occupancy. They cannot certify facial expression, interior detail, texture, lighting, physical plausibility or animation. Review failures with a real camera and an independent view.

## Reproduce validation

Set `SCENEREPLAY_TEST_BOB` to the absolute CLI path before running `python tools/test_unity.py --editor <Unity.exe> --graphics --agent-smoke`. The local integration test builds its own temporary assembly. Without that variable the package tests do not launch Bob.
