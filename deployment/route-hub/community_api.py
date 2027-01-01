"""Schema extraction for the offline author API. No service dependencies."""


def interfaces(schema, rewards):
    defs = schema["$defs"]
    catalog = {}
    permissions = {"view.codex": ["codex.read", "state.write"], "view.draft": ["state.write"],
                   "view.dashboard": ["state.write"], "nav.locate": ["nav.read"], "task.patrol": ["task.patrol"],
                   "nav.goto": ["nav.goto"], "task.result": ["task.read"], **{op: [op] for op in rewards}}
    for kind, field in (("node", "op"), ("view", "source")):
        for spec in defs[kind]["oneOf"]:
            if "$ref" in spec:
                spec = defs[spec["$ref"].split("/")[-1]]
            key = spec["properties"][field]["const"]
            if kind == "view":
                key = "view." + key
            catalog[key] = (spec, permissions.get(key, ["scene.read"] if key.startswith("scene.") else []))
    catalog["expression"] = (defs["expression"], [])

    catalog["plans"] = (defs["plans"], ["workflow.add"])
    return catalog


def details(key, perms, pages, coordinates):
    if key == "plans":
        return {"schemaVersion": 2, "capabilities": perms, "requiresConfirmation": True,
                "templates": ["material-run", "home-assistant"], "startsImmediately": False,
                "conditionalCapabilities": {"op": ["task.patrol", "task.daily", "task.mail", "task.home"],
                                            "revisit": "home.revisit"}}

    info = {"capabilities": perms}
    if key == "view.dashboard":
        info.update(schemaVersion=2, conditionalCapabilities={"codex": "codex.read", "map": "map.layer"})
    elif key in ("scene.wait", "scene.select"):
        info["v2Pages"] = sorted(pages)
    elif key == "scene.match":
        info["v2Signals"] = {"enemyBar": {"const": True, "excludes": {"combat": False}, "missing": "wait"}}
    elif key in ("nav.locate", "expression"):
        info["v2Coordinates"] = {"fields": coordinates, "rounding": "nearestAwayFromZero", "missing": "fallback"}
    return info


def standalone(schema, spec):
    defs = schema["$defs"]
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
    return {"$schema": schema["$schema"], **spec, "$defs": referenced}
