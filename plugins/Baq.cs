// Baq: BAQ definitions, native .baq exports and captured query results. Composed by typed_contract.py.
// Every service runs as the authenticated caller. No elevated identity, SQL, Db access or reflection.
// Ferry never opens, decrypts or rebuilds a .baq archive; ExportBaq produces it and the bytes pass through.
oResult = ""; oBase64 = "";
Func<string, string, Exception> ferryError = (code, message) =>
{
    var failure = new Ice.BLException(message);
    failure.Data["Ferry.v1.Code"] = code;
    failure.Data["Ferry.v1.Retryable"] = false;
    failure.Data["Ferry.v1.Uncertain"] = false;
    return failure;
};
// Arguments keep their declared scalar types, including ISO-looking text.
Func<string, Newtonsoft.Json.Linq.JObject> parseObject = text => { using (var reader = new System.IO.StringReader(text)) using (var json = new Newtonsoft.Json.JsonTextReader(reader) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }) return Newtonsoft.Json.Linq.JObject.Load(json); };
var a = parseObject(iArguments ?? "{}");
var op = iOperation ?? "";
Func<byte[], string> sha = bytes =>
{
    using (var hash = System.Security.Cryptography.SHA256.Create())
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
};
Func<System.IO.Stream, string> shaStream = stream =>
{
    using (var hash = System.Security.Cryptography.SHA256.Create())
        return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
};
Func<Newtonsoft.Json.Linq.JToken, string> digest = value => sha(System.Text.Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None)));
Action<object> respond = value =>
{
    var publicValue = Newtonsoft.Json.Linq.JToken.FromObject(value);
    Action<Newtonsoft.Json.Linq.JToken, bool> inspectShape = null;
    inspectShape = (token, insideRecord) => {
        if (token is Newtonsoft.Json.Linq.JArray) { if (insideRecord) throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "A nested native record collection needs an explicit Baq projection."); foreach (var item in (Newtonsoft.Json.Linq.JArray)token) inspectShape(item, true); }
        else if (token is Newtonsoft.Json.Linq.JObject) foreach (var member in ((Newtonsoft.Json.Linq.JObject)token).Properties()) inspectShape(member.Value, insideRecord);
    };
    inspectShape(publicValue, false); oResult = publicValue.ToString(Newtonsoft.Json.Formatting.None);
};
__BAQ_CONTRACT__
if (op == "describe")
{
    respond(new { contractVersion = 1, name = "Baq", contentType = "epicor.baq",
        operations = new[] { __BAQ_OPERATIONS__ }, operationEffects = baqOperationEffects,
        locationFields = new[] {
            new { name = "queryId", type = "string", required = false },
            new { name = "representation", type = "string", required = false },
            new { name = "captureId", type = "string", required = false } },
        metadataFields = new[] { new { name = "nativeSourceView", type = "string", editable = false, filterable = false } },
        capabilities = new { publication = "unavailable", replacement = new string[0],
            readSnapshot = true, snapshotRequired = true, rangeRead = true, wholeObjectBuffering = true,
            qualification = "see schema.describe", nativeSourceView = "BAQDesignerSvc and DynamicQuerySvc",
            execution = "results.capture runs regular and updatable BAQs; an updatable BAQ's GetList BPM directives run as the caller",
            // A browse section is in schema.describe as JSON text; consumers that don't know version 2 ignore this.
            browse = 2 } });
    return;
}
if (op == "schema.describe") { respond(baqSchema); return; }
if (!baqOperationEffects.Any(row => row.Value<string>("operation") == op))
    throw ferryError("INVALID_REQUEST", "Unknown Baq operation.");
Func<string, string> required = name =>
{
    var value = a.Value<string>(name);
    if (String.IsNullOrEmpty(value)) throw ferryError("INVALID_REQUEST", "Required Baq value: " + name);
    return value;
};
// An Int32 from the request, as Table reads it. REST DataSets can carry whole numbers as Double cells.
// So any integral number is accepted. Text and fractions are refused, never rounded.
Func<string, int?> integralValue = name =>
{
    var token = a[name];
    if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null) return null;
    decimal number;
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Integer) number = (decimal)(long)token;
    else if (token.Type == Newtonsoft.Json.Linq.JTokenType.Float) { double d = (double)token; if (Double.IsNaN(d) || Double.IsInfinity(d) || Math.Abs(d) > 2147483648.0) throw ferryError("INVALID_REQUEST", name + " must be a whole number."); number = (decimal)d; }
    else throw ferryError("INVALID_REQUEST", name + " must be a whole number.");
    if (number != Math.Truncate(number) || number < Int32.MinValue || number > Int32.MaxValue) throw ferryError("INVALID_REQUEST", name + " must be a whole number.");
    return (int)number;
};
// Native where clauses are built only from equality and prefix facts; values are quoted with doubled single quotes.
Func<string, string> quoted = value => "'" + (value ?? "").Replace("'", "''") + "'";
Func<string, string> likePrefix = value => "'" + (value ?? "").Replace("'", "''").Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%'";

// ---- Owned state: one folder per caller-chosen UUID under the caller's own UserData sandbox. ----
Func<string, Guid> ownedId = value =>
{
    Guid id;
    if (!Guid.TryParse(value, out id) || id == Guid.Empty) throw ferryError("INVALID_REQUEST", "A nonempty UUID is required.");
    return id;
};
Func<string, string, Ice.Customization.Sandbox.FilePath> ownedPath = (id, leaf) =>
    new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryBaq", Session.CompanyID, ownedId(id).ToString("N"), leaf));
Func<string, string, bool> exists = (id, leaf) => Sandbox.IO.File.Exists(ownedPath(id, leaf));
// A sharing or lock violation on writer.lock, as the host's I/O journal lock detects it.
Func<Exception, bool> lockBusy = lockFailure =>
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
Action<string, bool, Action> withOwned = (id, create, action) =>
{
    var directory = ownedPath(id, "");
    if (create) Sandbox.IO.Directory.CreateDirectory(directory);
    if (!Sandbox.IO.Directory.Exists(directory)) throw ferryError("NOT_FOUND", "Owned Baq state does not exist.");
    System.IO.Stream writer;
    try { writer = Sandbox.IO.File.Open(ownedPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
    catch (Exception openFailure) when (lockBusy(openFailure))
    {
        // Another call holds this ID. Nothing ran, so the same request can be sent again.
        var busy = ferryError("CONFLICT", "Another call is using this Baq capture or snapshot ID; nothing was changed. Retry the same request.");
        busy.Data["Ferry.v1.Retryable"] = true; throw busy;
    }
    using (writer) action();
};
// A missing state file. An intent alone is an interrupted capture or snapshot; nothing at all is NOT_FOUND.
Func<string, string, Newtonsoft.Json.Linq.JObject> loadOwned = (id, leaf) =>
{
    if (!Sandbox.IO.File.Exists(ownedPath(id, leaf)))
        throw exists(id, "intent.json") ? ferryError("CAPTURE_INCOMPLETE", "This Baq capture or snapshot was interrupted and holds no content. Close it and use a new ID.")
            : ferryError("NOT_FOUND", "Owned Baq state does not exist.");
    var saved = parseObject(Sandbox.IO.File.ReadAllText(ownedPath(id, leaf)));
    string checksum = saved.Value<string>("stateHash"); saved.Remove("stateHash");
    if (checksum != digest(saved) || saved.Value<string>("id") != ownedId(id).ToString("N") ||
        saved.Value<string>("company") != Session.CompanyID || saved.Value<string>("user") != Session.UserID)
        throw ferryError("INTEGRITY", "Baq state is corrupt or belongs to another caller.");
    return saved;
};
Action<string, string, Newtonsoft.Json.Linq.JObject> saveOwned = (id, leaf, value) =>
{
    var saved = (Newtonsoft.Json.Linq.JObject)value.DeepClone();
    saved["id"] = ownedId(id).ToString("N"); saved["company"] = Session.CompanyID; saved["user"] = Session.UserID;
    saved["stateHash"] = digest(saved);
    Sandbox.IO.File.WriteAllText(ownedPath(id, leaf), saved.ToString(Newtonsoft.Json.Formatting.None));
};
// CreateNew is admission. Even an incomplete marker prevents automatic regeneration under the same ID.
Action<string, Newtonsoft.Json.Linq.JObject> createIntent = (id, facts) =>
{
    var intent = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts.DeepClone(), ["phase"] = "prepared",
        ["id"] = ownedId(id).ToString("N"), ["company"] = Session.CompanyID, ["user"] = Session.UserID };
    intent["stateHash"] = digest(intent);
    var intentBytes = System.Text.Encoding.UTF8.GetBytes(intent.ToString(Newtonsoft.Json.Formatting.None));
    using (var stream = Sandbox.IO.File.Open(ownedPath(id, "intent.json"), System.IO.FileMode.CreateNew,
        System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(intentBytes, 0, intentBytes.Length); stream.Flush(); }
};
Func<string, string, System.IO.Stream> createFile = (id, leaf) => Sandbox.IO.File.Open(ownedPath(id, leaf), System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None);
Action<string, string, byte[]> writeBytes = (id, leaf, content) =>
{
    using (var stream = createFile(id, leaf)) { stream.Write(content, 0, content.Length); stream.Flush(); }
};

// ---- Native reads ----
// Native Guid cells become canonical strings once, so digests and views share one representation.
Action<Newtonsoft.Json.Linq.JObject> nativeRows = tableset =>
{
    foreach (var nativeTable in tableset.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var nativeRow in ((Newtonsoft.Json.Linq.JArray)nativeTable.Value).OfType<Newtonsoft.Json.Linq.JObject>())
        {
            nativeRow.Remove("ColumnNames"); nativeRow.Remove("SpecifiedProperties"); if (nativeRow["UserDefinedColumns"] is Newtonsoft.Json.Linq.JObject userColumns && !userColumns.HasValues) nativeRow.Remove("UserDefinedColumns");
            foreach (var guidCell in nativeRow.Properties().Where(p => p.Value.Type == Newtonsoft.Json.Linq.JTokenType.Guid).ToArray())
                guidCell.Value = ((Guid)guidCell.Value).ToString("D");
        }
};
// Int64 revisions stay exact on the public wire.
Action<Newtonsoft.Json.Linq.JObject> lossless = value =>
{
    foreach (var losslessTable in value.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var losslessRow in ((Newtonsoft.Json.Linq.JArray)losslessTable.Value).OfType<Newtonsoft.Json.Linq.JObject>())
            if (losslessRow["SysRevID"] != null && losslessRow["SysRevID"].Type != Newtonsoft.Json.Linq.JTokenType.Null)
                losslessRow["SysRevID"] = losslessRow["SysRevID"].ToString();
};
// True when GetList shows this exact query to the caller.
Func<string, bool> queryListed = queryId =>
{
    bool queryFound = false;
    this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => { bool listMore; foreach (var listRow in svc.GetList("QueryID = " + quoted(queryId), 2, 1, out listMore).DynamicQueryDesignerList) if (listRow.QueryID == queryId) queryFound = true; });
    return queryFound;
};
// GetByID returns the designer tableset. A missing or unreadable query has no DynamicQueryDesigner row.
// The Epicor GetByID can also raise "Record not found." for an absent query.
// A failed read is NOT_FOUND only when GetList confirms the query is absent; any other failure is kept.
Func<string, Newtonsoft.Json.Linq.JObject> getDefinition = queryId =>
{
    Newtonsoft.Json.Linq.JObject definition = null;
    try { this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => definition = Newtonsoft.Json.Linq.JObject.FromObject(svc.GetByID(queryId))); }
    catch (Exception)
    {
        // The check runs after the failed service call has closed.
        if (!queryListed(queryId)) throw ferryError("NOT_FOUND", "The exact BAQ is absent or not readable by this caller.");
        throw;
    }
    nativeRows(definition); definition.Remove("ExtensionTables");
    var header = definition["DynamicQueryDesigner"] as Newtonsoft.Json.Linq.JArray;
    if (header == null || header.Count != 1 || header[0].Value<string>("QueryID") != queryId) throw ferryError("NOT_FOUND", "The exact BAQ is absent or not readable by this caller.");
    return definition;
};
// The digest identifies one definition. GetByID generates rows with SysRevID 0 (field attributes) on every read.
// So their SysRowID is not part of the definition. Every stored row keeps all of its cells.
Func<Newtonsoft.Json.Linq.JObject, string> definitionDigest = definition =>
{
    var basis = (Newtonsoft.Json.Linq.JObject)definition.DeepClone();
    foreach (var table in basis.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var row in ((Newtonsoft.Json.Linq.JArray)table.Value).OfType<Newtonsoft.Json.Linq.JObject>())
            if (row["SysRevID"] != null && row["SysRevID"].Type == Newtonsoft.Json.Linq.JTokenType.Integer && row.Value<long>("SysRevID") == 0) row.Remove("SysRowID");
    return digest(basis);
};
// ExportBaq writes its own log. Options stay empty: their keys are not documented.
Func<string, Tuple<byte[], string[]>> exportBaq = queryId =>
{
    byte[] archive = null; System.Collections.Generic.List<string> log = null;
    this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => { var options = new System.Collections.Generic.Dictionary<string, string>(); archive = svc.ExportBaq(queryId, ref options, out log); });
    if (archive == null || archive.Length == 0) throw ferryError("EXPORT_FAILED", "ExportBaq returned no archive for " + queryId + ". " + String.Join(" ", log ?? new System.Collections.Generic.List<string>()));
    return Tuple.Create(archive, (log ?? new System.Collections.Generic.List<string>()).ToArray());
};
// Review JSON is derived content. Integers beyond 2^53 and SysRevID become decimal strings in a copy only.
Func<Newtonsoft.Json.Linq.JToken, string, byte[]> reviewJson = (content, representation) =>
{
    var copy = content.DeepClone();
    Action<Newtonsoft.Json.Linq.JToken> convert = null;
    convert = token => {
        if (token is Newtonsoft.Json.Linq.JObject) foreach (var member in ((Newtonsoft.Json.Linq.JObject)token).Properties().ToArray()) {
            if (member.Name == "SysRevID" && member.Value.Type != Newtonsoft.Json.Linq.JTokenType.Null) member.Value = member.Value.ToString();
            else if (member.Value.Type == Newtonsoft.Json.Linq.JTokenType.Integer) {
                decimal number;
                if (!Decimal.TryParse(member.Value.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out number) || number > 9007199254740991m || number < -9007199254740991m) member.Value = member.Value.ToString();
            } else convert(member.Value);
        }
        else if (token is Newtonsoft.Json.Linq.JArray) foreach (var item in (Newtonsoft.Json.Linq.JArray)token) convert(item);
    };
    convert(copy);
    return System.Text.Encoding.UTF8.GetBytes(new Newtonsoft.Json.Linq.JObject {
        ["schema"] = "baq-review/1", ["representation"] = representation, ["nativeSourceView"] = "BAQDesignerSvc.GetByID",
        ["integerEncoding"] = "SysRevID-and-unsafe-integers-as-decimal-strings", ["content"] = copy
    }.ToString(Newtonsoft.Json.Formatting.Indented));
};

if (op == "queries.list")
{
    int pageSize = integralValue("pageSize") ?? throw ferryError("INVALID_REQUEST", "An explicit pageSize is required; 0 requests the native complete list.");
    if (pageSize < 0) throw ferryError("INVALID_REQUEST", "pageSize cannot be negative.");
    var clauses = new System.Collections.Generic.List<string>();
    if (a.Value<string>("prefix") != null) clauses.Add("QueryID LIKE " + likePrefix(a.Value<string>("prefix")));
    if (a.Value<string>("authorId") != null) clauses.Add("AuthorID = " + quoted(a.Value<string>("authorId")));
    foreach (string flag in new[] { "IsShared", "SystemFlag", "Updatable", "ExtQuery" })
    {
        string argument = Char.ToLowerInvariant(flag[0]) + flag.Substring(1);
        if (a[argument] != null && a[argument].Type != Newtonsoft.Json.Linq.JTokenType.Null)
        {
            if (a[argument].Type != Newtonsoft.Json.Linq.JTokenType.Boolean) throw ferryError("INVALID_REQUEST", argument + " must be true or false.");
            clauses.Add(flag + " = " + (a.Value<bool>(argument) ? "1" : "0"));
        }
    }
    string where = String.Join(" AND ", clauses);
    string selectionDigest = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = pageSize }).Substring(0, 16);
    // GetList absolutePage is 1-based; Epicor serves page 0 as the same rows as page 1 (12.2). The cursor
    // "p:<n>:<digest>" holds the next native page n >= 2 for the same selection.
    int page = 1; string cursorText = a.Value<string>("cursor");
    if (!String.IsNullOrEmpty(cursorText))
    {
        var cursorParts = cursorText.Split(':');
        if (cursorParts.Length != 3 || cursorParts[0] != "p" || cursorParts[2] != selectionDigest || !Int32.TryParse(cursorParts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out page) || page < 2)
            throw ferryError("INVALID_REQUEST", "The cursor belongs to another selection; start a new listing.");
    }
    Newtonsoft.Json.Linq.JObject listed = null; bool morePages = false;
    this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => listed = Newtonsoft.Json.Linq.JObject.FromObject(svc.GetList(where, pageSize, page, out morePages)));
    nativeRows(listed);
    if (morePages && pageSize > 0 && page == Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "Native GetList continuation exceeds its Int32 page representation.");
    respond(new { items = listed["DynamicQueryDesignerList"] ?? new Newtonsoft.Json.Linq.JArray(), morePages, selectionDigest,
        nextCursor = morePages && pageSize > 0 ? "p:" + (page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + selectionDigest : null,
        consistency = "native page; queries can move between pages when they change" });
    return;
}
if (op == "query.get")
{
    var definition = getDefinition(required("queryId"));
    string sourceDigest = definitionDigest(definition); lossless(definition);
    definition["sourceDigest"] = sourceDigest; definition["nativeSourceView"] = "BAQDesignerSvc.GetByID";
    respond(definition); return;
}

// ---- Captures ----
Func<Newtonsoft.Json.Linq.JObject, object> captureReceipt = captured => new
{
    captureId = ownedId(captured.Value<string>("id")).ToString("D"), facts = captured["facts"], representation = captured.Value<string>("representation"),
    byteLength = captured.Value<long?>("byteLength"), sha256 = captured.Value<string>("sha256"), consistency = captured.Value<string>("consistency"),
    sourceDigest = captured.Value<string>("sourceDigest"), rowCount = captured.Value<long?>("rowCount"), reportedTotalRows = captured.Value<long?>("reportedTotalRows"),
    executions = captured.Value<int?>("executions"), totalsChanged = captured.Value<bool?>("totalsChanged"), updatable = captured.Value<bool?>("updatable"),
    truncated = captured.Value<bool?>("truncated"), stopReason = captured.Value<string>("stopReason"),
    columns = captured["columns"] ?? new Newtonsoft.Json.Linq.JArray(), outcomes = captured["outcomes"] ?? new Newtonsoft.Json.Linq.JArray(), closed = captured.Value<bool?>("closed") == true
};
// A repeated call with the same captureId and facts returns the retained receipt; it never re-runs the work.
Func<string, Newtonsoft.Json.Linq.JObject, bool> retainedCapture = (captureId, facts) =>
{
    if (exists(captureId, "capture.json"))
    {
        var prior = loadOwned(captureId, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(prior["facts"], facts)) throw ferryError("CONFLICT", "Capture identity has different facts.");
        if (prior.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "This capture identity is closed.");
        prior["id"] = captureId; respond(captureReceipt(prior)); return true;
    }
    if (exists(captureId, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted capture cannot regenerate under its original ID. Close it and use a new captureId.");
    return false;
};
// A file name inside the bulk ZIP: the query ID with characters outside [A-Za-z0-9._-] replaced. A numeric
// suffix is added when two IDs map to the same name. The manifest keeps the exact ID for every entry.
Func<string, System.Collections.Generic.HashSet<string>, string> entryName = (queryId, used) =>
{
    string stem = System.Text.RegularExpressions.Regex.Replace(queryId, "[^A-Za-z0-9._-]", "_");
    string candidate = stem + ".baq"; int suffix = 2;
    while (!used.Add(candidate.ToLowerInvariant())) candidate = stem + "~" + (suffix++).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".baq";
    return candidate;
};
if (op == "export.capture")
{
    string captureId = required("captureId");
    var selected = a["queryIds"] as Newtonsoft.Json.Linq.JArray;
    if (selected == null || selected.Count == 0) throw ferryError("INVALID_REQUEST", "Select at least one queryId.");
    var queryIds = new System.Collections.Generic.List<string>(); var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    foreach (var item in selected)
    {
        string id = item.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)item : item is Newtonsoft.Json.Linq.JObject ? ((Newtonsoft.Json.Linq.JObject)item).Value<string>("value") : null;
        if (String.IsNullOrEmpty(id) || !seen.Add(id)) throw ferryError("INVALID_REQUEST", "Select exact, unique, nonempty queryIds.");
        queryIds.Add(id);
    }
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["queryIds"] = new Newtonsoft.Json.Linq.JArray(queryIds) };
    withOwned(captureId, true, () =>
    {
        if (retainedCapture(captureId, facts)) return;
        createIntent(captureId, facts);
        var captured = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts };
        if (queryIds.Count == 1)
        {
            var exported = exportBaq(queryIds[0]);
            writeBytes(captureId, "payload.bin", exported.Item1);
            captured["representation"] = "export.baq"; captured["byteLength"] = exported.Item1.LongLength; captured["sha256"] = sha(exported.Item1);
            captured["outcomes"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["queryId"] = queryIds[0], ["status"] = "exported",
                ["byteLength"] = exported.Item1.LongLength, ["sha256"] = sha(exported.Item1), ["nativeLog"] = String.Join("\n", exported.Item2) });
            captured["consistency"] = "one-native-export";
        }
        else
        {
            // One ZIP: each export as <name>.baq plus manifest.json. A failed query is recorded and the rest continue.
            var outcomes = new Newtonsoft.Json.Linq.JArray(); var names = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal); int exportedCount = 0;
            using (var stream = createFile(captureId, "payload.bin"))
            {
                using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    foreach (string queryId in queryIds)
                    {
                        var outcome = new Newtonsoft.Json.Linq.JObject { ["queryId"] = queryId };
                        try
                        {
                            var exported = exportBaq(queryId);
                            string name = entryName(queryId, names);
                            var entry = archive.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
                            using (var entryStream = entry.Open()) entryStream.Write(exported.Item1, 0, exported.Item1.Length);
                            outcome["status"] = "exported"; outcome["entry"] = name; outcome["byteLength"] = exported.Item1.LongLength;
                            outcome["sha256"] = sha(exported.Item1); outcome["nativeLog"] = String.Join("\n", exported.Item2); exportedCount++;
                        }
                        catch (Exception failure)
                        {
                            string code = failure.Data["Ferry.v1.Code"] as string;
                            outcome["status"] = "failed"; outcome["errorCode"] = code ?? "EXPORT_FAILED"; outcome["message"] = failure.Message;
                        }
                        outcomes.Add(outcome);
                    }
                    var manifest = new Newtonsoft.Json.Linq.JObject { ["schema"] = "baq-export-manifest/1", ["company"] = Session.CompanyID,
                        ["exportedBy"] = Session.UserID, ["exportedAt"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture), ["queries"] = outcomes.DeepClone() };
                    var manifestEntry = archive.CreateEntry("manifest.json", System.IO.Compression.CompressionLevel.Optimal);
                    var manifestBytes = System.Text.Encoding.UTF8.GetBytes(manifest.ToString(Newtonsoft.Json.Formatting.Indented));
                    using (var entryStream = manifestEntry.Open()) entryStream.Write(manifestBytes, 0, manifestBytes.Length);
                }
                stream.Flush();
            }
            if (exportedCount == 0) throw ferryError("EXPORT_FAILED", "No selected BAQ could be exported: " + String.Join("; ", outcomes.Select(o => o.Value<string>("queryId") + ": " + o.Value<string>("message"))));
            using (var written = Sandbox.IO.File.OpenRead(ownedPath(captureId, "payload.bin"))) { captured["byteLength"] = written.Length; captured["sha256"] = shaStream(written); }
            captured["representation"] = "export.zip"; captured["outcomes"] = outcomes;
            captured["consistency"] = "one-native-export-per-query; queries can change between exports";
        }
        saveOwned(captureId, "capture.json", captured);
        captured["id"] = captureId; respond(captureReceipt(captured));
    });
    return;
}
// One result cell as CSV text: invariant culture, ISO dates, Base64 bytes, empty for null; quoted when needed.
Func<object, string> csvCell = value =>
{
    string text;
    if (value == null || value is DBNull) return "";
    if (value is DateTime) text = ((DateTime)value).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFK", System.Globalization.CultureInfo.InvariantCulture);
    else if (value is DateTimeOffset) text = ((DateTimeOffset)value).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", System.Globalization.CultureInfo.InvariantCulture);
    else if (value is bool) text = (bool)value ? "true" : "false";
    else if (value is byte[]) text = Convert.ToBase64String((byte[])value);
    else if (value is IFormattable) text = ((IFormattable)value).ToString(null, System.Globalization.CultureInfo.InvariantCulture);
    else text = value.ToString();
    if (text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 || (text.Length > 0 && (Char.IsWhiteSpace(text[0]) || Char.IsWhiteSpace(text[text.Length - 1])))) text = "\"" + text.Replace("\"", "\"\"") + "\"";
    return text;
};
if (op == "results.capture")
{
    string captureId = required("captureId"), queryId = required("queryId"), format = required("format");
    if (format != "csv" && format != "jsonl") throw ferryError("INVALID_REQUEST", "format must be csv or jsonl.");
    int pageSize = integralValue("pageSize") ?? throw ferryError("INVALID_REQUEST", "An explicit pageSize is required; 0 runs the query once without native paging.");
    if (pageSize < 0) throw ferryError("INVALID_REQUEST", "pageSize cannot be negative.");
    // Optional limits the caller chooses; there is no default, so an omitted limit captures the whole result.
    // A limit stops reading once reached and the receipt says the result was cut short (truncated, stopReason).
    int? maxRows = integralValue("maxRows"), maxPages = integralValue("maxPages");
    if (maxRows < 1 || maxPages < 1) throw ferryError("INVALID_REQUEST", "maxRows and maxPages are 1 or more; omit them to capture the whole result.");
    // Parameters arrive as exact {parameterId, value} records; values stay text, as the Epicor execution parameters are.
    var supplied = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken>(StringComparer.Ordinal);
    foreach (var parameter in (a["parameters"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()))
    {
        var record = parameter as Newtonsoft.Json.Linq.JObject; string parameterId = record?.Value<string>("parameterId");
        if (String.IsNullOrEmpty(parameterId) || record.Properties().Any(p => p.Name != "parameterId" && p.Name != "value") || supplied.ContainsKey(parameterId))
            throw ferryError("INVALID_REQUEST", "Parameters are unique {parameterId, value} records.");
        supplied[parameterId] = record["value"] ?? Newtonsoft.Json.Linq.JValue.CreateNull();
    }
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["queryId"] = queryId, ["format"] = format, ["pageSize"] = pageSize,
        ["parameters"] = new Newtonsoft.Json.Linq.JArray(supplied.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new Newtonsoft.Json.Linq.JObject { ["parameterId"] = p.Key, ["value"] = p.Value.DeepClone() })) };
    // Limits are facts only when supplied, so a request without them keeps its earlier identity.
    if (maxRows != null) facts["maxRows"] = maxRows.Value;
    if (maxPages != null) facts["maxPages"] = maxPages.Value;
    withOwned(captureId, true, () =>
    {
        if (retainedCapture(captureId, facts)) return;
        // Updatable BAQs run like any other, and Ferry
        // does not restrict them. Executing one runs its GetList BPM
        // directives as the caller, so the receipt says the query was updatable.
        var definition = getDefinition(queryId);
        var header = (Newtonsoft.Json.Linq.JObject)definition["DynamicQueryDesigner"][0];
        bool updatableQuery = header.Value<bool?>("Updatable") == true;
        Ice.Tablesets.QueryExecutionTableset execution = null;
        this.CallService<Ice.Contracts.DynamicQuerySvcContract>(svc => execution = svc.GetQueryExecutionParametersByID(queryId));
        var known = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach (var parameterRow in execution.ExecutionParameter)
        {
            known.Add(parameterRow.ParameterID);
            Newtonsoft.Json.Linq.JToken value;
            if (!supplied.TryGetValue(parameterRow.ParameterID, out value)) continue;
            parameterRow.IsEmpty = value.Type == Newtonsoft.Json.Linq.JTokenType.Null;
            parameterRow.ParameterValue = value.Type == Newtonsoft.Json.Linq.JTokenType.Null ? "" : value.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)value
                : value.Type == Newtonsoft.Json.Linq.JTokenType.Boolean ? ((bool)value ? "true" : "false") : Convert.ToString(((Newtonsoft.Json.Linq.JValue)value).Value, System.Globalization.CultureInfo.InvariantCulture);
            parameterRow.RowMod = "U";
        }
        foreach (string unknownParameter in supplied.Keys) if (!known.Contains(unknownParameter)) throw ferryError("INVALID_REQUEST", "The query has no parameter " + unknownParameter + ".");
        // Admission: from here an interruption leaves an incomplete capture that is never re-run under this ID.
        createIntent(captureId, facts);
        Action<string, string> setting = (name, value) =>
        {
            var existing = execution.ExecutionSetting.FirstOrDefault(row => row.Name == name);
            if (existing != null) { existing.Value = value; return; }
            execution.ExecutionSetting.Add(new Ice.Tablesets.ExecutionSettingRow { Name = name, Value = value, RowMod = "A" });
        };
        var columns = new Newtonsoft.Json.Linq.JArray(); string[] columnNames = null;
        long rowCount = 0; int executions = 0; var totals = new System.Collections.Generic.HashSet<long>(); bool pagingIgnored = false; string previousPage = null;
        string stopReason = "complete";
        using (var stream = createFile(captureId, "payload.bin"))
        using (var output = new System.IO.StreamWriter(stream, new System.Text.UTF8Encoding(false)))
        {
            output.NewLine = "\n";
            for (int page = 1; ; page++)
            {
                // capture.cancel leaves a marker. A running ExecuteByID cannot be interrupted, so the capture
                // stops before its next native execution and keeps the rows it already wrote.
                if (exists(captureId, "cancel.request")) { stopReason = "cancelled"; break; }
                if (pageSize > 0) { setting("PageSize", pageSize.ToString(System.Globalization.CultureInfo.InvariantCulture)); setting("PageNum", page.ToString(System.Globalization.CultureInfo.InvariantCulture)); setting("NeedTotal", "true"); }
                System.Data.DataSet result = null;
                this.CallService<Ice.Contracts.DynamicQuerySvcContract>(svc => result = svc.ExecuteByID(queryId, execution));
                executions++;
                if (result == null || !result.Tables.Contains("Results")) throw ferryError("INTEGRITY", "ExecuteByID returned no Results table.");
                if (result.Tables.Contains("Errors") && result.Tables["Errors"].Rows.Count > 0)
                {
                    var messages = result.Tables["Errors"].Rows.Cast<System.Data.DataRow>().Select(row => String.Join(" ", row.ItemArray.Where(cell => cell != null && !(cell is DBNull)).Select(cell => Convert.ToString(cell, System.Globalization.CultureInfo.InvariantCulture))));
                    throw ferryError("QUERY_FAILED", "The query reported errors; the capture is incomplete: " + String.Join("; ", messages));
                }
                if (result.Tables.Contains("ExecutionInfo"))
                    foreach (System.Data.DataRow info in result.Tables["ExecutionInfo"].Rows)
                    {
                        long total;
                        if (Convert.ToString(info["Name"]) == "TotalRows" && Int64.TryParse(Convert.ToString(info["Value"], System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out total)) totals.Add(total);
                    }
                var table = result.Tables["Results"];
                var pageNames = table.Columns.Cast<System.Data.DataColumn>().Select(column => column.ColumnName).ToArray();
                if (columnNames == null)
                {
                    columnNames = pageNames;
                    foreach (System.Data.DataColumn column in table.Columns) columns.Add(new Newtonsoft.Json.Linq.JObject { ["name"] = column.ColumnName, ["type"] = column.DataType.FullName });
                    if (format == "csv") output.WriteLine(String.Join(",", columnNames.Select(name => csvCell(name))));
                }
                else if (!pageNames.SequenceEqual(columnNames, StringComparer.Ordinal)) throw ferryError("INTEGRITY", "Result columns changed between pages.");
                string pageDigest; bool rowsLeft = false;
                using (var pageHash = System.Security.Cryptography.SHA256.Create())
                {
                    foreach (System.Data.DataRow row in table.Rows)
                    {
                        if (maxRows != null && rowCount >= maxRows.Value) { rowsLeft = true; break; }
                        string line;
                        if (format == "csv") line = String.Join(",", columnNames.Select(name => csvCell(row[name])));
                        else
                        {
                            var record = new Newtonsoft.Json.Linq.JObject();
                            foreach (string name in columnNames) record[name] = row.IsNull(name) ? Newtonsoft.Json.Linq.JValue.CreateNull() : Newtonsoft.Json.Linq.JToken.FromObject(row[name]);
                            line = record.ToString(Newtonsoft.Json.Formatting.None);
                        }
                        output.WriteLine(line);
                        var lineBytes = System.Text.Encoding.UTF8.GetBytes(line + "\n"); pageHash.TransformBlock(lineBytes, 0, lineBytes.Length, null, 0);
                        rowCount++;
                    }
                    pageHash.TransformFinalBlock(new byte[0], 0, 0); pageDigest = BitConverter.ToString(pageHash.Hash);
                }
                // A page larger than pageSize means Epicor ignored paging and returned the whole result once.
                if (pageSize > 0 && table.Rows.Count > pageSize) pagingIgnored = true;
                // maxRows reached inside this page: rows remain that were not written.
                if (rowsLeft) { stopReason = "maxRows"; break; }
                // A full page equal to the one before means the server ignored PageNum; continuing would never end.
                // A result whose consecutive pages hold identical rows is refused too; pageSize 0 runs it once.
                if (pageSize > 0 && table.Rows.Count == pageSize && pageDigest == previousPage)
                    throw ferryError("INTEGRITY", "Native page " + page.ToString(System.Globalization.CultureInfo.InvariantCulture) + " repeated the page before it, so paging cannot advance; the capture is incomplete. Use pageSize 0 to run the query once.");
                previousPage = pageDigest;
                if (pageSize == 0 || pagingIgnored) break;
                if (table.Rows.Count < pageSize) break;
                if (totals.Count > 0 && rowCount >= totals.Max()) break;
                // The result is not known to be complete, so reaching a limit here cuts it short.
                if (maxRows != null && rowCount >= maxRows.Value) { stopReason = "maxRows"; break; }
                if (maxPages != null && executions >= maxPages.Value) { stopReason = "maxPages"; break; }
                if (page == Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "Native paging exceeds its Int32 page representation.");
            }
            output.Flush();
        }
        var captured = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["representation"] = "results." + format, ["columns"] = columns,
            ["rowCount"] = rowCount, ["executions"] = executions, ["sourceDigest"] = definitionDigest(definition), ["updatable"] = updatableQuery,
            ["truncated"] = stopReason != "complete", ["stopReason"] = stopReason };
        if (totals.Count > 0) { captured["reportedTotalRows"] = totals.Max(); captured["totalsChanged"] = totals.Count > 1; }
        captured["consistency"] = pageSize == 0 || pagingIgnored ? "one-execution" : executions == 1 ? "one-page" : "paged-executions; rows can move between pages when data changes";
        using (var written = Sandbox.IO.File.OpenRead(ownedPath(captureId, "payload.bin"))) { captured["byteLength"] = written.Length; captured["sha256"] = shaStream(written); }
        saveOwned(captureId, "capture.json", captured);
        captured["id"] = captureId; respond(captureReceipt(captured));
    });
    return;
}
if (op == "capture.status")
{
    string statusId = required("captureId");
    withOwned(statusId, false, () =>
    {
        if (!exists(statusId, "capture.json")) { var intent = loadOwned(statusId, "intent.json"); respond(new { captureId = ownedId(statusId).ToString("D"), phase = "incomplete", facts = intent["facts"] }); return; }
        var state = loadOwned(statusId, "capture.json"); state["id"] = statusId; respond(captureReceipt(state));
    });
    return;
}
// Asks a running results capture to stop. It does not take writer.lock, which the running capture holds.
// Only an admitted capture (intent.json) can be canceled, so ownership is checked before the marker is written.
// The capture stops before its next native execution; one already running in Epicor finishes first.
if (op == "capture.cancel")
{
    string cancelId = required("captureId");
    Func<string, object> cancelReply = phase => new { captureId = ownedId(cancelId).ToString("D"), cancelRequested = phase == "running", phase };
    if (!exists(cancelId, "intent.json")) { respond(cancelReply("not-admitted")); return; }
    var cancelIntent = loadOwned(cancelId, "intent.json");
    if (exists(cancelId, "capture.json")) { var finished = loadOwned(cancelId, "capture.json"); respond(cancelReply(finished.Value<bool?>("closed") == true ? "closed" : "complete")); return; }
    if (cancelIntent["facts"]?.Value<string>("operation") != "results.capture") throw ferryError("INVALID_REQUEST", "Only a results capture can be canceled.");
    // A free writer.lock means no call is running this capture: it was interrupted and only needs capture.close.
    bool cancelRunning = false;
    try { using (Sandbox.IO.File.Open(ownedPath(cancelId, "writer.lock"), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None)) { } }
    catch (Exception probeFailure) when (lockBusy(probeFailure)) { cancelRunning = true; }
    if (!cancelRunning && !exists(cancelId, "capture.json")) { respond(cancelReply("incomplete")); return; }
    // The capture may have finished between the check above and the lock probe.
    if (!cancelRunning) { respond(cancelReply("complete")); return; }
    if (!exists(cancelId, "cancel.request")) saveOwned(cancelId, "cancel.request", new Newtonsoft.Json.Linq.JObject { ["requested"] = true });
    respond(cancelReply("running"));
    return;
}
if (op == "capture.close")
{
    string closeId = required("captureId");
    if (!Sandbox.IO.Directory.Exists(ownedPath(closeId, ""))) { respond(new { captureId = ownedId(closeId).ToString("D"), closed = true }); return; }
    withOwned(closeId, false, () =>
    {
        // A refused request takes the lock but admits nothing; there is no capture to close.
        if (!exists(closeId, "capture.json") && !exists(closeId, "intent.json")) { respond(new { captureId = ownedId(closeId).ToString("D"), closed = true }); return; }
        var state = exists(closeId, "capture.json") ? loadOwned(closeId, "capture.json") : loadOwned(closeId, "intent.json");
        // A snapshot ID shares this folder layout, so its view.bin is released here too.
        if (exists(closeId, "payload.bin")) Sandbox.IO.File.Delete(ownedPath(closeId, "payload.bin"));
        if (exists(closeId, "view.bin")) Sandbox.IO.File.Delete(ownedPath(closeId, "view.bin"));
        if (exists(closeId, "cancel.request")) Sandbox.IO.File.Delete(ownedPath(closeId, "cancel.request"));
        state["closed"] = true; saveOwned(closeId, "capture.json", state);
        respond(new { captureId = ownedId(closeId).ToString("D"), closed = true });
    });
    return;
}

// ---- File views: a live query (definition.json, query.baq) or a retained capture's file. ----
if (new[] { "list", "stat", "read.begin", "read.status", "read", "read.close", "read.acquire" }.Contains(op))
{
    var viewLocation = a["location"] as Newtonsoft.Json.Linq.JObject;
    if (viewLocation == null || viewLocation.Properties().Any(p => !new[] { "queryId", "representation", "captureId" }.Contains(p.Name)))
        throw ferryError("INVALID_REQUEST", "Use the complete structured Baq location.");
    string viewQuery = viewLocation.Value<string>("queryId"), viewCapture = viewLocation.Value<string>("captureId"), viewRepresentation = viewLocation.Value<string>("representation");
    if (String.IsNullOrEmpty(viewQuery) == String.IsNullOrEmpty(viewCapture)) throw ferryError("INVALID_REQUEST", "A Baq location names exactly one of queryId or captureId.");
    Func<string, Newtonsoft.Json.Linq.JToken> factOf = text => text == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : new Newtonsoft.Json.Linq.JValue(text);
    var viewFacts = new Newtonsoft.Json.Linq.JObject { ["queryId"] = factOf(viewQuery), ["representation"] = factOf(viewRepresentation), ["captureId"] = factOf(viewCapture) };
    if (op == "read.close")
    {
        string closeSnapshot = required("snapshotId");
        if (!Sandbox.IO.Directory.Exists(ownedPath(closeSnapshot, ""))) { respond(new { closed = true }); return; }
        withOwned(closeSnapshot, false, () => {
            // An interrupted snapshot holds only its intent. It closes the same way, so a partial view.bin is released.
            var closing = exists(closeSnapshot, "capture.json") ? loadOwned(closeSnapshot, "capture.json") : loadOwned(closeSnapshot, "intent.json");
            // A capture location may omit its representation; the snapshot recorded the capture's own one.
            // A live location without one means definition.json, as read.begin defaulted it.
            var expected = (Newtonsoft.Json.Linq.JObject)viewFacts.DeepClone();
            if (viewCapture != null && viewRepresentation == null) expected["representation"] = closing["facts"]["representation"];
            if (viewQuery != null && viewRepresentation == null) expected["representation"] = "definition.json";
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(closing["facts"], expected)) throw ferryError("CONFLICT", "Snapshot location changed.");
            if (exists(closeSnapshot, "view.bin")) Sandbox.IO.File.Delete(ownedPath(closeSnapshot, "view.bin"));
            closing["closed"] = true; saveOwned(closeSnapshot, "capture.json", closing); respond(new { closed = true });
        });
        return;
    }
    Newtonsoft.Json.Linq.JObject retained = null;
    if (viewCapture != null)
    {
        withOwned(viewCapture, false, () => retained = loadOwned(viewCapture, "capture.json"));
        if (retained.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "The source capture was closed.");
        if (viewRepresentation != null && viewRepresentation != retained.Value<string>("representation")) throw ferryError("REPRESENTATION_UNAVAILABLE", "This capture holds " + retained.Value<string>("representation") + ".");
        viewRepresentation = retained.Value<string>("representation");
    }
    else
    {
        viewRepresentation = viewRepresentation ?? "definition.json";
        if (viewRepresentation != "definition.json" && viewRepresentation != "query.baq") throw ferryError("REPRESENTATION_UNAVAILABLE", "A live query offers definition.json or query.baq.");
    }
    // Native read access is rechecked for live views; a retained capture is served from its verified bytes.
    Newtonsoft.Json.Linq.JObject liveDefinition = viewQuery != null ? getDefinition(viewQuery) : null;
    string viewRevision = retained != null ? retained.Value<string>("sha256") : definitionDigest(liveDefinition);
    Func<byte[]> selectedBytes = () =>
    {
        if (retained != null)
        {
            var bytes = Sandbox.IO.File.ReadAllBytes(ownedPath(viewCapture, "payload.bin"));
            if (bytes.LongLength != retained.Value<long>("byteLength") || sha(bytes) != retained.Value<string>("sha256")) throw ferryError("INTEGRITY", "Captured bytes changed.");
            return bytes;
        }
        if (viewRepresentation == "definition.json") return reviewJson(liveDefinition, viewRepresentation);
        return exportBaq(viewQuery).Item1;
    };
    Func<string, object> fileInfo = view => new {
        location = new { queryId = viewQuery, representation = view, captureId = viewCapture },
        kind = "file", fileName = viewQuery != null ? viewQuery + (view == "query.baq" ? ".baq" : ".definition.json") : view,
        contentType = view.EndsWith(".json") ? "application/json" : view.EndsWith(".csv") ? "text/csv; charset=utf-8" : view.EndsWith(".jsonl") ? "application/x-ndjson" : view.EndsWith(".zip") ? "application/zip" : (string)null,
        byteLength = retained != null ? retained.Value<long?>("byteLength") : (long?)null, revision = viewRevision,
        provider = new { nativeSourceView = view == "definition.json" ? "BAQDesignerSvc.GetByID" : view.EndsWith(".baq") || view.EndsWith(".zip") ? "BAQDesignerSvc.ExportBaq" : "DynamicQuerySvc.ExecuteByID",
            reviewSchema = view == "definition.json" ? "baq-review/1" : null } };
    if (op == "list")
    {
        var files = new System.Collections.Generic.List<object>();
        if (retained != null) files.Add(fileInfo(viewRepresentation));
        else { files.Add(fileInfo("definition.json")); files.Add(fileInfo("query.baq")); }
        respond(new { files, nextCursor = (string)null }); return;
    }
    if (op == "stat") { respond(new { exists = true, file = fileInfo(viewRepresentation) }); return; }
    string snapshot = required("snapshotId");
    if (viewCapture != null && ownedId(snapshot) == ownedId(viewCapture)) throw ferryError("CONFLICT", "Snapshot and source capture need distinct identities.");
    viewFacts["representation"] = viewRepresentation;
    withOwned(snapshot, op == "read.begin", () =>
    {
        if (op == "read.begin" && !exists(snapshot, "capture.json"))
        {
            if (exists(snapshot, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted snapshot cannot be recreated under the same ID.");
            createIntent(snapshot, viewFacts);
            var snapshotBytes = selectedBytes();
            writeBytes(snapshot, "view.bin", snapshotBytes);
            saveOwned(snapshot, "capture.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = viewFacts, ["byteLength"] = snapshotBytes.LongLength,
                ["sha256"] = sha(snapshotBytes), ["revision"] = viewRevision, ["consistency"] = retained != null ? "retained-capture" : viewRepresentation == "query.baq" ? "one-native-export" : "one-native-definition-read" });
        }
        var saved = loadOwned(snapshot, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(saved["facts"], viewFacts)) throw ferryError("CONFLICT", "The snapshot belongs to another location.");
        if (op == "read.begin" || op == "read.status")
        {
            if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot identity is closed; it cannot be regenerated.");
            using (var retainedView = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
                if (retainedView.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot length changed.");
            respond(new { snapshotId = snapshot, location = viewLocation, byteLength = saved.Value<long>("byteLength"),
                contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), consistency = saved.Value<string>("consistency") }); return;
        }
        if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot content has been released.");
        if (op == "read.acquire")
        {
            nativeCapabilities = snapshotCopy(() => Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")), saved.Value<long>("byteLength"), saved.Value<string>("sha256")); return;
        }
        long offset = a.Value<long?>("offset") ?? -1; int length = integralValue("length") ?? -1;
        if (offset < 0 || length < 1) throw ferryError("INVALID_REQUEST", "Read needs a nonnegative offset and positive length.");
        byte[] part;
        using (var stream = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
        {
            if (stream.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot content length changed.");
            int count = (int)Math.Min((long)length, stream.Length - Math.Min(offset, stream.Length)); part = new byte[count]; stream.Position = Math.Min(offset, stream.Length);
            for (int received = 0; received < count;)
            { int n = stream.Read(part, received, count - received); if (n == 0) throw ferryError("INTEGRITY", "Short snapshot read."); received += n; }
        }
        oBase64 = Convert.ToBase64String(part); respond(new { offset, bytesRead = part.Length, byteLength = saved.Value<long>("byteLength"), sha256 = sha(part),
            contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), location = viewLocation });
    });
    return;
}
throw ferryError("UNQUALIFIED_OPERATION", "This Baq operation is declared but not implemented.");
