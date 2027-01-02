"""Offline V2 protocol checks. Run with python -B check_dashboard.py."""
import io
import json
import unittest
import zipfile

from community_pack import api, digest, docs, load, read_plugin, validate


def sample(name):
    return load(docs() / name)[1]


class Protocol(unittest.TestCase):
    def setUp(self):
        self.meta, self.program, _ = load(docs() / "dashboard-map")
        self.view = self.program["view"]
        self.tabs = self.view["tabs"]
        self.blocks = {b["kind"]: b for tab in self.tabs for b in tab["blocks"]}
        self.layers = self.view["layers"]

    def invalid(self, obj, key, *values):
        for value in values:
            with self.subTest(key=key, value=str(value)[:60]):
                old = obj.get(key)
                present = key in obj
                obj[key] = value
                with self.assertRaisesRegex(ValueError, r"^community\.(schema|range|permission)"):
                    validate(self.meta, self.program)
                if present:
                    obj[key] = old
                else:
                    del obj[key]

    def test_public_archive(self):
        def read():
            body = json.dumps(self.program).encode()
            meta = dict(self.meta, id="tests.dashboard", minHost="1.0.0", files={"plugin.json": digest(body)})
            buf = io.BytesIO()
            with zipfile.ZipFile(buf, "w") as z:
                z.writestr("manifest.json", json.dumps(meta))
                z.writestr("plugin.json", body)
            return read_plugin(buf.getvalue())[1]

        self.assertEqual(read(), self.program)
        self.program["capabilities"].remove("map.layer")
        with self.assertRaisesRegex(ValueError, "community.permission"):
            read()

    def test_structure(self):
        self.invalid(self.program, "schemaVersion", 1, 3, True, 2.0)
        self.invalid(self.program, "state", {})
        for cap in self.program["capabilities"]:
            self.invalid(self.program, "capabilities", [v for v in self.program["capabilities"] if v != cap])
        self.invalid(self.view, "tabs", [], self.tabs * 9)
        self.invalid(self.view, "url", "x")
        self.invalid(self.tabs[0], "blocks", [], [self.blocks["text"]] * 17)
        self.invalid(self.tabs[0], "label", " ", "a" * 81)
        self.invalid(self.blocks["text"], "key", self.blocks["map"]["key"], "A", "a" * 33)
        self.invalid(self.blocks["text"], "kind", [], "unknown")
        self.invalid(self.blocks["map"], "initial", [])
        self.invalid(self.blocks["toggle"], "initial", 1)
        self.invalid(self.blocks["text"], "initial", False, " ", "\n", "\u202e", "a" * 81)
        self.invalid(self.blocks["number"], "min", -1, True, 1000001)
        self.invalid(self.blocks["number"], "max", 1000001, 0)
        self.invalid(self.blocks["number"], "initial", False, 1.0, -1)
        self.invalid(self.blocks["note"], "text", "", "a" * 501)
        self.invalid(self.blocks["select"], "initial", -1, False, len(self.blocks["select"]["choices"]))
        for kind, limit in (("select", 32), ("checklist", 128), ("queue", 128)):
            self.invalid(self.blocks[kind], "choices", [], ["a", "a"], [" "], list(map(str, range(limit + 1))))
        self.invalid(self.blocks["table"], "columns", [], ["a", "a"])
        self.invalid(self.blocks["table"], "rows", [], [["a"]], [["a", ""]], [["a", "b"]] * 513)

    def test_layers(self):
        layer = self.layers[0]
        self.invalid(self.view, "layers", [], None)
        self.invalid(layer, "id", self.layers[1]["id"], "1a")
        self.invalid(layer, "mapId", "other")
        self.invalid(layer, "mapVersion", "", 1)
        self.invalid(layer, "color", "#000", "#12345G", 123)
        self.invalid(layer, "kind", {}, "polygon")
        self.invalid(layer, "url", "x")
        for kind, minimum in (("pins", 1), ("line", 2), ("area", 3)):
            layer["kind"] = kind
            self.invalid(layer, "points", [[0, 0]] * (minimum - 1))
        for v in (True, None, -1, 32769, float("inf"), float("nan")):
            self.invalid(layer, "points", [[0, v]] * 3)
        self.invalid(layer, "points", [[1, 2, 3]] * 3)
        self.view["layers"] = [dict(layer, id=f"id{i}", points=[[0.25, 32768]] * 64) for i in range(64)]
        validate(self.meta, self.program)
        self.view["layers"][0]["points"].append([0, 0])
        with self.assertRaises(ValueError):
            validate(self.meta, self.program)

    def test_plain_dashboard_with_actions(self):
        self.program = dict(sample("material-plan"), schemaVersion=2, view=self.view)
        self.view["layers"] = []
        self.tabs[:] = [dict(label="T", blocks=[self.blocks["text"]])]
        validate(self.meta, self.program)
        self.invalid(self.program, "capabilities", ["state.write", "map.layer"])
        self.invalid(self.tabs[0], "blocks", [self.blocks["map"]], [self.blocks["codex"]])

    def only_v2(self):
        validate(self.meta, self.program)
        self.invalid(self.program, "schemaVersion", 1)

    def test_scenes(self):
        for page in ("ap.mail", "ap.daily", "ap.title"):
            self.program = dict(sample("world-ready"), schemaVersion=2)
            self.program["nodes"]["observe"]["page"] = page
            self.only_v2()
            self.program = dict(sample("scene-guide"), schemaVersion=2)
            self.program["actions"]["locate"]["nodes"]["locate"]["routes"][page] = "menu"
            self.only_v2()
        self.program = dict(sample("world-signals"), schemaVersion=2)
        node = self.program["actions"]["battle"]["nodes"]["check"]
        node["where"] = {"enemyBar": True}
        self.only_v2()
        self.invalid(node["where"], "enemyBar", False, 1, None)
        self.invalid(node["where"], "combat", False)

    def test_coordinates(self):
        self.program = dict(sample("map-check"), schemaVersion=2)
        action = self.program["actions"]["locate"]
        action["outputs"]["position"] = "integer"
        for node in action["nodes"].values():
            if node["op"] == "finish":
                node["values"]["position"] = {"ref": "find", "field": "x", "fallback": -1}
        self.only_v2()
        ref = action["nodes"]["located"]["values"]["position"]
        ref["field"] = "y"
        validate(self.meta, self.program)
        self.invalid(ref, "field", "distanceM", "matched")
        self.invalid(ref, "fallback", True, 1.5, 2147483648)
        del ref["fallback"]
        with self.assertRaises(ValueError):
            validate(self.meta, self.program)

    def test_target_distance(self):
        self.program = sample("map-check")
        action = self.program["actions"]["near"]
        action["outputs"]["distance"] = "integer"
        action["outputLabels"]["distance"] = "Distance"
        for node in action["nodes"].values():
            if node["op"] == "finish":
                node["values"]["distance"] = {"ref": "check", "field": "distanceM", "fallback": -1}
        validate(self.meta, self.program)
        self.program["schemaVersion"] = 2
        validate(self.meta, self.program)
        action["nodes"]["far"]["values"]["distance"]["field"] = "x"
        self.only_v2()

    def test_api(self):
        info = api()
        self.assertEqual(info["schemaVersions"], [1, 2])
        self.assertTrue({"x", "y"} <= set(info["referenceFields"]["nav.locate"]) & set(info["requiresFallback"]))
        self.assertEqual(api("view.dashboard")["example"], self.view)
        self.assertEqual(api("scene.match")["v2Signals"]["enemyBar"]["missing"], "wait")


if __name__ == "__main__":
    unittest.main()
