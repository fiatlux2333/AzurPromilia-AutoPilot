"""Offline author tool and the hub's v1 validator. Standard library only."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import re
import subprocess
import sys
import zipfile
import zlib

LIMIT = 512 * 1024
FILES = ("manifest.json", "plugin.json")
VERSION = r"(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}"
IDENT = r"[a-zA-Z][a-zA-Z0-9_]{0,31}"
RESERVED = {"completed", "status", "error", "duration", "count", "total", "constructor", "prototype"}
FILTERS = {"unowned", "owned", "unreached", "needStarBond", "variant", "normal", "watched"}
PAGES = {"ap.world", "ap.menu", "ap.map", "ap.region"}
WORLD_SIGNALS = {"combat", "bossBar", "skillHud", "mounted", "flying", "interact"}
MAPS = ("sprout-valley", "felis")
TASK_STATES = ("done", "partial", "unavailable", "failed", "stopped", "missing")
REWARDS = ("task.daily", "task.mail")
REF_FIELDS = {"scene.wait": ["available", "attempt"], "scene.select": ["available", "attempt"],
              "scene.match": ["available", "attempt", "matched"],
              "nav.locate": ["available", "attempt", "matched", "distanceM"],
              "task.result": ["available", "durationSec", "retry", "count", "total", "skipped", "received", "nothingToClaim"]}
FALLBACK_FIELDS = ("durationSec", "retry", "count", "total", "skipped", "distanceM")
OPS = {"add": lambda x, y: x + y, "sub": lambda x, y: x - y, "mul": lambda x, y: x * y,
       "min": min, "max": max, "ceilDiv": lambda x, y: -(-x // y), "gte": lambda x, y: x >= y}


def check(ok, field, reason="schema"):
    if not ok:
        raise ValueError(f"community.{reason} · {field}")


def obj(value, field, *names):
    check(isinstance(value, dict), field)
    if names:
        diff = set(value) ^ set(names)
        check(not diff, f"{field}.{','.join(sorted(diff))[:100]}")
    return value


def label(value, field, limit=80):
    check(isinstance(value, str) and value.strip() and len(value) <= limit
          and not re.search(r"[\x00-\x1f\x7f-\x9f\u202a-\u202e\u2066-\u2069\ud800-\udfff]", value), field)


def unique(items, field, limit):
    check(isinstance(items, list) and 1 <= len(items) <= limit
          and all(isinstance(v, str) for v in items) and len(set(items)) == len(items), field)
    return set(items)


def fields(raw, field, limit):
    check(len(obj(raw, field)) <= limit, field)
    for key, value in raw.items():
        check(re.fullmatch(IDENT, key) and key not in ("constructor", "prototype"), f"{field}.{key}")
        yield key, value


def integer(value):
    return type(value) is int and -2147483648 <= value <= 2147483647


def reference(e, path, prior, nodes, actions):
    key = e["ref"]
    check(isinstance(key, str) and key in prior, path + ".ref", "graph")
    source = nodes[key]
    op, field = source["op"], e.get("field")
    check(field in REF_FIELDS.get(op, ()), path + ".field")
    if op == "nav.locate" and field in ("matched", "distanceM"):
        check("target" in source, path + ".field")
    if op == "task.result":
        reward = actions[source["action"]]["nodes"][source["node"]]["op"] in REWARDS
        check(field != "skipped" if reward else field not in ("received", "nothingToClaim"), path + ".field")
    if field in FALLBACK_FIELDS:
        fallback = obj(e, path, "ref", "field", "fallback")["fallback"]
        check(integer(fallback), path + ".fallback")
        return min(0, fallback), max(5 if field == "retry" else 2147483647, fallback)
    obj(e, path, "ref", "field")
    return (1, source.get("attempts", 1)) if field == "attempt" else None


def expression(e, params, path, read=None, depth=0):
    check(depth <= 4, path)
    if integer(e):
        return e, e
    if type(e) is bool:
        return None
    if "param" in obj(e, path):
        name = obj(e, path, "param")["param"]
        check(isinstance(name, str) and name in params, path)
        spec = params[name]
        return None if spec["type"] == "boolean" else (spec["min"], spec["max"])
    if "ref" in e and read:
        return read(e, path)
    obj(e, path, "fn", "left", "right")
    a = expression(e["left"], params, path + ".left", read, depth + 1)
    b = expression(e["right"], params, path + ".right", read, depth + 1)
    check(a is not None and b is not None, path)
    fn = e["fn"]
    if fn == "gte":
        return None
    check(isinstance(fn, str) and fn in OPS, path)
    check(fn != "ceilDiv" or b[0] > 0, path, "range")
    bounds = [OPS[fn](x, y) for x in a for y in b]
    check(all(integer(v) for v in bounds), path, "range")
    return min(bounds), max(bounds)


def location(node, params, path, limits):
    move = node["op"] == "nav.goto"
    if move:
        obj(node, path, "op", "mapId", "mapVersion", "target")
    else:
        extra = [key for key in ("target", "onMismatch") if key in node]
        obj(node, path, "op", "mapId", "mapVersion", "timeoutMs", "onMatch", "onTimeout", *extra, *limits)
    check(node["mapId"] in MAPS and "stableFrames" not in limits, path)
    label(node["mapVersion"], path + ".mapVersion")
    targets = [] if move else [node["onMatch"]]
    if "onMismatch" in node:
        check("target" in node and isinstance(node["onMismatch"], str), path + ".onMismatch")
        targets.append(node["onMismatch"])
    if "target" in node:
        target = obj(node["target"], path + ".target", "x", "y", "radiusM")
        for field, value in target.items():
            key = path + ".target." + field
            lo, hi = (1, 60 if move else 5000) if field == "radiusM" else (0, 32768)
            if isinstance(value, dict):
                obj(value, key, "param")
                bounds = expression(value, params, key)
                valid = bounds is not None and lo <= bounds[0] <= bounds[1] <= hi
            else:
                valid = type(value) in (int, float) and lo <= value <= hi
            check(valid, key, "range")
    return targets


def result_routes(node, params, path, actions):
    obj(node, path, "op", "action", "node", "routes", *(["maxAgeSec"] if "maxAgeSec" in node else []))
    age = node.get("maxAgeSec", 3600)
    check(integer(age) and 1 <= age <= 3600, path + ".maxAgeSec", "range")
    check(isinstance(node["action"], str) and node["action"] in actions, path + ".action")
    source = obj(actions[node["action"]], path + ".action")
    nodes = obj(source.get("nodes"), path + ".node")
    check(isinstance(node["node"], str) and obj(nodes.get(node["node"]), path + ".node").get("op")
          in ("nav.goto", "task.patrol", *REWARDS), path + ".node")
    for key, spec in obj(source.get("parameters"), path + ".action").items():
        check(key in params and params[key]["type"] == obj(spec, path).get("type"), path + ".action")
    return list(obj(node["routes"], path + ".routes", *TASK_STATES).values())


def action(a, actions, named=False):
    extra = []
    if named and "outputLabels" in a:
        extra.append("outputLabels")
    obj(a, "action", "entry", "parameters", "outputs", "nodes", *extra)
    params, outputs, nodes = a["parameters"], a["outputs"], a["nodes"]
    for key, p in fields(params, "parameters", 32):
        path = "parameters." + key
        if obj(p, path).get("type") == "integer":
            obj(p, path, "label", "type", "min", "max", "default")
            check(all(integer(p[n]) for n in ("min", "max", "default"))
                  and p["min"] <= p["default"] <= p["max"], path, "range")
        else:
            obj(p, path, "label", "type", "default")
            check(p["type"] == "boolean" and type(p["default"]) is bool, path)
        label(p["label"], path)
    for key, kind in fields(outputs, "outputs", 16):
        check(key not in RESERVED and kind in ("boolean", "integer"), "outputs." + key)
    if extra:
        labels = obj(a["outputLabels"], "outputLabels")
        check(labels.keys() == outputs.keys(), "outputLabels")
        for name, text in labels.items():
            label(text, "outputLabels." + name)
    edges, required = {}, set()
    for key, node in fields(nodes, "nodes", 128):
        path = "nodes." + key
        op = obj(node, path).get("op")
        if op == "task.result":
            required.add("task.read")
            edges[key] = (0, result_routes(node, params, path, actions))
        elif op in REWARDS:
            obj(node, path, "op")
            check(not outputs, path)
            required.add(op)
            edges[key] = (0, [])
        elif op == "nav.goto":
            check(not outputs, path)
            required.add(op)
            edges[key] = (0, location(node, params, path, []))
        elif op == "task.patrol":
            obj(node, path, "op", "mapId", "routeId")
            check(not outputs and node["mapId"] in MAPS and isinstance(node["routeId"], str)
                  and re.fullmatch(r"[a-zA-Z0-9_-]{1,96}", node["routeId"]), path)
            required.add("task.patrol")
            edges[key] = (0, [])
        elif op == "finish":
            obj(node, path, "op", "status", "values")
            values = obj(node["values"], path)
            check(node["status"] in ("success", "partial") and values.keys() == outputs.keys(), path)
            edges[key] = (0, [])
        elif op == "branch":
            obj(node, path, "op", "condition", "onTrue", "onFalse")
            edges[key] = (0, [node["onTrue"], node["onFalse"]])
        else:
            limits = [k for k in ("attempts", "stableFrames") if k in node]
            required.add("nav.read" if op == "nav.locate" else "scene.read")
            if op == "nav.locate":
                targets = location(node, params, path, limits)
            elif op == "scene.wait":
                obj(node, path, "op", "page", "timeoutMs", "onMatch", "onTimeout", *limits)
                check(isinstance(node["page"], str) and node["page"] in PAGES, path + ".page")
                targets = [node["onMatch"]]
            elif op == "scene.match":
                other = "onMismatch" in node
                obj(node, path, "op", "where", "timeoutMs", "onMatch", "onTimeout", *limits,
                    *(["onMismatch"] if other else []))
                where = obj(node["where"], path + ".where")
                check(where, path + ".where")
                for signal, expected in where.items():
                    check(signal in WORLD_SIGNALS and type(expected) is bool, path + ".where." + signal)
                for signal, implied in (("flying", "mounted"), ("bossBar", "combat")):
                    check(not where.get(signal) or where.get(implied, True), path + ".where." + implied)
                check(not where.get("skillHud") or not (where.get("mounted") or where.get("flying")),
                      path + ".where.skillHud")
                targets = [node["onMatch"]]
                if other:
                    check(isinstance(node["onMismatch"], str), path + ".onMismatch")
                    targets.append(node["onMismatch"])
            else:
                check(op == "scene.select", path + ".op")
                obj(node, path, "op", "routes", "timeoutMs", "onTimeout", *limits)
                routes = obj(node["routes"], path + ".routes")
                check(len(routes) >= 2 and routes.keys() <= PAGES, path + ".routes")
                targets = list(routes.values())
            for field in limits:
                check(integer(node[field]) and 1 <= node[field] <= 3, path + "." + field, "range")
            ms = node["timeoutMs"]
            if isinstance(ms, dict):
                param = obj(ms, path, "param")["param"]
                check(isinstance(param, str) and param in params and params[param]["type"] == "integer"
                      and params[param]["min"] >= 1000, path, "range")
                ms = params[param]["max"]
            check(integer(ms) and 1000 <= ms <= 10000, path, "range")
            edges[key] = (ms * node.get("attempts", 1), [*targets, node["onTimeout"]])
    seen, stack = {}, set()

    def walk(key):
        check(isinstance(key, str) and key in edges and key not in stack, f"nodes.{key}", "graph")
        if key not in seen:
            stack.add(key)
            cost, targets = edges[key]
            seen[key] = cost + max((walk(t) for t in targets), default=0)
            stack.remove(key)
        return seen[key]

    duration = walk(a["entry"])
    check(duration <= 30000 and len(seen) == len(nodes), "entry", "graph")
    prior = {a["entry"]: set()}
    for key in reversed(seen):
        node, path = nodes[key], "nodes." + key

        def read(e, field):
            return reference(e, field, prior[key], nodes, actions)

        if node["op"] == "finish":
            for name, v in node["values"].items():
                bounds = expression(v, params, path + "." + name, read)
                check((bounds is None) == (outputs[name] == "boolean"), path + "." + name)
        elif node["op"] == "branch":
            check(expression(node["condition"], params, path + ".condition", read) is None, path)
        before_next = prior[key] | {key}
        for target in edges[key][1]:
            prior[target] = prior[target] & before_next if target in prior else before_next
    return required


def validate(m, p, public=False):
    obj(m, FILES[0], "id", "version", "title", "author", "description", "type", "game", "minHost", "mapId", "locale", "files")
    for key in ("id", "version", "minHost", "author", "title", "description"):
        label(m[key], key, 500 if key == "description" else 80)
    check(re.fullmatch(r"[a-z][a-z0-9-]{0,30}(?:\.[a-z][a-z0-9-]{0,30}){1,3}", m["id"])
          and not re.match(r"(?:apap|builtin|con|prn|aux|nul|com\d|lpt\d)\.", m["id"]), "id")
    check(m["game"] == "azur-promilia" and m["type"] == "plugin" and m["locale"] == "zh-CN"
          and m["mapId"] == "" and all(re.fullmatch(VERSION, m[k]) for k in ("version", "minHost")), FILES[0])
    check(not public or (m["minHost"] != "0.0.0" and not m["id"].startswith("example.")), "minHost/id", "localOnly")
    check(obj(p, FILES[1]).get("schemaVersion") == 1 and type(p["schemaVersion"]) is int, "schemaVersion")
    caps = set() if p.get("capabilities") == [] else unique(p.get("capabilities"), "capabilities", 9)
    keys = ["schemaVersion", "capabilities"]
    required = set()
    if "view" in p:
        keys.append("view")
        v = obj(p["view"], "view")
        if v.get("source") == "codex":
            obj(v, "view", "source", "filters", "sort")
            check(unique(v["filters"], "filters", 7) <= FILTERS and v["sort"] in ("id", "name", "missing"), "view")
            required = {"codex.read", "state.write"}
        else:
            obj(v, "view", "source", "groups", "slots", "choices")
            check(v["source"] == "draft" and integer(v["slots"]) and 1 <= v["slots"] <= 4, "view")
            for field, limit in (("groups", 16), ("choices", 32)):
                for item in unique(v[field], field, limit):
                    label(item, field)
            required = {"state.write"}
    if "actions" in p:
        keys.append("actions")
        if "presets" in p:
            check(p["presets"] is True, "presets")
            keys.append("presets")
            required.add("state.write")
        check(p["actions"], "actions")
        for key, a in fields(p["actions"], "actions", 8):
            check(obj(a, key).get("sources") == ["manual"], key)
            label(a.get("label"), key)
            try:
                required.update(action({k: val for k, val in a.items() if k not in ("sources", "label")}, p["actions"], True))
            except ValueError as exc:
                code, _, field = str(exc).partition(" · ")
                raise ValueError(f"{code} · actions.{key}.{field}") from exc
    elif "view" not in p:
        required.update(action({k: val for k, val in p.items() if k not in keys}, {"main": p}))
        keys.extend(["entry", "nodes", "parameters", "outputs"])
    obj(p, FILES[1], *keys)
    check(caps == required, "capabilities (expected " + json.dumps(sorted(required)) + ")", "permission")


def parse(raw):
    def pairs(items):
        result = dict(items)
        check(len(result) == len(items), "duplicate key")
        return result

    try:
        return json.loads(raw.decode("utf-8"), object_pairs_hook=pairs)
    except json.JSONDecodeError as exc:
        raise ValueError(f"community.schema · JSON line {exc.lineno} column {exc.colno}") from exc
    except (UnicodeError, RecursionError, OverflowError) as exc:
        raise ValueError("community.schema · JSON") from exc


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read_plugin(data, public=True):
    check(len(data) <= LIMIT, "ZIP", "archive")
    try:
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            check(len(z.infolist()) == 2 and sorted(z.namelist()) == list(FILES), "ZIP", "archive")
            for entry in z.infolist():
                check(entry.orig_filename == entry.filename and entry.file_size <= LIMIT // 2
                      and entry.compress_type in (0, 8) and not entry.flag_bits & 1, entry.filename, "archive")
            manifest, body = (z.read(f) for f in FILES)
    except (RuntimeError, zipfile.BadZipFile, OSError, EOFError, zlib.error, UnicodeError) as exc:
        raise ValueError("community.archive · ZIP") from exc
    m, p = parse(manifest), parse(body)
    check(obj(m, FILES[0]).get("files") == {FILES[1]: digest(body)}, FILES[1], "digest")
    validate(m, p, public)
    return m, p, digest(manifest)


def build(folder):
    check(sorted(f.name for f in folder.iterdir()) == list(FILES), "folder", "archive")
    for f in folder.iterdir():
        check(f.is_file() and not f.is_symlink() and f.stat().st_size <= LIMIT // 2, f.name, "archive")
    m = obj(parse((folder / FILES[0]).read_bytes()), FILES[0])
    body = (folder / FILES[1]).read_bytes()
    m["files"] = {FILES[1]: digest(body)}
    validate(m, parse(body))
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w") as z:
        for name, data in zip(FILES, (json.dumps(m, ensure_ascii=False, indent=2).encode(), body)):
            z.writestr(zipfile.ZipInfo(name), data, compress_type=zipfile.ZIP_DEFLATED)
    return buf.getvalue()


TEMPLATES = ("material-plan", "codex-list", "home-drafts", "world-ready", "scene-guide", "world-signals",
             "map-check", "patrol-request", "goto-check", "patrol-followup", "reward-check")


def docs():
    local = Path(__file__).resolve().with_name("workshop-plugin")
    return local if local.is_dir() else Path(__file__).resolve().parents[2] / "docs" / "workshop-plugin"


def initialize(folder, template, package_id, title, author):
    check(template in TEMPLATES, "template")
    source = docs() / template
    meta, _, _ = read_plugin(build(source), False)
    meta.update(id=package_id, title=title, author=author)
    body = (source / FILES[1]).read_bytes()
    validate(meta, parse(body))
    folder.mkdir(parents=True, exist_ok=False)
    for name, content in zip(FILES, (json.dumps(meta, ensure_ascii=False, indent=2).encode(), body)):
        with (folder / name).open("xb") as file:
            file.write(content)


def load(source, public=False):
    source = Path(source)
    if source.is_dir():
        data = build(source)
    else:
        check(source.stat().st_size <= LIMIT, "ZIP", "archive")
        data = source.read_bytes()
    meta, program, _ = read_plugin(data, public)
    return meta, program, data


def entries(program):
    return program.get("actions", {"main": program} if "entry" in program else {})


def describe(program):
    result = {}
    for name, item in entries(program).items():
        operations = sorted({node["op"] for node in item["nodes"].values()})
        result[name] = {"label": item.get("label", name), "parameters": item["parameters"],
                        "defaults": {key: v["default"] for key, v in item["parameters"].items()},
                        "outputs": item["outputs"], "operations": operations,
                        "requiresScene": any(op.startswith("scene.") or op == "nav.locate" for op in operations),
                        "rewards": [{"node": k, "category": n["op"].split(".")[1]}
                                    for k, n in item["nodes"].items() if n["op"] in REWARDS],
                        "destinations": [{"node": k, "mapId": n["mapId"], "mapVersion": n["mapVersion"], "target": n["target"]}
                                         for k, n in item["nodes"].items() if n["op"] == "nav.goto"],
                        "results": [{"node": k, "action": n["action"], "sourceNode": n["node"],
                                     "maxAgeSec": n.get("maxAgeSec", 3600)}
                                    for k, n in item["nodes"].items() if n["op"] == "task.result"],
                        "patrols": [{"node": k, "mapId": n["mapId"], "routeId": n["routeId"]}
                                    for k, n in item["nodes"].items() if n["op"] == "task.patrol"]}
    return result


def call(program, name, args):
    """Only call an action from a package validated by load(). Never opens a device."""
    available = entries(program)
    check(name in available, "actions." + name)
    item = available[name]
    params = item["parameters"]
    obj(args, "args")
    for key in args:
        check(key in params, "args." + key)
    values = {}
    for key, spec in params.items():
        value = args.get(key, spec["default"])
        valid = type(value) is bool if spec["type"] == "boolean" else integer(value) and spec["min"] <= value <= spec["max"]
        check(valid, "args." + key, "range")
        values[key] = value

    def evaluate(e):
        if not isinstance(e, dict):
            return e
        if "param" in e:
            return values[e["param"]]
        return OPS[e["fn"]](evaluate(e["left"]), evaluate(e["right"]))

    key = item["entry"]
    for _ in item["nodes"]:
        node = item["nodes"][key]
        if node["op"] == "finish":
            return {"status": node["status"], "values": {k: evaluate(v) for k, v in node["values"].items()}}
        check(node["op"] == "branch", f"actions.{name}.nodes.{key}", "hostRequired")
        key = node["onTrue"] if evaluate(node["condition"]) else node["onFalse"]
    raise ValueError("community.graph · entry")


def host_query(host, arg, feature):
    host = Path(host).resolve()
    exe = host / "APAP-NEXT.exe"
    # Older hosts ignore unrecognized flags and start the workbench. Check the bundled protocol first.
    schema = host / "docs" / "workshop-plugin" / "plugin.schema.json"
    check(exe.is_file() and schema.is_file() and feature in parse(schema.read_bytes()).get("$defs", {}),
          "host", "hostRequired")
    try:
        proc = subprocess.run([str(exe), "--community-probe", arg], capture_output=True, timeout=30)
    except subprocess.TimeoutExpired as exc:
        raise ValueError("community.probe · timeout") from exc
    check(proc.stdout, "host", "probe")
    result = obj(parse(proc.stdout), "probe")
    check(proc.returncode == 0, result.get("kind", "host"), "probe")
    return result


def routes(host):
    """Discover bundled patrol targets without starting a workbench or opening a player profile."""
    result = obj(host_query(host, "--routes", "navMap"), "routes", "routes")
    check(isinstance(result["routes"], list), "routes", "probe")
    for route in result["routes"]:
        obj(route, "route", "routeId", "mapId", "mapVersion", "name", "start", "points", "flight", "teleport")
        check(route["mapId"] in MAPS and isinstance(route["routeId"], str)
              and re.fullmatch(r"builtin-[0-9a-f]{12}", route["routeId"]), "route", "probe")
    return result


def probe(image, host):
    """Inspect an author's still image with an explicitly selected local APAP NEXT build."""
    image = Path(image).resolve()
    check(image.is_file() and image.suffix.lower() in (".png", ".jpg", ".jpeg", ".bmp"), "image", "probe")
    result = host_query(host, str(image), "worldSignals")
    obj(result, "probe", "page", "signals")
    signals = result["signals"]
    check((result["page"] is None and signals is None) or
          (result["page"] == "ap.world" and isinstance(signals, dict) and signals.keys() == WORLD_SIGNALS
           and all(type(v) is bool for v in signals.values())), "signals", "probe")
    return result


def api(name=None):
    """Return the interface list or one self-contained schema and a working example."""
    schema = parse((docs() / "plugin.schema.json").read_bytes())
    defs = schema["$defs"]
    catalog = {}
    for kind, field in (("node", "op"), ("view", "source")):
        for spec in defs[kind]["oneOf"]:
            key = spec["properties"][field]["const"]
            if kind == "view":
                key = "view." + key
            permissions = {"view.codex": ["codex.read", "state.write"], "view.draft": ["state.write"],
                           "nav.locate": ["nav.read"], "task.patrol": ["task.patrol"],
                           "nav.goto": ["nav.goto"], "task.result": ["task.read"], **{op: [op] for op in REWARDS}}
            catalog[key] = (spec, permissions.get(key, ["scene.read"] if key.startswith("scene.") else []))
    catalog["expression"] = (defs["expression"], [])
    if name is None:
        return {"schemaVersion": 1, "sources": ["manual"], "templates": TEMPLATES,
                "interfaces": {k: {"capabilities": perms} for k, (_, perms) in catalog.items()},
                "functions": list(OPS), "pages": sorted(PAGES), "worldSignals": sorted(WORLD_SIGNALS),
                "maps": MAPS, "taskStates": TASK_STATES, "maxWaitMs": 30000,
                "referenceFields": REF_FIELDS, "requiresFallback": FALLBACK_FIELDS}
    check(name in catalog, name, "unknownApi")
    spec, permissions = catalog[name]
    referenced = {}

    def include(value):
        if isinstance(value, dict):
            if "$ref" in value:
                key = value["$ref"].split("/")[-1]
                if key not in referenced:
                    referenced[key] = defs[key]
                    include(defs[key])
            for child in value.values():
                include(child)
        elif isinstance(value, list):
            for child in value:
                include(child)

    include(spec)
    template = {"view.codex": "codex-list", "view.draft": "home-drafts", "scene.wait": "world-ready",
                "scene.select": "scene-guide", "scene.match": "world-signals",
                "nav.locate": "map-check", "task.patrol": "patrol-request",
                "nav.goto": "goto-check", "task.result": "goto-check",
                **{op: "reward-check" for op in REWARDS}}.get(name, "material-plan")
    _, program, _ = load(docs() / template)
    if name.startswith("view."):
        example = program["view"]
    elif name == "expression":
        example = {"fn": "ceilDiv", "left": 93, "right": 8}
    else:
        example = next(n for a in entries(program).values() for n in a["nodes"].values() if n["op"] == name)
    return {"name": name, "capabilities": permissions, "template": template, "example": example,
            "schema": {"$schema": schema["$schema"], **spec, "$defs": referenced}}


def sdk(out):
    guide = docs() / "AGENT.md"
    files = {"community_pack.py": Path(__file__), "AGENTS.md": guide if guide.is_file() else docs().parent / "AGENTS.md"}
    for name in ("plugin.schema.json", "manifest.schema.json"):
        files["workshop-plugin/" + name] = docs() / name
    for template in TEMPLATES:
        load(docs() / template)
        for name in FILES:
            files[f"workshop-plugin/{template}/{name}"] = docs() / template / name
    content = {name: path.read_bytes() for name, path in files.items()}
    content["api.json"] = json.dumps(api(), indent=2).encode()
    with zipfile.ZipFile(out, "x") as archive:
        for name, raw in content.items():
            archive.writestr(zipfile.ZipInfo(name), raw, compress_type=zipfile.ZIP_DEFLATED)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("command", choices=["api", "init", "inspect", "call", "probe", "routes", "check", "preview", "pack", "sdk"])
    cli.add_argument("source", nargs="?", help="source folder, ZIP, interface name for api or screenshot for probe")
    cli.add_argument("--host", type=Path, help="trusted APAP NEXT directory for probe or routes")
    cli.add_argument("entry", nargs="?", help="action name for call")
    cli.add_argument("--args", default="{}", help="JSON argument overrides for call")
    cli.add_argument("--json", action="store_true", help="machine-readable output including validation errors")
    cli.add_argument("--out", type=Path)
    cli.add_argument("--public", action="store_true")
    cli.add_argument("--template", choices=TEMPLATES, default="material-plan")
    cli.add_argument("--id")
    cli.add_argument("--title")
    cli.add_argument("--author")
    args = cli.parse_args()
    structured = args.json or args.command in ("api", "inspect", "call", "probe", "routes")
    if structured:
        sys.stdout.reconfigure(encoding="utf-8")

    def emit(value):
        print(json.dumps(value, ensure_ascii=False))

    try:
        if args.command == "routes":
            check(args.host and not args.source and not args.out and not args.public, "routes --host <directory>")
            emit(routes(args.host))
            sys.exit(0)
        if args.command == "probe":
            check(args.host and args.source and not args.entry and not args.out and not args.public,
                  "probe <image> --host <directory>")
            emit(probe(args.source, args.host))
            sys.exit(0)
        check(args.host is None, "--host")
        if args.command == "sdk":
            if not args.out or args.source or args.public:
                cli.error("sdk requires --out file.zip")
            sdk(args.out)
            emit({"file": str(args.out), "sha256": digest(args.out.read_bytes())})
            sys.exit(0)
        if (args.entry is not None) != (args.command == "call"):
            cli.error("call requires one action name after the source")
        if args.command == "api":
            emit(api(args.source))
            sys.exit(0)
        if not args.source:
            cli.error("source folder or ZIP required")
        args.source = Path(args.source)
        if args.command == "init":
            if args.public or args.out or not all((args.id, args.title, args.author)):
                cli.error("init requires a new directory, --id, --title and --author. Local only.")
            initialize(args.source, args.template, args.id, args.title, args.author)
        m, p, data = load(args.source, args.public)
        if args.command == "call":
            emit(call(p, args.entry, parse(args.args.encode("utf-8"))))
            sys.exit(0)
        summary = {"id": m["id"], "version": m["version"], "title": m["title"],
                   "capabilities": p["capabilities"], "sha256": digest(data)}
        if args.command == "inspect":
            summary.update(actions=describe(p), view=p.get("view"), presets=p.get("presets", False))
        if args.command == "preview":
            if args.out:
                check(docs().parent.name == "docs", "preview --out", "repositoryRequired")
                script = docs().parents[1] / "web/scripts/preview-community.mjs"
                subprocess.run(["node", str(script), str(args.out.resolve())], check=True,
                               input=json.dumps({"item": m, "program": p}).encode())
            elif structured:
                summary["program"] = p
        if args.command == "pack":
            if not args.out or not args.source.is_dir():
                cli.error("pack requires a source directory and --out file.zip")
            with args.out.open("xb") as out:
                out.write(data)
        if structured:
            emit(summary)
        else:
            print(m["id"], m["version"], m["title"], *p["capabilities"], digest(data))
            if args.command == "preview" and not args.out:
                print(json.dumps(p, ensure_ascii=False, indent=2))
    except (ValueError, OSError, subprocess.CalledProcessError) as error:
        if structured:
            code, sep, field = str(error).partition(" · ")
            emit({"error": code if sep else "community.io", "field": field if sep else str(error)})
            sys.exit(2)
        cli.error(str(error))
