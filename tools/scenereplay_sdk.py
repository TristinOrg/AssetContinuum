"""Async SceneReplay client. Supply a coroutine call(tool_name, arguments).

Accepts MCP CallToolResult, Coplay's JSON envelope or an unwrapped object.
All actions run once. Explicitly discard stale tickets after a Unity edit.
"""
import base64
import binascii
import json
from copy import deepcopy


class SceneReplayError(RuntimeError):
    """Request failed, or returned a malformed or stale result."""


class SceneReplay:
    def __init__(self, call):
        self._call = call

    async def _invoke(self, tool, **args):
        result = await self._call("scenereplay_" + tool, args)
        if getattr(result, "isError", False):
            raise SceneReplayError(str(result.content))
        if hasattr(result, "content"):
            result = getattr(result, "structuredContent", None) or json.loads(result.content[0].text)
        for key in ("result", "data", None):
            if not isinstance(result, dict):
                raise SceneReplayError("Expected a structured SceneReplay response")
            if result.get("success") is False or result.get("accepted") is False or result.get("error"):
                raise SceneReplayError(str(result.get("message") or result.get("error") or result))
            if key and key in result:
                result = result[key]
        return result

    async def agent(self, mode, **options):
        payload = json.dumps(dict(mode=mode, **options), ensure_ascii=False, allow_nan=False, separators=(",", ":"))
        if len(payload.encode("utf-16-le")) > 1000000:
            raise ValueError("MCP request exceeds 500000 UTF-16 code units")
        return await self._invoke("agent", json=payload)

    @staticmethod
    def split_reviews(response):
        """Return a ticket-compatible summary and PNG bytes keyed by review path.

        Keep the original MCP response intact. Only extract the top-level review
        and character motion reviews, never interpret arbitrary user data as an image.
        """
        if not isinstance(response, dict):
            raise SceneReplayError("Expected a SceneReplay response object")
        images = {}

        def extract(row, key):
            if not isinstance(row, dict):
                raise SceneReplayError("Expected a motion sample object")
            result = row.copy()
            review = row.get("review")
            if isinstance(review, dict) and "imageBase64" in review:
                meta = review.copy()
                encoded = meta.pop("imageBase64")
                if not isinstance(encoded, str) or meta.get("mimeType") != "image/png":
                    raise SceneReplayError(f"Expected a PNG review at {key}")
                try:
                    data = base64.b64decode(encoded, validate=True)
                except (ValueError, binascii.Error) as exc:
                    raise SceneReplayError(f"Invalid base64 at {key}") from exc
                if not data.startswith(b"\x89PNG\r\n\x1a\n"):
                    raise SceneReplayError(f"Missing PNG signature at {key}")
                images[key] = data
                result["review"] = meta
            return result

        summary = extract(response, "review")
        checks = response.get("motionCheck")
        if isinstance(checks, list):
            summary["motionCheck"] = [extract(row, f"motionCheck[{i}].review")
                                      for i, row in enumerate(checks)]
        elif checks is not None:
            summary["motionCheck"] = extract(checks, "motionCheck.review")
        return summary, images

    async def _inventory_pages(self, limit, filters):
        allowed = {"name", "exactName", "underId", "kind", "role", "active", "evidence", "spatial",
                   "visibleFrom", "materialId", "centerBox", "expectedCount"}
        if set(filters) - allowed or type(limit) is not int or not 1 <= limit <= 200:
            raise ValueError("Expected inventory filters and a page size from 1 to 200")
        if "expectedCount" in filters and (type(filters["expectedCount"]) is not int
                                           or not 0 <= filters["expectedCount"] <= 50000):
            raise ValueError("Expected an integer target count from 0 to 50000")
        query = deepcopy(filters)
        seen = set()
        total = None
        while True:
            page = await self.agent("scene", action="inventory", offset=len(seen), limit=limit, **query)
            rows, revision, matched = page.get("rows"), page.get("revision"), page.get("matched")
            if (not isinstance(rows, list) or len(rows) > limit or not isinstance(revision, str)
                    or not revision.strip() or type(matched) is not int or not 0 <= matched <= 50000):
                raise SceneReplayError("Malformed inventory page")
            if "expectedCount" in query and matched != query["expectedCount"]:
                raise SceneReplayError("Inventory does not match the expected target count")
            if total is not None and (total != matched or query["revision"] != revision):
                raise SceneReplayError("Scene changed during iteration")
            query["revision"] = revision
            total = matched
            following = page.get("next")
            offset = len(seen) + len(rows)
            if following is not None:
                if type(following) is not int or not rows or following != offset or offset >= matched:
                    raise SceneReplayError("Invalid page cursor")
            elif offset != matched:
                raise SceneReplayError("Incomplete inventory")
            for row in rows:
                key = row.get("id") if isinstance(row, dict) else None
                if not isinstance(key, str) or not key.strip() or key in seen:
                    raise SceneReplayError("Missing or repeated part id")
                seen.add(key)
            skipped = page.get("skippedCount", 0)
            if type(skipped) is not int or not 0 <= skipped <= 50000:
                raise SceneReplayError("Invalid skipped geometry count")
            yield dict(query=query, matched=matched, rows=rows, skippedCount=skipped,
                       skipped=page.get("skipped", []))
            if following is None:
                return

    async def inventory(self, *, limit=100, **filters):
        """Iterate rows on one revision. A hierarchy change requires a fresh iteration."""
        async for page in self._inventory_pages(limit, filters):
            for row in page["rows"]:
                yield row

    async def layout_snapshot(self, *, kind="static", **filters):
        """Read a complete layout selection and its revision in one inventory call.

        snapshot = await sdk.layout_snapshot(kind="assembly", exactName="Shelf")
        plan = await sdk.preview_layout(snapshot, axis="x", gap=0.3)
        # Inspect snapshot["rows"] and plan["changes"] before await sdk.apply(plan).
        """
        return await self._scene_snapshot(kind, filters, 2)

    async def obstacle_snapshot(self, *, kind="static", **filters):
        """Read 1–128 blockers, including the revision used to protect against new obstacles."""
        return await self._scene_snapshot(kind, filters, 1)

    async def _scene_snapshot(self, kind, filters, minimum):
        if kind not in ("static", "assembly"):
            raise ValueError("Layout requires static or assembly targets")
        async for page in self._inventory_pages(128, dict(filters, kind=kind)):
            if page["skippedCount"]:
                raise SceneReplayError(f"Incomplete geometry selection ({page['skippedCount']} skipped): {page['skipped']}")
            if not minimum <= page["matched"] <= 128 or page["matched"] != len(page["rows"]):
                raise SceneReplayError(f"Select {minimum} to 128 targets in one complete inventory page")
            return page

    async def preview_layout(self, snapshot, *, axis, gap, obstacles=None, **options):
        """Recheck the complete pinned query in Unity. Never recapture or apply on failure."""
        query = snapshot.get("query") if isinstance(snapshot, dict) else None
        rows = snapshot.get("rows") if isinstance(snapshot, dict) else None
        if (not isinstance(query, dict) or query.get("kind") not in ("static", "assembly")
                or not isinstance(query.get("revision"), str) or not query["revision"].strip()
                or not isinstance(rows, list) or not 2 <= len(rows) <= 128 or snapshot.get("matched") != len(rows)
                or set(options) & {"ids", "query", "mode", "action"}):
            raise ValueError("Preview requires the complete layout snapshot without replacement targets")
        selected = {row["id"] for row in rows if isinstance(row, dict) and
                    isinstance(row.get("id"), str) and row["id"].strip()}
        if len(selected) != len(rows):
            raise ValueError("Expected unique selection IDs")
        keep_visible = options.get("keepVisible", False)
        if type(keep_visible) is not bool or (keep_visible and "visibleFrom" not in query):
            raise ValueError("keepVisible requires a snapshot with visibleFrom")
        blocker_ids = set()
        if obstacles is None and "avoidQuery" in options:
            filters = options.pop("avoidQuery")
            if not isinstance(filters, dict) or not isinstance(filters.get("revision"), str) or not filters["revision"].strip():
                raise ValueError("Supply a pinned obstacle query")
            filters = dict(filters)
            revision = filters.pop("revision")
            obstacles = await self.obstacle_snapshot(**filters)
            if obstacles["query"]["revision"] != revision:
                raise SceneReplayError("Obstacle query changed before layout")
        if obstacles is None and "avoidIds" in options:
            explicit = options["avoidIds"]
            if (not isinstance(explicit, (list, tuple)) or not 1 <= len(explicit) <= 128
                    or not all(isinstance(key, str) and key.strip() for key in explicit)):
                raise ValueError("Expected 1 to 128 explicit obstacle IDs")
            blocker_ids = set(explicit)
            if len(blocker_ids) != len(explicit) or blocker_ids & selected:
                raise ValueError("Expected unique obstacles distinct from layout targets")
        if obstacles is not None:
            blockers = obstacles.get("rows") if isinstance(obstacles, dict) else None
            if (not isinstance(blockers, list) or not 1 <= len(blockers) <= 128
                    or obstacles.get("matched") != len(blockers) or obstacles.get("skippedCount")
                    or not isinstance(obstacles.get("query"), dict) or not obstacles["query"].get("revision")
                    or set(options) & {"avoidQuery", "avoidIds"}):
                raise ValueError("Expected one complete obstacle selection")
            blocker_ids = {r["id"] for r in blockers if isinstance(r, dict) and isinstance(r.get("id"), str) and r["id"].strip()}
            if len(blocker_ids) != len(blockers) or blocker_ids & selected:
                raise ValueError("Expected unique obstacles distinct from layout targets")
            options["avoidQuery"] = obstacles["query"]
        result = await self.agent("scene", action="layout", query=query, axis=axis, gap=gap, **options)
        if blocker_ids or "obstacles" in result:
            returned = result.get("obstacles")
            if (not isinstance(returned, list) or len(returned) != len(blocker_ids)
                    or not all(isinstance(k, str) for k in returned) or set(returned) != blocker_ids):
                raise SceneReplayError("Preview obstacles differ from the selection")
        if (result.get("applied") or result.get("ready") is False
                or not isinstance(result.get("ticket"), str) or not result["ticket"].strip()):
            raise SceneReplayError("Expected an unapplied layout ticket")
        if keep_visible:
            evidence = result.get("sightAfter")
            if not isinstance(evidence, list) or len(evidence) != len(selected):
                raise SceneReplayError("Missing final sight evidence")
            pending = selected.copy()
            for item in evidence:
                key = item.get("id") if isinstance(item, dict) else None
                if not isinstance(key, str) or key not in pending:
                    raise SceneReplayError("Unexpected final sight target")
                pending.remove(key)
                point, tests = item.get("sightPoint"), item.get("sightTests")
                if (not isinstance(point, list) or len(point) != 3
                        or not all(type(v) in (int, float) and -3.403e38 < v < 3.403e38 for v in point)
                        or type(tests) is not int or not 1 <= tests <= 13):
                    raise SceneReplayError("Invalid final sight sample")
        changes = result.get("changes")
        if not isinstance(changes, list) or not changes:
            raise SceneReplayError("Missing layout changes")
        for change in changes:
            key = change.get("id") if isinstance(change, dict) else None
            if not isinstance(key, str) or key not in selected:
                raise SceneReplayError("Layout includes a duplicate or unselected target")
            selected.remove(key)
        if len(selected) != (2 if gap == "auto" else 1):
            raise SceneReplayError("Unexpected number of fixed layout targets")
        fixed = result.get("fixedIds")
        if (not isinstance(fixed, list) or len(fixed) != len(selected)
                or not all(isinstance(key, str) for key in fixed) or set(fixed) != selected):
            raise SceneReplayError("Fixed layout targets differ from the reviewed selection")
        return result

    @staticmethod
    def _part_count(report):
        count = report.get("total")
        rows, keys = report.get("parts"), report.get("selectionSet")
        if (type(count) is not int or not 1 <= count <= 64 or report.get("truncated") is not False
                or not isinstance(rows, list) or len(rows) != count
                or not isinstance(keys, list) or len(keys) != count + 1
                or not all(isinstance(key, str) and key for key in keys) or len(set(keys[1:])) != count
                or not all(isinstance(row, dict) and isinstance(row.get("id"), str) and row["id"] for row in rows)
                or len({row["id"] for row in rows}) != count):
            raise SceneReplayError("Expected a complete reviewed part selection")
        return count

    async def part_snapshot(self, where, *, persistent=False):
        """Read 1–64 targets. Persistent sets require a saved scene."""
        if type(persistent) is not bool or not isinstance(where, dict) or not where:
            raise ValueError("Provide predicates and a boolean persistence choice")
        query = deepcopy(where)
        report = await self.agent("parts", where=query, captureSet=True if persistent else "live")
        self._part_count(report)
        return dict(report, where=query)

    async def preview_parts(self, snapshot, *, translate=None, translate_world=None, scale_by=None):
        """Bind a transform preview to the entire reviewed set, without applying."""
        count = self._part_count(snapshot)
        if translate is not None and translate_world is not None:
            raise ValueError("Choose local or world translation")
        edit = {k: v for k, v in (("translate", translate), ("translateWorld", translate_world),
                                  ("scaleBy", scale_by)) if v is not None}
        if not edit or not isinstance(snapshot.get("where"), dict) or not snapshot["where"]:
            raise ValueError("Expected reviewed predicates and a transform edit")
        plan = await self.agent("parts", where=snapshot["where"], expectedCount=count,
                                expectedSet=snapshot["selectionSet"], edit=edit)
        changes = plan.get("changes")
        if (not isinstance(changes, list) or len(changes) != count
                or not all(isinstance(row, dict) and isinstance(row.get("id"), str) and row["id"] for row in changes)
                or len({row["id"] for row in changes}) != count or not plan.get("ticket")
                or type(plan.get("affectedTransforms")) is not int or plan["affectedTransforms"] < count):
            raise SceneReplayError("Incomplete batch preview")
        return plan

    async def capture(self):
        return (await self.agent("vision", action="capture"))["reference"]

    async def compare(self, reference, *, review=False):
        return await self.agent("vision", action="compare", reference=reference, review=review)

    async def preview_loop(self, reference, *, holdout=None, **options):
        """Replan several edits and return one ticket. A reserved view only judges the result."""
        if holdout is not None:
            views = reference.get("views", {})
            if holdout not in views or len(({"front", "top", "right"} & set(views)) - {holdout}) < 2:
                raise ValueError("Hold out an existing view and keep at least two orthographic views")
            options["holdout"] = holdout
        result = await self.agent("visualLoop", action="preview", reference=reference, **options)
        if result.get("applied") or (result.get("ticket") and not result.get("ready")):
            raise SceneReplayError("Unexpected visual preview state")
        if result.get("ready"):
            check = result.get("holdout", {})
            if not result.get("ticket") or (holdout and (check.get("view") != holdout or not check.get("passed"))):
                raise SceneReplayError("Missing approval ticket or independent verification")
        return result

    async def start_fit(self, reference, **options):
        """Calling this replaces any pending visual job and edit preview in the editor."""
        return await self.agent("autoFit", action="start", reference=reference, **options)

    async def advance(self, job, action="step"):
        if not job or action not in {"step", "finish", "cancel"}:
            raise ValueError("Expected job id and step, finish or cancel")
        return await self.agent("autoFit", action=action, job=job)

    async def apply(self, preview, *, mode="direct"):
        """Consume a ticket once. Use mode=preview or character for their separate stores."""
        ticket = preview.get("ticket")
        if (not isinstance(ticket, str) or not ticket or preview.get("applied")
                or preview.get("accepted") is False or preview.get("ready") is False):
            raise ValueError("A verified, unapplied ticket is required")
        if mode == "direct":
            return await self._invoke("apply", ticket=ticket)
        if mode == "character":
            return await self.agent("character", action="apply", ticket=ticket)
        if mode == "preview":
            return await self.agent("apply", ticket=ticket)
        raise ValueError("Unknown preview type")
