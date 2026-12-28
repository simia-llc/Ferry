// Reports writes. Composed into plugins/Reports.cs by typed_contract.py.
// Every write: preflight with no native effect, then intent (admission), then the native call, then readback.
// A replay with the same operationId and facts returns the stored receipt; an interrupted operation is
// reconciled by readback (operation.reconcile), never repeated.

// ---- Staged input (the Bpm/Efx protocol) ----
if (op.StartsWith("input.", StringComparison.Ordinal))
{
    string inputId = required("inputId");
    withOwned(inputId, op == "input.begin", () =>
    {
        if (op == "input.begin")
        {
            long size = Int64.Parse(required("byteLength"), System.Globalization.CultureInfo.InvariantCulture);
            string checksum = required("sha256");
            if (size < 0 || !System.Text.RegularExpressions.Regex.IsMatch(checksum, "^[a-f0-9]{64}$")) throw ferryError("INVALID_REQUEST", "Input needs its exact length and SHA-256.");
            var inputFacts = new Newtonsoft.Json.Linq.JObject { ["kind"] = "input", ["byteLength"] = size, ["sha256"] = checksum };
            if (!exists(inputId, "intent.json"))
            {
                createIntent(inputId, inputFacts); writeBytes(inputId, "input.bin", new byte[0]);
                saveOwned(inputId, "input.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = inputFacts, ["acceptedBytes"] = 0L, ["sealed"] = false });
            }
            else if (!Newtonsoft.Json.Linq.JToken.DeepEquals(loadOwned(inputId, "intent.json")["facts"], inputFacts)) throw ferryError("CONFLICT", "Input ID has different immutable facts.");
            respond(loadOwned(inputId, "input.json")); return;
        }
        var state = loadOwned(inputId, "input.json");
        if (op == "input.write")
        {
            if (state.Value<bool>("sealed")) throw ferryError("CONFLICT", "A sealed input is immutable.");
            byte[] chunk = Convert.FromBase64String(iBase64 ?? "");
            long offset = Int64.Parse(required("offset"), System.Globalization.CultureInfo.InvariantCulture);
            if (offset < 0 || chunk.Length == 0 || offset > state.Value<long>("acceptedBytes") || chunk.LongLength > state["facts"].Value<long>("byteLength") - offset || sha(chunk) != required("chunkSha256")) throw ferryError("INTEGRITY", "Input range or chunk digest is invalid.");
            using (var stream = Sandbox.IO.File.Open(ownedPath(inputId, "input.bin"), System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
            {
                if (stream.Length != state.Value<long>("acceptedBytes")) throw ferryError("INPUT_INCOMPLETE", "Input checkpoint and bytes disagree; reconcile this input instead of appending.");
                stream.Position = offset;
                if (offset < stream.Length)
                {
                    if (chunk.LongLength > stream.Length - offset) throw ferryError("CONFLICT", "A repeated input chunk may not overlap new content.");
                    foreach (byte value in chunk) if (stream.ReadByte() != value) throw ferryError("CONFLICT", "Repeated input bytes differ.");
                }
                else { stream.Write(chunk, 0, chunk.Length); stream.Flush(); state["acceptedBytes"] = stream.Length; saveOwned(inputId, "input.json", state); }
            }
        }
        else if (op == "input.seal")
        {
            using (var stream = Sandbox.IO.File.OpenRead(ownedPath(inputId, "input.bin")))
                if (stream.Length != state["facts"].Value<long>("byteLength") || shaStream(stream) != state["facts"].Value<string>("sha256")) throw ferryError("INTEGRITY", "Staged input verification failed.");
            state["sealed"] = true; saveOwned(inputId, "input.json", state);
        }
        else if (op == "input.close")
        {
            if (exists(inputId, "input.bin")) Sandbox.IO.File.Delete(ownedPath(inputId, "input.bin"));
            state["closed"] = true; saveOwned(inputId, "input.json", state);
        }
        else if (op != "input.status") throw ferryError("INVALID_REQUEST", "Unknown input operation.");
        respond(state);
    });
    return;
}
Func<string, byte[]> verifiedInput = id =>
{
    byte[] content = null;
    withOwned(id, false, () =>
    {
        var inputState = loadOwned(id, "input.json");
        if (inputState.Value<bool?>("sealed") != true || inputState.Value<bool?>("closed") == true) throw ferryError("INPUT_INCOMPLETE", "This write requires a retained, verified, sealed input.");
        content = Sandbox.IO.File.ReadAllBytes(ownedPath(id, "input.bin"));
        if (content.LongLength != inputState["facts"].Value<long>("byteLength") || sha(content) != inputState["facts"].Value<string>("sha256")) throw ferryError("INTEGRITY", "The sealed input changed.");
    });
    return content;
};
// The same verification, handing the sealed input to `use` as a stream (large inputs never become one array).
Action<string, Action<System.IO.Stream, string>> withVerifiedInput = (id, use) =>
{
    withOwned(id, false, () =>
    {
        var inputState = loadOwned(id, "input.json");
        if (inputState.Value<bool?>("sealed") != true || inputState.Value<bool?>("closed") == true) throw ferryError("INPUT_INCOMPLETE", "This write requires a retained, verified, sealed input.");
        string expected = inputState["facts"].Value<string>("sha256");
        using (var source = Sandbox.IO.File.OpenRead(ownedPath(id, "input.bin")))
        {
            if (source.Length != inputState["facts"].Value<long>("byteLength") || shaStream(source) != expected) throw ferryError("INTEGRITY", "The sealed input changed.");
            source.Position = 0; use(source, expected);
        }
    });
};

// ---- Operation receipts ----
Func<Newtonsoft.Json.Linq.JObject, object> operationReceipt = state => new
{
    operationId = ownedId(state.Value<string>("id")).ToString("D"), operation = state["facts"].Value<string>("operation"), facts = state["facts"],
    before = state["before"] ?? new Newtonsoft.Json.Linq.JObject(), phase = state.Value<string>("phase"), verification = state.Value<string>("verification"), nativeResult = state.Value<string>("nativeResult"),
    error = state.Value<string>("error"), note = state.Value<string>("note"), observations = state["observations"] ?? new Newtonsoft.Json.Linq.JArray(),
    closed = state.Value<bool?>("closed") == true
};
// A stored receipt answers again with its first response: a refusal keeps its refusal shape.
Action<string, Newtonsoft.Json.Linq.JObject> answerReceipt = (answerId, stored) =>
{
    if (stored["refusal"] is Newtonsoft.Json.Linq.JObject) { respond(stored["refusal"]); return; }
    stored["id"] = answerId; respond(operationReceipt(stored));
};
// Runs a write once. Returns true when a stored receipt answered the call.
Func<string, Newtonsoft.Json.Linq.JObject, bool> retainedOperation = (operationId, facts) =>
{
    if (exists(operationId, "receipt.json"))
    {
        var prior = loadOwned(operationId, "receipt.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(prior["facts"], facts)) throw ferryError("CONFLICT", "Operation identity has different facts.");
        answerReceipt(operationId, prior); return true;
    }
    if (exists(operationId, "intent.json")) throw uncertainError("OPERATION_UNCERTAIN", "An earlier attempt with this operationId was interrupted after admission. Run operation.reconcile; do not repeat the write.");
    return false;
};
// ---- Readback (never writes) ----
// Newest custom report store history row for a print program (display path), or null. A multi-layout print
// program is looked up as given, then by its first main layout. Item2 holds any lookup failure met before a row was found.
Func<string, Tuple<Newtonsoft.Json.Linq.JObject, string>> latestHistory = printProgram =>
{
    var lookupErrors = new System.Collections.Generic.List<string>();
    foreach (string candidate in new[] { printProgram }.Concat(splitPrintProgram(printProgram).Take(1)).Distinct())
    {
        Newtonsoft.Json.Linq.JArray rows;
        try { rows = historyList(candidate); } catch (Exception failure) { lookupErrors.Add(candidate + ": " + failure.Message); continue; }
        var newest = rows.OfType<Newtonsoft.Json.Linq.JObject>().OrderByDescending(r => integralValue(r["Version"]) ?? 0).FirstOrDefault();
        if (newest != null) return Tuple.Create(newest, lookupErrors.Count == 0 ? null : String.Join("; ", lookupErrors));
    }
    return Tuple.Create((Newtonsoft.Json.Linq.JObject)null, lookupErrors.Count == 0 ? null : String.Join("; ", lookupErrors));
};
// A failed before-read is recorded. Without a trusted prior version, an identical republish could look new, so it never verifies.
Func<string, Newtonsoft.Json.Linq.JObject> historyBefore = printProgram =>
{
    var newest = latestHistory(printProgram);
    var prior = new Newtonsoft.Json.Linq.JObject { ["historyVersion"] = newest.Item1 == null ? 0 : integralValue(newest.Item1["Version"]) ?? 0 };
    if (newest.Item2 != null) prior["historyReadError"] = newest.Item2;
    return prior;
};
// A digest of the style as Epicor exports it, or null when it is absent. An applied import replaces its rows.
Func<string, int, string> styleFingerprint = (reportId, styleNum) =>
{
    try { return digest(exportStyle(reportId, styleNum)); }
    catch (Exception failure) when (failure.Data["Ferry.v1.Code"] as string == "NOT_FOUND") { return null; }
};
// Electronic interfaces listed under one name, as GetElectronicInterfaceList returns them.
Func<string, Newtonsoft.Json.Linq.JArray> eiRows = eiName =>
{
    Ice.Tablesets.ElectronicInterfacesListTableset listed = null; bool more;
    this.CallService<Ice.Contracts.RptDataDefSvcContract>(svc => listed = svc.GetElectronicInterfaceList("Name = " + quoted(eiName), 0, 1, out more));
    return tablesetJson(listed)["ElectronicInterfaceList"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
};
// Readback per write kind. Returns (verification, observations).
// `before` holds native state observed at admission (not part of the replay identity).
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Tuple<string, Newtonsoft.Json.Linq.JArray>> observe = (facts, before) =>
{
    before = before ?? new Newtonsoft.Json.Linq.JObject();
    string kind = facts.Value<string>("operation"); var observations = new Newtonsoft.Json.Linq.JArray();
    if (kind == "rdl.publish" || kind == "history.restore")
    {
        bool allPresent = true;
        var layouts = (facts["layouts"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>().ToList();
        foreach (var expected in layouts)
        {
            string path = expected.Value<string>("path"); var seen = new Newtonsoft.Json.Linq.JObject { ["path"] = path, ["expectedSha256"] = expected["sha256"] };
            try { var bytes = exportRdl(path); seen["sha256"] = sha(bytes); seen["equal"] = sha(bytes) == expected.Value<string>("sha256"); }
            catch (Exception failure) { seen["error"] = failure.Message; allPresent = false; }
            observations.Add(seen);
        }
        // The report server keeps the Epicor re-serialized copy (BOM, indentation, LF line ends, tenant data-source
        // path; observed on Epicor 12.2). So server bytes rarely equal the input. The store is the proof: the publish
        // adds a history version whose ContentHash is GetReportHash of the submitted layouts.
        string expectedHash = facts.Value<string>("contentHash") ?? (layouts.Count == 1 ? layouts[0].Value<string>("sha256") : null);
        int priorVersion = integralValue(before["historyVersion"]) ?? 0;
        string priorError = before.Value<string>("historyReadError");
        var latestRead = latestHistory(facts.Value<string>("printProgram")); var latest = latestRead.Item1;
        var store = new Newtonsoft.Json.Linq.JObject { ["printProgram"] = facts["printProgram"], ["expectedContentHash"] = expectedHash, ["versionBefore"] = priorVersion };
        if (priorError != null) store["versionBeforeError"] = priorError;
        if (latestRead.Item2 != null) store["lookupError"] = latestRead.Item2;
        bool stored = false;
        if (latest != null)
        {
            int version = integralValue(latest["Version"]) ?? 0; store["version"] = version;
            if (version > priorVersion)
                try
                {
                    var found = historyVersion(latest.Value<string>("PrintProgram"), version); store["contentHash"] = found.Item1["contentHash"];
                    stored = priorError == null && expectedHash != null && String.Equals(found.Item1.Value<string>("contentHash"), expectedHash, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception failure) { store["error"] = failure.Message; }
        }
        observations.Add(store);
        return Tuple.Create(!allPresent ? "missing" : stored ? "verified" : "store-unconfirmed", observations);
    }
    if (kind == "rdd.import")
    {
        string id = facts.Value<string>("rptDefId");
        try
        {
            var current = rddFacts(exportRdd(id));
            foreach (var table in ((Newtonsoft.Json.Linq.JArray)current["tables"]).OfType<Newtonsoft.Json.Linq.JObject>())
                observations.Add(new Newtonsoft.Json.Linq.JObject { ["rptDefId"] = id, ["table"] = table["table"], ["rows"] = table["rows"], ["systemRows"] = table["systemRows"] });
            return Tuple.Create(Newtonsoft.Json.Linq.JToken.DeepEquals(current["tables"], facts["tables"]) ? "verified" : "differs", observations);
        }
        catch (Exception failure) { observations.Add(new Newtonsoft.Json.Linq.JObject { ["rptDefId"] = id, ["error"] = failure.Message }); return Tuple.Create("missing", observations); }
    }
    if (kind == "style.import")
    {
        string reportId = facts.Value<string>("reportId"); int styleNum = facts.Value<int>("styleNum");
        try
        {
            // Presence alone does not prove the import: a replaced style must differ from its admission-time fingerprint.
            var style = exportStyle(reportId, styleNum); string fingerprint = digest(style);
            string priorFingerprint = before.Value<string>("styleFingerprint");
            observations.Add(new Newtonsoft.Json.Linq.JObject { ["reportId"] = reportId, ["styleNum"] = styleNum, ["printProgram"] = styleRow(style, reportId, styleNum)["PrintProgram"],
                ["fingerprint"] = fingerprint, ["fingerprintBefore"] = priorFingerprint, ["beforeReadError"] = before["beforeReadError"] });
            bool changed = before["beforeReadError"] == null && (before.Value<bool?>("existedBefore") == false || (priorFingerprint != null && priorFingerprint != fingerprint));
            return Tuple.Create(changed ? "verified" : "unconfirmed", observations);
        }
        catch (Exception failure) { observations.Add(new Newtonsoft.Json.Linq.JObject { ["reportId"] = reportId, ["styleNum"] = styleNum, ["error"] = failure.Message }); return Tuple.Create("missing", observations); }
    }
    if (kind == "style.copy")
    {
        string reportId = facts.Value<string>("reportId");
        var priorStyles = new System.Collections.Generic.HashSet<int>((before["stylesBefore"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).Select(t => (int)t));
        var after = unsavedQuery("Ice", "ReportStyle", new[] { new[] { "ReportID", "nvarchar" }, new[] { "StyleNum", "int" }, new[] { "PrintProgram", "nvarchar" }, new[] { "StyleDescription", "nvarchar" } },
            new System.Collections.Generic.List<string[]> { new[] { "ReportID", "nvarchar", "=", quoted(reportId) } });
        foreach (System.Data.DataRow row in after.Rows)
        {
            int num = Convert.ToInt32(row["t_StyleNum"], System.Globalization.CultureInfo.InvariantCulture);
            if (!priorStyles.Contains(num)) observations.Add(new Newtonsoft.Json.Linq.JObject { ["reportId"] = reportId, ["styleNum"] = num, ["printProgram"] = cellText(row, "t_PrintProgram"), ["description"] = cellText(row, "t_StyleDescription") });
        }
        return Tuple.Create(observations.Count == 1 ? "verified" : observations.Count == 0 ? "missing" : "ambiguous", observations);
    }
    if (kind == "structuredOutput.import")
    {
        string id = facts.Value<string>("structuredOutputDefId");
        try { Ice.Tablesets.RptStructuredOutputDefTableset found = null; this.CallService<Ice.Contracts.StructuredOutputDefinitionSvcContract>(svc => found = svc.GetByID(id));
            observations.Add(new Newtonsoft.Json.Linq.JObject { ["structuredOutputDefId"] = id, ["rows"] = found.RptStructuredOutputDef.Count }); return Tuple.Create(found.RptStructuredOutputDef.Count == 1 ? "verified" : "missing", observations); }
        catch (Exception failure) { observations.Add(new Newtonsoft.Json.Linq.JObject { ["structuredOutputDefId"] = id, ["error"] = failure.Message }); return Tuple.Create("missing", observations); }
    }
    if (kind == "ei.import")
    {
        string name = facts.Value<string>("eiName");
        if (String.IsNullOrEmpty(name)) return Tuple.Create("not-observed", observations);
        var rows = eiRows(name);
        foreach (var row in rows) observations.Add(row);
        if (rows.Count == 0) return Tuple.Create("missing", observations);
        // The listing must differ from the one taken at admission; an unchanged listing does not prove the import.
        bool changed = before["beforeReadError"] == null && before["eiDigestBefore"] != null && before.Value<string>("eiDigestBefore") != digest(rows);
        return Tuple.Create(changed ? "verified" : "unconfirmed", observations);
    }
    return Tuple.Create("not-observed", observations);
};
// A readback that throws never discards the outcome: the failure becomes an observation and nothing is verified.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Tuple<string, Newtonsoft.Json.Linq.JArray>> observeSafely = (observedFacts, observedBefore) =>
{
    try { return observe(observedFacts, observedBefore); }
    catch (Exception failure)
    {
        string code = failure.Data["Ferry.v1.Code"] as string;
        return Tuple.Create("not-observed", new Newtonsoft.Json.Linq.JArray { new Newtonsoft.Json.Linq.JObject { ["readbackError"] = (code == null ? "" : code + ": ") + failure.Message } });
    }
};
// Admission, native effect and readback for one write. nativeEffect gets the receipt and returns the Epicor result text.
// An effect that Epicor declined may set phase "refused" and a "refusal" response instead; no readback follows.
Action<string, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Func<Newtonsoft.Json.Linq.JObject, string>, string> runWrite = (operationId, facts, before, nativeEffect, note) =>
{
    withOwned(operationId, true, () =>
    {
        if (retainedOperation(operationId, facts)) return;
        createIntent(operationId, facts);
        var receipt = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["before"] = before ?? new Newtonsoft.Json.Linq.JObject(), ["note"] = note, ["request"] = digest(a) };
        try
        {
            // From here a failure can follow a native change, so the host reports any later failure as uncertain.
            bridgeNativeEffectInvoked = true;
            receipt["nativeResult"] = nativeEffect(receipt);
            if (receipt.Value<string>("phase") != "refused") receipt["phase"] = "applied";
        }
        catch (Exception failure)
        {
            // The native call failed after admission. Some imports change state before refusing, so the outcome is
            // recorded as uncertain and the caller reconciles before any new attempt.
            receipt["phase"] = "uncertain"; receipt["error"] = (failure.Data["Ferry.v1.Code"] as string ?? "NATIVE_FAILED") + ": " + failure.Message;
            var failed = observeSafely(facts, before); receipt["verification"] = failed.Item1; receipt["observations"] = failed.Item2;
            saveOwned(operationId, "receipt.json", receipt);
            throw uncertainError("OPERATION_UNCERTAIN", "Epicor refused or failed the write after admission: " + failure.Message + " Run operation.reconcile before trying again.");
        }
        if (receipt.Value<string>("phase") == "refused") { saveOwned(operationId, "receipt.json", receipt); respond(receipt["refusal"]); return; }
        var seen = observeSafely(facts, before); receipt["verification"] = seen.Item1; receipt["observations"] = seen.Item2;
        saveOwned(operationId, "receipt.json", receipt);
        receipt["id"] = operationId; respond(operationReceipt(receipt));
    });
};
if (op == "operation.status" || op == "operation.reconcile" || op == "operation.close")
{
    string operationId = required("operationId");
    withOwned(operationId, false, () =>
    {
        Newtonsoft.Json.Linq.JObject state;
        if (exists(operationId, "receipt.json")) state = loadOwned(operationId, "receipt.json");
        else { var intent = loadOwned(operationId, "intent.json"); state = new Newtonsoft.Json.Linq.JObject { ["facts"] = intent["facts"], ["phase"] = "uncertain", ["error"] = "interrupted after admission" }; }
        if (op == "operation.reconcile")
        {
            if (state.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "This operation is closed.");
            var seen = observeSafely((Newtonsoft.Json.Linq.JObject)state["facts"], state["before"] as Newtonsoft.Json.Linq.JObject); state["verification"] = seen.Item1; state["observations"] = seen.Item2;
            state["reconciledAt"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            saveOwned(operationId, "receipt.json", state);
        }
        else if (op == "operation.close") { state["closed"] = true; saveOwned(operationId, "receipt.json", state); }
        state["id"] = operationId; respond(operationReceipt(state));
    });
    return;
}

// A finished operation answers an identical repeated request from its receipt before anything else runs,
// so a replay still works after its input was closed.
if (new[] { "rdl.publish", "history.restore", "rdd.import", "style.import", "structuredOutput.import", "ei.import" }.Contains(op) && a["operationId"] != null && exists(required("operationId"), "receipt.json"))
{
    bool answered = false; string replayId = required("operationId");
    withOwned(replayId, false, () =>
    {
        var stored = loadOwned(replayId, "receipt.json");
        if (stored.Value<string>("request") == digest(a)) { answerReceipt(replayId, stored); answered = true; }
    });
    if (answered) return;
}
// ---- Layout publication (also used by history.restore) ----
// Only this native writer updates the report server and custom report store together, with a
// matching hash. Steps: stage UserData/_TempZip/reports.zip, ExtractAndUploadReportsZip(printProgram), DeleteZip.
// Returns the rebuilt bundle, its layout facts and the Epicor GetReportHash of the layouts it holds.
Func<byte[], Tuple<byte[], Newtonsoft.Json.Linq.JArray, string>> layoutBundle = zipBytes =>
{
    var layouts = new Newtonsoft.Json.Linq.JArray();
    var hashed = new System.Collections.Generic.List<Tuple<string, byte[]>>();
    using (var source = new System.IO.Compression.ZipArchive(new System.IO.MemoryStream(zipBytes), System.IO.Compression.ZipArchiveMode.Read))
    using (var output = new System.IO.MemoryStream())
    {
        using (var bundle = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var entry in source.Entries.Where(e => e.Length > 0 || !e.FullName.EndsWith("/", StringComparison.Ordinal)).OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                string name = entry.FullName.Replace('\\', '/');
                if (!name.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase) || !name.StartsWith("reports/CustomReports/", StringComparison.OrdinalIgnoreCase) || name.Contains("/../") || name.Contains("//"))
                    throw ferryError("INVALID_REQUEST", "Layout entries are reports/CustomReports/<folder>/<name>.rdl; refused: " + name);
                string path = name.Substring(0, name.Length - 4);
                if (path.Split('/').Skip(2).Take(path.Split('/').Length - 3).Any(folder => !validFolderName(folder))) throw ferryError("INVALID_REQUEST", "A report folder name holds a character the report server refuses: " + name);
                byte[] bytes;
                using (var entryStream = entry.Open()) using (var copy = new System.IO.MemoryStream()) { entryStream.CopyTo(copy); bytes = copy.ToArray(); }
                // Bytes stay exactly as supplied (BOM included); a re-encoded layout only yields "No reports found".
                try { parseXml(bytes); } catch (System.Xml.XmlException failure) { throw ferryError("INVALID_REQUEST", "Layout " + name + " is not well-formed XML: " + failure.Message); }
                var copied = bundle.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression);
                copied.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using (var target = copied.Open()) target.Write(bytes, 0, bytes.Length);
                layouts.Add(new Newtonsoft.Json.Linq.JObject { ["path"] = path, ["byteLength"] = bytes.LongLength, ["sha256"] = sha(bytes) });
                hashed.Add(Tuple.Create(name, bytes));
            }
        if (layouts.Count == 0) throw ferryError("INVALID_REQUEST", "The layout bundle holds no RDL.");
        return Tuple.Create(output.ToArray(), layouts, reportHash(hashed));
    }
};
// "a/b/../c" -> "a/c", without a leading slash: the form the Epicor PrepareZipWithSsrsReports uses for entry
// names. For example, a "../Shared/Sub" subreport of Reports/Custom/Main becomes Reports/Custom/Shared/Sub.rdl.
Func<string, string> normalizedPath = path =>
{
    var parts = new System.Collections.Generic.List<string>();
    foreach (string part in path.Replace('\\', '/').Split('/'))
    {
        if (part.Length == 0 || part == ".") continue;
        if (part == ".." ) { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
        parts.Add(part);
    }
    return String.Join("/", parts);
};
// ExtractAndUploadReportsZip needs every subreport a main layout uses in the bundle. Without them it answers
// "No reports found in the specified locations." (observed on Epicor 12.2).
// Subreports the bundle lacks are added as the report server's current copy, exactly as exported, following
// subreports of subreports. The added paths are part of the operation's facts. Runs before admission: a
// subreport that can't be read, or that resolves outside CustomReports, refuses the publish.
Func<byte[], string[], Tuple<byte[], Newtonsoft.Json.Linq.JArray>> withSubreports = (zipBytes, mains) =>
{
    var entries = new System.Collections.Generic.Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    var order = new System.Collections.Generic.List<string>();
    using (var source = new System.IO.Compression.ZipArchive(new System.IO.MemoryStream(zipBytes), System.IO.Compression.ZipArchiveMode.Read))
        foreach (var entry in source.Entries.Where(e => !e.FullName.EndsWith("/", StringComparison.Ordinal)))
        {
            string name = entry.FullName.Replace('\\', '/');
            using (var entryStream = entry.Open()) using (var copy = new System.IO.MemoryStream()) { entryStream.CopyTo(copy); entries[name] = copy.ToArray(); }
            order.Add(name);
        }
    var added = new Newtonsoft.Json.Linq.JArray();
    var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var mainPaths = new System.Collections.Generic.HashSet<string>(mains.Select(m => normalizedPath(m)), StringComparer.OrdinalIgnoreCase);
    var queue = new System.Collections.Generic.Queue<string>(mainPaths);
    while (queue.Count > 0)
    {
        string path = queue.Dequeue();
        if (!seen.Add(path)) continue;
        byte[] bytes;
        if (!entries.TryGetValue(path + ".rdl", out bytes))
        {
            // Only subreports are completed; a main layout always comes from the caller's bundle.
            if (mainPaths.Contains(path)) throw ferryError("INVALID_REQUEST", "The bundle has no layout for " + path + ".");
            if (!customPath(path)) throw ferryError("INVALID_REQUEST", "Layout " + path + " is used as a subreport but lies outside reports/CustomReports; publish it with the bundle or move it.");
            try { bytes = exportRdl(path); }
            catch (Exception failure) { throw ferryError("INVALID_REQUEST", "Subreport " + path + " is not in the bundle and the report server has no copy to add: " + failure.Message); }
            entries[path + ".rdl"] = bytes; order.Add(path + ".rdl");
            added.Add(new Newtonsoft.Json.Linq.JObject { ["path"] = path, ["byteLength"] = bytes.LongLength, ["sha256"] = sha(bytes) });
        }
        string[] children;
        try { children = subreportPaths(bytes, path); }
        catch (System.Xml.XmlException) { children = new string[0]; } // layoutBundle refuses malformed layouts
        foreach (string child in children) queue.Enqueue(normalizedPath(child));
    }
    if (added.Count == 0) return Tuple.Create(zipBytes, added);
    using (var output = new System.IO.MemoryStream())
    {
        using (var bundle = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (string name in order)
            {
                var copied = bundle.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression);
                using (var target = copied.Open()) target.Write(entries[name], 0, entries[name].Length);
            }
        return Tuple.Create(output.ToArray(), added);
    }
};
// ExtractAndUploadReportsZip takes no file name: it reads the caller's fixed UserData/_TempZip/reports.zip.
// So publishes by one user are serialized by an exclusive lock file in that user's UserData, held across admission.
// A held lock refuses before admission, so the same request can simply be sent again.
// Only a sharing or lock violation means busy, as the Baq provider's writer lock detects it.
Func<Exception, bool> publishLockBusy = lockFailure =>
{
    for (var lockCause = lockFailure; lockCause != null; lockCause = lockCause.InnerException)
    {
        if (!(lockCause is System.IO.IOException) || lockCause is System.IO.FileNotFoundException || lockCause is System.IO.DirectoryNotFoundException) continue;
        int lockCode = lockCause.HResult;
        if (System.Environment.OSVersion.Platform == PlatformID.Win32NT && (lockCode == -2147024864 || lockCode == -2147024863)) return true;
        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux) && lockCode == 11) return true;
    }
    return false;
};
Action<Action> withPublishLock = work =>
{
    Sandbox.IO.Directory.CreateDirectory(new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData, "FerryReports"));
    System.IO.Stream held;
    try { held = Sandbox.IO.File.Open(new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData, "FerryReports/publish.lock"), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
    catch (Exception openFailure) when (publishLockBusy(openFailure))
    {
        var busy = ferryError("CONFLICT", "Another layout publish by this user is using the staging file; nothing was changed. Send the same request again.");
        busy.Data["Ferry.v1.Retryable"] = true; throw busy;
    }
    using (held) work();
};
Func<byte[], string, string> publishBundle = (bundle, printProgram) =>
{
    string published = null;
    this.CallService<Ice.Contracts.FileTransferSvcContract>(svc => svc.UploadFile(Epicor.ServiceModel.Utilities.SpecialFolder.UserData, "_TempZip/reports.zip", bundle));
    try { this.CallService<Ice.Contracts.ReportSvcContract>(svc => published = svc.ExtractAndUploadReportsZip(printProgram)); }
    // DeleteZip is best-effort cleanup of the fixed staging file; the next publish overwrites it,
    // so its failure must not replace the publish result.
    finally { try { this.CallService<Ice.Contracts.ReportSvcContract>(svc => svc.DeleteZip()); } catch (Exception) { } }
    if (published != null && published.IndexOf("No reports found", StringComparison.OrdinalIgnoreCase) >= 0) throw ferryError("PUBLISH_REFUSED", "Epicor found no reports in the bundle: " + published);
    return published;
};
if (op == "rdl.publish")
{
    string operationId = required("operationId"), printProgram = required("printProgram");
    byte[] input = verifiedInput(required("inputId"));
    byte[] zipInput = input;
    // "PK": a ZIP bundle. Anything else is one RDL.
    if (!(input.Length > 3 && input[0] == 0x50 && input[1] == 0x4B))
    {
        // One RDL: the caller names its display path.
        string path = required("path");
        if (!customPath(path)) throw ferryError("INVALID_REQUEST", "Only layouts under reports/CustomReports can be published.");
        using (var single = new System.IO.MemoryStream())
        {
            using (var zip = new System.IO.Compression.ZipArchive(single, System.IO.Compression.ZipArchiveMode.Create, true))
            { var entry = zip.CreateEntry(path.TrimStart('/') + ".rdl", System.IO.Compression.CompressionLevel.NoCompression); using (var target = entry.Open()) target.Write(input, 0, input.Length); }
            zipInput = single.ToArray();
        }
    }
    var mains = splitPrintProgram(printProgram);
    if (mains.Length == 0 || mains.Any(m => !customPath(m))) throw ferryError("INVALID_REQUEST", "printProgram names custom layouts under reports/CustomReports.");
    var bundle = layoutBundle(zipInput);
    var bundled = new System.Collections.Generic.HashSet<string>(bundle.Item2.Select(l => l.Value<string>("path")), StringComparer.OrdinalIgnoreCase);
    foreach (string main in mains) if (!bundled.Contains(main.TrimStart('/'))) throw ferryError("INVALID_REQUEST", "The bundle has no layout for " + main + ".");
    var completed = withSubreports(zipInput, mains);
    if (completed.Item2.Count > 0) bundle = layoutBundle(completed.Item1);
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["printProgram"] = printProgram, ["inputSha256"] = sha(input), ["layouts"] = bundle.Item2, ["contentHash"] = bundle.Item3, ["addedSubreports"] = completed.Item2 };
    withPublishLock(() => runWrite(operationId, facts, historyBefore(printProgram), pending => publishBundle(bundle.Item1, printProgram), "Each publish adds a CustomReportStoreHistory version; the report server keeps the Epicor re-serialized copy."));
    return;
}
if (op == "history.restore")
{
    string operationId = required("operationId"), printProgram = required("printProgram"), storedPath = required("storedPrintProgram"); int version = requiredInt("version");
    var found = historyVersion(storedPath, version);
    if (found.Item1.Value<string>("layout") != "tree") throw ferryError("HISTORY_FLAT_BUNDLE", "This version is a " + found.Item1.Value<string>("layout") + " bundle without a reports/ tree; Epicor cannot republish it (its own restore fails on it too).");
    var completed = withSubreports(found.Item2, splitPrintProgram(printProgram));
    var bundle = layoutBundle(completed.Item1);
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["printProgram"] = printProgram, ["storedPrintProgram"] = storedPath, ["version"] = version,
        ["bundleSha256"] = found.Item1["sha256"], ["layouts"] = bundle.Item2, ["contentHash"] = bundle.Item3, ["addedSubreports"] = completed.Item2 };
    withPublishLock(() => runWrite(operationId, facts, historyBefore(printProgram), pending => publishBundle(bundle.Item1, printProgram), "Republished the stored bundle; Epicor records it as a new history version."));
    return;
}
if (op == "rdd.import")
{
    string operationId = required("operationId");
    string xml = System.Text.Encoding.UTF8.GetString(verifiedInput(required("inputId"))).TrimStart('\uFEFF');
    var rdd = rddFacts(xml);
    string sourceId = rdd.Value<string>("rptDefId"), targetId = a.Value<string>("targetRptDefId");
    if (rdd.Value<bool>("systemRdd")) throw ferryError("INVALID_REQUEST", "Epicor refuses to import a definition whose header is a system RDD.");
    if (!String.IsNullOrEmpty(targetId) && targetId != sourceId)
    {
        // Rename every RptDefID cell that holds the source identity; nothing else changes.
        var document = parseXml(System.Text.Encoding.UTF8.GetBytes(xml));
        foreach (var cell in document.Descendants().Where(e => e.Name.LocalName == "RptDefID" && e.Value == sourceId)) cell.Value = targetId;
        xml = document.Declaration != null ? document.Declaration + document.ToString(System.Xml.Linq.SaveOptions.DisableFormatting) : document.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        rdd = rddFacts(xml);
    }
    bool existed = false; string id = rdd.Value<string>("rptDefId");
    this.CallService<Ice.Contracts.RptDataDefSvcContract>(svc => existed = svc.DoesRptExist(id));
    // ImportReport replaces an existing definition, so a system RDD already under the target ID is refused before admission.
    if (existed && rddFacts(exportRdd(id)).Value<bool>("systemRdd")) throw ferryError("INVALID_REQUEST", "RDD " + id + " is a system definition; Ferry does not replace it. Import under another targetRptDefId.");
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["rptDefId"] = id, ["sourceRptDefId"] = sourceId,
        ["xmlSha256"] = sha(System.Text.Encoding.UTF8.GetBytes(xml)), ["tables"] = rdd["tables"], ["containsSystemRows"] = rdd["containsSystemRows"] };
    runWrite(operationId, facts, new Newtonsoft.Json.Linq.JObject { ["existedBefore"] = existed }, pending => { string[] imported = null; this.CallService<Ice.Contracts.RptDataDefSvcContract>(svc => imported = svc.ImportReport(xml)); return String.Join(",", imported ?? new string[0]); },
        existed ? "Replaced an existing definition: native import deletes and re-inserts every child row." : "Created a new definition.");
    return;
}
// A ReportTableset from style.get / export JSON. Rows are re-added through IceTable.Add: JSON deserialization
// skips it, and native services reject rows that were not added this way (observed on Epicor 12.2).
Func<Newtonsoft.Json.Linq.JObject, Ice.Tablesets.ReportTableset> reportTableset = json =>
{
    var copy = (Newtonsoft.Json.Linq.JObject)json.DeepClone();
    foreach (string extra in new[] { "Paths", "sourceDigest", "nativeSourceView" }) copy.Remove(extra);
    foreach (var table in copy.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var row in ((Newtonsoft.Json.Linq.JArray)table.Value).OfType<Newtonsoft.Json.Linq.JObject>())
            if (row["SysRevID"] != null && row["SysRevID"].Type == Newtonsoft.Json.Linq.JTokenType.String) row["SysRevID"] = Int64.Parse((string)row["SysRevID"], System.Globalization.CultureInfo.InvariantCulture);
    var tableset = copy.ToObject<Ice.Tablesets.ReportTableset>();
    var reports = tableset.Report.ToList(); tableset.Report.Clear(); foreach (var r in reports) tableset.Report.Add(r);
    var styles = tableset.ReportStyle.ToList(); tableset.ReportStyle.Clear(); foreach (var r in styles) tableset.ReportStyle.Add(r);
    var printers = tableset.RptStylePrinters.ToList(); tableset.RptStylePrinters.Clear(); foreach (var r in printers) tableset.RptStylePrinters.Add(r);
    var images = tableset.ReportStyleImage.ToList(); tableset.ReportStyleImage.Clear(); foreach (var r in images) tableset.ReportStyleImage.Add(r);
    var rules = tableset.ReportStyleRule.ToList(); tableset.ReportStyleRule.Clear(); foreach (var r in rules) tableset.ReportStyleRule.Add(r);
    var components = tableset.ReportComp.ToList(); tableset.ReportComp.Clear(); foreach (var r in components) tableset.ReportComp.Add(r);
    return tableset;
};
if (op == "style.import")
{
    string operationId = required("operationId");
    var allCompaniesToken = a["allCompanies"];
    if (allCompaniesToken == null || allCompaniesToken.Type != Newtonsoft.Json.Linq.JTokenType.Boolean) throw ferryError("INVALID_REQUEST", "allCompanies must be stated explicitly (true imports the style to every company).");
    bool allCompanies = (bool)allCompaniesToken;
    var json = parseObject(System.Text.Encoding.UTF8.GetString(verifiedInput(required("inputId"))).TrimStart('\uFEFF'));
    var styleRows = (json["ReportStyle"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>().ToList();
    if (styleRows.Count != 1) throw ferryError("INVALID_REQUEST", "A style input holds exactly one ReportStyle row.");
    string reportId = styleRows[0].Value<string>("ReportID"); int styleNum = styleRows[0].Value<int>("StyleNum");
    int? target = integralValue(a["targetStyleNum"]);
    if (a["targetStyleNum"] != null && a["targetStyleNum"].Type != Newtonsoft.Json.Linq.JTokenType.Null && target == null) throw ferryError("INVALID_REQUEST", "targetStyleNum is an Int32.");
    if (target != null && target.Value != styleNum)
    {
        // Move the style to another style number in every table that carries it. Moved rows get new identities:
        // the source SysRowID would collide with the original style when both live in one database.
        int newNum = target.Value;
        foreach (var table in json.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
            foreach (var row in ((Newtonsoft.Json.Linq.JArray)table.Value).OfType<Newtonsoft.Json.Linq.JObject>())
                foreach (string field in new[] { "StyleNum", "StyleNumber" })
                    if (row[field] != null && integralValue(row[field]) == styleNum)
                    {
                        row[field] = newNum;
                        if (row["SysRowID"] != null) row["SysRowID"] = Guid.Empty.ToString("D");
                    }
        styleNum = newNum;
    }
    // The native importer accepts at most one routing rule per style and creates the report before refusing more.
    if ((json["ReportStyleRule"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).Count > 1) throw ferryError("INVALID_REQUEST", "Epicor imports at most one ReportStyleRule per style.");
    string imagesInput = a.Value<string>("imagesInputId");
    System.Data.DataSet images = String.IsNullOrEmpty(imagesInput) ? null : dataSetFromXml(System.Text.Encoding.UTF8.GetString(verifiedInput(imagesInput)).TrimStart('\uFEFF'));
    var tableset = reportTableset(json);
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["reportId"] = reportId, ["styleNum"] = styleNum, ["allCompanies"] = allCompanies,
        ["inputSha256"] = digest(json), ["images"] = images != null };
    // ImportReportStyle replaces an existing style with the same number; the receipt says whether one was there.
    var existing = unsavedQuery("Ice", "ReportStyle", new[] { new[] { "ReportID", "nvarchar" }, new[] { "StyleNum", "int" } },
        new System.Collections.Generic.List<string[]> { new[] { "ReportID", "nvarchar", "=", quoted(reportId) }, new[] { "StyleNum", "int", "=", styleNum.ToString(System.Globalization.CultureInfo.InvariantCulture) } });
    // The fingerprint lets readback tell a replaced style from one the import left unchanged.
    var styleBefore = new Newtonsoft.Json.Linq.JObject { ["existedBefore"] = existing.Rows.Count > 0 };
    if (existing.Rows.Count > 0)
        try { styleBefore["styleFingerprint"] = styleFingerprint(reportId, styleNum); }
        catch (Exception failure) { styleBefore["beforeReadError"] = failure.Message; }
    runWrite(operationId, facts, styleBefore, pending =>
    {
        this.CallService<Ice.Contracts.ReportSvcContract>(svc => svc.ImportReportStyle(ref tableset, allCompanies));
        if (images != null) this.CallService<Ice.Contracts.ReportSvcContract>(svc => svc.ImportReportStyleImages(images));
        return "imported";
    }, "Epicor ignores CompanyList on import; set it again if the style was limited to some companies.");
    return;
}
if (op == "style.copy")
{
    string operationId = required("operationId"), reportId = required("reportId"), folder = required("folder"); int styleNum = requiredInt("styleNum");
    bool overwrite = optionalBool("overwrite") ?? false;
    if (!validFolderName(folder)) throw ferryError("INVALID_REQUEST", "The folder name holds a character the report server refuses.");
    this.CallService<Ice.Contracts.ReportSvcContract>(svc => svc.ValidateFolderName(folder));
    // Replay compares the caller's facts only: stylesBefore legitimately changes once the copy exists.
    if (Sandbox.IO.Directory.Exists(ownedPath(operationId, "")) && (exists(operationId, "receipt.json") || exists(operationId, "intent.json")))
    {
        withOwned(operationId, false, () =>
        {
            if (!exists(operationId, "receipt.json")) throw uncertainError("OPERATION_UNCERTAIN", "An earlier copy with this operationId was interrupted after admission. Run operation.reconcile; do not repeat the copy.");
            var prior = loadOwned(operationId, "receipt.json"); var priorFacts = (Newtonsoft.Json.Linq.JObject)prior["facts"];
            if (priorFacts.Value<string>("operation") != op || priorFacts.Value<string>("reportId") != reportId || priorFacts.Value<int>("styleNum") != styleNum ||
                priorFacts.Value<string>("folder") != folder || priorFacts.Value<bool>("overwrite") != overwrite) throw ferryError("CONFLICT", "Operation identity has different facts.");
            answerReceipt(operationId, prior);
        });
        return;
    }
    string printProgram = styleRow(exportStyle(reportId, styleNum), reportId, styleNum).Value<string>("PrintProgram");
    var stylesBefore = unsavedQuery("Ice", "ReportStyle", new[] { new[] { "ReportID", "nvarchar" }, new[] { "StyleNum", "int" } },
        new System.Collections.Generic.List<string[]> { new[] { "ReportID", "nvarchar", "=", quoted(reportId) } }).Rows.Cast<System.Data.DataRow>()
        .Select(r => Convert.ToInt32(r["t_StyleNum"], System.Globalization.CultureInfo.InvariantCulture)).OrderBy(n => n).ToArray();
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["reportId"] = reportId, ["styleNum"] = styleNum, ["folder"] = folder, ["overwrite"] = overwrite };
    var copyBefore = new Newtonsoft.Json.Linq.JObject { ["printProgram"] = printProgram, ["stylesBefore"] = new Newtonsoft.Json.Linq.JArray(stylesBefore) };
    // The Kinetic copy sequence: folders, collect (redeploys the source from the store first), conflict check, copy.
    Ice.Tablesets.CopiedReportFoldersTableset folders = null;
    this.CallService<Ice.Contracts.ReportSvcContract>(svc => folders = svc.GetCopiedReportFolders(printProgram));
    foreach (var folderRow in folders.CopiedReportFolders)
    {
        string updated = null; folderRow.Folder = folder;
        this.CallService<Ice.Contracts.ReportSvcContract>(svc => updated = svc.GetDisplayPathWithUpdatedFolderName(folderRow.OriginalPaths, folder));
        folderRow.CopiedPaths = updated;
    }
    const string redeployNote = "Collect redeployed the source style's layouts from the custom report store to the report server before the conflict check.";
    // Collect redeploys the source layouts, a native effect. So it runs after admission, and a refusal is a stored receipt.
    runWrite(operationId, facts, copyBefore, copyReceipt =>
    {
        System.Data.DataSet collected = null;
        this.CallService<Ice.Contracts.ReportSvcContract>(svc => collected = svc.CollectReportsForCopyAndCheckForDuplicates2(reportId, styleNum, printProgram, folders));
        var conflicts = new Newtonsoft.Json.Linq.JArray();
        if (collected != null)
            foreach (System.Data.DataTable table in collected.Tables)
                foreach (System.Data.DataRow row in table.Rows)
                {
                    bool modified = (table.Columns.Contains("IsModified") && !row.IsNull("IsModified") && Convert.ToBoolean(row["IsModified"])) || (table.Columns.Contains("IsDuplicate") && !row.IsNull("IsDuplicate") && Convert.ToBoolean(row["IsDuplicate"]));
                    if (modified) conflicts.Add(new Newtonsoft.Json.Linq.JObject { ["table"] = table.TableName, ["reportPath"] = table.Columns.Contains("ReportPath") ? cellText(row, "ReportPath") : null, ["customPath"] = table.Columns.Contains("ReportCustomPath") ? cellText(row, "ReportCustomPath") : null });
                    if (overwrite && table.Columns.Contains("Overwrite")) row["Overwrite"] = true;
                }
        copyReceipt["before"]["conflicts"] = conflicts;
        if (conflicts.Count > 0 && !overwrite)
        {
            copyReceipt["phase"] = "refused"; copyReceipt["verification"] = "not-copied";
            copyReceipt["error"] = "STYLE_COPY_CONFLICT: modified layouts already exist in the target folder.";
            copyReceipt["refusal"] = Newtonsoft.Json.Linq.JObject.FromObject(new { refused = true, code = "STYLE_COPY_CONFLICT", operationId = ownedId(operationId).ToString("D"), phase = "refused", conflicts,
                sourceRedeployed = true, note = "Modified layouts already exist in the target folder; nothing was copied. " + redeployNote + " Repeat with overwrite: true and a new operationId to replace them." });
            return null;
        }
        this.CallService<Ice.Contracts.ReportSvcContract>(svc => svc.CopySsrsStyle(reportId, styleNum, collected));
        return "copied";
    }, redeployNote + " The copied layouts are on the report server only until published with rdl.publish.");
    return;
}
if (op == "structuredOutput.import")
{
    string operationId = required("operationId");
    var json = parseObject(System.Text.Encoding.UTF8.GetString(verifiedInput(required("inputId"))).TrimStart('\uFEFF'));
    foreach (string extra in new[] { "sourceDigest", "nativeSourceView" }) json.Remove(extra);
    var headers = (json["RptStructuredOutputDef"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>().ToList();
    if (headers.Count != 1) throw ferryError("INVALID_REQUEST", "A structured output input holds exactly one RptStructuredOutputDef row.");
    string id = headers[0].Value<string>("RptStructuredOutputDefID");
    bool present = true;
    // Any lookup failure counts as absent; the native Update below still enforces access and uniqueness.
    try { Ice.Tablesets.RptStructuredOutputDefTableset found = null; this.CallService<Ice.Contracts.StructuredOutputDefinitionSvcContract>(svc => found = svc.GetByID(id)); present = found != null && found.RptStructuredOutputDef.Count > 0; }
    catch (Exception) { present = false; }
    if (present && !exists(operationId, "receipt.json") && !exists(operationId, "intent.json")) throw ferryError("CONFLICT", "Structured output definition " + id + " already exists; this import only creates.");
    foreach (var table in json.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var row in ((Newtonsoft.Json.Linq.JArray)table.Value).OfType<Newtonsoft.Json.Linq.JObject>())
        {
            row["RowMod"] = "A";
            if (row["SysRevID"] != null && row["SysRevID"].Type == Newtonsoft.Json.Linq.JTokenType.String) row["SysRevID"] = Int64.Parse((string)row["SysRevID"], System.Globalization.CultureInfo.InvariantCulture);
        }
    var tableset = json.ToObject<Ice.Tablesets.RptStructuredOutputDefTableset>();
    var defs = tableset.RptStructuredOutputDef.ToList(); tableset.RptStructuredOutputDef.Clear(); foreach (var r in defs) tableset.RptStructuredOutputDef.Add(r);
    var files = tableset.RptStructuredOutputFile.ToList(); tableset.RptStructuredOutputFile.Clear(); foreach (var r in files) tableset.RptStructuredOutputFile.Add(r);
    var elements = tableset.RptStructuredOutputFileElement.ToList(); tableset.RptStructuredOutputFileElement.Clear(); foreach (var r in elements) tableset.RptStructuredOutputFileElement.Add(r);
    var namespaces = tableset.RptStructuredOutputFileXMLNS.ToList(); tableset.RptStructuredOutputFileXMLNS.Clear(); foreach (var r in namespaces) tableset.RptStructuredOutputFileXMLNS.Add(r);
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["structuredOutputDefId"] = id, ["inputSha256"] = digest(json) };
    runWrite(operationId, facts, null, pending => { this.CallService<Ice.Contracts.StructuredOutputDefinitionSvcContract>(svc => svc.Update(ref tableset)); return "created"; }, null);
    return;
}
if (op == "ei.import")
{
    string operationId = required("operationId");
    Version version;
    if (!Version.TryParse(required("formatVersion"), out version)) throw ferryError("INVALID_REQUEST", "formatVersion is the Epicor version that produced the export, for example 12.2.100.9.");
    System.Data.DataSet data = null; string inputSha = null;
    withVerifiedInput(required("inputId"), (source, digestText) => { data = dataSetFromStream(source); inputSha = digestText; });
    string name = data.Tables.Contains("EFTHead") && data.Tables["EFTHead"].Rows.Count == 1 && data.Tables["EFTHead"].Columns.Contains("Name") ? cellText(data.Tables["EFTHead"].Rows[0], "Name") : null;
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["formatVersion"] = version.ToString(), ["eiName"] = name, ["inputSha256"] = inputSha };
    // The listing under this name at admission; readback requires it to change.
    var eiBefore = new Newtonsoft.Json.Linq.JObject();
    if (!String.IsNullOrEmpty(name))
        try { var listedBefore = eiRows(name); eiBefore["eiRowsBefore"] = listedBefore.Count; eiBefore["eiDigestBefore"] = digest(listedBefore); }
        catch (Exception failure) { eiBefore["beforeReadError"] = failure.Message; }
    runWrite(operationId, facts, eiBefore, pending =>
    {
        System.Data.DataSet result = null; this.CallService<Ice.Contracts.RptDataDefSvcContract>(svc => result = svc.ImportElectronicInterface(version, data));
        return result == null ? "" : String.Join(", ", result.Tables.Cast<System.Data.DataTable>().Select(t => t.TableName + ": " + t.Rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " rows"));
    },
        "Electronic interfaces depend on the Epicor EI extension; deployment of EI extensions in Epicor cloud has not been tested.");
    return;
}
