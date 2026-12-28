Func<Newtonsoft.Json.Linq.JObject> selectionPreview = () =>
{
    object native = null;
    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => native = svc.GetLibraryList(makeLibrarySearch(options)));
    var dataset = Newtonsoft.Json.Linq.JObject.FromObject(native); nativeDefinition(dataset);
    var rows = ((Newtonsoft.Json.Linq.JArray)dataset["EfxLibraryList"]).OfType<Newtonsoft.Json.Linq.JObject>();
    string name = a.Value<string>("name") ?? "", match = a.Value<string>("nameMatch") ?? "prefix";
    if (!new[] { "exact", "prefix", "contains", "wildcard" }.Contains(match)) throw ferryError("INVALID_REQUEST", "Invalid name predicate.");
    Func<string, string, bool> wildcard = (value, pattern) => System.Text.RegularExpressions.Regex.IsMatch(value,
        "\\A" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "\\z", System.Text.RegularExpressions.RegexOptions.Singleline);
    rows = rows.Where(row => match == "exact" ? row.Value<string>("LibraryID") == name : match == "prefix" ? row.Value<string>("LibraryID").StartsWith(name, StringComparison.Ordinal) :
        match == "contains" ? row.Value<string>("LibraryID").IndexOf(name, StringComparison.Ordinal) >= 0 : wildcard(row.Value<string>("LibraryID"), name));
    var rules = a["rules"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
    foreach (var rule in rules.OfType<Newtonsoft.Json.Linq.JObject>())
    {
        string field = rule.Value<string>("field"), operatorName = rule.Value<string>("operator");
        if (!new[] { "LibraryID", "Description", "Published", "Private", "OwnedByCompany", "Disabled", "ReadOnly", "Mode", "IsProtected" }.Contains(field)) throw ferryError("INVALID_REQUEST", "The catalog predicate is not advertised.");
        if (!new[] { "equals", "notEquals", "contains", "prefix", "wildcard" }.Contains(operatorName)) throw ferryError("INVALID_REQUEST", "Invalid catalog predicate operator.");
        // Tagged fields keep mixed string/Boolean/integer predicates lossless in
        // a DataTable. An untagged value cell is also accepted.
        var expected = rule["value"];
        if (rule.Property("valueType") != null) {
            string type = rule.Value<string>("valueType");
            if (type == "null") expected = Newtonsoft.Json.Linq.JValue.CreateNull();
            else if (type == "string" && rule["stringValue"]?.Type == Newtonsoft.Json.Linq.JTokenType.String) expected = rule["stringValue"];
            else if (type == "boolean" && rule["booleanValue"]?.Type == Newtonsoft.Json.Linq.JTokenType.Boolean) expected = rule["booleanValue"];
            else if (type == "integer" && rule["integerValue"]?.Type == Newtonsoft.Json.Linq.JTokenType.String) expected = new Newtonsoft.Json.Linq.JValue(Int64.Parse(rule.Value<string>("integerValue"), System.Globalization.CultureInfo.InvariantCulture));
            else throw ferryError("INVALID_REQUEST", "Invalid typed catalog predicate value.");
        }
        if (expected == null) throw ferryError("INVALID_REQUEST", "An explicit catalog predicate value is required.");
        rows = rows.Where(row =>
        {
            var observed = row[field];
            if (operatorName == "equals" || operatorName == "notEquals") return Newtonsoft.Json.Linq.JToken.DeepEquals(observed, expected) == (operatorName == "equals");
            if (observed == null || observed.Type != Newtonsoft.Json.Linq.JTokenType.String || expected.Type != Newtonsoft.Json.Linq.JTokenType.String) return false;
            string value = (string)observed, pattern = (string)expected;
            return operatorName == "contains" ? value.IndexOf(pattern, StringComparison.Ordinal) >= 0 : operatorName == "prefix" ? value.StartsWith(pattern, StringComparison.Ordinal) : wildcard(value, pattern);
        });
    }
    var included = a["include"] as Newtonsoft.Json.Linq.JArray;
    var excluded = a["exclude"] as Newtonsoft.Json.Linq.JArray;
    Func<Newtonsoft.Json.Linq.JToken, string> stringValue = row => row is Newtonsoft.Json.Linq.JObject ? row.Value<string>("value") : (string)row;
    var selected = rows.Where(row => (included == null || included.Count == 0 || included.Any(pattern => wildcard(row.Value<string>("LibraryID"), stringValue(pattern)))) &&
        (excluded == null || !excluded.Any(pattern => wildcard(row.Value<string>("LibraryID"), stringValue(pattern))))).OrderBy(row => row.Value<string>("LibraryID"), StringComparer.Ordinal).ToArray();
    if (a["libraryIds"] is Newtonsoft.Json.Linq.JArray) {
        var requestedIds = selectedIds("libraryIds");
        var missing = requestedIds.Where(id => !selected.Any(row => row.Value<string>("LibraryID") == id)).ToArray();
        if (missing.Length > 0)
        {
            var failure = ferryError("SELECTION_INCOMPLETE", "An explicit library is absent, denied, or excluded by the selected native catalog options.");
            var errors = new System.Data.DataSet("EfxErrors");
            var table = errors.Tables.Add("Outcomes");
            table.Columns.Add("LibraryId");
            table.Columns.Add("Status");
            foreach (var id in missing) table.Rows.Add(id, "missing-denied-or-excluded");
            failure.Data["Ferry.v1.ErrorData"] = errors;
            throw failure;
        }
        selected = selected.Where(row => requestedIds.Contains(row.Value<string>("LibraryID"), StringComparer.Ordinal)).ToArray();
    }
    string containingFunction = a.Value<string>("containingFunction");
    if (containingFunction != null)
    {
        var withFunction = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
        foreach (var row in selected)
        {
            object functions = null;
            this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => functions = svc.GetFunctionList2(row.Value<string>("LibraryID"), a.Value<int>("functionSearchKind"), ""));
            var functionRows = Newtonsoft.Json.Linq.JObject.FromObject(functions)["EfxFunctionList"];
            if (functionRows.Any(fn => wildcard(fn.Value<string>("FunctionID"), containingFunction))) withFunction.Add(row);
        }
        selected = withFunction.ToArray();
    }
    var selection = new Newtonsoft.Json.Linq.JObject { ["items"] = new Newtonsoft.Json.Linq.JArray(selected), ["options"] = options,
        ["complete"] = true, ["nativePaging"] = false, ["count"] = selected.LongLength, ["source"] = "native-unpaged-catalog" };
    selection["selectionDigest"] = digest(selection); return selection;
};
if (op == "selection.preview") {
    var selection = selectionPreview();
    if (a["pageSize"] != null || a["cursor"] != null) {
        int pageSize = a.Value<int>("pageSize"); if (pageSize < 1) throw ferryError("INVALID_REQUEST", "Provider paging requires an explicit positive pageSize.");
        int offset = 0; string cursor = a.Value<string>("cursor");
        if (cursor != null) { string prefix = selection.Value<string>("selectionDigest") + ":"; if (!cursor.StartsWith(prefix, StringComparison.Ordinal) || !Int32.TryParse(cursor.Substring(prefix.Length), out offset) || offset < 0) throw ferryError("CONFLICT", "The live native catalog or selection facts changed; restart preview."); }
        var full = (Newtonsoft.Json.Linq.JArray)selection["items"]; var page = new Newtonsoft.Json.Linq.JArray(full.Skip(offset).Take(pageSize).Select(row => row.DeepClone()));
        long next = (long)offset + page.Count; selection["items"] = page; selection["pageComplete"] = next >= full.Count; selection["paging"] = "provider-offset-over-complete-live-native-enumeration";
        selection["nextCursor"] = next < full.Count ? new Newtonsoft.Json.Linq.JValue(selection.Value<string>("selectionDigest") + ":" + next.ToString(System.Globalization.CultureInfo.InvariantCulture)) : Newtonsoft.Json.Linq.JValue.CreateNull();
    }
    respond(selection); return;
}
if (op == "export.selection")
{
    string existingGroupId = required("captureId");
    if (exists(existingGroupId, "intent.json"))
    {
        withOwned(existingGroupId, false, () =>
        {
            var oldFacts = (Newtonsoft.Json.Linq.JObject)a.DeepClone(); oldFacts["operation"] = op;
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(loadOwned(existingGroupId, "intent.json")["facts"], oldFacts)) throw ferryError("CONFLICT", "Export group has different immutable facts.");
            if (!exists(existingGroupId, "group.json")) throw ferryError("CAPTURE_INCOMPLETE", "Group admission was interrupted.");
            var prior = loadOwned(existingGroupId, "group.json");
            if (prior.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "This export group is closed.");
            foreach (var item in prior["outcomes"].Where(row => row.Value<string>("status") == "captured")) getLibrary(item.Value<string>("libraryId"));
            respond(prior);
        });
        return;
    }
    var selection = selectionPreview();
    if (selection.Value<string>("selectionDigest") != required("selectionDigest")) throw ferryError("CONFLICT", "The complete selection changed after preview.");
    var selected = (Newtonsoft.Json.Linq.JArray)selection["items"];
    var captures = a["captures"] as Newtonsoft.Json.Linq.JArray;
    var exportOptions = a["exportOptions"] as Newtonsoft.Json.Linq.JObject;
    if (captures == null || exportOptions == null || captures.Count != selected.Count ||
        captures.Select(row => row.Value<string>("libraryId")).Distinct(StringComparer.Ordinal).Count() != captures.Count ||
        selected.Any(row => !captures.Any(capture => capture.Value<string>("libraryId") == row.Value<string>("LibraryID"))))
        throw ferryError("SELECTION_INCOMPLETE", "Every selected library needs exactly one explicit capture identity.");
    string groupId = required("captureId");
    if (captures.Any(row => ownedId(row.Value<string>("captureId")) == ownedId(groupId)) ||
        captures.Select(row => ownedId(row.Value<string>("captureId"))).Distinct().Count() != captures.Count)
        throw ferryError("CONFLICT", "The group and child captures need distinct identities.");
    withOwned(groupId, true, () =>
    {
        var facts = (Newtonsoft.Json.Linq.JObject)a.DeepClone(); facts["operation"] = op;
        if (exists(groupId, "intent.json"))
        {
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(loadOwned(groupId, "intent.json")["facts"], facts)) throw ferryError("CONFLICT", "Export group identity has different facts.");
            if (!exists(groupId, "group.json")) throw ferryError("CAPTURE_INCOMPLETE", "Interrupted group admission cannot be replayed.");
            respond(loadOwned(groupId, "group.json")); return;
        }
        createIntent(groupId, facts);
        var outcomes = new Newtonsoft.Json.Linq.JArray();
        // Declared library dependencies come from each capture's retained definition,
        // so a consumer need not download references/libraries.json once per library.
        var dependencies = new Newtonsoft.Json.Linq.JArray();
        var group = new Newtonsoft.Json.Linq.JObject { ["captureId"] = groupId, ["selectionDigest"] = selection["selectionDigest"], ["outcomes"] = outcomes,
            ["dependencies"] = dependencies, ["phase"] = "capturing", ["complete"] = false, ["nativeSourceView"] = "ExportLibrary; independent per-library captures" };
        saveOwned(groupId, "group.json", group);
        foreach (var item in selected.OfType<Newtonsoft.Json.Linq.JObject>())
        {
            string target = item.Value<string>("LibraryID"), childId = captures.Single(row => row.Value<string>("libraryId") == target).Value<string>("captureId");
            // Record the owned child attempt before it can allocate a capture.
            // A lost reply must leave its exact identity available for cleanup.
            int outcomeIndex = outcomes.Count;
            outcomes.Add(new Newtonsoft.Json.Linq.JObject { ["libraryId"] = target, ["captureId"] = childId, ["status"] = "capturing" });
            saveOwned(groupId, "group.json", group);
            try
            {
                var captured = captureOne(childId, target, "export.capture", exportOptions); captured["status"] = "captured";
                // referenceCount marks this library's declared dependencies as listed in full below.
                // A reference without a recognized target leaves the count absent; the consumer then reads the capture view.
                var declared = loadOwned(childId, "capture.json")["definition"]?["EfxRefLibrary"] as Newtonsoft.Json.Linq.JArray;
                var targets = declared == null ? null : declared.Select(row => row.Value<string>("LibraryRef") ?? row.Value<string>("ReferenceID")).ToArray();
                if (targets != null && targets.All(value => !String.IsNullOrEmpty(value)))
                {
                    captured["referenceCount"] = targets.Length;
                    foreach (var dependency in targets) dependencies.Add(new Newtonsoft.Json.Linq.JObject { ["from"] = target, ["to"] = dependency });
                }
                outcomes[outcomeIndex] = captured;
            }
            catch (Exception failure)
            {
                outcomes[outcomeIndex] = new Newtonsoft.Json.Linq.JObject { ["libraryId"] = target, ["captureId"] = childId, ["status"] = "failed",
                    ["errorCode"] = failure.Data["Ferry.v1.Code"] as string ?? "CAPTURE_FAILED", ["message"] = failure.Message };
                if (a.Value<bool?>("allowPartial") != true)
                {
                    foreach (var remaining in selected.Skip(outcomes.Count)) outcomes.Add(new Newtonsoft.Json.Linq.JObject { ["libraryId"] = remaining.Value<string>("LibraryID"), ["captureId"] = captures.Single(capture => capture.Value<string>("libraryId") == remaining.Value<string>("LibraryID")).Value<string>("captureId"), ["status"] = "notInvoked" });
                    group["phase"] = "failed"; saveOwned(groupId, "group.json", group); respond(group); return;
                }
            }
            saveOwned(groupId, "group.json", group);
        }
        group["complete"] = outcomes.All(row => row.Value<string>("status") == "captured"); group["phase"] = group.Value<bool>("complete") ? "ready" : "partial";
        saveOwned(groupId, "group.json", group); respond(group);
    });
    return;
}
