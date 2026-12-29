"""Edit only vertex positions in Blender, in the original Unity mesh-local XYZ.

Keep the Unity payload for collect(). Work on the mesh in Edit Mode and return
to Object Mode before collecting. Unity checks the displacement limit on preview.
Compact payloads use Base64 little-endian Float32 positions and Int32 indices.
"""

from base64 import b64decode, b64encode
from collections import Counter
import struct

import bpy


_STAMP = "scenereplay_stamp"
_ID = "scenereplay_vertex_id"


def _number(value):
    return type(value) in (float, int) and abs(value) <= 3.4028234663852886e38


def _triples(value, fmt):
    if not isinstance(value, str):
        raise ValueError("Expected compact Base64 string")
    raw = b64decode(value, validate=True)
    if len(raw) % 12:
        raise ValueError("Incomplete compact XYZ or triangle")
    return struct.iter_unpack(fmt, raw)


def _source(payload):
    stamp = payload.get("stamp")
    vertices = payload.get("positions")
    slots = payload.get("submeshes")
    if not isinstance(stamp, str) or not stamp.strip():
        raise ValueError("Missing Unity stamp")
    if not isinstance(slots, list) or not slots:
        raise ValueError("Expected a list of submeshes")
    if not isinstance(payload.get("compact", False), bool):
        raise ValueError("Expected boolean compact flag")
    if payload.get("compact"):
        vertices = list(_triples(vertices, "<3f"))
        slots = [[i for face in _triples(slot, "<3i") for i in face] for slot in slots]
    if not isinstance(vertices, list) or not vertices or any(
        not isinstance(point, (list, tuple)) or len(point) != 3 or not all(map(_number, point))
        for point in vertices
    ):
        raise ValueError("Expected finite XYZ positions")
    # Check all indices before passing them to Blender's low-level mesh API.
    if any(
        not isinstance(slot, list) or len(slot) % 3 or
        any(type(i) is not int or not 0 <= i < len(vertices) for i in slot)
        for slot in slots
    ):
        raise ValueError("Expected triangle indices per submesh")
    return stamp, vertices, slots


def _triangles(slots):
    for slot, indices in enumerate(slots):
        for start in range(0, len(indices), 3):
            yield slot, indices[start:start + 3]


def create(payload: dict):
    """Create a linked mesh with empty material slots and stable point IDs."""
    stamp, vertices, slots = _source(payload)
    mesh = bpy.data.meshes.new("SceneReplay")
    obj = None
    try:
        mesh.from_pydata(vertices, [], [face for _, face in _triangles(slots)])
        for _ in slots:
            mesh.materials.append(None)
        for polygon, (slot, _) in zip(mesh.polygons, _triangles(slots)):
            polygon.material_index = slot
        ids = mesh.attributes.new(_ID, "INT", "POINT")
        # Zero is reserved for newly created vertices with no source identity.
        ids.data.foreach_set("value", list(range(1, len(vertices) + 1)))
        mesh[_STAMP] = stamp
        obj = bpy.data.objects.new(mesh.name, mesh)
        bpy.context.collection.objects.link(obj)
        return obj
    except Exception:
        if obj is not None:
            bpy.data.objects.remove(obj, do_unlink=True)
        bpy.data.meshes.remove(mesh)
        raise


def _oriented(a, b, c):
    return min((a, b, c), (b, c, a), (c, a, b))


def collect(obj, payload: dict, max_displacement: float) -> dict:
    """Restore source order and reject edits outside the position-only contract."""
    stamp, vertices, slots = _source(payload)
    if not _number(max_displacement) or max_displacement <= 0:
        raise ValueError("Expected a positive finite displacement limit")
    if (obj.type != "MESH" or obj.mode != "OBJECT" or obj.parent or obj.modifiers or
            obj.constraints or obj.data.shape_keys or not obj.matrix_basis.is_identity or
            not obj.matrix_world.is_identity):
        raise ValueError("Use an untransformed mesh in Object Mode without modifiers or shape keys")
    mesh = obj.data
    if mesh.get(_STAMP) != stamp:
        raise ValueError("Unity source stamp changed")
    ids = mesh.attributes.get(_ID)
    if (not ids or ids.domain != "POINT" or ids.data_type != "INT" or
            len(mesh.vertices) != len(vertices)):
        raise ValueError("Missing original vertex IDs or changed vertex count")
    order = [item.value - 1 for item in ids.data]
    positions = [None] * len(vertices)
    for index, vertex in zip(order, mesh.vertices):
        if not 0 <= index < len(vertices) or positions[index] is not None:
            raise ValueError("Invalid or duplicate original vertex ID")
        point = list(vertex.co)
        if not all(map(_number, point)):
            raise ValueError("Nonfinite vertex position")
        positions[index] = point

    expected = Counter((slot, _oriented(*face)) for slot, face in _triangles(slots))
    for polygon in mesh.polygons:
        if polygon.loop_total != 3:
            raise ValueError("Expected triangles only")
        key = polygon.material_index, _oriented(*(order[i] for i in polygon.vertices))
        if not expected[key]:
            raise ValueError("Triangle, winding or material slot changed")
        expected[key] -= 1
    if any(expected.values()) or len(mesh.materials) != len(slots) or any(e.is_loose for e in mesh.edges):
        raise ValueError("Topology or material slot count changed")
    result = {"mode": "roundtrip", "action": "preview", "stamp": stamp,
              "maxDisplacement": float(max_displacement)}
    if payload.get("compact"):
        raw = bytearray(12 * len(positions))
        for index, point in enumerate(positions):
            struct.pack_into("<3f", raw, 12 * index, *point)
        result.update(compact=True, positions=b64encode(raw).decode("ascii"),
                      submeshes=payload["submeshes"].copy())
    else:
        result.update(positions=positions, submeshes=[slot.copy() for slot in slots])
    return result
