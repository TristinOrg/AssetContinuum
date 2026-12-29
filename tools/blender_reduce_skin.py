"""Experimental Blender candidate generator. No asset writes or rig replacement."""
import math
import bpy
from mathutils import Vector
from mathutils.bvhtree import BVHTree
from mathutils.geometry import barycentric_transform
from blender_positions import create


def reduce_skin(payload, ratio=0.5):
    """Use on a Unity triangle mesh with UV0 and at most four weights per vertex.

    weights rows alternate index and weight, padded to four influences.
    Return a candidate for offline verification, never a roundtrip preview.
    """
    if not 0 < ratio < 1 or bpy.context.mode != "OBJECT":
        raise ValueError("Choose a reduction ratio in (0,1) in Object Mode")
    # Unhandled channels cannot follow a change of topology. Never silently strip them.
    supported = {"stamp", "positions", "submeshes", "uv", "weights",
                 "mesh", "renderer", "path", "compact"}
    extra = sorted(payload.keys() - supported)
    if extra:
        raise ValueError("Unsupported reduction fields: " + ", ".join(extra))
    count = len(payload["positions"])
    weights, uv = payload["weights"], payload["uv"]
    if len(weights) != count or len(uv) != count or payload.get("compact"):
        raise ValueError("Expected plain positions, weights and UV0 of equal length")
    if any(len(pair) != 2 or not all(map(math.isfinite, pair)) for pair in uv):
        raise ValueError("Invalid UV0")
    for row in weights:
        if (len(row) != 8 or any(not 0 <= i < 4096 or i != int(i) for i in row[::2])
                or any(not 0 <= v <= 1 for v in row[1::2])
                or abs(sum(row[1::2]) - 1) > 0.001):
            raise ValueError("Invalid skin weights")
    previous = bpy.context.view_layer.objects.active
    objects = []
    try:
        source = create(payload)
        objects.append(source)
        layer = source.data.uv_layers.new()
        for loop in source.data.loops:
            layer.data[loop.index].uv = uv[loop.vertex_index]
        for index in sorted({int(i) for row in weights for i in row[::2]}):
            source.vertex_groups.new(name=str(index))
        for index, row in enumerate(weights):
            for bone, value in zip(row[::2], row[1::2]):
                if value:
                    source.vertex_groups[str(int(bone))].add([index], value, "REPLACE")

        target = source.copy()
        target.data = source.data.copy()
        objects.append(target)
        bpy.context.collection.objects.link(target)
        bpy.context.view_layer.objects.active = target

        def apply(modifier):
            if "FINISHED" not in bpy.ops.object.modifier_apply(modifier=modifier.name):
                raise RuntimeError("Blender modifier did not finish")

        decimate = target.modifiers.new("Reduce", "DECIMATE")
        decimate.ratio = ratio
        decimate.use_collapse_triangulate = True
        apply(decimate)
        indices = list(range(len(target.data.vertices)))
        for group in target.vertex_groups:
            group.remove(indices)
        transfer = target.modifiers.new("Rebind", "DATA_TRANSFER")
        transfer.object = source
        transfer.use_vert_data = True
        transfer.data_types_verts = {"VGROUP_WEIGHTS"}
        transfer.vert_mapping = "POLYINTERP_NEAREST"
        transfer.layers_vgroup_select_src = "ALL"
        transfer.layers_vgroup_select_dst = "NAME"
        apply(transfer)
        return _candidate(target, payload)
    finally:
        for obj in reversed(objects):
            mesh = obj.data
            bpy.data.objects.remove(obj, do_unlink=True)
            if not mesh.users:
                bpy.data.meshes.remove(mesh)
        bpy.context.view_layer.objects.active = previous


def _candidate(obj, payload):
    mesh = obj.data
    result = dict(positions=[], weights=[], uv=[], submeshes=[[] for _ in payload["submeshes"]])
    # Unity uses a single index for all attributes. Split Blender face-corner UV seams.
    ids = {}
    for face in mesh.polygons:
        if face.loop_total != 3:
            raise ValueError("Expected triangles")
        for loop in face.loop_indices:
            point = mesh.loops[loop].vertex_index
            uv = tuple(mesh.uv_layers.active.data[loop].uv)
            key = point, uv
            if key not in ids:
                vertex = mesh.vertices[point]
                top = sorted(((g.weight, int(obj.vertex_groups[g.group].name))
                              for g in vertex.groups if g.weight > 0), reverse=True)[:4]
                total = sum(w for w, _ in top)
                if not total or not math.isfinite(total):
                    raise ValueError("Unbound vertex after weight transfer")
                row = [value for weight, bone in top for value in (bone, weight / total)]
                ids[key] = len(ids)
                result["positions"].append(list(vertex.co))
                result["uv"].append(uv)
                result["weights"].append(row + [0] * (8 - len(row)))
            result["submeshes"][face.material_index].append(ids[key])
    if any(bool(a) != bool(b) for a, b in zip(payload["submeshes"], result["submeshes"])):
        raise ValueError("Reduction lost a material region")
    return result


def surface_errors(source, candidate):
    """Sample candidate face centers against original triangles in the same slot."""
    if len(source["submeshes"]) != len(candidate["submeshes"]):
        raise ValueError("Changed material slot count")
    points = [Vector(v) for v in source["positions"]]
    uv = [Vector((*v, 0)) for v in source["uv"]]
    results = []
    for indices, reduced in zip(source["submeshes"], candidate["submeshes"]):
        if bool(indices) != bool(reduced):
            raise ValueError("Changed material region")
        if not indices:
            results.append(None)
            continue
        faces = [indices[i:i+3] for i in range(0, len(indices), 3)]
        tree = BVHTree.FromPolygons(points, faces, all_triangles=True)
        distances, drift = [], []
        for start in range(0, len(reduced), 3):
            face = reduced[start:start+3]
            center = sum((Vector(candidate["positions"][i]) for i in face), Vector()) / 3
            tex = sum((Vector((*candidate["uv"][i], 0)) for i in face), Vector()) / 3
            nearest, _, index, distance = tree.find_nearest(center)
            if index is None:
                raise ValueError("No matching source triangle")
            ids = faces[index]
            expected = barycentric_transform(nearest, *(points[i] for i in ids), *(uv[i] for i in ids))
            distances.append(distance)
            drift.append((expected - tex).length)
        # Candidate-only sampling cannot see removed thin geometry.
        reduced_faces = [reduced[i:i+3] for i in range(0, len(reduced), 3)]
        back = BVHTree.FromPolygons(candidate["positions"], reduced_faces, all_triangles=True)
        worst, vertex = max((back.find_nearest(points[i])[3], i) for i in set(indices))
        drift.sort()
        results.append(dict(faces=len(drift), maxDistance=max(distances),
                            maxMissingDistance=worst, sourceVertex=vertex,
                            p99UV=drift[int(.99 * len(drift))], maxUV=drift[-1]))
    return results
