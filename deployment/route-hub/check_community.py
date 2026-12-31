"""Pure protocol checks shared with Algorithms. Does not import the service or access a database."""
import copy
import io
import json
from pathlib import Path
import zipfile
from community_pack import OPS, PAGES, TEMPLATES, WORLD_SIGNALS, api, build, call, describe, digest, parse, read_plugin, validate

DOC = Path(__file__).resolve().parents[2] / "docs" / "workshop-plugin"


def reject(call, key):
    try:
        call()
    except ValueError as exc:
        assert str(exc).startswith(key), (key, exc)
    else:
        raise AssertionError(key)


def main():
    for name in TEMPLATES:
        raw = build(DOC / name)
        assert raw == build(DOC / name)
        meta, p, _ = read_plugin(raw, False)
        reject(lambda: read_plugin(raw), "community.localOnly")
        assert meta["files"]["plugin.json"] == digest((DOC / name / "plugin.json").read_bytes())
    meta, p, _ = read_plugin(build(DOC / "world-ready"), False)
    cases = json.loads((DOC / "cases.json").read_text("utf8"))
    _, plan, _ = read_plugin(build(DOC / "material-plan"), False)
    more = json.loads((DOC / "action-cases.json").read_text("utf8"))
    _, guide, _ = read_plugin(build(DOC / "scene-guide"), False)
    scenes = json.loads((DOC / "scene-cases.json").read_text("utf8"))
    _, signals, _ = read_plugin(build(DOC / "world-signals"), False)
    conditions = parse((DOC / "signal-cases.json").read_bytes())
    _, nav, _ = read_plugin(build(DOC / "map-check"), False)
    _, patrol, _ = read_plugin(build(DOC / "patrol-request"), False)
    _, move, _ = read_plugin(build(DOC / "goto-check"), False)
    _, follow, _ = read_plugin(build(DOC / "patrol-followup"), False)
    _, rewards, _ = read_plugin(build(DOC / "reward-check"), False)
    for category in ("daily", "mail"):
        op = "task." + category
        assert api(op)["capabilities"] == [op]
        assert describe(rewards)[category]["rewards"] == [{"node": "claim", "category": category}]
        reject(lambda: call(rewards, category, {}), "community.hostRequired")
        reject(lambda: call(rewards, category + "Result", {}), "community.hostRequired")
    assert api("nav.goto")["capabilities"] == ["nav.goto"] and api("task.result")["capabilities"] == ["task.read"]
    assert set(api()["taskStates"]) == set(api("task.result")["schema"]["properties"]["routes"]["required"])
    assert describe(follow)["follow"]["requiresScene"] and describe(follow)["review"]["results"][0]["maxAgeSec"] == 3600
    assert not describe(move)["go"]["requiresScene"] and describe(move)["go"]["destinations"][0]["target"]["x"] == {"param": "x"}
    reject(lambda: call(move, "go", {}), "community.hostRequired · actions.go.nodes.move")
    reject(lambda: call(move, "review", {}), "community.hostRequired · actions.review.nodes.last")
    assert api("nav.locate")["capabilities"] == ["nav.read"]
    assert api("task.patrol")["capabilities"] == ["task.patrol"]
    assert api("nav.locate")["schema"]["$defs"]["navMap"]["enum"] == list(api()["maps"])
    assert describe(nav)["near"]["requiresScene"] and not describe(patrol)["request"]["requiresScene"]
    assert describe(patrol)["request"]["patrols"][0]["routeId"] == "builtin-23c77363242e"
    reject(lambda: call(nav, "near", {}), "community.hostRequired · actions.near.nodes.check")
    reject(lambda: call(patrol, "request", {}), "community.hostRequired · actions.request.nodes.offer")
    for key in WORLD_SIGNALS:
        example = copy.deepcopy(signals)
        example["actions"]["battle"]["nodes"]["check"]["where"] = {key: True}
        validate(meta, example)
    for name in api()["interfaces"]:
        spec = api(name)
        assert spec["example"] and spec["template"] in TEMPLATES and spec["schema"]["description"]
    assert set(api("scene.select")["schema"]["$defs"]["scenePage"]["enum"]) == PAGES
    assert set(api("scene.match")["schema"]["$defs"]["worldSignals"]["properties"]) == WORLD_SIGNALS
    assert api("scene.match")["capabilities"] == ["scene.read"] and set(api()["worldSignals"]) == WORLD_SIGNALS
    assert set(api("expression")["schema"]["oneOf"][-1]["properties"]["fn"]["enum"]) == OPS.keys()
    assert describe(p)["main"]["requiresScene"] and not describe(plan)["plan"]["requiresScene"]
    for entry, args, expected in parse((DOC / "calculations.json").read_bytes()):
        assert call(plan, entry, args) == {"status": "success", "values": expected}
    reject(lambda: call(plan, "plan", {"rate": True}), "community.range")
    reject(lambda: call(plan, "plan", {"double": 1}), "community.range")
    reject(lambda: call(plan, "plan", {"other": 1}), "community.schema")
    reject(lambda: call(plan, "other", {}), "community.schema")
    reject(lambda: call(guide, "locate", {}), "community.hostRequired")
    reject(lambda: call(signals, "battle", {}), "community.hostRequired · actions.battle.nodes.check")
    groups = ((p, cases), (plan, more), (guide, scenes), (signals, conditions),
              (move, parse((DOC / "task-cases.json").read_bytes())),
              (rewards, parse((DOC / "reference-cases.json").read_bytes())),
              (nav, parse((DOC / "nav-cases.json").read_bytes())), (patrol, parse((DOC / "patrol-cases.json").read_bytes())))
    for source, group in groups:
        for field, value, key in group:
            program = copy.deepcopy(source)
            parts = field.split(".")
            target = program
            for part in parts[:-1]:
                target = target[part]
            target[parts[-1]] = value
            reject(lambda: validate(meta, program), key)
    plan["view"] = parse((DOC / "home-drafts/plugin.json").read_bytes())["view"]
    validate(meta, plan)
    del plan["view"], plan["presets"]
    plan["capabilities"] = []
    validate(meta, plan)
    optional = copy.deepcopy(p)
    optional["entry"] = "check"
    optional["parameters"]["observeNow"] = {"type": "boolean", "label": "Observe", "default": False}
    optional["nodes"]["check"] = dict(op="branch", condition={"param": "observeNow"}, onTrue="observe", onFalse="unknown")
    validate(meta, optional)
    assert call(optional, "main", {})["status"] == "partial"
    reject(lambda: call(optional, "main", {"observeNow": True}), "community.hostRequired")
    optional["capabilities"] = []
    reject(lambda: validate(meta, optional), "community.permission")
    reject(lambda: parse(b'{"a":0,"a":1}'), "community.schema")
    for name, reason in (("../plugin.json", "archive"), ("plugin.json", "digest")):
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, "w") as z:
            z.writestr("manifest.json", json.dumps(meta))
            z.writestr(name, "{}")
        reject(lambda: read_plugin(buf.getvalue(), False), "community." + reason)
    action = {k: v for k, v in p.items() if k not in ("schemaVersion", "capabilities")}
    action.update(sources=["manual"], label="World")
    multi = dict(schemaVersion=1, capabilities=["scene.read"], actions=dict(a=action, b=action))
    validate(meta, multi)
    action["sources"] = ["workflow"]
    reject(lambda: validate(meta, multi), "community.schema")
    print(f"{len(TEMPLATES)} samples, {sum(len(group) for _, group in groups)} shared rejections, API catalog, calls, ZIP and manual scope passed")


if __name__ == "__main__":
    main()
