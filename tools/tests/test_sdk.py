import json
import unittest
from types import SimpleNamespace
from unittest.mock import AsyncMock

from tools.scenereplay_sdk import SceneReplay, SceneReplayError


class SdkTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.call = AsyncMock()
        self.sdk = SceneReplay(self.call)

    async def test_part_snapshot_replays_reviewed_set_without_auto_apply(self):
        self.call.side_effect = [
            {"total": 1, "parts": [{"id": "unity:1"}], "truncated": False, "selectionSet": ["root", "object"]},
            {"ticket": "t", "affectedTransforms": 2, "changes": [{"id": "unity:9"}]}]
        query = {"exactName": "Coffee"}
        snapshot = await self.sdk.part_snapshot(query, persistent=True)
        query["exactName"] = "Other"
        self.assertIs(json.loads(self.call.call_args.args[1]["json"])["captureSet"], True)
        plan = await self.sdk.preview_parts(snapshot, scale_by=[1, 2, 1])
        self.assertEqual(plan["ticket"], "t")
        self.assertEqual(self.call.await_count, 2)
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"]), {
            "mode": "parts", "where": {"exactName": "Coffee"}, "expectedCount": 1,
            "expectedSet": ["root", "object"], "edit": {"scaleBy": [1, 2, 1]}})

    async def test_world_translation_is_explicit_and_exclusive(self):
        snapshot = {"total": 1, "parts": [{"id": "a"}], "truncated": False,
                    "selectionSet": ["live:root", "live:a"], "where": {"exactName": "A"}}
        with self.assertRaises(ValueError):
            await self.sdk.preview_parts(snapshot, translate=[1, 0, 0], translate_world=[0, 1, 0])
        self.call.assert_not_awaited()
        self.call.return_value = {"ticket": "t", "changes": [{"id": "a"}], "affectedTransforms": 1}
        await self.sdk.preview_parts(snapshot, translate_world=[0, .2, 0])
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"])["edit"], {"translateWorld": [0, .2, 0]})

    async def test_incomplete_or_duplicate_part_sets_are_rejected(self):
        report = {"total": 2, "parts": [{"id": "a"}, {"id": "b"}], "truncated": False,
                  "selectionSet": ["root", "a", "b"]}
        for change in ({"total": True}, {"truncated": True}, {"selectionSet": ["root", "a", "a"]},
                       {"parts": [{"id": "a"}]}, {"selectionSet": None}):
            self.call.return_value = dict(report, **change)
            with self.assertRaises(SceneReplayError):
                await self.sdk.part_snapshot({"name": "Coffee"})
        self.call.return_value = report
        snapshot = await self.sdk.part_snapshot({"name": "Coffee"})
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"])["captureSet"], "live")
        self.call.return_value = {"ticket": "t", "changes": [{"id": "a"}], "affectedTransforms": 2}
        with self.assertRaises(SceneReplayError):
            await self.sdk.preview_parts(snapshot, translate=[0, 1, 0])

    async def test_capture_envelope_and_compare_text(self):
        self.call.side_effect = [
            {"result": {"success": True, "data": {"reference": {"views": {}}}}},
            SimpleNamespace(isError=False, structuredContent=None, content=[SimpleNamespace(text='{"score":1}')])]
        ref = await self.sdk.capture()
        self.assertEqual((await self.sdk.compare(ref))["score"], 1)
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"])["reference"], {"views": {}})

    async def test_split_reviews_keeps_ticket_and_motion_results_without_repeating_image_text(self):
        frame = {"mimeType": "image/png", "imageBase64": "iVBORw0KGgo=", "views": ["full"]}
        raw = {"ticket": "abc", "review": frame, "motionCheck": [
            {"passed": True}, {"passed": False, "review": frame}], "other": {"imageBase64": "keep"}}
        summary, images = SceneReplay.split_reviews(raw)
        self.assertEqual(list(images), ["review", "motionCheck[1].review"])
        self.assertEqual(images["review"], b"\x89PNG\r\n\x1a\n")
        self.assertFalse(summary["motionCheck"][1]["passed"])
        self.assertEqual(summary["review"]["views"], ["full"])
        self.assertEqual(summary["other"]["imageBase64"], "keep")
        self.assertNotIn("imageBase64", summary["motionCheck"][1]["review"])
        self.assertIn("imageBase64", raw["review"])
        self.call.return_value = {"applied": True}
        await self.sdk.apply(summary, mode="character")
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"])["ticket"], "abc")
        raw = {"ready": False, "motionCheck": {"review": frame}}
        blocked, images = SceneReplay.split_reviews(raw)
        self.assertEqual(list(images), ["motionCheck.review"])
        with self.assertRaises(ValueError):
            await self.sdk.apply(blocked, mode="character")
        self.call.assert_awaited_once()

    def test_split_reviews_handles_absent_and_malformed_inputs(self):
        self.assertEqual(SceneReplay.split_reviews({"accepted": True}), ({"accepted": True}, {}))
        for invalid in ["%", "YQ==", None, "🙂"]:
            with self.assertRaises(SceneReplayError):
                SceneReplay.split_reviews({"review": {"mimeType": "image/png", "imageBase64": invalid}})
        for malformed in [None, {"motionCheck": [0]}, {"review": {"imageBase64": "iVBORw0KGgo="}}]:
            with self.assertRaises(SceneReplayError):
                SceneReplay.split_reviews(malformed)

    async def test_inventory_pins_revision(self):
        self.call.side_effect = [
            dict(revision="v", rows=[{"id": "a"}], next=1, matched=2),
            dict(revision="v", rows=[{"id": "b"}], next=None, matched=2)]
        self.assertEqual([r["id"] async for r in self.sdk.inventory(limit=1, kind="static")], ["a", "b"])
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"]),
                         dict(mode="scene", action="inventory", kind="static", offset=1, limit=1, revision="v"))

    async def test_layout_pins_asset_and_world_box_across_preview(self):
        rows = [{"id": "a"}, {"id": "b"}]
        self.call.side_effect = [dict(revision="r", matched=2, rows=rows, next=None),
                                 {"ticket": "t", "changes": [{"id": "b"}], "fixedIds": ["a"], "obstacles": []}]
        bounds = [[0, 0, -1], [5, 4, 1]]
        snapshot = await self.sdk.layout_snapshot(materialId="m", centerBox=bounds, expectedCount=2)
        bounds[0][0] = 42
        await self.sdk.preview_layout(snapshot, axis="x", gap=.1)
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"])["query"],
                         dict(kind="static", materialId="m", expectedCount=2,
                              centerBox=[[0, 0, -1], [5, 4, 1]], revision="r"))

    async def test_expected_count_cannot_be_ignored_by_the_transport(self):
        self.call.return_value = dict(revision="r", matched=2, rows=[{"id": "a"}, {"id": "b"}], next=None)
        with self.assertRaises(ValueError):
            await self.sdk.layout_snapshot(expectedCount=True)
        with self.assertRaises(SceneReplayError):
            await self.sdk.layout_snapshot(expectedCount=4)
        self.call.assert_awaited_once()

    async def test_inventory_spatial(self):
        self.call.return_value = dict(revision="v", rows=[], next=None, matched=0)
        filters = dict(active=True, evidence="name", spatial=dict(referenceId="unity:7", direction="left"))
        self.assertEqual([r async for r in self.sdk.inventory(**filters)], [])
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"]),
                         dict(mode="scene", action="inventory", offset=0, limit=100, **filters))

    async def test_inventory_stops_on_inconsistency(self):
        for revision, key, cursor in [("v2", "b", None), ("v", "a", None), ("v", "b", 1)]:
            self.call.side_effect = [
                dict(revision="v", rows=[{"id": "a"}], next=1, matched=2),
                dict(revision=revision, rows=[{"id": key}], next=cursor, matched=2)]
            with self.assertRaises(SceneReplayError):
                _ = [r async for r in self.sdk.inventory()]

    async def test_layout_snapshot_pins_one_complete_query_and_previews_without_apply(self):
        rows = [{"id": "a"}, {"id": "b"}]
        self.call.side_effect = [dict(revision="r1", rows=rows, next=None, matched=2),
                                 {"ticket": "t", "changes": [{"id": "b"}], "fixedIds": ["a"], "obstacles": ["unity:5"]}, {"changed": 1}]
        filters = dict(kind="assembly", underId="unity:10", exactName="Shelf")
        snapshot = await self.sdk.layout_snapshot(**filters)
        self.call.assert_awaited_once()
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"]),
                         dict(mode="scene", action="inventory", limit=128, offset=0, **filters))
        self.assertEqual(snapshot["rows"], rows)
        self.assertEqual(snapshot["matched"], 2)
        self.assertEqual(snapshot["query"], dict(filters, revision="r1"))
        plan = await self.sdk.preview_layout(snapshot, axis="x", gap=0.2, avoidIds=["unity:5"])
        self.assertEqual(self.call.await_count, 2)
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"]),
                         dict(mode="scene", action="layout", query=snapshot["query"],
                              axis="x", gap=0.2, avoidIds=["unity:5"]))
        await self.sdk.apply(plan)
        self.call.assert_awaited_with("scenereplay_apply", {"ticket": "t"})

    async def test_layout_snapshot_preserves_observer_and_checks_size_before_preview(self):
        self.call.return_value = dict(revision="r", rows=[{"id": str(i)} for i in range(128)],
                                      next=None, matched=128)
        point = [2, 4, 3]
        snapshot = await self.sdk.layout_snapshot(visibleFrom=point)
        point[0] = 9
        self.assertEqual(snapshot["query"], dict(kind="static", visibleFrom=[2, 4, 3], revision="r"))
        with self.assertRaises(ValueError):
            await self.sdk.preview_layout(snapshot, axis="z", gap=0, ids=["a", "b"])
        snapshot["rows"].pop()
        with self.assertRaises(ValueError):
            await self.sdk.preview_layout(snapshot, axis="z", gap=0)
        self.call.assert_awaited_once()

    async def test_snapshot_rejects_incomplete_or_invalid_inventory_without_fetching_more(self):
        page = dict(revision="r", rows=[{"id": "a"}, {"id": "b"}], next=None, matched=2)
        for changes in [dict(skippedCount=1), dict(skippedCount=True), dict(matched=1, rows=[{"id": "a"}]), dict(matched=3, next=2),
                        dict(matched=129, next=2), dict(matched=3), dict(revision=True),
                        dict(rows=[None, None]), dict(rows=[{"id": "a"}, {"id": "a"}])]:
            self.call.reset_mock()
            self.call.return_value = dict(page, **changes)
            with self.assertRaises(SceneReplayError):
                await self.sdk.layout_snapshot()
            self.call.assert_awaited_once()

    async def test_keep_visible_requires_evidence_for_each_reviewed_target(self):
        self.call.return_value = dict(revision="v", rows=[dict(id=k) for k in "ab"], matched=2)
        unpinned = await self.sdk.layout_snapshot()
        with self.assertRaises(ValueError):
            await self.sdk.preview_layout(unpinned, axis="z", gap=.2, keepVisible=True)
        snapshot = await self.sdk.layout_snapshot(visibleFrom=[1, 2, 3])
        a, b = [dict(id=k, sightTests=13, sightPoint=[1, 2, 3]) for k in "ab"]
        plan = dict(ticket="t", changes=[dict(id="a")], fixedIds=["b"])
        for evidence in (None, [a], [a, a], [a, dict(b, id="foreign")], [a, dict(b, sightTests=True)],
                         [b, dict(a, sightPoint=[1, False, 0])], [a, dict(b, sightPoint=[0, float("nan"), 0])]):
            self.call.return_value = dict(plan, sightAfter=evidence)
            with self.assertRaises(SceneReplayError):
                await self.sdk.preview_layout(snapshot, axis="z", gap=.2, keepVisible=True)
        self.call.return_value = dict(plan, sightAfter=[b, a])
        result = await self.sdk.preview_layout(snapshot, axis="z", gap=.2, keepVisible=True)
        self.assertEqual("t", result["ticket"])

    async def test_layout_verifies_explicit_and_unrequested_obstacles(self):
        self.call.return_value = dict(revision="r", rows=[dict(id="a"), dict(id="b")], matched=2)
        snapshot = await self.sdk.layout_snapshot()
        plan = dict(ticket="t", changes=[{"id":"b"}], fixedIds=["a"])
        for ids in (["a"], [], ["z", "z"], ["z", None]):
            with self.assertRaises(ValueError):
                await self.sdk.preview_layout(snapshot, axis="x", gap=.1, avoidIds=ids)
        self.call.assert_awaited_once()
        self.call.return_value = dict(plan, obstacles=["unexpected"])
        for options in ({}, {"avoidIds":["z"]}):
            with self.assertRaises(SceneReplayError):
                await self.sdk.preview_layout(snapshot, axis="x", gap=.1, **options)
        pinned = dict(kind="static", revision="v")
        page = dict(revision="v", rows=[dict(id="z")], matched=1)
        self.call.side_effect = [dict(page, revision="changed"), page, dict(plan, obstacles=["z"])]
        with self.assertRaises(SceneReplayError):
            await self.sdk.preview_layout(snapshot, axis="x", gap=.1, avoidQuery=pinned)
        result = await self.sdk.preview_layout(snapshot, axis="x", gap=.1, avoidQuery=pinned)
        self.assertEqual(result["ticket"], "t")

    async def test_pinned_obstacles_match_preview(self):
        plan = dict(ticket="t", changes=[{"id": "a"}], fixedIds=["b"])
        self.call.side_effect = [dict(revision="r", rows=[dict(id="a"), dict(id="b")], matched=2),
                                 dict(revision="v", rows=[dict(id="z")], matched=1),
                                 dict(plan, obstacles=["z"]), dict(plan, obstacles=["b"])]
        targets = await self.sdk.layout_snapshot()
        blockers = await self.sdk.obstacle_snapshot(exactName="Bin")
        async def preview(**options):
            return await self.sdk.preview_layout(targets, axis="x", gap=0.5, obstacles=blockers, **options)
        self.assertEqual("t", (await preview())["ticket"])
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"])["avoidQuery"],
                         dict(kind="static", exactName="Bin", revision="v"))
        with self.assertRaises(SceneReplayError):
            await preview()
        with self.assertRaises(ValueError):
            await preview(avoidIds=["a"])
        blockers["rows"][0]["id"] = "b"
        with self.assertRaises(ValueError):
            await preview()

    async def test_preview_rejects_foreign_missing_and_duplicate_changes(self):
        self.call.return_value = dict(revision="v", rows=[dict(id=k) for k in "abc"], matched=3)
        snapshot = await self.sdk.layout_snapshot()
        for ids in ("aa", "ax", "a", "abc", ""):
            self.call.return_value = dict(ticket="t", changes=[dict(id=k) for k in ids])
            with self.assertRaises(SceneReplayError):
                await self.sdk.preview_layout(snapshot, axis="y", gap=1)
        for fixed in (None, ["a", "a"], ["a", "b"], ["a", "x"], ["a", {}]):
            self.call.return_value = dict(ticket="t", changes=[{"id": "b"}], fixedIds=fixed)
            with self.assertRaises(SceneReplayError):
                await self.sdk.preview_layout(snapshot, axis="y", gap="auto")
        self.call.return_value = dict(ticket="t", changes=[{"id": "b"}], fixedIds=["c", "a"], obstacles=[])
        plan = await self.sdk.preview_layout(snapshot, axis="y", gap="auto")
        self.assertEqual("t", plan["ticket"])

    async def test_snapshot_rejects_nonlayout_kinds_but_inventory_keeps_them(self):
        with self.assertRaises(ValueError):
            await self.sdk.layout_snapshot(kind="skin")
        self.call.assert_not_awaited()
        self.call.return_value = dict(revision="r", rows=[], next=None, matched=0)
        self.assertEqual([row async for row in self.sdk.inventory(kind="skin")], [])

    async def test_layout_preview_does_not_retry_stale_queries_or_accept_malformed_tickets(self):
        self.call.side_effect = [dict(revision="r", rows=[{"id": "a"}, {"id": "b"}], next=None, matched=2),
                                 {"error": "stale"}, {"ticket": ""}, {"ticket": "t", "applied": True}]
        snapshot = await self.sdk.layout_snapshot()
        for _ in range(3):
            with self.assertRaises(SceneReplayError):
                await self.sdk.preview_layout(snapshot, axis="x", gap=1)
        self.assertEqual(self.call.await_count, 4)

    async def test_proposal_needs_explicit_apply(self):
        self.call.side_effect = [{"job": "j"}, {"ready": True, "ticket": "t"}, {"changed": 1}]
        session = await self.sdk.start_fit({"views": {}}, maxTrials=2)
        result = await self.sdk.advance(session["job"])
        self.assertEqual(self.call.await_count, 2)
        self.assertEqual((await self.sdk.apply(result))["changed"], 1)
        self.call.assert_awaited_with("scenereplay_apply", {"ticket": "t"})

    async def test_visual_loop_requires_holdout_evidence(self):
        ref = {"views": dict.fromkeys(["front", "top", "iso"], "mask")}
        with self.assertRaises(ValueError):
            await self.sdk.preview_loop(ref, holdout="front")
        self.call.assert_not_awaited()
        self.call.return_value = {"ready": True, "ticket": "abc"}
        with self.assertRaises(SceneReplayError):
            await self.sdk.preview_loop(ref, holdout="iso")
        self.call.return_value["holdout"] = {"view": "iso", "passed": True}
        plan = await self.sdk.preview_loop(ref, holdout="iso", maxRounds=3)
        self.assertEqual(plan["ticket"], "abc")
        payload = json.loads(self.call.call_args.args[1]["json"])
        self.assertEqual(payload, dict(mode="visualLoop", action="preview", reference=ref, holdout="iso", maxRounds=3))
        self.assertEqual(self.call.await_count, 2)

    async def test_visual_rejection_is_returned_without_apply(self):
        self.call.return_value = {"ready": False, "applied": False, "reason": "holdout rejected"}
        proposal = await self.sdk.preview_loop({"views": {}})
        with self.assertRaises(ValueError):
            await self.sdk.apply(proposal)
        self.assertEqual(self.call.await_count, 1)

    async def test_ticket_dispatch(self):
        self.call.return_value = {"applied": True}
        for mode, expected in [("character", {"mode": "character", "action": "apply"}),
                               ("preview", {"mode": "apply"})]:
            await self.sdk.apply({"ticket": "t"}, mode=mode)
            self.assertEqual(json.loads(self.call.call_args.args[1]["json"]), dict(expected, ticket="t"))

    async def test_rejects_unready_and_oversized_requests(self):
        with self.assertRaises(ValueError):
            await self.sdk.apply({"ready": False, "ticket": "t"})
        with self.assertRaises(ValueError):
            await self.sdk.agent("edit", instruction="x"*500000)
        with self.assertRaises(ValueError):
            await self.sdk.agent("vision", span=float("nan"))
        self.call.assert_not_awaited()

    async def test_no_retry_on_ambiguous_write_or_provider_failure(self):
        self.call.side_effect = [TimeoutError(), {"result": {"success": False, "message": "ticket expired"}}]
        with self.assertRaises(TimeoutError):
            await self.sdk.apply({"ticket": "t"})
        self.assertEqual(self.call.await_count, 1)
        with self.assertRaisesRegex(SceneReplayError, "ticket expired"):
            await self.sdk.apply({"ticket": "t"})
        self.assertEqual(self.call.await_count, 2)
