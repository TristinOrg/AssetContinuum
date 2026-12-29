"""Run with blender --background --factory-startup --disable-autoexec --python-exit-code 1 --python tools/test_blender_positions.py"""

if __name__ == "__main__":
    from array import array
    from base64 import b64encode
    import json
    from pathlib import Path
    import struct
    import sys
    import unittest

    sys.dont_write_bytecode = True
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    import bmesh
    import bpy
    from blender_positions import _ID, collect, create

    class PositionTests(unittest.TestCase):
        def setUp(self):
            self.source = {"stamp": "original", "extra": "ignored",
                           "positions": [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]],
                           "submeshes": [[0, 1, 2], [], [0, 2, 3]]}
            self.load_mesh(self.source)

        def load_mesh(self, payload):
            self.obj = create(payload)
            self.mesh = self.obj.data
            self.addCleanup(bpy.data.meshes.remove, self.mesh)
            self.addCleanup(bpy.data.objects.remove, self.obj, do_unlink=True)

        def reorder_and_edit(self):
            bm = bmesh.new()
            try:
                bm.from_mesh(self.mesh)
                bm.verts.sort(key=lambda v: -v.index)
                bm.verts.index_update()
                bm.faces.sort(key=lambda f: -f.index)
                bm.to_mesh(self.mesh)
            finally:
                bm.free()
            self.assertEqual(4, self.mesh.attributes[_ID].data[0].value)
            self.mesh.vertices[0].co.z = -0.125

        def test_reorder_and_edit(self):
            self.reorder_and_edit()
            result = json.loads(json.dumps(collect(self.obj, self.source, 0.25), allow_nan=False))
            self.assertEqual(result, {"mode": "roundtrip", "action": "preview", "stamp": "original",
                                      "positions": [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, -0.125]],
                                      "submeshes": self.source["submeshes"], "maxDisplacement": 0.25})
            self.assertEqual([0, 1, 0], self.source["positions"][3])

        @staticmethod
        def compact(z=0):
            points = struct.pack("<12f", 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, z)
            return {"stamp": "original", "compact": True, "positions": b64encode(points).decode("ascii"),
                    "submeshes": ["AAAAAAEAAAACAAAA", "", "AAAAAAIAAAADAAAA"]}

        def test_compact_reorder_preserves_binary_layout_and_checks_topology(self):
            payload = self.compact()
            self.load_mesh(payload)
            self.reorder_and_edit()
            result = json.loads(json.dumps(collect(self.obj, payload, 0.25), allow_nan=False))
            self.assertEqual(result, dict(self.compact(-0.125), mode="roundtrip", action="preview",
                                          maxDisplacement=0.25))
            self.assertEqual(payload, self.compact())
            self.mesh.polygons[0].flip()
            with self.assertRaisesRegex(ValueError, "Triangle"):
                collect(self.obj, payload, 0.25)

        def test_compact_malformed_input_cannot_bypass_validation(self):
            negative = b64encode(struct.pack("<3i", 0, 1, -1)).decode("ascii")
            for change in ({"compact": 1}, {"positions": "!"}, {"positions": "AAAA"},
                           {"positions": []}, self.compact(float("nan")), {"submeshes": ["AA=="]},
                           {"submeshes": [[0, 1, 2]]}, {"submeshes": [negative]}):
                payload = dict(self.compact(), **change)
                with self.assertRaises(ValueError):
                    create(payload)
                with self.assertRaises(ValueError):
                    collect(self.obj, payload, 1)

        def test_cyclic_permutation_and_topology_errors(self):
            self.mesh.polygons[0].vertices = (1, 2, 0)
            self.assertEqual(self.source["positions"], collect(self.obj, self.source, 1)["positions"])
            for face, slot in [((0, 2, 1), 0), ((0, 1, 3), 0), ((0, 1, 2), 2), ((0, 2, 3), 2)]:
                self.mesh.polygons[0].vertices = face
                self.mesh.polygons[0].material_index = slot
                with self.assertRaisesRegex(ValueError, "Triangle"):
                    collect(self.obj, self.source, 1)

        def test_missing_invalid_or_duplicate_ids(self):
            ids = self.mesh.attributes[_ID]
            for value in (0, -1, 5, 2):
                ids.data[0].value = value
                with self.assertRaisesRegex(ValueError, "ID"):
                    collect(self.obj, self.source, 1)
            self.mesh.attributes.remove(ids)
            with self.assertRaisesRegex(ValueError, "ID"):
                collect(self.obj, self.source, 1)

        def test_added_vertex(self):
            self.mesh.vertices.add(1)
            with self.assertRaisesRegex(ValueError, "vertex count"):
                collect(self.obj, self.source, 1)

        def test_stale_source_and_nonfinite_input(self):
            with self.assertRaisesRegex(ValueError, "stamp"):
                collect(self.obj, dict(self.source, stamp="other"), 1)
            for value in (0, -1, float("inf"), float("nan")):
                with self.assertRaisesRegex(ValueError, "limit"):
                    collect(self.obj, self.source, value)
            for value in (float("inf"), float("nan")):
                # The single-coordinate setter clamps infinity to FLT_MAX.
                self.mesh.vertices.foreach_set("co", array("f", [value] + [0] * 11))
                with self.assertRaisesRegex(ValueError, "Nonfinite"):
                    collect(self.obj, self.source, 1)

        def test_object_transform_and_modifier(self):
            self.obj.location.y = 0.5
            with self.assertRaisesRegex(ValueError, "untransformed"):
                collect(self.obj, self.source, 1)
            self.obj.location.y = 0
            self.obj.modifiers.new("Decimate", "DECIMATE")
            with self.assertRaisesRegex(ValueError, "modifiers"):
                collect(self.obj, self.source, 1)

        def test_malformed_payload_before_mesh_creation(self):
            count = len(bpy.data.meshes)
            for change in ({"positions": [[float("nan"), 0, 0]]}, {"submeshes": [[0, 1]]},
                           {"submeshes": [[0, 1, -1]]}, {"submeshes": [[0, 1, 4]]}):
                with self.assertRaises(ValueError):
                    create(dict(self.source, **change))
            self.assertEqual(count, len(bpy.data.meshes))

    tests = unittest.defaultTestLoader.loadTestsFromTestCase(PositionTests)
    if not unittest.TextTestRunner(verbosity=2).run(tests).wasSuccessful():
        raise RuntimeError("Blender position checks failed")
