// CompilationException exposes error strings, not a structured compiler diagnostic API.
// Only the recognized compiler-text grammar yields positions; the original message is always retained.
Action<System.Data.DataTable, string, string, string, string> addCompilerDiagnostic = (diagnosticTable, operationId, targetText, detail, correlationId) =>
{
    foreach (string column in new[] { "OperationId", "Target", "Origin", "Message", "CorrelationId", "Code", "File", "Severity", "StartLine", "StartColumn", "EndLine", "EndColumn", "FieldSource", "PositionSource", "CoordinateConvention" })
        if (!diagnosticTable.Columns.Contains(column)) diagnosticTable.Columns.Add(column);
    var diagnosticRow = diagnosticTable.NewRow(); diagnosticRow["OperationId"] = operationId; diagnosticRow["Target"] = targetText;
    diagnosticRow["Origin"] = "native-generated-compiler"; diagnosticRow["Message"] = detail; diagnosticRow["CorrelationId"] = correlationId;
    var match = System.Text.RegularExpressions.Regex.Match(detail ?? "", @"^\s*(?:(?<file>[^\r\n]+?)\((?<line>[0-9]+),(?<column>[0-9]+)(?:,(?<endLine>[0-9]+),(?<endColumn>[0-9]+))?\)\s*:\s*)?(?<severity>error|warning)\s+(?<code>[A-Za-z]+[0-9]+)\s*:", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    if (match.Success) {
        diagnosticRow["Code"] = match.Groups["code"].Value; diagnosticRow["Severity"] = match.Groups["severity"].Value; diagnosticRow["FieldSource"] = "parsed-compiler-text";
        if (match.Groups["file"].Success) {
            diagnosticRow["File"] = match.Groups["file"].Value.Trim(); diagnosticRow["StartLine"] = match.Groups["line"].Value; diagnosticRow["StartColumn"] = match.Groups["column"].Value;
            diagnosticRow["PositionSource"] = "native-generated-file; authored-source-mapping-unavailable";
            diagnosticRow["CoordinateConvention"] = "compiler-reported; base-and-column-units-unverified";
            if (match.Groups["endLine"].Success) { diagnosticRow["EndLine"] = match.Groups["endLine"].Value; diagnosticRow["EndColumn"] = match.Groups["endColumn"].Value; }
        }
    }
    diagnosticTable.Rows.Add(diagnosticRow);
};
Func<string, Guid> ownedId = value =>
{
    Guid id;
    if (!Guid.TryParse(value, out id) || id == Guid.Empty) throw ferryError("INVALID_REQUEST", "A nonempty UUID is required.");
    return id;
};
Func<string, string, Ice.Customization.Sandbox.FilePath> ownedPath = (id, leaf) =>
    new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryBpm", Session.CompanyID, ownedId(id).ToString("N"), leaf));
Func<string, string, bool> exists = (id, leaf) => Sandbox.IO.File.Exists(ownedPath(id, leaf));
Action<string, bool, Action> withOwned = (id, create, action) =>
{
    var directory = ownedPath(id, "");
    if (create) Sandbox.IO.Directory.CreateDirectory(directory);
    if (!Sandbox.IO.Directory.Exists(directory)) throw ferryError("NOT_FOUND", "Owned Bpm state does not exist.");
    using (var writer = Sandbox.IO.File.Open(ownedPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate,
        System.IO.FileAccess.ReadWrite, System.IO.FileShare.None)) action();
};
Func<string, string, Newtonsoft.Json.Linq.JObject> loadOwned = (id, leaf) =>
{
    var saved = parseObject(Sandbox.IO.File.ReadAllText(ownedPath(id, leaf)));
    string checksum = saved.Value<string>("stateHash"); saved.Remove("stateHash");
    if (checksum != digest(saved) || saved.Value<string>("id") != ownedId(id).ToString("N") ||
        saved.Value<string>("company") != Session.CompanyID || saved.Value<string>("user") != Session.UserID)
        throw ferryError("INTEGRITY", "Bpm state is corrupt or belongs to another caller.");
    return saved;
};
Action<string, string, Newtonsoft.Json.Linq.JObject> saveOwned = (id, leaf, value) =>
{
    var saved = (Newtonsoft.Json.Linq.JObject)value.DeepClone();
    saved["id"] = ownedId(id).ToString("N"); saved["company"] = Session.CompanyID; saved["user"] = Session.UserID;
    saved["stateHash"] = digest(saved);
    Sandbox.IO.File.WriteAllText(ownedPath(id, leaf), saved.ToString(Newtonsoft.Json.Formatting.None));
};
Action<string, Newtonsoft.Json.Linq.JObject> createIntent = (id, facts) =>
{
    var intent = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts.DeepClone(), ["phase"] = "prepared",
        ["id"] = ownedId(id).ToString("N"), ["company"] = Session.CompanyID, ["user"] = Session.UserID };
    intent["stateHash"] = digest(intent);
    var intentBytes = System.Text.Encoding.UTF8.GetBytes(intent.ToString(Newtonsoft.Json.Formatting.None));
    // CreateNew is admission. Even an incomplete marker prevents automatic replay.
    using (var stream = Sandbox.IO.File.Open(ownedPath(id, "intent.json"), System.IO.FileMode.CreateNew,
        System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(intentBytes, 0, intentBytes.Length); stream.Flush(); }
};
Action<string, string, byte[]> writeBytes = (id, leaf, content) =>
{
    using (var stream = Sandbox.IO.File.Open(ownedPath(id, leaf), System.IO.FileMode.CreateNew,
        System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(content, 0, content.Length); stream.Flush(); }
};
Func<string, bool> isMutation = name => bpmOperationEffects.Any(row => row.Value<string>("operation") == name && row.Value<string>("effect") == "nativeMutation");
Func<string, Newtonsoft.Json.Linq.JObject> receipt = id =>
{
    if (exists(id, "receipt.json")) return loadOwned(id, "receipt.json");
    var intent = loadOwned(id, "intent.json");
    if (!isMutation(intent["facts"]?.Value<string>("operation"))) throw ferryError("CONFLICT", "This owned identity is not a native mutation operation.");
    return new Newtonsoft.Json.Linq.JObject { ["operationId"] = ownedId(id).ToString("D"), ["phase"] = "uncertain",
        ["uncertain"] = true, ["reason"] = "Intent exists without a complete receipt; invocation cannot be excluded.", ["facts"] = intent["facts"] };
};
// Import verification reads the target methods' directives by package directive ID. Native Import closes the
// request's database connection, so this normally succeeds only in a later operation.reconcile call.
Func<Newtonsoft.Json.Linq.JArray, Newtonsoft.Json.Linq.JArray> observeImportedDirectives = wanted =>
{
    var found = new Newtonsoft.Json.Linq.JArray();
    foreach (var bySource in wanted.GroupBy(row => row.Value<string>("source"), StringComparer.Ordinal))
    {
        var codes = bySource.Select(row => row.Value<string>("methodCode")).Distinct(StringComparer.Ordinal).ToArray();
        Ice.Tablesets.BpDirectiveRow[] rows = null;
        this.CallService<Ice.Contracts.BpMethodSvcContract>(svc => rows = svc.GetDirectivesForMethodsCollection(bySource.Key, codes));
        // Rows from this method can carry an empty Source; the queried source is authoritative.
        foreach (var row in rows ?? new Ice.Tablesets.BpDirectiveRow[0])
            found.Add(new Newtonsoft.Json.Linq.JObject { ["directiveId"] = row.DirectiveID.ToString("D"), ["source"] = bySource.Key, ["methodCode"] = row.BpMethodCode,
                ["name"] = row.Name, ["directiveGroup"] = row.DirectiveGroup, ["isEnabled"] = row.IsEnabled });
    }
    return found;
};
// Missing package IDs fail verification.
// Duplicate imports receive new IDs, so report extra same-name directives.
// If the caller permits duplicates, retain them as the requested outcome.
// observedDirectives still lists each returned directive.
Func<Newtonsoft.Json.Linq.JArray, Newtonsoft.Json.Linq.JArray, bool, Newtonsoft.Json.Linq.JArray> importDifferences = (wanted, found, copiesAllowed) =>
{
    var differences = new Newtonsoft.Json.Linq.JArray();
    foreach (var incoming in wanted)
    {
        string wantedId = incoming.Value<string>("directiveId");
        if (!found.Any(present => String.Equals(present.Value<string>("directiveId"), wantedId, StringComparison.OrdinalIgnoreCase)))
            differences.Add(new Newtonsoft.Json.Linq.JObject { ["directiveId"] = wantedId, ["methodCode"] = incoming["methodCode"], ["difference"] = "missing" });
        int copies = found.Count(present => String.Equals(present.Value<string>("methodCode"), incoming.Value<string>("methodCode"), StringComparison.OrdinalIgnoreCase) &&
            present.Value<string>("name") == incoming.Value<string>("name"));
        if (copies > 1 && !copiesAllowed)
            differences.Add(new Newtonsoft.Json.Linq.JObject { ["directiveId"] = wantedId, ["methodCode"] = incoming["methodCode"], ["difference"] = "sameNameCopies", ["copies"] = copies });
    }
    return differences;
};
// A receipt for one method omits retained method content when the caller can no longer read that method.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> publicReceipt = state =>
{
    var outward = (Newtonsoft.Json.Linq.JObject)state.DeepClone(); outward.Remove("expected");
    var scope = state["target"] as Newtonsoft.Json.Linq.JObject;
    if (scope != null && scope.Value<string>("methodCode") != null && outward["definition"] != null)
    {
        bool readable;
        try { readable = readMethod(scope.Value<string>("source"), scope.Value<string>("methodCode"))["BpMethod"].Any(); } catch { readable = false; }
        if (!readable) { outward.Remove("definition"); outward.Remove("differences"); outward["contentOmitted"] = "native-method-unavailable-in-current-context"; }
    }
    if (scope?.Value<bool?>("copySet") == true && outward["definition"] != null)
    {
        // operation.close removes expected; the retained definition rows then name the copy targets.
        var copyTargets = (state["expected"]?["targets"] as Newtonsoft.Json.Linq.JArray)?.Select(target => Tuple.Create(target.Value<string>("source"), target.Value<string>("methodCode")))
            ?? (state["definition"]?["BpDirective"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).Select(row => Tuple.Create(row.Value<string>("Source"), row.Value<string>("BpMethodCode")));
        bool readable = true;
        try { foreach (var target in copyTargets.Distinct().ToArray()) getMethod(target.Item1, target.Item2); } catch (Exception) { readable = false; }
        if (!readable) { outward.Remove("definition"); outward.Remove("differences"); outward["contentOmitted"] = "native-copy-target-unavailable-in-current-context"; }
    }
    return outward;
};
// observe returns current native facts (or null). verify compares them with the request (null: unverifiable).
Action<string, Newtonsoft.Json.Linq.JObject, Func<Newtonsoft.Json.Linq.JObject>, Newtonsoft.Json.Linq.JObject, Func<Newtonsoft.Json.Linq.JObject>, Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray>> mutate =
    (id, scopeFacts, effect, expected, observe, verify) =>
{
    withOwned(id, true, () =>
    {
        var facts = (Newtonsoft.Json.Linq.JObject)a.DeepClone(); facts["operation"] = op;
        if (exists(id, "intent.json"))
        {
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(loadOwned(id, "intent.json")["facts"], facts)) throw ferryError("CONFLICT", "Operation ID is bound to different immutable facts.");
            respond(publicReceipt(receipt(id))); return;
        }
        createIntent(id, facts);
        var state = new Newtonsoft.Json.Linq.JObject { ["operationId"] = ownedId(id).ToString("D"), ["target"] = scopeFacts.DeepClone(),
            ["phase"] = "invoking", ["facts"] = facts, ["uncertain"] = true, ["expected"] = expected?.DeepClone() };
        saveOwned(id, "receipt.json", state); // Durable intent before any native effect.
        try
        {
            var nativeResult = effect(); state["phase"] = "applied"; state["uncertain"] = false; state["nativeResult"] = nativeResult;
            saveOwned(id, "receipt.json", state);
            try
            {
                var observed = observe == null ? null : observe();
                var differences = observed == null || verify == null ? null : verify(observed);
                if (differences != null) state["differences"] = differences;
                if (observed != null) state["readbackDigest"] = digest(observed);
                // A method write's readback names the method's own digest; it is the next write's expectedDigest.
                if (observed?["sourceDigest"]?.Type == Newtonsoft.Json.Linq.JTokenType.String) state["sourceDigest"] = observed["sourceDigest"].DeepClone();
                state["phase"] = differences != null && differences.Count == 0 ? "verified" : "applied";
                state["verification"] = observed == null ? "not-observed; effect-verification-pending" : differences == null ? "native-state-observed; effect-verification-pending" : differences.Count == 0 ? "requested-semantics-observed" : "different-or-superseded";
                if (observed != null) { lossless(observed); state["definition"] = observed; }
                saveOwned(id, "receipt.json", state);
            }
            catch (Exception readback)
            {
                state["verification"] = "unverified"; state["readbackError"] = readback.Message;
                saveOwned(id, "receipt.json", state);
            }
            respond(publicReceipt(state));
        }
        catch (Exception failure)
        {
            // Invocation began. Native errors alone do not prove rollback across all methods.
            state["phase"] = bridgeNativeEffectInvoked ? "uncertain" : "notApplied"; state["uncertain"] = bridgeNativeEffectInvoked; state["nativeError"] = failure.Message;
            try { saveOwned(id, "receipt.json", state); } catch { /* Intent still prevents replay. */ }
            if (bridgeNativeEffectInvoked) failure.Data["Ferry.v1.Code"] = "OPERATION_UNCERTAIN";
            failure.Data["Ferry.v1.Uncertain"] = bridgeNativeEffectInvoked;
            var errors = failure.Data["Ferry.v1.ErrorData"] as System.Data.DataSet ?? new System.Data.DataSet("BpmErrors");
            string targetText = scopeFacts.ToString(Newtonsoft.Json.Formatting.None);
            for (Exception current = failure; current != null; current = current.InnerException) if (current is Epicor.Customization.CompilationException) {
                var compilation = (Epicor.Customization.CompilationException)current;
                var diagnostics = errors.Tables.Contains("Diagnostics") ? errors.Tables["Diagnostics"] : errors.Tables.Add("Diagnostics");
                foreach (var compilerMessage in compilation.ExceptionMessageList) foreach (string detail in compilerMessage.Errors) addCompilerDiagnostic(diagnostics, ownedId(id).ToString("D"), targetText, detail, compilation.CorrelationId.ToString("D"));
                if (diagnostics.Rows.Count == 0) addCompilerDiagnostic(diagnostics, ownedId(id).ToString("D"), targetText, compilation.GetFullText(), compilation.CorrelationId.ToString("D"));
            }
            var operations = errors.Tables.Add("Operations"); operations.Columns.Add("OperationId"); operations.Columns.Add("Phase");
            operations.Rows.Add(ownedId(id).ToString("D"), state.Value<string>("phase")); failure.Data["Ferry.v1.ErrorData"] = errors;
            throw;
        }
    });
};
// Recovery never repeats the native effect. Duplicate admission precedes fresh-token checks.
if (a.Value<string>("operationId") != null && isMutation(op))
{
    string previousId = a.Value<string>("operationId");
    if (exists(previousId, "intent.json"))
    {
        withOwned(previousId, false, () =>
        {
            var priorFacts = (Newtonsoft.Json.Linq.JObject)a.DeepClone(); priorFacts["operation"] = op;
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(loadOwned(previousId, "intent.json")["facts"], priorFacts)) throw ferryError("CONFLICT", "Operation ID is bound to different facts.");
            respond(publicReceipt(receipt(previousId)));
        });
        return;
    }
}
if (op == "operation.status" || op == "operation.reconcile")
{
    var statusId = required("operationId");
    withOwned(statusId, false, () =>
    {
        var state = receipt(statusId);
        if (op == "operation.reconcile")
        {
            var scope = state["target"] as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject();
            string scopeSource = scope.Value<string>("source"), scopeCode = scope.Value<string>("methodCode");
            if (state["facts"]?.Value<string>("operation") == "copy.apply" && state["expected"] is Newtonsoft.Json.Linq.JObject)
            {
                var observed = observeCopy((Newtonsoft.Json.Linq.JObject)state["expected"]);
                var differences = compareCopy((Newtonsoft.Json.Linq.JObject)state["expected"], observed);
                state["differences"] = differences;
                state["matchingRequestedState"] = differences.Count == 0;
                state["observedDigest"] = digest(observed);
                lossless(observed);
                state["definition"] = observed;
                if (differences.Count == 0) { state["phase"] = "verified"; state["uncertain"] = false; state["verification"] = "requested-copy-ids-and-semantics-observed"; }
            }
            else if (scopeSource != null && scopeCode != null)
            {
                var current = readMethod(scopeSource, scopeCode); state["observedDigest"] = methodDigest(current);
                if (state["expected"] is Newtonsoft.Json.Linq.JObject)
                {
                    var differences = compareChanges((Newtonsoft.Json.Linq.JObject)state["expected"], current);
                    state["differences"] = differences; state["matchingRequestedState"] = differences.Count == 0;
                    // As for copies: an exact match settles the receipt. Causation stays unproven.
                    // A notApplied receipt is already settled and keeps its phase.
                    if (differences.Count == 0 && state.Value<string>("phase") != "notApplied") { state["phase"] = "verified"; state["uncertain"] = false; state["verification"] = "requested-semantics-observed; reconciled"; }
                }
            }
            else if (state["facts"]?.Value<string>("operation") == "import.apply" && state["expected"]?["importedDirectives"] is Newtonsoft.Json.Linq.JArray)
            {
                var wanted = (Newtonsoft.Json.Linq.JArray)state["expected"]["importedDirectives"];
                var found = observeImportedDirectives(wanted);
                var differences = importDifferences(wanted, found, state["expected"].Value<bool?>("allowDuplicateDirectiveIds") == true);
                state["observedDirectives"] = found; state["differences"] = differences; state["matchingRequestedState"] = differences.Count == 0;
                // No missing ID and no unallowed same-name copy settles the receipt.
                if (differences.Count == 0 && state.Value<string>("phase") != "notApplied") { state["phase"] = "verified"; state["uncertain"] = false; state["verification"] = "requested-import-ids-observed; reconciled"; }
            }
            else state["observation"] = "no single-method readback for this effect; inspect the affected objects explicitly";
            state["reconciliation"] = "observed-current-state; causation-unproven";
            saveOwned(statusId, "receipt.json", state);
        }
        respond(publicReceipt(state));
    });
    return;
}
if (op == "capture.close" || op == "operation.close")
{
    var closeId = required(op == "capture.close" ? "captureId" : "operationId");
    withOwned(closeId, false, () =>
    {
        if (op == "capture.close")
        {
            var state = exists(closeId, "capture.json") ? loadOwned(closeId, "capture.json") : loadOwned(closeId, "intent.json");
            foreach (string leaf in new[] { "payload.bin", "view.bin" }) if (exists(closeId, leaf)) Sandbox.IO.File.Delete(ownedPath(closeId, leaf));
            state.Remove("definition"); state["closed"] = true; saveOwned(closeId, "capture.json", state);
        }
        else
        {
            var state = receipt(closeId);
            if (state.Value<bool?>("uncertain") == true || new[] { "prepared", "invoking", "uncertain" }.Contains(state.Value<string>("phase")))
                throw ferryError("OPERATION_UNCERTAIN", "Unresolved mutation evidence cannot be closed.");
            state["closed"] = true; state.Remove("expected"); saveOwned(closeId, "receipt.json", state);
        }
        respond(new { closed = true, retainedIdentity = true });
    });
    return;
}
