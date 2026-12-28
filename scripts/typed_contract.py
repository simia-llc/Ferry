"""Compose Ferry's native typed Function boundary around its in-process core."""
from __future__ import annotations

import json
import re
from pathlib import Path


def signature():
    rows = []
    inputs = (("iOperation", "System.String"), ("iRequest", "System.Data.DataSet"),
              ("iBase64", "System.String"))
    outputs = (("oData", "System.Data.DataSet"), ("oBase64", "System.String"),
               ("oSuccess", "System.Boolean"), ("oErrorCode", "System.String"),
               ("oErrorMessage", "System.String"), ("oEpicorMessage", "System.String"),
               ("oRetryable", "System.Boolean"), ("oUncertain", "System.Boolean"),
               ("oNextCursor", "System.String"), ("oErrorData", "System.Data.DataSet"))
    for response, arguments in ((False, inputs), (True, outputs)):
        for order, (name, data_type) in enumerate(arguments, 1):
            rows.append({"Response": response, "ParameterID": order,
                         "ArgumentName": name, "Order": order, "DataType": data_type,
                         "Optional": False, "Description": ""})
    return rows


# What only version 2 of a browse section may use.
BROWSE_V2_TOP = {"maps", "columns", "fileActions", "values"}
BROWSE_SEARCH_KEYS = {"operation", "arg", "args", "rows", "item", "title", "passes", "sort", "errors", "why"}
BROWSE_V2_ITEM = {"meta", "icon", "location", "download", "layout", "passes"}
BROWSE_V2_LIST = {"where", "sort", "first", "errors", "more", "handler", "why"}
BROWSE_V2_BLOCKS = {"lines", "chips", "json", "handler"}
BROWSE_V2_ACTION = {"form", "copy", "save", "handler", "local", "danger", "advanced"}
# Effects that don't touch Epicor data: a read, or Ferry's own retained state.
BROWSE_NO_CONFIRM = {"read", "ownedState"}


def validate_browse(browse: dict, operations: list) -> None:
    """Refuse a browse section that a consumer couldn't draw or could draw unsafely: wrong
    version, references to folders, items or operations that don't exist, aren't advertised or have no declared
    effect, bindings that aren't plain data, a change to Epicor data with neither a confirmation nor a form, or a
    guard argument (expected*) that isn't marked required."""
    def fail(message):
        raise ValueError("Browse section: " + message)
    if not isinstance(browse, dict) or browse.get("version") not in (1, 2):
        fail("version must be 1 or 2")
    version = browse["version"]
    advertised = {o["operation"] for o in operations if o.get("advertised")}
    # The consumer takes each operation's effect from schema.describe and treats a missing one as a write, so
    # every operation the section names must declare it.
    effects = {o["operation"]: o.get("effect") for o in operations}
    folders, items = browse.get("folders", {}), browse.get("items", {})
    if not isinstance(folders, dict) or not isinstance(items, dict) or not browse.get("places"):
        fail("places, folders and items are required")

    def later(where, used):
        if version == 1 and used:
            fail(f"{where} uses {', '.join(sorted(used))}, which needs version 2")

    def operation(name, where):
        if name not in advertised:
            fail(f"{where} names operation {name!r}, which the provider doesn't advertise")
        if not isinstance(effects.get(name), str) or not effects[name]:
            fail(f"{where} names operation {name!r}, which declares no effect")

    def binding(value, where):
        if isinstance(value, dict):
            if set(value) - {"from", "as", "when", "required"} or not isinstance(value.get("from"), str):
                fail(f"{where}: a binding is {{from, as?, when?, required?}}")
            for ref in [value["from"]] + ([value["when"]] if "when" in value else []):
                if not re.fullmatch(r"(item|scope|form)\.[A-Za-z0-9_.]+", ref):
                    fail(f"{where}: {ref!r} must name item.<field>, scope.<field> or form.<field>")
            if value.get("as") not in (None, "integer", "string", "boolean"):
                fail(f"{where}: as is integer, string or boolean")
            if "required" in value and not isinstance(value["required"], bool):
                fail(f"{where}: required is true or false")
        elif value is not None and not isinstance(value, (str, int, float, bool)):
            fail(f"{where}: a literal argument is a scalar")

    def read(spec, where):
        operation(spec.get("operation"), where)
        for key, value in spec.get("args", {}).items():
            binding(value, f"{where} argument {key}")

    def condition(when, where):
        for one in when if isinstance(when, list) else [when]:
            if not isinstance(one, dict) or not isinstance(one.get("field"), str):
                fail(f"{where}: a condition names a field")
            known = {"in", "notIn", "present", "pattern", "notPattern"}
            if len(set(one) & known) != 1 or set(one) - known - {"field"}:
                fail(f"{where}: a condition is one of in, notIn, present, pattern or notPattern")
            for key in ("pattern", "notPattern"):
                if key in one:
                    try:
                        re.compile(one[key])
                    except re.error as error:
                        fail(f"{where}: {key} isn't a regular expression ({error})")

    def text(value, where):
        if isinstance(value, str):
            return
        if isinstance(value, dict) and "parts" in value:
            if not isinstance(value["parts"], list) or set(value) - {"parts", "join"}:
                fail(f"{where}: text parts are {{parts: [...], join?}}")
            for part in value["parts"]:
                text(part, where)
        elif isinstance(value, dict) and "when" in value and set(value) <= {"when", "then", "else"}:
            condition(value["when"], where)
            for key in ("then", "else"):
                if key in value:
                    text(value[key], where)
        else:
            fail(f"{where}: text is a template, {{parts, join?}} or {{when, then, else}}")

    def item(name, where):
        if name not in items:
            fail(f"{where} names item type {name!r}, which isn't defined")

    def folder(name, where):
        if name not in folders:
            fail(f"{where} names folder {name!r}, which isn't defined")

    def location(spec, where):
        for key, value in spec.items():
            binding(value, f"{where} {key}")

    def form(spec, where):
        if not isinstance(spec, dict) or not isinstance(spec.get("title"), str):
            fail(f"{where}: a form has a title")
        names = [f.get("name") for f in spec.get("fields", [])]
        if not all(isinstance(n, str) and n for n in names) or len(set(names)) != len(names):
            fail(f"{where}: every form field has its own name")

    def action(spec, where):
        later(where, set(spec) & BROWSE_V2_ACTION)
        kinds = [k for k in ("copy", "save") if k in spec]
        if kinds and ("operation" in spec or "handler" in spec or len(kinds) > 1):
            fail(f"{where}: an action is one call, copy, save or handler")
        if "when" in spec:
            condition(spec["when"], where)
        if "form" in spec:
            form(spec["form"], where)
        if "save" in spec:
            location(spec["save"].get("location", {}), f"{where} save")
        if kinds or (spec.get("local") is True and "handler" in spec and "operation" not in spec):
            return
        read(spec, where)
        if "fresh" in spec:
            read(spec["fresh"], f"{where} fresh read")
        # A change to Epicor data says so in its own words, or asks in a form, rather than in the consumer's text.
        confirm = spec.get("confirm")
        worded = (isinstance(confirm, dict) and isinstance(confirm.get("title"), str) and confirm["title"].strip()
                  and isinstance(confirm.get("message"), str) and confirm["message"].strip())
        effect = effects.get(spec.get("operation"))
        if effect not in BROWSE_NO_CONFIRM and not worded and "form" not in spec:
            fail(f"{where} changes something ({effect}) and needs confirm.title and confirm.message, or a form")
        # A guard (expectedRevision, expectedSha256, ...) filled from the item must never be dropped silently.
        for key, value in spec.get("args", {}).items():
            if key.startswith("expected") and isinstance(value, dict) and value.get("required") is not True:
                fail(f"{where} argument {key} is a guard and must be marked required: true")

    def block(spec, where):
        kind = spec.get("block")
        later(where, {kind} & BROWSE_V2_BLOCKS)
        if "when" in spec:
            condition(spec["when"], where)
        if kind == "live":
            read(spec.get("read", {}), f"{where} live block")
            shown = spec.get("show")
            for inner in shown if isinstance(shown, list) else [shown] if shown else []:
                block(inner, where)
        if kind == "handler" and not isinstance(spec.get("handler"), str):
            fail(f"{where}: a handler block names its handler")

    later("the section", set(browse) & BROWSE_V2_TOP)
    # values: words for a raw field, used wherever a consumer shows that field by name.
    values = browse.get("values", {})
    if not isinstance(values, dict) or not all(isinstance(k, str) and k for k in values):
        fail("values maps field names to text")
    for key, value in values.items():
        text(value, f"values {key}")
    maps = browse.get("maps", {})
    for key, value in values.items():
        for name in re.findall(r"\|map:([A-Za-z0-9_]+)", json.dumps(value)):
            if name not in maps:
                fail(f"values {key} uses map {name!r}, which the section doesn't define")
    for place in browse["places"]:
        where = f"place {place.get('id')}"
        folder(place.get("folder"), where)
        # category and order only say where the place belongs in the consumer's tree.
        if "category" in place and (not isinstance(place["category"], str) or not place["category"].strip()):
            fail(f"{where}: category is a non-empty text")
        if "order" in place and (isinstance(place["order"], bool) or not isinstance(place["order"], (int, float))):
            fail(f"{where}: order is a number")
    for name, spec in folders.items():
        where = f"folder {name}"
        for entry in spec.get("entries", []):
            if "folder" in entry:
                folder(entry["folder"], where)
            elif "location" not in entry:
                fail(f"{where}: an entry opens a folder or a location")
            when = entry.get("when")
            if when and "handler" in when:
                later(where, {"a handler condition"})
            elif when:
                read({"operation": when.get("probe"), "args": when.get("args", {})}, f"{where} probe")
        for key in ("list", "days"):
            if key in spec:
                later(where, set(spec[key]) & BROWSE_V2_LIST)
                if "handler" not in spec[key]:
                    read(spec[key], f"{where} {key}")
                item(spec[key].get("item"), f"{where} {key}")
                if "where" in spec[key]:
                    condition(spec[key]["where"], f"{where} {key}")
        if "search" in spec:
            # One read whose text argument the user types; its rows become items, as in a list.
            found = spec["search"]
            later(where, {"search"})
            if not isinstance(found, dict) or set(found) - BROWSE_SEARCH_KEYS:
                fail(f"{where} search: keys are {', '.join(sorted(BROWSE_SEARCH_KEYS))}")
            if not isinstance(found.get("arg"), str) or not found["arg"] or found["arg"] in found.get("args", {}):
                fail(f"{where} search: arg names the argument the typed text fills, apart from args")
            if not isinstance(found.get("rows"), str) or not found["rows"]:
                fail(f"{where} search: rows names the result field holding the rows")
            if effects.get(found.get("operation")) != "read":
                fail(f"{where} search: the operation must be a read")
            declared = next((p for o in operations if o["operation"] == found.get("operation")
                             for p in o.get("parameters", []) if p.get("name") == found["arg"]), None)
            if declared is None or declared.get("type") != "string":
                fail(f"{where} search: {found['operation']} declares no string parameter {found['arg']!r}")
            read(found, f"{where} search")
            item(found.get("item"), f"{where} search")
            if "title" in found:
                text(found["title"], f"{where} search title")
            if not all(isinstance(k, str) and isinstance(v, str) for k, v in found.get("passes", {}).items()):
                fail(f"{where} search: passes maps scope names to row fields")
        for link in spec.get("links", []):
            location(link.get("location", {}), f"{where} link")
        if "order" in spec:
            later(where, {"order"})
            if spec["order"] != "user":
                fail(f"{where}: order is \"user\", or left out to keep the provider's order")
        if "actions" in spec:
            later(where, {"actions"})
            for one in spec["actions"]:
                action(one, f"{where} action {one.get('id')}")
    for name, spec in items.items():
        where = f"item {name}"
        later(where, set(spec) & BROWSE_V2_ITEM)
        if not spec.get("key"):
            fail(f"{where} needs key fields")
        if "opens" in spec:
            folder(spec["opens"], where)
        if "location" in spec:
            location(spec["location"], f"{where} location")
        for key in ("title", "fallbackTitle", "description", "type", "status"):
            if key in spec:
                text(spec[key], f"{where} {key}")
        for key, value in spec.get("meta", {}).items():
            text(value, f"{where} meta {key}")
        if "download" in spec:
            location(spec["download"].get("location", {}), f"{where} download")
        for one in spec.get("preview", []):
            block(one, where)
        for one in spec.get("actions", []):
            action(one, f"{where} action {one.get('id')}")
    for one in browse.get("fileActions", []):
        where = f"file action {one.get('id')}"
        if not one.get("extensions") or not isinstance(one.get("handler"), str):
            fail(f"{where} names its handler and extensions")
        action(one, where)


def with_browse(schema: dict, catalog: dict) -> dict:
    """A provider's schema with its browse section, checked. The document travels as one JSON text: the typed
    boundary carries flat tables, not nested documents."""
    if "browse" in catalog:
        validate_browse(catalog["browse"], catalog["operations"])
        schema["browse"] = json.dumps(catalog["browse"], separators=(",", ":"), ensure_ascii=False)
    return schema


# The Function arguments a provider body names, renamed to the typed bridge's core variables.
CORE_RENAMES = {"iOperation": "coreOperation", "iArguments": "coreArguments", "iBase64": "coreInputBase64",
                "oResult": "coreResult", "oBase64": "coreOutputBase64"}
# Efx lifecycle operations an efxLifecycleUnqualified lane leaves unqualified (scripts/lanes.py). plugins/Efx.cs refuses the same
# list behind efxTarget121; scripts/test-version-lanes.py checks the two agree.
EFX_UNQUALIFIED_121 = {"lifecycle.lock", "lifecycle.release", "lifecycle.regenerate", "lifecycle.regenerateAll"}


def cs_verbatim_json(value, *, ascii_only: bool = False) -> str:
    """A C# verbatim string literal holding value as compact JSON."""
    return '@"' + json.dumps(value, separators=(",", ":"), ensure_ascii=ascii_only).replace('"', '""') + '"'


def _core_renames(code: str) -> str:
    for original, replacement in CORE_RENAMES.items():
        code = re.sub(rf"(?<!\.)\b{original}\b", replacement, code)
    return code


def _quoted_list(names) -> str:
    return ', '.join('"' + name + '"' for name in names)


def _effects(operations) -> list:
    return [{"operation": o["operation"], "effect": o["effect"]} for o in operations]


def _catalog(root: Path, name: str) -> dict:
    return json.loads((root / "contracts" / name / "operations.json").read_text(encoding="utf-8"))


def _catalog_contract(core: str, token: str, variable: str, schema: dict, operations: list, advertised: list) -> str:
    """Fill a catalog provider's __<token>_CONTRACT__ (its schema and every operation's effect) and __<token>_OPERATIONS__."""
    contract = 'var ' + variable + 'Schema = Newtonsoft.Json.Linq.JObject.Parse(' + cs_verbatim_json(schema) + ');\n'
    contract += ('var ' + variable + 'OperationEffects = Newtonsoft.Json.Linq.JArray.Parse(' + cs_verbatim_json(_effects(operations))
                 + ').OfType<Newtonsoft.Json.Linq.JObject>().ToArray();\n')
    return core.replace("__" + token + "_CONTRACT__", contract).replace("__" + token + "_OPERATIONS__", _quoted_list(advertised))


def render(template: str, core: str, *, host: bool) -> str:
    core = _core_renames(core)
    result = template.replace("__HOST__", "true" if host else "false")
    result = result.replace("__CORE_BODY__", core)
    if "__HOST__" in result or "__CORE_BODY__" in result:
        raise ValueError("Unresolved typed Function template token")
    return result


def render_file(root: Path, source: str, *, host: bool, file_store_ef: str = "efcore", native_api: str = "current", table_extension: str | None = None,
                core_override: str | None = None, lane=None) -> str:
    """lane: the build lane (scripts/lanes.py). Without it, the lane is resolved from file_store_ef and native_api.
    table_extension: source composed at Table's __TABLE_EXTENSION__ (default plugins/table/Extension.cs).
    A separately distributed Table build may supply its own; other plugins ignore it.
    core_override: the source text to compose instead of reading it (render_host_split uses it)."""
    from entity_framework import ENTITY_FRAMEWORKS
    from native_api import NATIVE_APIS
    import lanes
    if lane is None:
        if file_store_ef not in ENTITY_FRAMEWORKS:
            raise ValueError("FileStore EF target must be one of " + ", ".join(ENTITY_FRAMEWORKS))
        if native_api not in NATIVE_APIS:
            raise ValueError("Unknown native API profile")
        lane = lanes.resolve(root, file_store_ef=file_store_ef, native_api=native_api)
    api = lane.api
    core = core_override if core_override is not None else (root / source).read_text(encoding="utf-8")
    if host:
        core = core.replace("__IO_OPERATIONS__", (root / "server/IoOperations.cs").read_text(encoding="utf-8").replace("/*__IO_EXPORTS__*/\n", ""))
        core = core.replace("__BUNDLES__", (root / "server/Bundles.cs").read_text(encoding="utf-8"))
        core = core.replace("__IO_BATCHES__", (root / "server/IoBatches.cs").read_text(encoding="utf-8"))
        core = core.replace("__NATIVE_STAGE__", (root / "server/NativeStage.cs").read_text(encoding="utf-8"))
        # Maintained Call consumer helper, copied verbatim from Call's src/shared/UseCall.cs; qualify Data types
        # without changing its contract. It is a delegate variable (the Kinetic Check Syntax rejects local functions,
        # BPM009), so it goes before the code that calls it.
        helper = re.sub(r"\b(DataSet|DataRowState)\b", r"System.Data.\1", (root / "server/UseCall.cs").read_text(encoding="utf-8"))
        core = core.replace("__CALL_DISPATCH__", helper + "\n" + (root / "server/CallDispatch.cs").read_text(encoding="utf-8"))
        # The host reports the Core component release it was built from (plugins.list, settings.effective).
        release = json.loads((root / "scripts/release-components.json").read_text(encoding="utf-8"))["components"]["Core"]["version"]
        if not re.fullmatch(r"[0-9]+(\.[0-9]+)*", release):
            raise ValueError("Core release label must be dotted digits")
        core = core.replace("__FERRY_RELEASE__", release)
    if source == "plugins/SandboxFolder.cs":
        core = core.replace("__SANDBOX_METADATA__", (root / "plugins/sandbox/Metadata.cs").read_text(encoding="utf-8"))
    if source == "plugins/Efx.cs":
        from native_fields import EFX_KEYS, efx_fields, efx_options
        fields = {"keys": EFX_KEYS, "fields": efx_fields(api.classic)}
        operations = json.loads((root / "contracts/efx/operations.json").read_text())["operations"]
        unavailable = api.efx_unavailable
        # Efx writes are enabled on every API profile; operations the profile lacks are listed as unavailable.
        advertised = [o["operation"] for o in operations if o.get("advertised") and o["operation"] not in unavailable]
        field_enums = [{"table":f["table"],"field":f["name"],"value":v} for f in fields["fields"] for v in f.get("enumValues", [])]
        schema = {"schema": "efx-catalog/1", "fieldEnums":field_enums, "fields": [{k:v for k,v in f.items() if k != "enumValues"} for f in fields["fields"]], "operations": [{k:v for k,v in o.items() if k != "parameters"} for o in operations], "parameters": [{"operation":o["operation"], **p} for o in operations for p in o.get("parameters", [])]}
        native_options = efx_options()
        schema["targetProfile"] = lane.efx_catalog_profile
        schema["nativeWriteAdapterEnabled"] = True
        if unavailable:
            schema["unavailableOperations"] = [{"operation":operation,"reason":reason} for operation,reason in unavailable.items()]
            for operation in schema["operations"]:
                operation["available"] = operation["operation"] not in unavailable
                if not operation["available"]:
                    operation["unavailableReason"] = unavailable[operation["operation"]]
        if api.classic:
            schema["workflowFormat"] = "native-xml"
        schema["reviewFileSchema"] = "efx-review/2"
        schema["reviewIntegerEncoding"] = "SysRevID-and-unsafe-integers-as-decimal-strings"
        schema["optionFields"] = [{"nativeClass":name, **{k:v for k,v in field.items() if k != "enumValues"}} for name, option_fields in native_options.items() for field in option_fields]
        schema["optionEnums"] = [{"nativeClass":name, "field":field["name"], "value":value} for name, option_fields in native_options.items() for field in option_fields for value in field.get("enumValues", [])]
        schema["rowKeys"] = [{"table":table,"field":field,"order":order} for table,keys in fields["keys"].items() for order,field in enumerate(keys)]
        schema["representations"] = [{"representation":representation,"read":True,"writeAction":write} for representation,write in (("source.cs","Body.Code"),("usings.cs","Body.Usings"),("workflow.json","Body.Workflow"),("workflow.native.xml","explicit native workflow conversion"),("thumbnail.bin","Thumbnail"),("metadata.json","explicit field patches"),("signature.json","explicit keyed changes"),("references/*.json","explicit keyed changes"),("mappings.json","explicit keyed changes"),("definition.json","explicit changes"),("package.efxj","explicit import/install"),("package.efxb","explicit import/install"))]
        if api.classic:
            for representation in schema["representations"]:
                if representation["representation"] == "workflow.json":
                    representation.update(read=False,writeAction="unavailable on " + api.label)
                if representation["representation"] == "workflow.native.xml":
                    representation["writeAction"] = "Body.Workflow (native XML)"
        # The same list is compiled into plugins/Efx.cs behind efxTarget121; keep the two together.
        unavailable121 = EFX_UNQUALIFIED_121 if lane.efx_lifecycle_unqualified else set()
        advertised = [name for name in advertised if name not in unavailable121]
        schema["unqualifiedMutationOperations"] = [{"operation": name} for name in sorted(unavailable121)]
        contract = "const bool efxWriteTarget = true;\n"
        contract += "const bool efxTarget121 = " + ("true" if lane.efx_lifecycle_unqualified else "false") + ";\n"
        contract += 'var efxSchema = Newtonsoft.Json.Linq.JObject.Parse(' + cs_verbatim_json(schema) + ');\n'
        contract += 'var efxFields = ((Newtonsoft.Json.Linq.JArray)efxSchema["fields"]).OfType<Newtonsoft.Json.Linq.JObject>().ToArray();\n'
        contract += 'var efxOperationEffects = Newtonsoft.Json.Linq.JArray.Parse(' + cs_verbatim_json(_effects(operations)) + ').OfType<Newtonsoft.Json.Linq.JObject>().ToArray();\n'
        contract += 'var efxKeys = new System.Collections.Generic.Dictionary<string,string[]>(StringComparer.Ordinal) { ' + ', '.join('{"'+k+'",new[]{'+','.join('"'+v+'"' for v in vs)+'}}' for k,vs in fields["keys"].items()) + ' };\n'
        core = core.replace("__EFX_CONTRACT__", contract).replace("__EFX_OPERATIONS__", _quoted_list(advertised))
        for token, module in (("STATE","State"),("CHANGES","Changes"),("VIEWS","Views"),("NATIVE_READS","NativeReads"),("AUTHORING","Authoring"),("LIFECYCLE","Lifecycle"),("INPUT","Input"),("SELECTION","Selection"),("INPUT_VIEWS","InputViews"),("PACKAGES","Packages"),("METADATA","Metadata"),("CAPTURE","Capture"),("OPTIONS","Options"),("CONTENT","Content"),("COPY","Copy")):
            module_body = (root / "plugins/efx" / (module + ".cs")).read_text(encoding="utf-8")
            core = core.replace("__EFX_" + token + "__", module_body)
    if source == "plugins/Bpm.cs":
        from native_fields import BPM_KEYS, bpm_fields
        fields = {"keys": BPM_KEYS, "fields": bpm_fields()}
        catalog = _catalog(root, "bpm")
        operations = catalog["operations"]
        # Write policy: every write, or only the qualified ones. The lane may set it; otherwise the API generation does.
        qualified_writes = lane.bpm_qualified_writes
        write_enabled = qualified_writes is None
        classic_writes = set() if write_enabled else qualified_writes
        unavailable_authoring = api.bpm_unavailable_authoring
        advertised = [o["operation"] for o in operations if o.get("advertised") and (write_enabled or o["effect"] != "nativeMutation" or o["operation"] in classic_writes) and o["operation"] not in unavailable_authoring]
        schema = {"schema": "bpm-catalog/1", "targetProfile": lane.catalog_profile, "nativeWriteAdapterEnabled": write_enabled,
                  "qualification": catalog["qualification"], "reviewFileSchema": "bpm-review/1",
                  "reviewIntegerEncoding": "SysRevID-and-unsafe-integers-as-decimal-strings",
                  "fieldEnums": [{"table": f["table"], "field": f["name"], "value": v} for f in fields["fields"] for v in f.get("enumValues", [])],
                  "fields": [{k: v for k, v in f.items() if k != "enumValues"} for f in fields["fields"]],
                  "operations": [{k: v for k, v in o.items() if k != "parameters"} for o in operations],
                  "parameters": [{"operation": o["operation"], **{k: v for k, v in p.items() if k != "enum"}} for o in operations for p in o.get("parameters", [])],
                  "parameterEnums": [{"operation": o["operation"], "parameter": p["name"], "value": v} for o in operations for p in o.get("parameters", []) for v in p.get("enum", [])],
                  "excluded": catalog["excluded"],
                  "rowKeys": [{"table": table, "field": field, "order": order} for table, keys in fields["keys"].items() for order, field in enumerate(keys)],
                  "representations": [{"representation": r, "scope": s, "read": True, "writeAction": w} for r, s, w in (
                      ("metadata.json", "method", "explicit BpMethod field patches"), ("arguments.json", "method", "read-only native signature"),
                      ("directives.json", "method", "explicit directive changes"), ("definition.json", "method", "explicit changes"),
                      ("metadata.json", "directive", "explicit BpDirective field patches"), ("workflow.native.xml", "directive", "Body.Workflow (native XAML)"),
                      ("workflow.json", "directive", "Body.Workflow (Kinetic JSON)"), ("cgc.txt", "directive", "read-only native field"),
                      ("thumbnail.bin", "directive", "Thumbnail (Base64 string field)"), ("package.bpm", "export capture", "explicit import"))]}
        if not write_enabled:
            schema["unavailableOperations"] = [{"operation": o["operation"], "reason": "native writes are unqualified on this lane"} for o in operations if o["effect"] == "nativeMutation" and o["operation"] not in classic_writes]
            schema["qualifiedWriteOperations"] = sorted(classic_writes)
        if unavailable_authoring:
            schema.setdefault("unavailableOperations", []).extend({"operation": op, "reason": api.label + " BpMethod does not expose " + method} for op, method in unavailable_authoring.items())
        contract = "const bool bpmWriteTarget = " + ("true" if write_enabled else "false") + ";\n"
        contract += "const bool bpmTarget121 = " + ("true" if lane.bpm_ice51 else "false") + ";\n"
        contract += "const bool bpmClassicApi = " + ("true" if api.classic else "false") + ";\n"
        contract += "var bpmQualifiedWrites = new string[] { " + ", ".join('"' + s + '"' for s in sorted(classic_writes)) + " };\n"
        with_browse(schema, catalog)
        contract += 'var bpmSchema = Newtonsoft.Json.Linq.JObject.Parse(' + cs_verbatim_json(schema) + ');\n'
        contract += 'var bpmFields = ((Newtonsoft.Json.Linq.JArray)bpmSchema["fields"]).OfType<Newtonsoft.Json.Linq.JObject>().ToArray();\n'
        contract += 'var bpmOperationEffects = Newtonsoft.Json.Linq.JArray.Parse(' + cs_verbatim_json(_effects(operations)) + ').OfType<Newtonsoft.Json.Linq.JObject>().ToArray();\n'
        contract += 'var bpmKeys = new System.Collections.Generic.Dictionary<string,string[]>(StringComparer.Ordinal) { ' + ', '.join('{"' + k + '",new[]{' + ','.join('"' + v + '"' for v in vs) + '}}' for k, vs in fields["keys"].items()) + ' };\n'
        core = core.replace("__BPM_CONTRACT__", contract).replace("__BPM_OPERATIONS__", _quoted_list(advertised))
        for token, module in (("CHANGES", "Changes"), ("STATE", "State"), ("INPUT", "Input"), ("VIEWS", "Views"), ("CAPTURE", "Capture"),
                              ("READS", "Reads"), ("AUTHORING", "Authoring"), ("ADMIN", "Admin"), ("CONTENT", "Content"), ("COPY", "Copy"), ("COPY_CHECKS", "CopyChecks")):
            core = core.replace("__BPM_" + token + "__", (root / "plugins/bpm" / (module + ".cs")).read_text(encoding="utf-8"))
        for op, method in unavailable_authoring.items():
            pattern = r'case "' + re.escape(op) + r'": authored = svc\.' + method + r'\([^;]*; break;'
            core, count = re.subn(pattern, 'case "' + op + '": throw ferryError("CAPABILITY_UNAVAILABLE", "' + api.label + ' BpMethod does not expose ' + method + '.");', core)
            if count != 1:
                raise ValueError("Review classic BPM authoring adapter: " + op)
        if "__BPM_" in core:
            raise ValueError("Unresolved Bpm composition token")
    if source == "plugins/Baq.cs":
        catalog = _catalog(root, "baq")
        operations = catalog["operations"]
        advertised = [o["operation"] for o in operations if o.get("advertised")]
        profile = lane.catalog_profile
        schema = {"schema": "baq-catalog/1", "targetProfile": profile, "qualification": catalog["qualification"],
                  "reviewFileSchema": "baq-review/1", "reviewIntegerEncoding": "SysRevID-and-unsafe-integers-as-decimal-strings",
                  "operations": [{k: v for k, v in o.items() if k != "parameters"} for o in operations],
                  "parameters": [{"operation": o["operation"], **{k: v for k, v in p.items() if k != "enum"}} for o in operations for p in o.get("parameters", [])],
                  "parameterEnums": [{"operation": o["operation"], "parameter": p["name"], "value": v} for o in operations for p in o.get("parameters", []) for v in p.get("enum", [])],
                  "representations": catalog["representations"], "excluded": catalog["excluded"]}
        with_browse(schema, catalog)
        core = _catalog_contract(core, "BAQ", "baq", schema, operations, advertised)
        if "__BAQ_" in core:
            raise ValueError("Unresolved Baq composition token")
    if source == "plugins/Reports.cs":
        catalog = _catalog(root, "reports")
        operations = catalog["operations"]
        advertised = [o["operation"] for o in operations if o.get("advertised")]
        profile = lane.catalog_profile
        schema = {"schema": "reports-catalog/1", "targetProfile": profile, "qualification": catalog["qualification"],
                  "operations": [{k: v for k, v in o.items() if k != "parameters"} for o in operations],
                  "parameters": [{"operation": o["operation"], **{k: v for k, v in p.items() if k != "enum"}} for o in operations for p in o.get("parameters", [])],
                  "representations": catalog["representations"], "excluded": catalog["excluded"]}
        core = _catalog_contract(core, "REPORTS", "reports", schema, operations, advertised)
        for token, module in (("READS", "Reads"), ("PACKAGE", "Package"), ("WRITES", "Writes"), ("VIEWS", "Views")):
            core = core.replace("__REPORTS_" + token + "__", (root / "plugins/reports" / (module + ".cs")).read_text(encoding="utf-8"))
        if "__REPORTS_" in core:
            raise ValueError("Unresolved Reports composition token")
    if source == "plugins/Table.cs":
        catalog = _catalog(root, "table")
        operations = catalog["operations"]
        advertised = [o["operation"] for o in operations if o.get("advertised")]
        profile = lane.catalog_profile
        schema = {"schema": "table-catalog/1", "targetProfile": profile, "qualification": catalog["qualification"],
                  "operations": [{k: v for k, v in o.items() if k != "parameters"} for o in operations],
                  "parameters": [{"operation": o["operation"], **{k: v for k, v in p.items() if k != "enum"}} for o in operations for p in o.get("parameters", [])],
                  "parameterEnums": [{"operation": o["operation"], "parameter": p["name"], "value": v} for o in operations for p in o.get("parameters", []) for v in p.get("enum", [])],
                  "operators": catalog["operators"], "representations": catalog["representations"], "excluded": catalog["excluded"]}
        core = _catalog_contract(core, "TABLE", "table", schema, operations, advertised)
        extension = table_extension if table_extension is not None else (root / "plugins/table/Extension.cs").read_text(encoding="utf-8")
        core = core.replace("__TABLE_EXTENSION__", extension)
        if "__TABLE_" in core:
            raise ValueError("Unresolved Table composition token")
    if source == "plugins/SystemMonitor.cs":
        catalog = _catalog(root, "system-monitor")
        operations = catalog["operations"]
        advertised = [o["operation"] for o in operations if o.get("advertised")]
        profile = lane.catalog_profile
        schema = {"schema": "system-monitor-catalog/1", "targetProfile": profile, "scope": catalog["scope"], "qualification": catalog["qualification"],
                  "operations": [{k: v for k, v in o.items() if k != "parameters"} for o in operations],
                  "parameters": [{"operation": o["operation"], **{k: v for k, v in p.items() if k != "enum"}} for o in operations for p in o.get("parameters", [])],
                  "parameterEnums": [{"operation": o["operation"], "parameter": p["name"], "value": v} for o in operations for p in o.get("parameters", []) for v in p.get("enum", [])],
                  "outcomes": catalog["outcomes"], "excluded": catalog["excluded"]}
        with_browse(schema, catalog)
        core = _catalog_contract(core, "SYSMON", "sysmon", schema, operations, advertised)
        if "__SYSMON_" in core:
            raise ValueError("Unresolved SystemMonitor composition token")
    if source == "plugins/Attachments.cs":
        catalog = _catalog(root, "attachments")
        operations = catalog["operations"]
        advertised = [o["operation"] for o in operations if o.get("advertised")]
        profile = lane.catalog_profile
        schema = {"schema": "attachments-catalog/1", "targetProfile": profile, "qualification": catalog["qualification"],
                  "operations": [{k: v for k, v in o.items() if k != "parameters"} for o in operations],
                  "parameters": [{"operation": o["operation"], **p} for o in operations for p in o.get("parameters", [])],
                  "representations": catalog["representations"], "storageTypes": catalog["storageTypes"],
                  "errorCodes": catalog["errorCodes"], "excluded": catalog["excluded"]}
        with_browse(schema, catalog)
        core = _catalog_contract(core, "ATTACHMENTS", "attachments", schema, operations, advertised)
        if "__ATTACHMENTS_" in core:
            raise ValueError("Unresolved Attachments composition token")
    if source in ("plugins/Efx.cs", "plugins/Bpm.cs"):
        scan = (root / "plugins/content/Scan.cs").read_text(encoding="utf-8")
        pairs = json.loads((root / "contracts/content/simple-fold.json").read_text(encoding="utf-8"))["pairs"]
        fold = "var contentFoldMap = new System.Collections.Generic.Dictionary<int,int> {" + ",".join("{"+str(a)+","+str(b)+"}" for a,b in pairs) + "};"
        scan = scan.replace("__CONTENT_FOLD__", fold)
        core = core.replace("__CONTENT_SCAN__", scan).replace("__CONTENT_REPORT__", (root / "plugins/content/Report.cs").read_text(encoding="utf-8"))
    if source == "plugins/FileStore.cs":
        core = core.replace("__FILESTORE_AGGREGATE__", (root / "plugins/filestore/Aggregate.cs").read_text(encoding="utf-8"))
    evidence_provider = Path(source).stem in ("Logs", "WindowsEvents", "PostingLogs", "BOExport", "DbExport", "Ssrs")
    if evidence_provider:
        provider = Path(source).stem
        modules = root / "plugins/evidence"
        operations = (modules / (provider + "Operations.cs")).read_text(encoding="utf-8")
        early = ""
        if provider == "Logs":
            boundary = "// Selection-dependent evidence operations."
            if operations.count(boundary) != 1:
                raise ValueError("Logs composition requires one explicit selection boundary")
            early, operations = operations.split(boundary, 1)
            operations = boundary + operations
        prelude = (modules / "Prelude.cs").read_text(encoding="utf-8")
        for token, fragment in (("PRELUDE", prelude), ("EARLY", early), ("SOURCE", (modules / (provider + "Source.cs")).read_text(encoding="utf-8")), ("OPERATIONS", operations), ("DATASET", (modules / "Dataset.cs").read_text(encoding="utf-8")), ("CAPTURE", (modules / "Capture.cs").read_text(encoding="utf-8")), ("CODECS", (modules / "Codecs.cs").read_text(encoding="utf-8"))):
            core = core.replace("__EVIDENCE_" + token + "__", fragment)
        if provider == "DbExport":
            refused = api.db_rendering_unavailable
            rendering = ('throw fault("UNSUPPORTED_OPERATION", "' + refused + '");'
                         if refused else (modules / "EpicorDbRendering.cs").read_text(encoding="utf-8"))
            core = core.replace("__EVIDENCE_DB_RENDERING__", rendering).replace("__EVIDENCE_DB_RENDERING_SUPPORTED__", "false" if refused else "true")
        if provider == "Ssrs":
            core += "\n" + (modules / "SsrsCorrelation.cs").read_text(encoding="utf-8")
        if provider != "Ssrs":
            core += '\nvoid evidenceAuthorizeResource(string kind, string id, Newtonsoft.Json.Linq.JObject ready) { }\n'
        if provider not in ("Logs", "Ssrs"):
            core += '\nvoid evidenceReleaseSource(string id, Newtonsoft.Json.Linq.JObject selection) { }\n'
        if "__EVIDENCE_" in core:
            raise ValueError("Unresolved evidence provider composition token")
    if source in ("plugins/SandboxFolder.cs", "plugins/CustomizationStore.cs", "plugins/Zip.cs") or evidence_provider:
        if source != "plugins/SandboxFolder.cs":
            core = core.replace("__OWNED_IO__", (root / "plugins/managed/OwnedIO.cs").read_text(encoding="utf-8"))
            core = core.replace("__PUBLICATION__", (root / "plugins/managed/CustomizationPublication.cs").read_text(encoding="utf-8")) if source.endswith("CustomizationStore.cs") else core
            if source.endswith("Zip.cs"):
                for token, module in (("__ARCHIVE_ENGINE__", "ArchiveEngine"), ("__ARCHIVE_REQUEST_READER__", "ArchiveRequestReader"), ("__ARCHIVE_STATE__", "ArchiveState"), ("__ARCHIVE_SNAPSHOTS__", "ArchiveSnapshots"), ("__ARCHIVE_SESSION__", "ArchiveSession"), ("__ARCHIVE_ENTRY_READER__", "ArchiveEntryReader")):
                    core = core.replace(token, (root / "plugins/zip" / (module + ".cs")).read_text(encoding="utf-8"))
        adapters = root / "plugins/silica"
        for name in ("GetSilica", "GetSilicaIO", "SilicaPayload", "SilicaValue"):
            core += "\n" + (adapters / (name + ".cs")).read_text(encoding="utf-8")
    if source in ("plugins/SandboxFolder.cs", "plugins/FileTransfer.cs"):
        core += "\n" + (root / "plugins/managed/ListingPage.cs").read_text(encoding="utf-8")
    if not host:
        core += "\n" + (root / "plugins/managed/SnapshotCopy.cs").read_text(encoding="utf-8")
    if source in ("plugins/Efx.cs", "plugins/Bpm.cs"):
        core = core.replace("__WORKFLOW_COMPARISON__", (root / "plugins/content/Workflow.cs").read_text(encoding="utf-8"))
    # Version modules run on the fully composed source, so an adapter sees every fragment its plugin includes:
    # the API generation's adapters (scripts/native_api.py), then the EF flavor's (scripts/entity_framework.py).
    # Each applies only to the plugin source it is registered for.
    core = api.adapt(source, core)
    core = lane.ef.adapt(source, core)
    result = render((root / "server/TypedBridge.template.cs").read_text(encoding="utf-8"), core, host=host)
    return result if host else project_descriptor(result, source)


# Split host (docs/HOST-SPLIT.md). The I/O, batch and bundle code runs in a Private framework function of the
# same library; Dispatch passes it these host values through a DataSet carrier. The list is the exact interface
# found by Roslyn data-flow analysis of the composed host (every value the moved code reads from the host).
HOST_FRAMEWORK = "IoFramework"
HOST_FRAMEWORK_INPUTS = (
    ("a", "Newtonsoft.Json.Linq.JObject"), ("op", "string"), ("coreInputBase64", "string"),
    ("ferryError", "Func<string, string, Exception>"), ("getDescriptor", "Func<string, Newtonsoft.Json.Linq.JObject>"),
    ("goodHash", "Func<string, bool>"), ("invoke", "Func<string, string, string, string, Tuple<string, string>>"),
    ("load", "Func<Guid, Newtonsoft.Json.Linq.JObject>"), ("markProviderMutation", "Action"),
    ("parseAddress", "Func<string, Tuple<string, string>>"), ("parseObject", "Func<string, Newtonsoft.Json.Linq.JObject>"),
    ("path", "Func<Guid, string, Ice.Customization.Sandbox.FilePath>"), ("requestGuid", "Func<string, Guid>"),
    ("respond", "Action<object>"), ("save", "Action<Guid, Newtonsoft.Json.Linq.JObject>"), ("setInvokeBase64", "Action<string>"),
    ("sha", "Func<byte[], string>"), ("takeNativeCapabilities", "Func<System.Data.DataSet>"),
    ("userPath", "Func<string[], Ice.Customization.Sandbox.FilePath>"),
)
# The I/O insertion point: the two placeholder lines, adjacent, at any indentation.
HOST_FRAMEWORK_MARKER = re.compile(r"__IO_OPERATIONS__[ \t]*\r?\n[ \t]*__BUNDLES__")
# The only Dispatch handlers after the insertion point that read the framework's exports (ioTenant, ioLoad);
# scripts/test-split-host.py checks this list against server/Dispatch.cs. upload.begin needs them only with ioParentId.
HOST_FRAMEWORK_EXPORT_OPS = ("settings.effective", "upload.begin", "upload.close")
HOST_FRAMEWORK_PREFIXES = ("io.", "batch.", "bundle.")


def host_framework_signature():
    """The framework function's own signature: one carrier in, one carrier out."""
    return [{"Response": False, "ParameterID": 1, "ArgumentName": "iHost", "Order": 1, "DataType": "System.Data.DataSet", "Optional": False, "Description": ""},
            {"Response": True, "ParameterID": 1, "ArgumentName": "oFramework", "Order": 1, "DataType": "System.Data.DataSet", "Optional": False, "Description": ""}]


def host_framework_call() -> str:
    """Dispatch's side, placed at HOST_FRAMEWORK_MARKER, the I/O insertion point. It sends the carrier, checks the reply
    envelope, rethrows a returned failure inside the core's try, returns when the framework handled the operation, and
    otherwise continues with the framework's ioTenant and ioLoad. A reply it cannot read is uncertain once the moved
    code has marked a provider change, and certain otherwise."""
    name = HOST_FRAMEWORK
    def refuse(detail):
        return 'throw ferryFrameworkReplyIntegrity("' + detail + '");'
    selected = " || ".join([f'op.StartsWith("{prefix}", StringComparison.Ordinal)' for prefix in HOST_FRAMEWORK_PREFIXES]
                           + [f'op == "{export}"' for export in HOST_FRAMEWORK_EXPORT_OPS if export != "upload.begin"]
                           + ['op == "upload.begin" && a["ioParentId"] != null'])
    return "\n".join([
        "// I/O, batches and bundles run in this library's Private " + name + " function (docs/HOST-SPLIT.md). Dispatch calls it only",
        "// for those operations and for the three handlers that read its exports; every other request skips the call.",
        "string ioTenant = null;",
        'Func<string, Newtonsoft.Json.Linq.JObject> ioLoad = ferryIoNotLoaded => { throw ferryError("INTEGRITY", "Ferry\'s I/O state was not loaded for this operation; reinstall the whole Ferry library."); };',
        "if (" + selected + ")",
        "{",
        '    var ferryHostCarrier = new System.Data.DataSet("FerryHost");',
        '    var ferryHostTable = ferryHostCarrier.Tables.Add("' + name + '");',
        '    ferryHostTable.Columns.Add("Version", typeof(int));',
        *[f'    ferryHostTable.Columns.Add("{arg}", typeof({kind}));' for arg, kind in HOST_FRAMEWORK_INPUTS],
        "    ferryHostTable.Rows.Add(1, " + ", ".join(arg for arg, _ in HOST_FRAMEWORK_INPUTS) + ");",
        "    var ferryFrameworkReply = ThisLib." + name + "(ferryHostCarrier);",
        "    Func<string, Exception> ferryFrameworkReplyIntegrity = detail =>",
        "    {",
        '        var replyFailure = ferryError("INTEGRITY", "Ferry\'s ' + name + ' function returned an unexpected carrier (" + detail + "); reinstall the whole Ferry library.");',
        '        replyFailure.Data["Ferry.v1.Uncertain"] = providerMutationInvoked;',
        "        return replyFailure;",
        "    };",
        '    var ferryFrameworkTable = ferryFrameworkReply != null && ferryFrameworkReply.DataSetName == "FerryFramework" && ferryFrameworkReply.Tables.Contains("Framework") ? ferryFrameworkReply.Tables["Framework"] : null;',
        "    if (ferryFrameworkTable == null) " + refuse("no Framework table"),
        '    foreach (var ferryFrameworkColumn in new[] { "Version", "Handled", "Failure", "IoTenant", "IoLoad" })',
        "        if (!ferryFrameworkTable.Columns.Contains(ferryFrameworkColumn)) " + refuse("a column is missing"),
        "    if (ferryFrameworkTable.Rows.Count != 1) " + refuse("not one row"),
        "    var ferryFrameworkRow = ferryFrameworkTable.Rows[0];",
        "    if (ferryFrameworkRow.RowState == System.Data.DataRowState.Deleted || ferryFrameworkRow.RowState == System.Data.DataRowState.Detached) " + refuse("deleted row"),
        '    if (!(ferryFrameworkRow["Version"] is int) || (int)ferryFrameworkRow["Version"] != 1) ' + refuse("version"),
        "    // A failure is the moved code's own exception object: rethrown here, inside the core's try, it is classified exactly as inline.",
        '    var ferryFrameworkFailure = ferryFrameworkRow["Failure"];',
        "    if (!(ferryFrameworkFailure is DBNull) && !(ferryFrameworkFailure is Exception)) " + refuse("failure is not an exception"),
        "    if (ferryFrameworkFailure is Exception) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture((Exception)ferryFrameworkFailure).Throw();",
        '    if (!(ferryFrameworkRow["Handled"] is bool)) ' + refuse("handled flag"),
        '    if ((bool)ferryFrameworkRow["Handled"]) return;',
        '    ioLoad = ferryFrameworkRow["IoLoad"] as Func<string, Newtonsoft.Json.Linq.JObject>;',
        "    if (ioLoad == null) " + refuse("no ioLoad"),
        '    var ferryFrameworkTenant = ferryFrameworkRow["IoTenant"];',
        "    if (!(ferryFrameworkTenant is DBNull) && !(ferryFrameworkTenant is string)) " + refuse("tenant is not text"),
        "    ioTenant = ferryFrameworkTenant as string;",
        "}",
    ])


def host_framework_body(moved: str) -> str:
    """The framework function's body around the moved code. moved must contain the export marker once."""
    name = HOST_FRAMEWORK
    if moved.count("/*__IO_EXPORTS__*/\n") != 1:
        raise ValueError("Review the I/O export point")
    moved = moved.replace("/*__IO_EXPORTS__*/\n", 'ferryFrameworkRow["IoTenant"] = (object)ioTenant ?? DBNull.Value; ferryFrameworkRow["IoLoad"] = ioLoad;\n')
    refused = '        throw ferryFrameworkIntegrity("Ferry\'s Dispatch passed an unexpected carrier to ' + name + ' (" + {} + "); reinstall the whole Ferry library.");'
    required = ", ".join('"' + arg + '"' for arg, _ in HOST_FRAMEWORK_INPUTS)
    types = " || ".join(f'ferryHostTable.Columns["{arg}"].DataType != typeof({kind})' for arg, kind in HOST_FRAMEWORK_INPUTS)
    unpack = "\n".join(f'    var {arg} = ferryHostRow["{arg}"] as {kind};' for arg, kind in HOST_FRAMEWORK_INPUTS)
    nulls = " || ".join(f"{arg} == null" for arg, _ in HOST_FRAMEWORK_INPUTS)
    return "\n".join([
        "// Ferry host framework: I/O, batches and bundles (docs/HOST-SPLIT.md). Generated by the build from server/IoOperations.cs,",
        "// server/IoBatches.cs and server/Bundles.cs. Private: only Dispatch in this library calls it, once per request that reaches",
        "// the I/O insertion point. A carrier it refuses is refused before any moved code runs, so that refusal is certain.",
        'Func<string, Exception> ferryFrameworkIntegrity = message => { var integrityFailure = new Ice.BLException(message); integrityFailure.Data["Ferry.v1.Code"] = "INTEGRITY"; integrityFailure.Data["Ferry.v1.Retryable"] = false; integrityFailure.Data["Ferry.v1.Uncertain"] = false; return integrityFailure; };',
        'var ferryFrameworkCarrier = new System.Data.DataSet("FerryFramework");',
        'var ferryFrameworkTable = ferryFrameworkCarrier.Tables.Add("Framework");',
        'ferryFrameworkTable.Columns.Add("Version", typeof(int));',
        'ferryFrameworkTable.Columns.Add("Handled", typeof(bool));',
        'ferryFrameworkTable.Columns.Add("Failure", typeof(object));',
        'ferryFrameworkTable.Columns.Add("IoTenant", typeof(string));',
        'ferryFrameworkTable.Columns.Add("IoLoad", typeof(object));',
        "var ferryFrameworkRow = ferryFrameworkTable.Rows.Add(1, false, DBNull.Value, DBNull.Value, DBNull.Value);",
        "oFramework = ferryFrameworkCarrier;",
        "bool ferryFrameworkFellThrough = false;",
        "try",
        "{",
        '    var ferryHostTable = iHost != null && iHost.DataSetName == "FerryHost" && iHost.Tables.Contains("' + name + '") ? iHost.Tables["' + name + '"] : null;',
        "    if (ferryHostTable == null)",
        refused.format('"no ' + name + ' table"'),
        '    foreach (var ferryHostColumn in new[] { "Version", ' + required + " })",
        "        if (!ferryHostTable.Columns.Contains(ferryHostColumn))",
        refused.replace("        throw", "            throw").format('"missing " + ferryHostColumn'),
        f"    if (ferryHostTable.Columns.Count != {len(HOST_FRAMEWORK_INPUTS) + 1} || ferryHostTable.Rows.Count != 1)",
        refused.format('"unexpected columns or rows"'),
        '    if (ferryHostTable.Columns["Version"].DataType != typeof(int) || ' + types + ")",
        refused.format('"column types"'),
        "    var ferryHostRow = ferryHostTable.Rows[0];",
        "    if (ferryHostRow.RowState == System.Data.DataRowState.Deleted || ferryHostRow.RowState == System.Data.DataRowState.Detached)",
        refused.format('"deleted row"'),
        '    if (!(ferryHostRow["Version"] is int) || (int)ferryHostRow["Version"] != 1)',
        refused.format('"version"'),
        unpack,
        "    if (" + nulls + ")",
        refused.format('"a value is missing"'),
        "    // The moved code, unchanged. A handler that responds returns, which leaves this function with Handled true;",
        "    // reaching the end means the operation belongs to the rest of Dispatch.",
        moved,
        "    ferryFrameworkFellThrough = true;",
        "}",
        'catch (Exception ferryFrameworkFailure) { ferryFrameworkRow["Failure"] = ferryFrameworkFailure; }',
        'finally { ferryFrameworkRow["Handled"] = !ferryFrameworkFellThrough; }',
    ])


def render_host_split(root: Path, *, file_store_ef: str = "efcore", native_api: str = "current", lane=None) -> dict:
    """Returns {"Dispatch": code, HOST_FRAMEWORK: code}: the host as build-native.py ships it (docs/HOST-SPLIT.md).
    The lane (or the profile arguments) pass through to render_file; the host does not vary by lane."""
    dispatch = (root / "server/Dispatch.cs").read_text(encoding="utf-8")
    if len(HOST_FRAMEWORK_MARKER.findall(dispatch)) != 1:
        raise ValueError("Review the host framework insertion point")
    # The rest of Dispatch is composed exactly as render_file composes it, with the framework call in place of the moved code.
    composed = render_file(root, "server/Dispatch.cs", host=True, file_store_ef=file_store_ef, native_api=native_api, lane=lane,
                           core_override=HOST_FRAMEWORK_MARKER.sub(lambda _: host_framework_call(), dispatch))
    io = (root / "server/IoOperations.cs").read_text(encoding="utf-8").replace("__IO_BATCHES__", (root / "server/IoBatches.cs").read_text(encoding="utf-8"))
    moved = _core_renames(io + "\n" + (root / "server/Bundles.cs").read_text(encoding="utf-8"))
    return {"Dispatch": composed, HOST_FRAMEWORK: host_framework_body(moved)}


def project_descriptor(result: str, source: str) -> str:
    """Fill the bridge's descriptor projection with the source's I/O semantics, if it declares any.
    One projection serves the describe reply and the descriptor check, so both fingerprint the same document."""
    from io_contract import descriptor
    semantic = descriptor(source)
    if semantic is None:
        return result
    literal = cs_verbatim_json(semantic, ascii_only=True)
    anchor = '/*__DESCRIPTOR_PROJECTION__*/'
    injection = ('var ioSemantic = Newtonsoft.Json.Linq.JObject.Parse(' + literal + '); '
                 'foreach (var ioProperty in ioSemantic.Properties()) descriptor[ioProperty.Name] = ioProperty.Value.DeepClone();')
    if result.count(anchor) != 1:
        raise ValueError('Review semantic descriptor projection anchor')
    return result.replace(anchor, injection)
