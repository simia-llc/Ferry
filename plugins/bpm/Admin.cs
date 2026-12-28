// Named native effects outside one method's row save. Each has an immutable operation ID and receipt.
// Observation reads the affected method rows where they are identifiable; other effects stay pending verification.
Func<string, string[], Newtonsoft.Json.Linq.JObject> observeMethods = (observeSource, codes) =>
{
    var present = new Newtonsoft.Json.Linq.JArray();
    foreach (var observedCode in codes)
    {
        var observedRows = readRows(observeSource, whereEquals("BpMethodCode", observedCode), "");
        foreach (var observedMethod in observedRows["BpMethod"].Where(row => row.Value<string>("BpMethodCode") == observedCode))
            present.Add(new Newtonsoft.Json.Linq.JObject { ["source"] = observeSource, ["methodCode"] = observedCode, ["sysRevId"] = observedMethod["SysRevID"]?.ToString() });
    }
    return new Newtonsoft.Json.Linq.JObject { ["methods"] = present };
};
Func<string[], Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray> missingMethods = (codes, observed) =>
    new Newtonsoft.Json.Linq.JArray(codes.Where(code => !observed["methods"].Any(row => row.Value<string>("methodCode") == code))
        .Select(code => new Newtonsoft.Json.Linq.JObject { ["field"] = "BpMethodCode", ["key"] = code, ["difference"] = "method-not-observed" }));
if (op == "methods.register" || op == "triggers.prepare")
{
    string[] registered = null;
    Newtonsoft.Json.Linq.JObject registerScope;
    string registerSource = op == "methods.register" ? "BO" : "DB";
    string[] tables = null;
    if (op == "methods.register")
    {
        string serviceKind = required("serviceKind");
        if (!new[] { "BO", "Lib", "Proc", "Rpt" }.Contains(serviceKind)) throw ferryError("INVALID_REQUEST", "serviceKind is BO, Lib, Proc or Rpt (native contract documentation).");
        registerScope = new Newtonsoft.Json.Linq.JObject { ["source"] = "BO", ["systemCode"] = required("systemCode"), ["serviceKind"] = serviceKind, ["serviceName"] = required("serviceName"), ["methodMask"] = required("methodMask") };
    }
    else
    {
        var tableRows = a["tables"] as Newtonsoft.Json.Linq.JArray;
        tables = tableRows?.Select(row => row is Newtonsoft.Json.Linq.JObject ? row.Value<string>("value") : (string)row).ToArray();
        // The native list mode takes bare table names (UD33, not Ice.UD33). A qualified name registers nothing and reports no error.
        if (tables == null || tables.Length == 0 || tables.Any(name => String.IsNullOrEmpty(name) || name.IndexOfAny(new[] { '.', ',', '*', ' ' }) >= 0) || tables.Distinct(StringComparer.OrdinalIgnoreCase).Count() != tables.Length)
            throw ferryError("INVALID_REQUEST", "tables must be unique bare table names without dots, commas, spaces or masks.");
        registerScope = new Newtonsoft.Json.Linq.JObject { ["source"] = "DB", ["tables"] = String.Join(",", tables) };
    }
    mutate(required("operationId"), registerScope, () =>
    {
        this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
        {
            bridgeNativeEffectInvoked = true;
            registered = op == "methods.register"
                ? svc.RegisterMethodCustomization(registerScope.Value<string>("systemCode"), registerScope.Value<string>("serviceKind"), registerScope.Value<string>("serviceName"), registerScope.Value<string>("methodMask"))
                : svc.PrepareTriggerDefinitions(String.Join(",", tables), true);
        });
        return new Newtonsoft.Json.Linq.JObject { ["methodCodes"] = new Newtonsoft.Json.Linq.JArray(registered ?? new string[0]) };
    }, null, () => observeMethods(registerSource, registered ?? new string[0]),
       observed => registered == null || registered.Length == 0 ? null : missingMethods(registered, observed));
    return;
}
if (op == "ubaq.regenerate")
{
    string queryId = required("queryId");
    string companyId = a.Value<string>("companyId");
    if (companyId == null) throw ferryError("INVALID_REQUEST", "An explicit companyId is required (the BAQ's company).");
    var regenScope = new Newtonsoft.Json.Linq.JObject { ["source"] = "DQ", ["companyId"] = companyId, ["queryId"] = queryId };
    mutate(required("operationId"), regenScope, () =>
    {
        this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => { bridgeNativeEffectInvoked = true; svc.RegenUpdatableQueryBpm(companyId, queryId); });
        return new Newtonsoft.Json.Linq.JObject { ["nativeApplyReturned"] = true };
    }, null, () =>
    {
        // DQ methods are named Ice.<company>/<BAQID with '-' as '_'>.<Method>; an all-company BAQ uses "_".
        // RegenUpdatableQueryBpm above takes the real QueryID; only this business-object lookup is mapped.
        var baseRows = readRows("DQ", whereEquals("BusinessObject", (companyId.Length == 0 ? "_" : companyId) + "/" + dqQueryName(queryId)), "");
        return new Newtonsoft.Json.Linq.JObject { ["generatedDirectives"] = new Newtonsoft.Json.Linq.JArray(baseRows["BpDirective"].Where(row => (row.Value<string>("Name") ?? "").StartsWith("##", StringComparison.Ordinal))
            .Select(row => new Newtonsoft.Json.Linq.JObject { ["directiveId"] = row["DirectiveID"], ["methodCode"] = row["BpMethodCode"], ["name"] = row["Name"], ["isEnabled"] = row["IsEnabled"], ["isUpToDate"] = row["IsUpToDate"] })) };
    }, null);
    return;
}
if (op == "group.update" || op == "group.delete")
{
    string groupName = required("directiveGroup");
    var groupScope = new Newtonsoft.Json.Linq.JObject { ["directiveGroup"] = groupName };
    string newGroup = null; bool enabled = false; int visibility = 0, reenter = 0;
    if (op == "group.update")
    {
        newGroup = a.Value<string>("newDirectiveGroup") ?? throw ferryError("INVALID_REQUEST", "newDirectiveGroup must be explicit; repeat directiveGroup to keep it.");
        enabled = a.Value<bool?>("isEnabled") ?? throw ferryError("INVALID_REQUEST", "isEnabled must be explicit.");
        visibility = a.Value<int?>("visibilityScope") ?? throw ferryError("INVALID_REQUEST", "visibilityScope must be explicit.");
        requireVisibilityScope(visibility);
        reenter = a.Value<int?>("reenterMax") ?? throw ferryError("INVALID_REQUEST", "reenterMax must be explicit.");
    }
    // Group effects reach many directives at once, so they keep the single-directive refusals.
    // Members are read in every supported source before admission. The Epicor DQ filter can hide some hooks.
    var refusedMembers = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
    foreach (string memberSource in new[] { "BO", "DB", "DQ" })
        foreach (var member in readRows(memberSource, "", whereEquals("DirectiveGroup", groupName))["BpDirective"].OfType<Newtonsoft.Json.Linq.JObject>()
            .Where(row => String.Equals(row.Value<string>("DirectiveGroup"), groupName, StringComparison.OrdinalIgnoreCase)))
        {
            string memberReason = member.Value<bool?>("IsProtected") == true ? "DIRECTIVE_PROTECTED" : generatedDirective(member) ? "DIRECTIVE_GENERATED" : null;
            if (memberReason != null) refusedMembers.Add(new Newtonsoft.Json.Linq.JObject { ["directiveId"] = member["DirectiveID"], ["source"] = memberSource,
                ["methodCode"] = member["BpMethodCode"], ["name"] = member["Name"], ["code"] = memberReason });
        }
    if (refusedMembers.Count > 0)
    {
        string memberCode = refusedMembers.Any(row => row.Value<string>("code") == "DIRECTIVE_PROTECTED") ? "DIRECTIVE_PROTECTED" : "DIRECTIVE_GENERATED";
        var groupRefusal = ferryError(memberCode, "The group contains protected or designer-generated (##) directives. Nothing was sent: " +
            String.Join(", ", refusedMembers.Select(row => row.Value<string>("source") + " " + row.Value<string>("methodCode") + " " + row.Value<string>("name") + " (" + row.Value<string>("code") + ")")));
        var groupData = new System.Data.DataSet("BpmErrors"); var groupTable = groupData.Tables.Add("RefusedDirectives");
        foreach (string column in new[] { "DirectiveId", "Source", "MethodCode", "Name", "Code" }) groupTable.Columns.Add(column);
        foreach (var refused in refusedMembers) groupTable.Rows.Add(refused.Value<string>("directiveId"), refused.Value<string>("source"), refused.Value<string>("methodCode"), refused.Value<string>("name"), refused.Value<string>("code"));
        groupRefusal.Data["Ferry.v1.ErrorData"] = groupData; throw groupRefusal;
    }
    mutate(required("operationId"), groupScope, () =>
    {
        Newtonsoft.Json.Linq.JObject outcome = new Newtonsoft.Json.Linq.JObject { ["nativeApplyReturned"] = true };
        this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
        {
            bridgeNativeEffectInvoked = true;
            // anyGroup is always false: an explicit nonempty group, never every group.
            if (op == "group.delete") svc.DeleteDirectiveGroup(false, groupName);
            else { var recompiled = Newtonsoft.Json.Linq.JObject.FromObject(svc.UpdateDirectives(groupName, newGroup, enabled, visibility, reenter)); nativeRows(recompiled); outcome["recompileOutput"] = recompiled; }
        });
        return outcome;
    }, null, null, null);
    return;
}
