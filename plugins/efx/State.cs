// CompilationException exposes error strings, not a structured compiler diagnostic API.
// Only the recognized compiler-text grammar yields positions; the original message is always retained.
Action<System.Data.DataTable, string, string, string, string> addCompilerDiagnostic = (table, operationId, target, detail, correlationId) =>
{
    foreach (string field in new[] { "OperationId", "LibraryId", "Origin", "Message", "CorrelationId", "Code", "File", "Severity", "StartLine", "StartColumn", "EndLine", "EndColumn", "FieldSource", "PositionSource", "CoordinateConvention" })
        if (!table.Columns.Contains(field)) table.Columns.Add(field);
    var row = table.NewRow(); row["OperationId"] = operationId; row["LibraryId"] = target;
    row["Origin"] = "native-generated-compiler"; row["Message"] = detail; row["CorrelationId"] = correlationId;
    var match = System.Text.RegularExpressions.Regex.Match(detail ?? "", @"^\s*(?:(?<file>[^\r\n]+?)\((?<line>[0-9]+),(?<column>[0-9]+)(?:,(?<endLine>[0-9]+),(?<endColumn>[0-9]+))?\)\s*:\s*)?(?<severity>error|warning)\s+(?<code>[A-Za-z]+[0-9]+)\s*:", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    if (match.Success) {
        row["Code"] = match.Groups["code"].Value; row["Severity"] = match.Groups["severity"].Value; row["FieldSource"] = "parsed-compiler-text";
        if (match.Groups["file"].Success) {
            row["File"] = match.Groups["file"].Value.Trim(); row["StartLine"] = match.Groups["line"].Value; row["StartColumn"] = match.Groups["column"].Value;
            row["PositionSource"] = "native-generated-file; authored-source-mapping-unavailable";
            row["CoordinateConvention"] = "compiler-reported; base-and-column-units-unverified";
            if (match.Groups["endLine"].Success) { row["EndLine"] = match.Groups["endLine"].Value; row["EndColumn"] = match.Groups["endColumn"].Value; }
        }
    }
    table.Rows.Add(row);
};
Func<string, Guid> ownedId = value =>
{
    Guid id;
    if (!Guid.TryParse(value, out id) || id == Guid.Empty) throw ferryError("INVALID_REQUEST", "A nonempty UUID is required.");
    return id;
};
Func<string, string, Ice.Customization.Sandbox.FilePath> ownedPath = (id, leaf) =>
    new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryEfx", Session.CompanyID, ownedId(id).ToString("N"), leaf));
Func<string, string, bool> exists = (id, leaf) => Sandbox.IO.File.Exists(ownedPath(id, leaf));
Action<string, bool, Action> withOwned = (id, create, action) =>
{
    var directory = ownedPath(id, "");
    if (create) Sandbox.IO.Directory.CreateDirectory(directory);
    if (!Sandbox.IO.Directory.Exists(directory)) throw ferryError("NOT_FOUND", "Owned Efx state does not exist.");
    using (var writer = Sandbox.IO.File.Open(ownedPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate,
        System.IO.FileAccess.ReadWrite, System.IO.FileShare.None)) action();
};
Func<string, string, Newtonsoft.Json.Linq.JObject> loadOwned = (id, leaf) =>
{
    var saved = parseObject(Sandbox.IO.File.ReadAllText(ownedPath(id, leaf)));
    string checksum = saved.Value<string>("stateHash"); saved.Remove("stateHash");
    if (checksum != digest(saved) || saved.Value<string>("id") != ownedId(id).ToString("N") ||
        saved.Value<string>("company") != Session.CompanyID || saved.Value<string>("user") != Session.UserID)
        throw ferryError("INTEGRITY", "Efx state is corrupt or belongs to another caller.");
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
    var bytes = System.Text.Encoding.UTF8.GetBytes(intent.ToString(Newtonsoft.Json.Formatting.None));
    // CreateNew is admission. Even an incomplete marker prevents automatic replay.
    using (var stream = Sandbox.IO.File.Open(ownedPath(id, "intent.json"), System.IO.FileMode.CreateNew,
        System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(bytes, 0, bytes.Length); stream.Flush(); }
};
Action<string, string, byte[]> writeBytes = (id, leaf, bytes) =>
{
    using (var stream = Sandbox.IO.File.Open(ownedPath(id, leaf), System.IO.FileMode.CreateNew,
        System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(bytes, 0, bytes.Length); stream.Flush(); }
};
Func<string, Newtonsoft.Json.Linq.JObject, object> captureReceipt = (id, captured) => new
{
    captureId = ownedId(id).ToString("D"), libraryId = captured["facts"].Value<string>("libraryId"),
    sourceDigest = captured.Value<string>("definitionDigest"), nativeSourceView = "designer.GetLibrary",
    consistency = captured.Value<string>("consistency"), byteLength = captured.Value<long?>("byteLength"),
    sha256 = captured.Value<string>("sha256"), options = captured["facts"]["options"]
};
Func<string, Newtonsoft.Json.Linq.JObject> receipt = id =>
{
    if (exists(id, "receipt.json")) return loadOwned(id, "receipt.json");
    var intent = loadOwned(id, "intent.json");
    if (!efxOperationEffects.Any(row => row.Value<string>("operation") == intent["facts"]?.Value<string>("operation") && row.Value<string>("effect") == "nativeMutation")) throw ferryError("CONFLICT", "This owned identity is not a native mutation operation.");
    return new Newtonsoft.Json.Linq.JObject { ["operationId"] = ownedId(id).ToString("D"), ["phase"] = "uncertain",
        ["uncertain"] = true, ["reason"] = "Intent exists without a complete receipt; invocation cannot be excluded.", ["facts"] = intent["facts"] };
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> publicReceipt = state =>
{
    string target = state.Value<string>("libraryId") ?? state["facts"]?.Value<string>("libraryId");
    var result = (Newtonsoft.Json.Linq.JObject)state.DeepClone(); result.Remove("expected");
    if (!String.IsNullOrEmpty(target)) { var accessible = readLibrary(target); if (!(accessible["EfxLibrary"]?.Any(row => row.Value<string>("LibraryID") == target) ?? false)) { result.Remove("facts"); result.Remove("definition"); result.Remove("nativeResult"); result.Remove("differences"); result["contentOmitted"] = "native-library-unavailable-in-current-context"; } }
    return result;
};
// Native BOUpdErrorTableset methods can return error rows without throwing.
// An Error row means the native effect may be partial, so the operation becomes uncertain.
// The error rows reach the receipt as nativeErrors and the typed error data as NativeErrors.
Func<object, string, Newtonsoft.Json.Linq.JObject> nativeUpdateErrors = (nueReturned, nueLabel) =>
{
    var nueToken = nueReturned == null ? null : Newtonsoft.Json.Linq.JToken.FromObject(nueReturned);
    var nueResult = nueToken as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject { ["nativeReturn"] = nueToken };
    var nueRows = (nueResult["BOUpdError"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>()
        .Where(nueRow => String.Equals(nueRow.Value<string>("ErrorType"), "Error", StringComparison.OrdinalIgnoreCase)).ToArray();
    if (nueResult.Value<bool?>("HasErrors") != true && nueRows.Length == 0) return nueResult;
    var nueFailure = ferryError("OPERATION_UNCERTAIN", nueLabel + " reported native errors; reconcile this operation before any new attempt." +
        String.Concat(nueRows.Select(nueRow => " " + (nueRow.Value<string>("ErrorText") ?? ""))));
    var nueErrors = new Newtonsoft.Json.Linq.JArray();
    var nueData = new System.Data.DataSet("EfxErrors"); var nueTable = nueData.Tables.Add("NativeErrors");
    foreach (var nueRow in nueRows)
    {
        // Keep scalar native fields only. Each value travels as text in a joined record.
        var nueRecord = new Newtonsoft.Json.Linq.JObject();
        foreach (var nueField in nueRow.Properties().Where(nueProperty => nueProperty.Value is Newtonsoft.Json.Linq.JValue && nueProperty.Value.Type != Newtonsoft.Json.Linq.JTokenType.Null))
            nueRecord[nueField.Name] = nueField.Value.ToString();
        nueErrors.Add(nueRecord);
        foreach (var nueField in nueRecord.Properties()) if (!nueTable.Columns.Contains(nueField.Name)) nueTable.Columns.Add(nueField.Name);
        var nueDataRow = nueTable.NewRow(); foreach (var nueField in nueRecord.Properties()) nueDataRow[nueField.Name] = (string)nueField.Value; nueTable.Rows.Add(nueDataRow);
    }
    // Exception data holds serializable values, so the rows travel as JSON text.
    nueFailure.Data["Ferry.Efx.NativeErrors"] = nueErrors.ToString(Newtonsoft.Json.Formatting.None);
    nueFailure.Data["Ferry.v1.ErrorData"] = nueData;
    throw nueFailure;
};
Action<string, string, Func<Newtonsoft.Json.Linq.JObject>, Newtonsoft.Json.Linq.JObject> mutate = (id, target, effect, expected) =>
{
    withOwned(id, true, () =>
    {
        var facts = (Newtonsoft.Json.Linq.JObject)a.DeepClone(); facts["operation"] = op;
        if (exists(id, "intent.json"))
        {
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(loadOwned(id, "intent.json")["facts"], facts)) throw ferryError("CONFLICT", "Operation ID is bound to different immutable facts.");
            respond(publicReceipt(receipt(id))); return;
        }
        // The requested fields as they stand before the save. If the readback still shows exactly these
        // values, Epicor accepted the call but kept the library unchanged (seen on a frozen library).
        var unchangedDifferences = expected == null ? null : compareChanges(expected, readLibrary(target));
        createIntent(id, facts);
        var state = new Newtonsoft.Json.Linq.JObject { ["operationId"] = ownedId(id).ToString("D"), ["libraryId"] = target,
            ["phase"] = "invoking", ["facts"] = facts, ["uncertain"] = true, ["expected"] = expected?.DeepClone() };
        // copy.apply journals its new GlobalID before import, so a lost reply can still be reconciled by identity.
        if (op == "copy.apply") state["targetGlobalId"] = expected["EfxLibrary"][0]["GlobalID"].ToString();
        saveOwned(id, "receipt.json", state); // Durable intent before any native effect.
        try
        {
            var nativeResult = effect(); state["phase"] = "applied"; state["uncertain"] = false; state["nativeResult"] = nativeResult;
            saveOwned(id, "receipt.json", state);
            try
            {
                var persisted = readLibrary(target);
                var differences = expected == null ? new Newtonsoft.Json.Linq.JArray() : compareChanges(expected, persisted);
                state["differences"] = differences; state["readbackDigest"] = digest(persisted);
                bool keptUnchanged = expected != null && differences.Count > 0 && Newtonsoft.Json.Linq.JToken.DeepEquals(differences, unchangedDifferences);
                state["phase"] = expected != null && differences.Count == 0 ? "verified" : keptUnchanged ? "notApplied" : "applied";
                state["verification"] = expected == null ? "native-state-observed; effect-verification-pending" : differences.Count == 0 ? "requested-semantics-observed" : keptUnchanged ? "unchanged" : "different-or-superseded";
                if (keptUnchanged)
                {
                    var frozen = persisted["EfxLibrary"]?.FirstOrDefault()?.Value<bool?>("Frozen") == true;
                    state["notAppliedReason"] = "Epicor accepted the save but every requested field still holds its previous value" +
                        (frozen ? "; the library is frozen (promoted), so demote it before changing it." : ".");
                }
                saveOwned(id, "receipt.json", state);
                lossless(persisted); state["definition"] = persisted;
            }
            catch (Exception readback)
            {
                state["verification"] = "unverified"; state["readbackError"] = readback.Message;
                saveOwned(id, "receipt.json", state);
            }
            var outward = (Newtonsoft.Json.Linq.JObject)state.DeepClone(); outward.Remove("expected"); respond(outward);
        }
        catch (Exception failure)
        {
            // Invocation began. Native errors alone do not prove rollback across all methods.
            state["phase"] = bridgeNativeEffectInvoked ? "uncertain" : "notApplied"; state["uncertain"] = bridgeNativeEffectInvoked; state["nativeError"] = failure.Message;
            if (failure.Data["Ferry.Efx.NativeErrors"] is string nativeErrorJson) state["nativeErrors"] = Newtonsoft.Json.Linq.JArray.Parse(nativeErrorJson);
            try { saveOwned(id, "receipt.json", state); } catch { /* Intent still prevents replay. */ }
            if (bridgeNativeEffectInvoked) failure.Data["Ferry.v1.Code"] = "OPERATION_UNCERTAIN";
            failure.Data["Ferry.v1.Uncertain"] = bridgeNativeEffectInvoked;
            var errors = failure.Data["Ferry.v1.ErrorData"] as System.Data.DataSet ?? new System.Data.DataSet("EfxErrors");
            for (Exception current = failure; current != null; current = current.InnerException) if (current is Epicor.Customization.CompilationException compilation) {
                var diagnostics = errors.Tables.Contains("Diagnostics") ? errors.Tables["Diagnostics"] : errors.Tables.Add("Diagnostics");
                foreach (var message in compilation.ExceptionMessageList) foreach (string detail in message.Errors) addCompilerDiagnostic(diagnostics, ownedId(id).ToString("D"), target, detail, compilation.CorrelationId.ToString("D"));
                if (diagnostics.Rows.Count == 0) addCompilerDiagnostic(diagnostics, ownedId(id).ToString("D"), target, compilation.GetFullText(), compilation.CorrelationId.ToString("D"));
            }
            var table = errors.Tables.Add("Operations"); table.Columns.Add("OperationId"); table.Columns.Add("Phase");
            table.Rows.Add(ownedId(id).ToString("D"), state.Value<string>("phase")); failure.Data["Ferry.v1.ErrorData"] = errors;
            throw;
        }
    });
};
// Recovery never repeats the native effect. Duplicate admission precedes fresh-token checks.
if (a.Value<string>("operationId") != null && efxOperationEffects.Any(row => row.Value<string>("operation") == op && row.Value<string>("effect") == "nativeMutation"))
{
    string previousId = a.Value<string>("operationId");
    if (exists(previousId, "intent.json"))
    {
        withOwned(previousId, false, () =>
        {
            var facts = (Newtonsoft.Json.Linq.JObject)a.DeepClone(); facts["operation"] = op;
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(loadOwned(previousId, "intent.json")["facts"], facts)) throw ferryError("CONFLICT", "Operation ID is bound to different facts.");
            respond(publicReceipt(receipt(previousId)));
        });
        return;
    }
}
if (op == "operation.status" || op == "operation.reconcile")
{
    var id = required("operationId");
    withOwned(id, false, () =>
    {
        var state = receipt(id);
        if (op == "operation.reconcile")
        {
            var target = state.Value<string>("libraryId") ?? state["facts"].Value<string>("libraryId");
            var current = readLibrary(target); state["observedDigest"] = digest(current);
            // A target that no longer exists leaves nothing for the receipt to protect, so it may be closed.
            // Whether the write ever applied stays unknown; the receipt says so.
            if (!current["EfxLibrary"].Any() && state.Value<string>("phase") != "verified")
            {
                state["phase"] = "targetAbsent"; state["uncertain"] = false; state["matchingRequestedState"] = false;
                state["verification"] = "target-absent-when-reconciled; outcome-unproven";
            }
            else if (state["expected"] is Newtonsoft.Json.Linq.JObject)
            {
                var differences = compareChanges((Newtonsoft.Json.Linq.JObject)state["expected"], current);
                state["differences"] = differences; state["matchingRequestedState"] = differences.Count == 0;
                string reconciledOperation = state["facts"]?.Value<string>("operation");
                if (reconciledOperation == "copy.apply" && differences.Count == 0) { state["phase"] = "verified"; state["uncertain"] = false; state["verification"] = "requested-copy-identity-and-semantics-observed"; }
                // Any other write whose readback equals its requested state can be closed, lifecycle changes included.
                // Readback cannot show which write produced that state, so the cause stays unproven.
                // A notApplied receipt is settled: a later matching state came from another write.
                else if (differences.Count == 0 && state.Value<string>("phase") != "notApplied") { state["phase"] = "reconciled"; state["uncertain"] = false; state["verification"] = "requested-state-observed; cause-unproven"; }
            }
            state["reconciliation"] = "observed-current-state; causation-unproven";
            saveOwned(id, "receipt.json", state);
        }
        respond(publicReceipt(state));
    });
    return;
}
if (op == "capture.close" || op == "operation.close")
{
    var id = required(op == "capture.close" ? "captureId" : "operationId");
    var skippedChildren = new Newtonsoft.Json.Linq.JArray();
    withOwned(id, false, () =>
    {
        if (op == "capture.close")
        {
            string stateFile = exists(id, "group.json") ? "group.json" : "capture.json";
            var state = exists(id, stateFile) ? loadOwned(id, stateFile) : loadOwned(id, "intent.json");
            if (stateFile == "group.json" && state["outcomes"] is Newtonsoft.Json.Linq.JArray outcomes) {
                var groupFacts = loadOwned(id, "intent.json")["facts"];
                var expectedOptions = Newtonsoft.Json.Linq.JObject.FromObject(makeExportOptions((Newtonsoft.Json.Linq.JObject)groupFacts["exportOptions"]));
                foreach (var child in outcomes.Where(item => item.Value<string>("status") != "notInvoked")) {
                    string childId = child.Value<string>("captureId");
                    // A child ID can belong to another caller after a collision. Its state then fails the owner check.
                    // Skip that child and report it; one foreign child must not block closing the group.
                    try {
                        if (exists(childId, "intent.json")) withOwned(childId, false, () => {
                            var childState = exists(childId, "capture.json") ? loadOwned(childId, "capture.json") : loadOwned(childId, "intent.json");
                            var childFacts = childState["facts"];
                            // A failed admission may have collided with another capture.
                            // Never close that capture merely because the caller named its ID.
                            if (childFacts?.Value<string>("libraryId") != child.Value<string>("libraryId") || childFacts.Value<string>("operation") != "export.capture" || !Newtonsoft.Json.Linq.JToken.DeepEquals(childFacts["options"], expectedOptions)) return;
                            foreach (string childLeaf in new[] { "payload.bin", "view.bin" }) if (exists(childId, childLeaf)) Sandbox.IO.File.Delete(ownedPath(childId, childLeaf));
                            childState.Remove("definition"); childState["closed"] = true; saveOwned(childId, "capture.json", childState);
                        });
                    } catch (Exception childFailure) {
                        skippedChildren.Add(new Newtonsoft.Json.Linq.JObject { ["captureId"] = childId, ["libraryId"] = child.Value<string>("libraryId"),
                            ["errorCode"] = childFailure.Data["Ferry.v1.Code"] as string ?? "CLEANUP_PENDING", ["message"] = childFailure.Message });
                    }
                }
            }
            foreach (string leaf in new[] { "payload.bin", "view.bin" }) if (exists(id, leaf)) Sandbox.IO.File.Delete(ownedPath(id, leaf));
            state.Remove("definition"); state["closed"] = true; saveOwned(id, stateFile, state);
        }
        else
        {
            var state = receipt(id);
            if (state.Value<bool?>("uncertain") == true || new[] { "prepared", "invoking", "uncertain" }.Contains(state.Value<string>("phase")))
                throw ferryError("OPERATION_UNCERTAIN", "Unresolved mutation evidence cannot be closed.");
            state["closed"] = true; state.Remove("expected"); saveOwned(id, "receipt.json", state);
        }
        respond(new { closed = true, retainedIdentity = true, skippedChildren });
    });
    return;
}
