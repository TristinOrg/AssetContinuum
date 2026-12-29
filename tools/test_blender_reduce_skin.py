"""Run with blender -b --factory-startup --disable-autoexec --python-exit-code 1 -P tools/test_blender_reduce_skin.py."""
if __name__ == "__main__":
    import sys
    from pathlib import Path
    import bpy
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from blender_reduce_skin import reduce_skin, surface_errors

    size = 8
    points = [[i, j, i * j * .01] for i in range(size) for j in range(size)]
    slots = [[], []]
    for i in range(size - 1):
        for j in range(size - 1):
            a = i * size + j
            b = a + size
            slots[int(i >= 4)].extend([a, b, b + 1, a, b + 1, a + 1])
    source = dict(stamp="test", positions=points, submeshes=slots,
                  uv=[[x / size, y / size] for x, y, _ in points],
                  weights=[[2, x / size, 7, 1 - x / size, 0, 0, 0, 0] for x, _, _ in points])
    active = bpy.context.view_layer.objects.active
    before = len(bpy.data.objects), len(bpy.data.meshes)
    result = reduce_skin(source)
    assert all(result["submeshes"])
    assert sum(map(len, result["submeshes"])) < sum(map(len, slots))
    for p, u, row in zip(result["positions"], result["uv"], result["weights"]):
        assert abs(sum(row[1::2]) - 1) < 1e-6
        assert all(b in (2, 7) for b, v in zip(row[::2], row[1::2]) if v)
    for field in ("blendShapes", "uv1", "colors", "weights1"):
        try:
            reduce_skin(dict(source, **{field: [1]}))
        except ValueError as exc:
            assert field in str(exc)
        else:
            raise AssertionError("Silently dropped " + field)
    for change in (dict(uv=[]), dict(weights=[[0] * 8] * len(points))):
        try:
            reduce_skin(dict(source, **change))
        except ValueError:
            continue
        raise AssertionError("Malformed source accepted")
    assert active == bpy.context.view_layer.objects.active
    assert before == (len(bpy.data.objects), len(bpy.data.meshes))
    print("PASS reduction, two slots, sparse bone IDs, validation and cleanup")

    assert max(r["maxUV"] for r in surface_errors(source, source)) < 1e-5
    shifted = dict(result, uv=[[x + 0.5, y] for x, y in result["uv"]])
    assert all(r["p99UV"] > .45 for r in surface_errors(source, shifted))
    print("PASS face-center material audit")

    thin = dict(positions=[[0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 2]],
                uv=[[0, 0]] * 4, submeshes=[[0, 1, 2, 0, 1, 3]])
    lost = surface_errors(thin, dict(thin, submeshes=[[0, 1, 2]]))[0]
    assert lost["maxDistance"] < 1e-6
    assert lost["sourceVertex"] == 3 and lost["maxMissingDistance"] == 2
    print("PASS missing triangle identified by reverse query")
