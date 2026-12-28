// Directive context uses these FunctionKind/Target.kind pairs: DQ 1/2, BO 0/0, DB 2/1.
// Arguments use Kind 2.
// Directions are INPUT 0, OUTPUT 1, INPUT-OUTPUT 2, and RETVAL 3.
Func<Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JToken> camelTypeData = null;
camelTypeData = token =>
{
    if (token is Newtonsoft.Json.Linq.JArray) return new Newtonsoft.Json.Linq.JArray(((Newtonsoft.Json.Linq.JArray)token).Select(camelTypeData));
    if (!(token is Newtonsoft.Json.Linq.JObject)) return token == null ? new Newtonsoft.Json.Linq.JObject() : token.DeepClone();
    var camelOutput = new Newtonsoft.Json.Linq.JObject();
    foreach (var member in ((Newtonsoft.Json.Linq.JObject)token).Properties().Where(p => p.Name != "$type"))
        camelOutput[member.Name.Length == 0 ? member.Name : Char.ToLowerInvariant(member.Name[0]) + member.Name.Substring(1)] = camelTypeData(member.Value);
    return camelOutput;
};
Func<Newtonsoft.Json.Linq.JObject, string, string, string> functionDefinition = (subset, directiveIdText, workflowJson) =>
{
    var methodRow = subset["BpMethod"].Single();
    string contextSource = methodRow.Value<string>("Source"), code = methodRow.Value<string>("BpMethodCode");
    int functionKind = contextSource == "DQ" ? 1 : contextSource == "BO" ? 0 : 2, targetKind = contextSource == "DQ" ? 2 : contextSource == "BO" ? 0 : 1;
    int lastDot = code.LastIndexOf('.'); string methodName = lastDot >= 0 ? code.Substring(lastDot + 1) : code;
    string head = lastDot >= 0 ? code.Substring(0, lastDot) : ""; int firstDot = head.IndexOf('.');
    string system = firstDot >= 0 ? head.Substring(0, firstDot) : head, rest = firstDot >= 0 ? head.Substring(firstDot + 1) : "";
    if (contextSource == "BO") { int nsDot = rest.IndexOf('.'); rest = nsDot >= 0 ? rest.Substring(nsDot + 1) : rest; }
    var directions = new System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal) { { "INPUT", 0 }, { "OUTPUT", 1 }, { "INPUT-OUTPUT", 2 }, { "RETVAL", 3 } };
    var arguments = new Newtonsoft.Json.Linq.JArray(subset["BpArgument"].Select(argument => new Newtonsoft.Json.Linq.JObject {
        ["Name"] = argument.Value<string>("BpArgumentName") ?? "", ["Type"] = argument.Value<string>("TypeInfo") ?? "", ["TypeName"] = argument.Value<string>("Type") ?? "",
        ["Direction"] = directions.ContainsKey(argument.Value<string>("Direction") ?? "") ? directions[argument.Value<string>("Direction")] : 0, ["Kind"] = 2 }));
    var variables = new Newtonsoft.Json.Linq.JArray();
    if (!String.IsNullOrEmpty(workflowJson) && parseObject(workflowJson)["Variables"] is Newtonsoft.Json.Linq.JArray workflowVariables)
        foreach (var variable in workflowVariables.OfType<Newtonsoft.Json.Linq.JObject>())
        {
            var typeData = variable["TypeData"] ?? variable["Type"];
            var typeObject = typeData as Newtonsoft.Json.Linq.JObject;
            string typeName = String.Join(".", new[] { typeObject?.Value<string>("Namespace") ?? typeObject?.Value<string>("namespace"), typeObject?.Value<string>("Name") ?? typeObject?.Value<string>("name") }.Where(part => !String.IsNullOrEmpty(part)));
            variables.Add(new Newtonsoft.Json.Linq.JObject { ["Name"] = variable.Value<string>("Name") ?? "", ["Type"] = camelTypeData(typeData).ToString(Newtonsoft.Json.Formatting.None), ["TypeName"] = typeName });
        }
    return new Newtonsoft.Json.Linq.JObject {
        ["FunctionKind"] = functionKind,
        ["Target"] = new Newtonsoft.Json.Linq.JObject { ["kind"] = targetKind, ["id"] = code, ["alias"] = code, ["productCode"] = new Newtonsoft.Json.Linq.JObject { ["value"] = system },
            ["name"] = methodRow.Value<string>("BusinessObject") ?? rest, ["method"] = methodName, ["hasRootTransaction"] = methodRow.Value<bool?>("HasRootTransaction") == true },
        ["SupportsAdvancedFeatures"] = true, ["SupportsDbAccessInCode"] = 0, ["DebugMode"] = false,
        ["Arguments"] = arguments, ["LocalVariables"] = variables, ["CustomReferences"] = new Newtonsoft.Json.Linq.JArray(),
        ["EfxLibrary"] = Newtonsoft.Json.Linq.JValue.CreateNull(), ["EfxCurrentFunctionId"] = directiveIdText }.ToString(Newtonsoft.Json.Formatting.None);
};
// The draft workflow for one directive: explicit caller JSON, a JSON body in the draft, or the live native JSON.
Func<Newtonsoft.Json.Linq.JObject, string, string> draftWorkflow = (subset, directiveIdText) =>
{
    if (!String.IsNullOrEmpty(a.Value<string>("workflowJson"))) return workflowBody(a.Value<string>("workflowJson"));
    var draftRow = subset["BpDirective"].OfType<Newtonsoft.Json.Linq.JObject>().SingleOrDefault(row => String.Equals(row.Value<string>("DirectiveID"), directiveIdText, StringComparison.OrdinalIgnoreCase));
    if (draftRow == null) throw ferryError("NOT_FOUND", "The directive is not part of this method.");
    string draftBody = draftRow.Value<string>("Body") ?? "";
    if (draftBody.TrimStart().StartsWith("{", StringComparison.Ordinal)) return draftBody;
    return draftBody.Length == 0 ? "" : liveWorkflow(directiveGuid(directiveIdText));
};
if (op == "methods.list")
{
    string listSource = checkedSource(required("source"));
    int pageSize = a.Value<int?>("pageSize") ?? throw ferryError("INVALID_REQUEST", "An explicit pageSize is required; 0 requests the native complete list.");
    if (pageSize < 0) throw ferryError("INVALID_REQUEST", "pageSize cannot be negative.");
    string where = whereEquals("Source", listSource);
    if (a.Value<string>("systemCode") != null) where += " AND " + whereEquals("SystemCode", a.Value<string>("systemCode"));
    if (a.Value<string>("businessObject") != null) where += " AND " + whereEquals("BusinessObject", a.Value<string>("businessObject"));
    string selectionDigest = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = pageSize }).Substring(0, 16);
    // GetList absolutePage is 1-based, and Epicor serves absolutePage 0 as the same page as 1.
    // The first call asks for page 1. The cursor "p:<n>:<digest>" names the next native page, so n is always 2 or more.
    // A cursor that names page 1 or less is refused, and the caller starts a new listing.
    int page = 1; string cursorText = a.Value<string>("cursor");
    if (!String.IsNullOrEmpty(cursorText))
    {
        var cursorParts = cursorText.Split(':');
        if (cursorParts.Length != 3 || cursorParts[0] != "p" || cursorParts[2] != selectionDigest || !Int32.TryParse(cursorParts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out page) || page < 2)
            throw ferryError("INVALID_REQUEST", "The cursor belongs to another selection or an earlier listing; start a new listing.");
    }
    Newtonsoft.Json.Linq.JObject listed = null; bool morePages = false;
    this.CallService<Ice.Contracts.BpMethodSvcContract>(svc => listed = Newtonsoft.Json.Linq.JObject.FromObject(svc.GetList(where, pageSize, page, out morePages)));
    nativeRows(listed); lossless(listed);
    if (morePages && pageSize > 0 && page == Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "Native GetList continuation exceeds its Int32 page representation.");
    if (a.Value<bool?>("directiveCounts") == true)
    {
        // GetList leaves HasPre/Base/PostProcessing false even on methods with directives, and most BAQ hooks are
        // empty stubs. GetRowsEx with a directive filter returns only the methods that have a matching directive.
        // So one always-true filter counts every directive of the source, company-less ones included.
        // An updatable BAQ's ##BASE## holds its update logic, so those count too.
        // An empty filter instead returns every method with its arguments, which is far slower.
        // GetDirectivesForMethodsCollection skips the company-less ##BASE## rows, so it can't decide this.
        // Only counts leave the server, not directive bodies.
        var listedMethods = listed["BpMethodList"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
        var directiveTotals = new System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal);
        var enabledTotals = new System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal);
        if (listedMethods.Count > 0)
            foreach (var counted in readRows(listSource, "", "DirectiveType >= 0")["BpDirective"])
            {
                string countedCode = counted.Value<string>("BpMethodCode") ?? "";
                int seen; directiveTotals.TryGetValue(countedCode, out seen); directiveTotals[countedCode] = seen + 1;
                if (counted.Value<bool?>("IsEnabled") == true) { int on; enabledTotals.TryGetValue(countedCode, out on); enabledTotals[countedCode] = on + 1; }
            }
        foreach (var methodRow in listedMethods.OfType<Newtonsoft.Json.Linq.JObject>())
        {
            int total, on; string countCode = methodRow.Value<string>("BpMethodCode") ?? "";
            directiveTotals.TryGetValue(countCode, out total); enabledTotals.TryGetValue(countCode, out on);
            methodRow["DirectiveCount"] = total; methodRow["EnabledDirectiveCount"] = on;
        }
    }
    respond(new { items = listed["BpMethodList"] ?? new Newtonsoft.Json.Linq.JArray(), morePages, selectionDigest,
        nextCursor = morePages && pageSize > 0 ? "p:" + (page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + selectionDigest : null,
        consistency = "native page; rows can move between pages when methods change" });
    return;
}
if (op == "methods.read")
{
    string readSource = checkedSource(required("source")), businessObject = required("businessObject");
    var rows = readRows(readSource, whereEquals("BusinessObject", businessObject), "");
    var methodsOut = new Newtonsoft.Json.Linq.JArray(); var digests = new Newtonsoft.Json.Linq.JArray();
    foreach (var methodRow in rows["BpMethod"].Where(row => row.Value<string>("BusinessObject") == businessObject))
    {
        var subset = methodSubset(rows, readSource, methodRow.Value<string>("BpMethodCode"));
        digests.Add(new Newtonsoft.Json.Linq.JObject { ["methodCode"] = methodRow.Value<string>("BpMethodCode"), ["sourceDigest"] = methodDigest(subset) });
    }
    var all = new Newtonsoft.Json.Linq.JObject { ["BpMethod"] = rows["BpMethod"], ["BpArgument"] = rows["BpArgument"], ["BpDirective"] = rows["BpDirective"] };
    lossless(all); all["methodDigests"] = digests; all["nativeSourceView"] = "BpMethodSvc.GetRowsEx";
    respond(all); return;
}
if (op == "method.get")
{
    var definition = getMethod(required("source"), required("methodCode"));
    var sourceDigest = methodDigest(definition); lossless(definition);
    definition["sourceDigest"] = sourceDigest; definition["nativeSourceView"] = "BpMethodSvc.GetRowsEx";
    respond(definition); return;
}
if (op == "directives.list")
{
    string directiveSource = checkedSource(required("source"));
    var directiveWhere = new System.Collections.Generic.List<string>();
    if (a.Value<string>("directiveGroup") != null) directiveWhere.Add(whereEquals("DirectiveGroup", a.Value<string>("directiveGroup")));
    if (a.Value<bool?>("isEnabled") != null) directiveWhere.Add("IsEnabled = " + (a.Value<bool>("isEnabled") ? "true" : "false"));
    // nameContains: directives whose Name contains the text under an ordinal case-insensitive comparison (no
    // Unicode normalization or linguistic folding). No native Name clause is sent: a database collation that is
    // case-sensitive or linguistic could drop rows the ordinal test would keep. The always-true DirectiveType
    // clause reads every directive of the source with its method, as methods.list directiveCounts does, and the
    // test below selects.
    string nameContains = a.Value<string>("nameContains");
    if (nameContains != null)
    {
        if (nameContains.Trim().Length == 0) throw ferryError("INVALID_REQUEST", "nameContains needs text to search for.");
        if (directiveWhere.Count == 0) directiveWhere.Add("DirectiveType >= 0");
    }
    string objectWhere = a.Value<string>("businessObject") == null ? "" : whereEquals("BusinessObject", a.Value<string>("businessObject"));
    var rows = readRows(directiveSource, objectWhere, String.Join(" AND ", directiveWhere));
    var items = new Newtonsoft.Json.Linq.JArray(rows["BpDirective"].Where(row =>
        // Group names compare ignoring case, as the group writes (Admin.cs) and the native UpdateDirectives and
        // DeleteDirectiveGroup calls do. So this list shows every directive a group change would touch.
        (a.Value<string>("directiveGroup") == null || String.Equals(row.Value<string>("DirectiveGroup"), a.Value<string>("directiveGroup"), StringComparison.OrdinalIgnoreCase)) &&
        (a.Value<bool?>("isEnabled") == null || row.Value<bool>("IsEnabled") == a.Value<bool>("isEnabled")) &&
        (nameContains == null || (row.Value<string>("Name") ?? "").IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0)).Select(directiveSummary));
    var itemSet = new Newtonsoft.Json.Linq.JObject { ["items"] = items }; lossless(itemSet);
    respond(itemSet); return;
}
if (op == "workflow.get")
{
    var workflowId = directiveGuid(required("directiveId"));
    respond(new { directiveId = workflowId.ToString("D"), workflowJson = liveWorkflow(workflowId), nativeSourceView = "BpMethodSvc.GetKineticDirective" }); return;
}
if (op == "context.get")
{
    var subset = getMethod(required("source"), required("methodCode"));
    string contextDirective = directiveGuid(required("directiveId")).ToString("D");
    respond(new { functionDefinition = functionDefinition(subset, contextDirective, draftWorkflow(subset, contextDirective)),
        evidence = "Directive context shape tested on 12.2. Check other native versions before use." }); return;
}
