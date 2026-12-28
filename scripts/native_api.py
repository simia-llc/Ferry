"""Epicor native API generations a lane can target (scripts/native-targets.json "nativeApi", default "current").

"current" is the API the plugin source is written against. Each older generation records what its service contract
lacks and the source adaptations that compose around it. Missing operations reflect that service contract; they are
not application limits or EF6 rules. A new generation is one more NativeApi entry in NATIVE_APIS, with adapter
functions only where the Epicor API actually differs.
"""
from __future__ import annotations

import code_tokens

CLASSIC_UNAVAILABLE = {
    "identifier.library": "ICE 4.3.200 has no EfxLibraryDesigner.IsValidLibraryId; native creation still validates its identifier.",
    "identifier.function": "ICE 4.3.200 has no EfxLibraryDesigner.IsValidFunctionId; native save still validates its identifier.",
    "identifier.parameter": "ICE 4.3.200 has no EfxLibraryDesigner.IsValidFunctionParam; native save still validates its parameter.",
    "validation.workflow": "ICE 4.3.200 has no BpMethod.ValidateKineticWidgetFunction for unsaved Function workflows.",
    "validation.code": "ICE 4.3.200 BpMethod parses BPM editor definitions, not Efx library context; Function validation selects the unavailable Editor:Custom factory.",
    "completion.code": "ICE 4.3.200 BpMethod parses BPM editor definitions, not Efx library context; Function completion selects the unavailable Editor:Custom factory.",
    "validation.expression": "ICE 4.3.200 BpMethod expression validation uses the same BPM-only editor definition and unavailable Function editor factory.",
    "completion.expression": "ICE 4.3.200 BpMethod expression completion uses the same BPM-only editor definition and unavailable Function editor factory.",
}

# Anchors are C# token sequences in the composed plugin source, comments included (scripts/code_tokens.py), so
# reformatting a plugin keeps them. Each must still occur the stated number of times, so a source change cannot
# silently skip an adaptation.
def replace_exact(source: str, old: str, new: str, count: int = 1) -> str:
    pattern = code_tokens.anchor(old)
    actual = len(pattern.findall(source))
    if actual != count:
        raise ValueError(f"Review ICE 4.3.200 adaptation: expected {count}, found {actual}: {old}")
    return pattern.sub(lambda _: new, source)


def _find(source: str, anchor: str, start: int = 0, *, end: bool = False) -> int:
    position = code_tokens.find(source, anchor, start, end=end)
    if position < 0:
        raise ValueError(f"Review ICE 4.3.200 adaptation: anchor not found: {anchor}")
    return position


def _contains(source: str, anchor: str) -> bool:
    return code_tokens.contains(source, anchor)


def _enclosing_block_end(source: str, start: int) -> int:
    position = code_tokens.enclosing_block_end(source, start)
    if position < 0:
        raise ValueError("Review ICE 4.3.200 adaptation: no enclosing block end")
    return position

def file_transfer_43(source: str) -> str:
    # The API returns the selected directory and its complete descendant
    # inventory, with server-relative FullName rather than provider-relative paths.
    # Verify one root record and its ancestry before projecting relative identities.
    source = replace_exact(source,
        'foreach (var child in svc.GetFolderContents(target.Item3, "", true, false)) { break; }',
        'if (!svc.ServerDirectoryExists(target.Item3, "")) throw ferryError("NOT_FOUND", "The native FileTransfer root does not exist.");')
    # ServerDirectoryExists answered false for a missing ancestor.
    # The current lane's walk up after a refused parent listing is not needed here.
    # Replace the rest of the ServerPathSvc lambda, from this comment to the lambda's closing brace.
    start = _find(source, '// The native listing refuses a missing directory and names its server path in the error.')
    end = _enclosing_block_end(source, start)
    source = source[:start] + '''            directoryExists = svc.ServerDirectoryExists(target.Item3, target.Item2);
            if (directoryExists) {
                var paths = svc.GetPaths(target.Item3, target.Item2, false);
                if (paths.Count > 0) directoryModified = paths.Where(entry => !entry.IsFile).OrderBy(entry => entry.FullName.Length).First().LastWriteTimeUtc;
            }
''' + source[end:]
    start = _find(source, 'Action<string> walk=null;walk=relative=>{')
    end = _find(source, '};walk(target.Item2);', start, end=True)
    source = source[:start] + '''        var inventory = svc.GetPaths(target.Item3, target.Item2, true);
        var directories = inventory.Where(entry => !entry.IsFile).OrderBy(entry => entry.FullName.Length).ToArray();
        if (inventory.Count == 0) return;
        // Native 4.3.200 represents the selected UserData root with FullName="".
        // Accept that identity only for a root request; null remains invalid.
        if (directories.Length == 0 || directories[0].FullName == null || (directories[0].FullName.Length == 0 && target.Item2.Length != 0)) throw ferryError("INVALID_REQUEST", "The native path inventory has no selected directory.");
        string nativeRoot = directories[0].FullName.Replace('\\\\','/').TrimEnd('/');
        if (directories.Count(entry => entry.FullName.Replace('\\\\','/').TrimEnd('/') == nativeRoot) != 1) throw ferryError("INVALID_REQUEST", "The native path inventory has an ambiguous selected directory.");
        string nativePrefix = nativeRoot.Length == 0 ? "" : nativeRoot + "/";
        foreach (var child in inventory) {
            string nativePath = child.FullName.Replace('\\\\','/');
            if (nativePath.TrimEnd('/') == nativeRoot) continue;
            if (!nativePath.StartsWith(nativePrefix, StringComparison.Ordinal)) throw ferryError("INVALID_REQUEST", "FileTransfer returned a path outside the selected directory.");
            string tail = nativePath.Substring(nativePrefix.Length);
            string path = target.Item2.Length == 0 ? tail : target.Item2 + "/" + tail;
            if (reserved(path.Split('/')[0])) continue;
            // Match the current lane: one name this provider cannot address is counted as
            // omitted, not thrown. The flat inventory still holds its descendants, so skip them.
            string[] classicSegments = tail.Split('/');
            // A traversal segment is a path outside the selection, not an unaddressable name.
            if (classicSegments.Any(segment => segment == "." || segment == "..")) throw ferryError("INVALID_REQUEST", "FileTransfer returned a path outside the selected directory.");
            int classicUnsafeDepth = 0;
            for (int classicDepth = 1; classicDepth <= classicSegments.Length && classicUnsafeDepth == 0; classicDepth++) {
                string classicPrefix = String.Join("/", classicSegments, 0, classicDepth);
                if (unsafePath(target.Item2.Length == 0 ? classicPrefix : target.Item2 + "/" + classicPrefix)) classicUnsafeDepth = classicDepth;
            }
            if (classicUnsafeDepth > 0 && classicUnsafeDepth < classicSegments.Length) continue;
            if (!recursive && classicSegments.Length > 1) continue;
            bool directory = !child.IsFile; string leaf = classicSegments[classicSegments.Length - 1];
            long? length = directory ? (long?)null : child.Length;
            bool matches = (kind == "both" || (directory ? kind == "directory" : kind == "file")) && leaf.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0;
            if (classicUnsafeDepth > 0) { if (matches || (recursive && directory)) omitted = checked(omitted + 1); continue; }
            if (matches) selection.Consider(path, () => info(target.Item1, path, length, child.LastWriteTimeUtc, null, null));
        }''' + source[end:]
    if _contains(source, 'svc.GetFolderContents('):
        raise ValueError("Review ICE 4.3.200 FileTransfer adaptation")
    return source

def reports_43(source: str) -> str:
    # ICE 4.3.200 has no CustomReportStoreHistorySvc.GetCustomReportStoreHistoryByPrintProgram, and its list row has
    # no DisplayPath. On 12.2 that method splits the print program on commas and runs GetList with
    # PrintProgram = '<path>' for each path, stamping DisplayPath (12.2). This is the same
    # composition over the 4.3.200 GetList, with the literal quoted; pageSize 0 is the method's own "every row".
    # Paths are split as splitPrintProgram does on 12.2: trimmed, empty segments dropped, and the trimmed path stamped.
    source = replace_exact(source,
        '''    Ice.Tablesets.CustomReportStoreHistoryListTableset listed = null;
    this.CallService<Ice.Contracts.CustomReportStoreHistorySvcContract>(svc => listed = svc.GetCustomReportStoreHistoryByPrintProgram(printProgram));
    var value = tablesetJson(listed);
    return value["CustomReportStoreHistoryList"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
''',
        '''    var rows = new Newtonsoft.Json.Linq.JArray();
    foreach (string displayPath in splitPrintProgram(printProgram))
    {
        Ice.Tablesets.CustomReportStoreHistoryListTableset listed = null; bool morePages = false;
        this.CallService<Ice.Contracts.CustomReportStoreHistorySvcContract>(svc => listed = svc.GetList("PrintProgram = " + quoted(displayPath), 0, 1, out morePages));
        var value = tablesetJson(listed);
        foreach (var row in (value["CustomReportStoreHistoryList"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>())
        {
            row["DisplayPath"] = displayPath;
            rows.Add(row);
        }
    }
    return rows;
''')
    source = replace_exact(source,
        'nativeSourceView = "CustomReportStoreHistorySvc.GetCustomReportStoreHistoryByPrintProgram"',
        'nativeSourceView = "CustomReportStoreHistorySvc.GetList"')
    if _contains(source, 'GetCustomReportStoreHistoryByPrintProgram('):
        raise ValueError("Review ICE 4.3.200 Reports adaptation")
    return source

def system_monitor_43(source: str) -> str:
    # ICE 4.3.200's SysTask row has no HostServerID. The projection leaves it out, so tasks report hostServerId as
    # null, the same value a task without a recorded host gets on the other lanes.
    return replace_exact(source, ' ["HostServerID"] = row.HostServerID,', '')

def efx_43(source: str) -> str:
    # Not adapted: GetFunctionList2 takes (libraryID, kind, functionIDStartsWith) on every API generation.
    for operation, call in (
        ('validation.code','svc.ValidateCustomCode(snippetWithScope, functionDefinition, a.Value<bool?>("isAsync") ?? false)'),
        ('completion.code','svc.GetCustomCodeCompletionInfo(snippetWithScope, a.Value<int>("position"), functionDefinition, a.Value<bool?>("isAsync") ?? false)'),
        ('validation.expression','svc.ValidateExpression(a.Value<string>("expressionWithScope"), functionDefinition)'),
        ('completion.expression','svc.GetExpressionCodeCompletionInfo(a.Value<string>("expressionWithScope"), a.Value<int>("position"), functionDefinition)')):
        source = replace_exact(source, f'case "{operation}": result = {call}; break;',
            f'case "{operation}": throw ferryError("UNSUPPORTED_OPERATION", "{CLASSIC_UNAVAILABLE[operation]}");')
    for operation, method in (('identifier.library', 'IsValidLibraryId'), ('identifier.function', 'IsValidFunctionId'), ('identifier.parameter', 'IsValidFunctionParam')):
        source = replace_exact(source,
            f'case "{operation}": designerResult = svc.{method}(required("proposedValue")); break;',
            f'case "{operation}": throw ferryError("UNSUPPORTED_OPERATION", "{CLASSIC_UNAVAILABLE[operation]}");')
    # Library copy: ICE 4.3.200 has no IsValidLibraryId. Native ImportLibrary validates the target identifier itself.
    source = replace_exact(source,
        'object identifier = null;\n    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => identifier = svc.IsValidLibraryId(targetId));',
        'object identifier = null;')
    # Library creation uses the same native check; on 4.3.200 the native save validates the identifier itself.
    source = replace_exact(source,
        'object createIdentifier = null; this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => createIdentifier = svc.IsValidLibraryId(target));',
        'object createIdentifier = null;')
    source = replace_exact(source,
        'case "validation.workflow": result = svc.ValidateKineticWidgetFunction(definition.ToString(Newtonsoft.Json.Formatting.None), functionId); break;',
        'case "validation.workflow": throw ferryError("UNSUPPORTED_OPERATION", "' + CLASSIC_UNAVAILABLE['validation.workflow'] + '");')
    source = replace_exact(source,
        'case "authoring.eol": result = svc.GetEndOfLineSequence(); break;',
        'case "authoring.eol": result = System.Environment.NewLine; break;')
    source = replace_exact(source,
        'case "authoring.dbEntities": result = svc.GetDBEntityList(a.Value<string>("nameStartsWith")); break;',
        'case "authoring.dbEntities": result = svc.GetEntityList("DB", (Ice.Contracts.BO.BpMethod.EntityFilter)0, false).Where(entity => entity.Name.StartsWith(a.Value<string>("nameStartsWith") ?? "", StringComparison.OrdinalIgnoreCase)).ToArray(); break;')
    # Read actual XML from the native Function. A BPM directive conversion is not
    # a supported substitute for the missing Function Kinetic conversion API.
    helper = '''
Func<string, string, string> readClassicWorkflow = (targetLibrary, targetFunction) => {
    var workflowDefinition = getLibrary(targetLibrary);
    var workflowRow = workflowDefinition["EfxFunction"].SingleOrDefault(candidate => candidate.Value<string>("FunctionID") == targetFunction);
    if (workflowRow == null) throw ferryError("NOT_FOUND", "The native Function is absent.");
    if (workflowRow.Value<int>("Kind") == 2) throw ferryError("REPRESENTATION_UNAVAILABLE", "A native workflow requires a widget Function.");
    return workflowRow.Value<string>("Body");
};
'''
    source = replace_exact(source, '// Int64 revisions stay exact on the public wire; native conversion occurs at save.', helper + '\n// Int64 revisions stay exact on the public wire; native conversion occurs at save.')
    source = replace_exact(source,
        'case "workflow.get": designerResult = svc.GetKineticFunction(required("libraryId"), required("functionId")); break;',
        'case "workflow.get": designerResult = readClassicWorkflow(required("libraryId"), required("functionId")); break;')
    source = replace_exact(source,
        'representation = "workflow.json", content = (string)designerResult, nativeSourceView = "designer.GetKineticFunction"',
        'representation = "workflow.native.xml", content = (string)designerResult, nativeSourceView = "designer.GetLibrary"')
    source = replace_exact(source,
        'string graph = null; this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => graph = svc.GetKineticFunction(definition["EfxLibrary"][0].Value<string>("LibraryID"), selectedFunction));\n        value = normalizeWorkflow(parseObject(graph));',
        'throw ferryError("REPRESENTATION_UNAVAILABLE", "ICE 4.3.200 exposes native workflow XML; workflow.json requires the absent GetKineticFunction API.");')
    source = replace_exact(source,
        'faithfulPackage == null ? new[] { "workflow.native.xml", "workflow.json" } : new[] { "workflow.native.xml" }',
        'new[] { "workflow.native.xml" }')
    start = _find(source, 'if (op == "validation.workflow" &&')
    end = _find(source, 'var context = ', start)
    source = source[:start] + source[end:]
    source = replace_exact(source,
        'rowToChange["Body"] = normalizeWorkflow(parseObject(cell.Value<string>("stringValue"))).ToString(Newtonsoft.Json.Formatting.None);',
        'var nativeXml = cell.Value<string>("stringValue");\n                if (!nativeXml.TrimStart().StartsWith("<", StringComparison.Ordinal)) throw ferryError("INVALID_REQUEST", "ICE 4.3.200 workflow patches require native XML.");\n                System.Xml.Linq.XDocument.Parse(nativeXml);\n                rowToChange["Body"] = nativeXml;')
    source = replace_exact(source, 'Workflow patches require a widget Function and explicit native workflow JSON.', 'Workflow patches require a widget Function and explicit native workflow XML.')
    start = _find(source, 'if (!equal && actual != null && table == "EfxFunction" && field.Name == "Body"')
    end = _find(source, 'if (!equal) differences.Add', start)
    source = source[:start] + source[end:]
    # Search catalog queries: ICE 4.3.200 runs unsaved queries on the Ecf Function tables, but its
    # EfxFunctionSignature table has no Description column. A query naming it fails with "Bad SQL statement".
    source = replace_exact(source,
        'string[] contentSignatureFields = new[] { "ArgumentName", "Description", "DataType", "DataTypeInfo" };',
        'string[] contentSignatureFields = new[] { "ArgumentName", "DataType", "DataTypeInfo" };')
    if _contains(source, 'svc.GetKineticFunction('):
        raise ValueError("Review ICE 4.3.200 Efx adaptation")
    return source


class NativeApi:
    """One native service API generation.

    classic: the generation predates Kinetic workflow JSON. Efx then reads and writes native workflow XML, its
    catalog uses the classic field profile, and Bpm copy rewrites the stored native body (bpmClassicApi).
    efx_unavailable: Efx operations the service contract lacks, with the reason each reports.
    bpm_qualified_writes: None when every Bpm native write is enabled; otherwise the only writes qualified here.
    A lane's "bpmQualifiedWrites" overrides it, for lanes that share this API but differ in qualification.
    bpm_unavailable_authoring: Bpm authoring operations whose BpMethod member is absent, mapped to that member.
    adapters: source rewrites applied after a plugin is composed, keyed by plugin source path.
    db_rendering_unavailable: None when DbExport can read report rendering; otherwise its refusal text.
    removed_references: library references this generation does not have, keyed by library ID.
    """

    def __init__(self, name: str, label: str, *, classic: bool = False, efx_unavailable: dict | None = None,
                 bpm_qualified_writes: set | None = None, bpm_unavailable_authoring: dict | None = None,
                 adapters: dict | None = None, db_rendering_unavailable: str | None = None,
                 removed_references: dict | None = None):
        self.name = name
        self.label = label
        self.classic = classic
        self.efx_unavailable = efx_unavailable or {}
        self.bpm_qualified_writes = bpm_qualified_writes
        self.bpm_unavailable_authoring = bpm_unavailable_authoring or {}
        self._adapters = adapters or {}
        self.db_rendering_unavailable = db_rendering_unavailable
        self._removed = removed_references or {}

    def adapt(self, source: str, core: str) -> str:
        """Rewrite a plugin's composed source for this generation (unchanged when it needs nothing)."""
        adapter = self._adapters.get(source)
        return adapter(core) if adapter else core

    def references(self, library_id: str, refs: list) -> list:
        removed = set(self._removed.get(library_id, ()))
        return [r for r in refs if r["ReferenceID"] not in removed]


NATIVE_APIS = {
    "current": NativeApi("current", "the current API"),
    "ice-4.3.200": NativeApi(
        "ice-4.3.200", "ICE 4.3.200", classic=True, efx_unavailable=CLASSIC_UNAVAILABLE,
        # The classic profile refuses Bpm writes except these, each supported on ICE 4.3.200.
        bpm_qualified_writes={"copy.apply"},
        # ICE 4.3.200 does not expose these BpMethod members.
        bpm_unavailable_authoring={"authoring.eol": "GetEndOfLineSequence", "authoring.dbEntities": "GetDBEntityList"},
        adapters={"plugins/Efx.cs": efx_43, "plugins/Reports.cs": reports_43,
                  "plugins/SystemMonitor.cs": system_monitor_43, "plugins/FileTransfer.cs": file_transfer_43},
        db_rendering_unavailable="ICE 4.3.200 has no report-rendering aggregate source; activity details remain available.",
        removed_references={"FerryDbExport": ["ICE.SysActivityReportRender"]},
    ),
}
