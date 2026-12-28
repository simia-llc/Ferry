// Native validation of one directive. The service needs a JSON body and only the checked directive row.
// Native severities: 4 is a compile error and 3 is information. Severity 1 is also treated as an error.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, string, Newtonsoft.Json.Linq.JObject> validateDirective = (subset, directiveRow, workflowJson) =>
{
    var request = new Newtonsoft.Json.Linq.JObject {
        ["BpMethod"] = new Newtonsoft.Json.Linq.JArray(subset["BpMethod"].Select(row => { var copy = (Newtonsoft.Json.Linq.JObject)row.DeepClone(); copy["RowMod"] = ""; return copy; })),
        ["BpArgument"] = new Newtonsoft.Json.Linq.JArray(subset["BpArgument"].Select(row => { var copy = (Newtonsoft.Json.Linq.JObject)row.DeepClone(); copy["RowMod"] = ""; return copy; })),
        ["BpDirective"] = new Newtonsoft.Json.Linq.JArray(new Func<Newtonsoft.Json.Linq.JObject>(() => { var copy = (Newtonsoft.Json.Linq.JObject)directiveRow.DeepClone(); copy["Body"] = workflowJson; return copy; })()),
        ["ExtensionTables"] = new Newtonsoft.Json.Linq.JArray() };
    Newtonsoft.Json.Linq.JObject checkedRows = null;
    this.CallService<Ice.Contracts.BpMethodSvcContract>(svc => checkedRows = Newtonsoft.Json.Linq.JObject.FromObject(svc.ValidateKineticDirective(nativeTableset(request))));
    var diagnostics = checkedRows?["BpValidation"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
    return new Newtonsoft.Json.Linq.JObject { ["directiveId"] = directiveRow.Value<string>("DirectiveID"), ["diagnostics"] = diagnostics,
        ["valid"] = !diagnostics.Any(row => row.Value<int?>("Severity") == 4 || row.Value<int?>("Severity") == 1),
        ["diagnosticOrigin"] = "native-unsaved-validator", ["severityConvention"] = "native: 4 compile error, 3 information; 1 and 4 count as errors" };
};
// Validates every changed directive that will be enabled and carries (or keeps) a workflow body.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray> validateChanged = changed =>
{
    var reports = new Newtonsoft.Json.Linq.JArray();
    foreach (var changedRow in changed["BpDirective"].OfType<Newtonsoft.Json.Linq.JObject>().Where(row => (row.Value<string>("RowMod") == "U" || row.Value<string>("RowMod") == "A") && row.Value<bool?>("IsEnabled") == true))
    {
        string changedBody = changedRow.Value<string>("Body") ?? "";
        if (changedBody.Length == 0) continue;
        string checkedBody = changedBody.TrimStart().StartsWith("{", StringComparison.Ordinal) ? changedBody : liveWorkflow(directiveGuid(changedRow.Value<string>("DirectiveID")));
        reports.Add(validateDirective(changed, changedRow, checkedBody));
    }
    return reports;
};
// Joined scalar tables: one summary row per directive and one row per native diagnostic.
Func<Newtonsoft.Json.Linq.JArray, Newtonsoft.Json.Linq.JObject> flatReports = reports => new Newtonsoft.Json.Linq.JObject {
    ["summary"] = new Newtonsoft.Json.Linq.JArray(reports.Select(report => new Newtonsoft.Json.Linq.JObject { ["directiveId"] = report["directiveId"], ["valid"] = report["valid"] })),
    ["diagnostics"] = new Newtonsoft.Json.Linq.JArray(reports.SelectMany(report => report["diagnostics"].Select(row => new Newtonsoft.Json.Linq.JObject {
        ["directiveId"] = report["directiveId"], ["element"] = row["Element"], ["elementId"] = row["ElementId"], ["severity"] = row["Severity"], ["text"] = row["Text"] }))),
    ["severityConvention"] = "native: 4 compile error, 3 information; 1 and 4 count as errors" };
Func<string> validationMode = () =>
{
    string mode = a.Value<string>("validation") ?? "none";
    if (mode != "none" && mode != "report" && mode != "require") throw ferryError("INVALID_REQUEST", "validation must be none, report or require.");
    return mode;
};
Action<Newtonsoft.Json.Linq.JArray> refuseInvalid = reports =>
{
    if (!reports.Any(report => report.Value<bool>("valid") == false)) return;
    var refusal = ferryError("VALIDATION_FAILED", "Native validation found errors in a directive that would be enabled. Nothing was sent.");
    var refusalData = new System.Data.DataSet("BpmErrors"); var refusalTable = refusalData.Tables.Add("Diagnostics");
    foreach (string column in new[] { "DirectiveId", "Element", "ElementId", "Severity", "Text" }) refusalTable.Columns.Add(column);
    foreach (var report in reports) foreach (var row in report["diagnostics"]) refusalTable.Rows.Add(report.Value<string>("directiveId"), row.Value<string>("Element"), row.Value<string>("ElementId"), row.Value<string>("Severity"), row.Value<string>("Text"));
    refusal.Data["Ferry.v1.ErrorData"] = refusalData; throw refusal;
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> compilationFacts = persisted => new Newtonsoft.Json.Linq.JObject {
    ["directives"] = new Newtonsoft.Json.Linq.JArray(persisted["BpDirective"].Select(row => new Newtonsoft.Json.Linq.JObject {
        ["directiveId"] = row["DirectiveID"], ["isEnabled"] = row["IsEnabled"], ["isUpToDate"] = row["IsUpToDate"], ["compilerDiagnostics"] = row["CompilerDiagnostics"] })) };
if (op == "changes.preview" || op == "changes.apply" || op == "directive.create")
{
    string changeSource = checkedSource(required("source")), changeCode = required("methodCode");
    var current = getMethod(changeSource, changeCode);
    if (required("expectedDigest") != methodDigest(current))
    {
        var conflict = ferryError("CONFLICT", "The method changed. Preserve the draft and reread its native tokens.");
        var conflicts = new System.Data.DataSet("BpmErrors"); var conflictTable = conflicts.Tables.Add("Conflicts");
        foreach (string column in new[] { "Source", "MethodCode", "ExpectedDigest", "ObservedDigest" }) conflictTable.Columns.Add(column);
        conflictTable.Rows.Add(changeSource, changeCode, required("expectedDigest"), methodDigest(current)); conflict.Data["Ferry.v1.ErrorData"] = conflicts; throw conflict;
    }
    Newtonsoft.Json.Linq.JObject createRow = null;
    if (op == "directive.create")
    {
        int directiveType = a.Value<int?>("directiveType") ?? throw ferryError("INVALID_REQUEST", "An explicit directiveType is required.");
        Ice.Tablesets.BpMethodTableset defaults = nativeTableset(new Newtonsoft.Json.Linq.JObject { ["BpMethod"] = current["BpMethod"], ["BpArgument"] = current["BpArgument"], ["BpDirective"] = new Newtonsoft.Json.Linq.JArray(), ["ExtensionTables"] = new Newtonsoft.Json.Linq.JArray() });
        this.CallService<Ice.Contracts.BpMethodSvcContract>(svc => svc.GetNewBpDirectiveEx(ref defaults, changeSource, changeCode, directiveType));
        var defaulted = Newtonsoft.Json.Linq.JObject.FromObject(defaults); nativeRows(defaulted);
        createRow = defaulted["BpDirective"].OfType<Newtonsoft.Json.Linq.JObject>().SingleOrDefault(row => row.Value<string>("RowMod") == "A") ?? defaulted["BpDirective"].OfType<Newtonsoft.Json.Linq.JObject>().LastOrDefault();
        if (createRow == null) throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "The native service returned no new directive row.");
        // Preserve empty behavior as a materialized empty workflow (see emptyKineticWorkflow).
        if (bpmTarget121 && String.IsNullOrEmpty(createRow.Value<string>("Body")))
            createRow["Body"] = emptyKineticWorkflow;
        if (a["changes"] is Newtonsoft.Json.Linq.JArray createChanges && createChanges.Any()) throw ferryError("INVALID_REQUEST", "directive.create takes values for changeId \"directive\" only.");
    }
    var changed = applyChanges(current, a, createRow);
    string mode = validationMode();
    var reports = mode == "none" ? null : validateChanged(changed);
    if (mode == "require") refuseInvalid(reports);
    if (op == "changes.preview") { lossless(changed); if (reports != null) changed["validation"] = flatReports(reports); respond(changed); return; }
    var scopeFacts = new Newtonsoft.Json.Linq.JObject { ["source"] = changeSource, ["methodCode"] = changeCode };
    if (createRow != null) scopeFacts["directiveId"] = createRow.Value<string>("DirectiveID");
    var update = updateTableset(current, changed);
    mutate(required("operationId"), scopeFacts, () =>
    {
        var native = nativeTableset(update);
        this.CallService<Ice.Contracts.BpMethodSvcContract>(svc => { bridgeNativeEffectInvoked = true; svc.Update(ref native); });
        var result = new Newtonsoft.Json.Linq.JObject { ["nativeApplyReturned"] = true };
        if (createRow != null) result["directiveId"] = createRow.Value<string>("DirectiveID");
        if (reports != null) result["validation"] = flatReports(reports);
        return result;
    }, changed, () =>
    {
        var persisted = readMethod(changeSource, changeCode);
        // sourceDigest is the method.get digest of the method rows, taken before compilation facts are added.
        // A caller passes it as the next expectedDigest.
        // readbackDigest covers the whole readback, compilation facts included, so it is not a method digest.
        string persistedDigest = methodDigest(persisted);
        persisted["compilation"] = compilationFacts(persisted);
        persisted["sourceDigest"] = persistedDigest;
        return persisted;
    }, persisted => compareChanges(changed, persisted));
    return;
}
if (op.StartsWith("validation.", StringComparison.Ordinal) || op.StartsWith("completion.", StringComparison.Ordinal))
{
    var subset = getMethod(required("source"), required("methodCode"));
    if (a.Value<string>("expectedDigest") != null && a.Value<string>("expectedDigest") != methodDigest(subset))
        throw ferryError("CONFLICT", "The unsaved draft's base method changed.");
    string draftRevision = required("draftRevision");
    if (a["changes"] is Newtonsoft.Json.Linq.JArray draftChanges && draftChanges.Any()) subset = applyChanges(subset, a, null);
    string draftDirective = directiveGuid(required("directiveId")).ToString("D");
    var selectedRow = subset["BpDirective"].OfType<Newtonsoft.Json.Linq.JObject>().SingleOrDefault(row => String.Equals(row.Value<string>("DirectiveID"), draftDirective, StringComparison.OrdinalIgnoreCase));
    if (selectedRow == null) throw ferryError("NOT_FOUND", "The directive is not part of this method.");
    string workflowJson = draftWorkflow(subset, draftDirective);
    if (op == "validation.directive")
    {
        if (workflowJson.Length == 0) throw ferryError("REPRESENTATION_UNAVAILABLE", "The directive has no workflow body to validate.");
        var directiveReport = validateDirective(subset, selectedRow, workflowJson); directiveReport["draftRevision"] = draftRevision;
        respond(directiveReport); return;
    }
    string context = functionDefinition(subset, draftDirective, workflowJson);
    object nativeOutput = null;
    this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
    {
        switch (op)
        {
            case "validation.code": nativeOutput = svc.ValidateCustomCode(new Newtonsoft.Json.Linq.JObject { ["Code"] = required("snippet"), ["IsCondition"] = a.Value<bool?>("isCondition") ?? false }.ToString(Newtonsoft.Json.Formatting.None), context, a.Value<bool?>("isAsync") ?? false); break;
            case "completion.code": nativeOutput = svc.GetCustomCodeCompletionInfo(new Newtonsoft.Json.Linq.JObject { ["Code"] = required("snippet"), ["IsCondition"] = a.Value<bool?>("isCondition") ?? false }.ToString(Newtonsoft.Json.Formatting.None), a.Value<int?>("position") ?? throw ferryError("INVALID_REQUEST", "position is required."), context, a.Value<bool?>("isAsync") ?? false); break;
            case "validation.expression": nativeOutput = svc.ValidateExpression(required("expressionWithScope"), context); break;
            case "completion.expression": nativeOutput = svc.GetExpressionCodeCompletionInfo(required("expressionWithScope"), a.Value<int?>("position") ?? throw ferryError("INVALID_REQUEST", "position is required."), context); break;
            default: throw ferryError("INVALID_REQUEST", "Unknown draft operation.");
        }
    });
    if (nativeOutput == null) throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "The native draft service returned no result.");
    var output = Newtonsoft.Json.Linq.JObject.FromObject(nativeOutput);
    output["draftRevision"] = draftRevision;
    if (op.StartsWith("validation.", StringComparison.Ordinal))
    {
        var errors = output["diagnostics"] as Newtonsoft.Json.Linq.JArray ?? output["Diagnostics"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
        output["diagnostics"] = errors; output.Remove("Diagnostics");
        // ValidateCustomCode and ValidateExpression return CodeDiagnostic rows, where severity 2 is CodeDiagnosticSevertity.Error.
        output["valid"] = !errors.Any(row => (row.Value<int?>("Severity") ?? row.Value<int?>("severity")) == 2);
        output["diagnosticOrigin"] = "native-unsaved-validator";
    }
    respond(output); return;
}
if (op.StartsWith("authoring.", StringComparison.Ordinal))
{
    object authored = null;
    this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
    {
        switch (op)
        {
            case "authoring.widgets": authored = svc.GetWidgets(); break;
            case "authoring.eol": authored = svc.GetEndOfLineSequence(); break;
            case "authoring.references": authored = svc.GetAvailableReferences(required("referenceGroup")); break;
            case "authoring.variableTypes": authored = svc.GetDirectiveVariableTypes(); break;
            case "authoring.identifier": authored = svc.IsValidIdentifier(required("varName")); break;
            case "authoring.dbEntities": authored = svc.GetDBEntityList(a.Value<string>("nameStartsWith") ?? ""); break;
            case "authoring.types": authored = svc.GetMatchedTypes(required("assemblyId"), a.Value<string>("baseType"), a.Value<string>("typeStartsWith"), a.Value<string>("typeEndsWith")); break;
            case "authoring.classes": authored = svc.GetMatchedClasses(required("assemblyId"), a.Value<string>("matchToMethod"), a.Value<string>("methodSource")); break;
            case "authoring.externalFolders": authored = svc.GetFoldersForExternalAssemblies(); break;
            case "authoring.groups": authored = svc.GetDirectiveGroups(required("sources")); break;
            case "authoring.entities":
                int filter = a.Value<int?>("filter") ?? 0;
                if (filter < 0 || filter > 2) throw ferryError("INVALID_REQUEST", "filter is 0 (all), 1 (framework) or 2 (product).");
                authored = svc.GetEntityList(checkedSource(required("source")), (Ice.Contracts.BO.BpMethod.EntityFilter)filter, a.Value<bool?>("withDirectivesOnly") ?? false); break;
            case "authoring.services": authored = svc.GetBpmDirectiveServicesTS(); break;
            case "authoring.tables": authored = svc.GetBpmDirectiveTablesTS(); break;
            default: throw ferryError("INVALID_REQUEST", "Unknown authoring operation.");
        }
    });
    if (authored == null) { respond(new { available = false }); return; }
    if (authored is string || authored is bool) { respond(new { value = authored }); return; }
    if (authored is System.Collections.Generic.List<Ice.Contracts.BO.BpMethod.ClassInfo>)
    {
        // Each class carries method collections; project them as joined scalar rows.
        var classList = (System.Collections.Generic.List<Ice.Contracts.BO.BpMethod.ClassInfo>)authored;
        respond(new { classes = classList.Select(info => new { name = info.Name, requiresDbContext = info.RequiresDbContext }),
            methods = classList.SelectMany(info => info.Methods.Select(item => new { className = info.Name, method = item.Item1, isStatic = false, nativeFlag = item.Item2 })
                .Concat(info.StaticMethods.Select(item => new { className = info.Name, method = item.Item1, isStatic = true, nativeFlag = item.Item2 }))) });
        return;
    }
    var authoredToken = Newtonsoft.Json.Linq.JToken.FromObject(authored);
    if (authoredToken is Newtonsoft.Json.Linq.JObject) { nativeRows((Newtonsoft.Json.Linq.JObject)authoredToken); respond(authoredToken); }
    else respond(new { items = authoredToken });
    return;
}
