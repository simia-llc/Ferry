// Generic metadata edits: caller identity, immutable intent, exact effect witness and receipt.
// Coordination/staging is not a metadata effect. Only publishing the sidecar starts that effect.
// Local functions, not delegates: SandboxFolder.cs calls these before the __SANDBOX_METADATA__ insertion point.
string metadataCanonical(Newtonsoft.Json.Linq.JToken value)
{
    if (value is Newtonsoft.Json.Linq.JObject)
        return "{" + String.Join(",", ((Newtonsoft.Json.Linq.JObject)value).Properties().OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => Newtonsoft.Json.JsonConvert.SerializeObject(p.Name) + ":" + metadataCanonical(p.Value))) + "}";
    if (value is Newtonsoft.Json.Linq.JArray) return "[" + String.Join(",", ((Newtonsoft.Json.Linq.JArray)value).Select(metadataCanonical)) + "]";
    return value == null ? "null" : value.ToString(Newtonsoft.Json.Formatting.None);
}
string metadataDigest(Newtonsoft.Json.Linq.JToken value) => sha(System.Text.Encoding.UTF8.GetBytes(metadataCanonical(value)));
string metadataLeaf(Ice.Customization.Sandbox.FilePath path) =>
    path.Subpath.Substring(Math.Max(path.Subpath.LastIndexOf('/'), path.Subpath.LastIndexOf('\\')) + 1);
string metadataNextLeaf(Ice.Customization.Sandbox.FilePath directory)
{
    // The artifact writer serializes generations. Native clocks can repeat or go backwards;
    // lexicographic head selection must still put the newly committed record last.
    long sequence = DateTime.UtcNow.Ticks;
    foreach (var file in native.Directory.GetFiles(directory))
    {
        string name = metadataLeaf(file); long previousSequence;
        if (System.Text.RegularExpressions.Regex.IsMatch(name, "^[0-9]{19}-[a-f0-9]{32}[.]json$") &&
            Int64.TryParse(name.Substring(0, 19), out previousSequence))
        {
            if (previousSequence == Int64.MaxValue) throw ferryError("INTEGRITY", "Metadata generation sequence is exhausted.");
            sequence = Math.Max(sequence, previousSequence + 1);
        }
    }
    return sequence.ToString("D19", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".json";
}
string metadataId(string text)
{
    Guid parsed;
    if (!Guid.TryParse(text, out parsed) || parsed == Guid.Empty) throw ferryError("INVALID_REQUEST", "A retained nonempty metadata operation GUID is required.");
    return parsed.ToString("N");
}
Ice.Customization.Sandbox.FilePath metadataOperationPath(string folder, string id, string leaf)
{
    return sandboxPath(rootOf(folder), "FerrySandboxMetadataOperations", Session.CompanyID, metadataId(id), leaf);
}
Newtonsoft.Json.Linq.JObject metadataDocument(Ice.Customization.Sandbox.FilePath path)
{
    if (!native.File.Exists(path)) return null;
    var document = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(native.File.ReadAllText(path),
        new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
    if (document == null) throw ferryError("INTEGRITY", "Metadata operation document is empty.");
    string claimed = document.Value<string>("stateHash"); document.Remove("stateHash");
    if (claimed != metadataDigest(document)) throw ferryError("INTEGRITY", "Metadata operation document checksum differs.");
    return document;
}
void metadataWriteDocument(Ice.Customization.Sandbox.FilePath path, Newtonsoft.Json.Linq.JObject value, bool replace)
{
    var saved = (Newtonsoft.Json.Linq.JObject)value.DeepClone(); saved["stateHash"] = metadataDigest(saved);
    if (!replace && native.File.Exists(path))
    {
        if (metadataDigest(metadataDocument(path)) != metadataDigest(value)) throw ferryError("CONFLICT", "Metadata operation document already has different facts.");
        return;
    }
    var temporary = new Ice.Customization.Sandbox.FilePath(path.Folder, path.Subpath + "." + Guid.NewGuid().ToString("N") + ".partial");
    using (var output = native.File.Open(temporary, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
    using (var writer = new System.IO.StreamWriter(output, new System.Text.UTF8Encoding(false)))
        writer.Write(saved.ToString(Newtonsoft.Json.Formatting.None));
    native.File.Move(temporary, path, replace);
}
Newtonsoft.Json.Linq.JObject metadataOwner(string folder, string id, string path)
{
    var ownerRecord = metadataDocument(metadataOperationPath(folder, id, "owner.json"));
    if (ownerRecord == null) return null;
    if (ownerRecord.Value<string>("operationId") != metadataId(id) || ownerRecord.Value<string>("company") != Session.CompanyID ||
        ownerRecord.Value<string>("user") != Session.UserID || ownerRecord.Value<string>("tenant") != Convert.ToString(Session.TenantID))
        throw ferryError("ACCESS_DENIED", "Metadata operation belongs to another caller.");
    if (ownerRecord.Value<string>("folder") != folder || ownerRecord.Value<string>("path") != path)
        throw ferryError("CONFLICT", "Metadata operation belongs to another location.");
    return ownerRecord;
}
Newtonsoft.Json.Linq.JObject metadataRawRecord(Ice.Customization.Sandbox.FilePath path)
{
    return Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(native.File.ReadAllText(path),
        new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
}
void metadataRetainWitness(string folder, string path, Newtonsoft.Json.Linq.JObject record)
{
    string retainedId = record?.Value<string>("metadataOperationId");
    if (String.IsNullOrEmpty(retainedId)) return; // Legacy descriptive records have no operation receipt.
    retainedId = metadataId(retainedId);
    var intent = metadataDocument(metadataOperationPath(folder, retainedId, "intent.json"));
    if (intent == null || intent.Value<string>("folder") != folder || !samePath(intent.Value<string>("path"), path) ||
        intent.Value<string>("recordDigest") != metadataDigest(record))
        throw ferryError("RECOVERY_REQUIRED", "Metadata effect witness does not match its retained intent.");
    // Internal preservation does not grant a foreign caller access to this operation.
    // A native-authorized later edit/delete may retire the sidecar only after preserving its exact witness.
    metadataWriteDocument(metadataOperationPath(folder, retainedId, "complete.json"),
        (Newtonsoft.Json.Linq.JObject)intent["receipt"].DeepClone(), false);
}
Newtonsoft.Json.Linq.JObject metadataResolve(string folder, string id, string path)
{
    var ownerRecord = metadataOwner(folder, id, path);
    if (ownerRecord == null) return new Newtonsoft.Json.Linq.JObject { ["operationId"] = metadataId(id), ["status"] = "unknown", ["reason"] = "No admitted operation is visible; absence does not prove a delayed request stopped." };
    var receipt = metadataDocument(metadataOperationPath(folder, id, "complete.json"));
    if (receipt != null) return receipt;
    var intent = metadataDocument(metadataOperationPath(folder, id, "intent.json"));
    if (intent == null) return new Newtonsoft.Json.Linq.JObject { ["operationId"] = metadataId(id), ["status"] = "notCommitted", ["reason"] = "Operation is locked for observation and has no effect intent." };
    string leaf = intent.Value<string>("recordLeaf");
    if (leaf == null || !System.Text.RegularExpressions.Regex.IsMatch(leaf, "^[0-9]{19}-[a-f0-9]{32}[.]json$"))
        throw ferryError("INTEGRITY", "Metadata effect identity is invalid.");
    var effectFile = new Ice.Customization.Sandbox.FilePath(metadataDirectory(folder, path), leaf);
    // Re-read: an unlocked caller can race a completion that retired the sidecar.
    if (!native.File.Exists(effectFile))
        return metadataDocument(metadataOperationPath(folder, id, "complete.json")) ??
            new Newtonsoft.Json.Linq.JObject { ["operationId"] = metadataId(id), ["status"] = "unknown", ["reason"] = "Effect intent exists without a verified completion witness." };
    var effectRecord = metadataRawRecord(effectFile);
    if (effectRecord?.Value<string>("metadataOperationId") != metadataId(id) || metadataDigest(effectRecord) != intent.Value<string>("recordDigest"))
        throw ferryError("INTEGRITY", "Metadata effect witness changed.");
    receipt = (Newtonsoft.Json.Linq.JObject)intent["receipt"].DeepClone();
    return receipt;
}
bool metadataCleanup(string folder, string path, System.Collections.Generic.List<object> errors)
{
    bool pending = false;
    try
    {
        var directory = metadataDirectory(folder, path);
        var records = native.Directory.GetFiles(directory).Where(p => p.Subpath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(metadataLeaf, StringComparer.Ordinal).ToArray();
        bool headRetained = false;
        foreach (var candidate in records)
        {
            try
            {
                var record = metadataRawRecord(candidate);
                if (record?.Value<string>("folder") != folder || !samePath(record.Value<string>("path"), path))
                    throw ferryError("RECOVERY_REQUIRED", "Unrecognized private metadata record was retained.");
                if (!headRetained) { headRetained = true; continue; }
                metadataRetainWitness(folder, path, record);
                native.File.Delete(candidate);
            }
            catch (Exception failure) { pending = true; errors.Add(new { action = "retireMetadata", code = failure.Data["Ferry.v1.Code"] as string ?? "IO_ERROR", message = withoutServerPath(failure.Message) }); }
        }
    }
    catch (Exception failure) { pending = true; errors.Add(new { action = "inspectMetadata", code = failure.Data["Ferry.v1.Code"] as string ?? "IO_ERROR", message = withoutServerPath(failure.Message) }); }
    return pending;
}
IDisposable metadataLock(Ice.Customization.Sandbox.FilePath directory, bool create)
{
    if (create) native.Directory.CreateDirectory(directory);
    return native.File.Open(new Ice.Customization.Sandbox.FilePath(directory, "writer.lock"),
        create ? System.IO.FileMode.OpenOrCreate : System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None);
}
object metadataFile(string folder, string path, long length, Newtonsoft.Json.Linq.JObject record)
{
    return new { location = new { folder, path }, kind = "file", fileName = path.Substring(path.LastIndexOf('/') + 1),
        byteLength = length, contentType = (string)null, revision = (string)null, createdAt = (DateTime?)null, modifiedAt = (DateTime?)null,
        createdBy = (string)null, modifiedBy = (string)null, provider = new {
            note = record.Value<string>("note"), source = record.Value<string>("source"),
            publishedAt = record.Value<string>("publishedAt"), publishedBy = record.Value<string>("publishedBy"),
            publishedSha256 = record.Value<string>("publishedSha256"), metadataUpdatedAt = record.Value<string>("metadataUpdatedAt"),
            metadataUpdatedBy = record.Value<string>("metadataUpdatedBy"), metadataOperationId = record.Value<string>("metadataOperationId") } };
}
bool metadataHandle(string folder, string path, Ice.Customization.Sandbox.FilePath source)
{
    if (op != "updateMetadata" && op != "metadata.status" && op != "metadata.reconcile" && op != "metadata.close") return false;
    if (String.IsNullOrEmpty(Session.CompanyID) || String.IsNullOrEmpty(Session.UserID))
        throw ferryError("ACCESS_DENIED", "Metadata operations require an authenticated company and user.");
    string operationId = op == "updateMetadata" && a["operationId"] == null ? Guid.NewGuid().ToString("N") : metadataId(a.Value<string>("operationId"));
    string phase = "validation";
    var timers = new System.Collections.Generic.Dictionary<string, double>();
    var clock = System.Diagnostics.Stopwatch.StartNew();
    void timing(string name) { timers[name] = clock.Elapsed.TotalMilliseconds; clock.Restart(); }
    try
    {
        Newtonsoft.Json.Linq.JObject providerPatch = null;
        if (op == "updateMetadata")
        {
            if (path.Length == 0) throw ferryError("INVALID_REQUEST", "An exact metadata file path is required.");
            if (a.Value<string>("expectedRevision") != null) throw ferryError("INVALID_REQUEST", "Sandbox revision-guarded metadata update is unavailable.");
            var patch = a["patch"] as Newtonsoft.Json.Linq.JObject; providerPatch = patch?["provider"] as Newtonsoft.Json.Linq.JObject;
            if (patch == null || patch.Properties().Count() != 1 || providerPatch == null || !providerPatch.Properties().Any() ||
                providerPatch.Properties().Any(p => p.Name != "note" && p.Name != "source" ||
                    p.Value.Type != Newtonsoft.Json.Linq.JTokenType.String && p.Value.Type != Newtonsoft.Json.Linq.JTokenType.Null))
                throw ferryError("INVALID_REQUEST", "Only string or null provider.note and provider.source patches are supported.");
        }
        else if (metadataOwner(folder, operationId, path) == null)
        {
            respond(new { metadataReceipt = metadataResolve(folder, operationId, path), closed = false }); return true;
        }
        phase = "operationLock";
        using (var operationWriter = metadataLock(metadataOperationPath(folder, operationId, ""), op == "updateMetadata"))
        {
            var ownerRecord = metadataOwner(folder, operationId, path);
            bool closed = metadataDocument(metadataOperationPath(folder, operationId, "closed.json")) != null;
            if (ownerRecord != null && providerPatch != null && ownerRecord.Value<string>("patchDigest") != metadataDigest(providerPatch))
                throw ferryError("CONFLICT", "Metadata operation has a different patch.");
            if (op == "metadata.status")
            {
                respond(new { metadataReceipt = metadataResolve(folder, operationId, path),
                    closed }); return true;
            }
            if (op == "updateMetadata" && closed)
                throw ferryError("OPERATION_CLOSED", "Metadata operation is closed; its identity cannot create a new edit.");
            phase = "artifactLock";
            using (var artifactWriter = metadataLock(metadataDirectory(folder, path), true))
            {
                timing("lockAcquireMs");
                if (ownerRecord == null)
                {
                    if (!native.File.Exists(source)) throw ferryError("NOT_FOUND", "Sandbox file not found.");
                    if (native.Directory.GetDirectories(metadataOperationPath(folder, operationId, "")).Any() ||
                        native.Directory.GetFiles(metadataOperationPath(folder, operationId, "")).Any(p => metadataLeaf(p) != "writer.lock"))
                        throw ferryError("RECOVERY_REQUIRED", "Unjournaled metadata operation content cannot be adopted.");
                    ownerRecord = new Newtonsoft.Json.Linq.JObject { ["operationId"] = operationId, ["company"] = Session.CompanyID,
                        ["user"] = Session.UserID, ["tenant"] = Convert.ToString(Session.TenantID), ["folder"] = folder, ["path"] = path,
                        ["patchDigest"] = metadataDigest(providerPatch) };
                    metadataWriteDocument(metadataOperationPath(folder, operationId, "owner.json"), ownerRecord, false);
                }
                var receipt = metadataResolve(folder, operationId, path);
                Newtonsoft.Json.Linq.JObject prepared = null;
                var cleanupErrors = new System.Collections.Generic.List<object>();
                bool cleanupPending = false;
                if (receipt.Value<string>("status") == "unknown")
                {
                    var failure = ferryError("OPERATION_UNCERTAIN", "Metadata effect intent has no verified completion; retain this identity.");
                    failure.Data["Ferry.v1.Uncertain"] = true; throw failure;
                }
                if (op == "updateMetadata" && receipt.Value<string>("status") != "complete")
                {
                    if (!native.File.Exists(source)) throw ferryError("NOT_FOUND", "Sandbox file not found.");
                    phase = "prepare"; long length = fileLength(source); var previous = metadataFor(folder, path);
                    var record = previous == null ? new Newtonsoft.Json.Linq.JObject { ["folder"] = folder, ["path"] = path } : (Newtonsoft.Json.Linq.JObject)previous.DeepClone();
                    foreach (var field in new[] { "note", "source" }) if (providerPatch.Property(field) != null) record[field] = providerPatch[field].DeepClone();
                    record["metadataUpdatedAt"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
                    record["metadataUpdatedBy"] = Session.UserID; record["metadataOperationId"] = operationId;
                    string recordLeaf = metadataNextLeaf(metadataDirectory(folder, path));
                    receipt = new Newtonsoft.Json.Linq.JObject { ["operationId"] = operationId, ["status"] = "complete",
                        ["location"] = new Newtonsoft.Json.Linq.JObject { ["folder"] = folder, ["path"] = path },
                        ["patchDigest"] = ownerRecord["patchDigest"].DeepClone(), ["metadataDigest"] = metadataDigest(record),
                        ["metadataUpdatedAt"] = record["metadataUpdatedAt"].DeepClone(), ["metadataUpdatedBy"] = Session.UserID };
                    prepared = new Newtonsoft.Json.Linq.JObject { ["record"] = record, ["byteLength"] = length };
                    metadataWriteDocument(metadataOperationPath(folder, operationId, "prepared.json"), prepared, true);
                    var pending = metadataOperationPath(folder, operationId, "record.pending");
                    if (native.File.Exists(pending)) native.File.Delete(pending); // Owned preparation only; no effect intent exists.
                    using (var output = native.File.Open(pending, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
                    using (var writer = new System.IO.StreamWriter(output, new System.Text.UTF8Encoding(false))) writer.Write(record.ToString(Newtonsoft.Json.Formatting.None));
                    metadataWriteDocument(metadataOperationPath(folder, operationId, "intent.json"), new Newtonsoft.Json.Linq.JObject {
                        ["folder"] = folder, ["path"] = path, ["recordLeaf"] = recordLeaf, ["recordDigest"] = metadataDigest(record), ["receipt"] = receipt }, false);
                    timing("prepareMs"); phase = "publishMetadata"; bridgeNativeEffectInvoked = true;
                    native.File.Move(pending, new Ice.Customization.Sandbox.FilePath(metadataDirectory(folder, path), recordLeaf));
                    receipt = metadataResolve(folder, operationId, path);
                    timing("commitMs");
                }
                if (receipt.Value<string>("status") != "complete" && op != "metadata.close")
                { respond(new { metadataReceipt = receipt, closed }); return true; }
                if (receipt.Value<string>("status") == "complete")
                {
                    try { metadataWriteDocument(metadataOperationPath(folder, operationId, "complete.json"), receipt, false); }
                    catch (Exception failure)
                    { cleanupPending = true; cleanupErrors.Add(new { action = "retainMetadataReceipt", code = "IO_ERROR", message = withoutServerPath(failure.Message) }); }
                }
                phase = "retireMetadata";
                if (receipt.Value<string>("status") == "complete")
                    cleanupPending = metadataCleanup(folder, path, cleanupErrors) || cleanupPending;
                timing("retireMs");
                if (op == "metadata.close")
                {
                    try
                    {
                        metadataWriteDocument(metadataOperationPath(folder, operationId, "closed.json"),
                            new Newtonsoft.Json.Linq.JObject { ["operationId"] = operationId, ["closed"] = true }, false);
                        closed = true;
                        if (native.Directory.GetDirectories(metadataOperationPath(folder, operationId, "")).Any())
                        { cleanupPending = true; cleanupErrors.Add(new { action = "closeMetadataOperation", code = "RECOVERY_REQUIRED", message = "Unrecognized operation directories were retained." }); }
                        foreach (var item in native.Directory.GetFiles(metadataOperationPath(folder, operationId, "")))
                        {
                            string name = metadataLeaf(item);
                            if (name == "prepared.json" || name == "record.pending" || System.Text.RegularExpressions.Regex.IsMatch(name, "^(owner|prepared|intent|complete|closed)[.]json[.][a-f0-9]{32}[.]partial$"))
                                native.File.Delete(item);
                            else if (name != "owner.json" && name != "intent.json" && name != "complete.json" && name != "closed.json" && name != "writer.lock")
                            { cleanupPending = true; cleanupErrors.Add(new { action = "closeMetadataOperation", code = "RECOVERY_REQUIRED", message = "Unrecognized operation file was retained: " + name }); }
                        }
                    }
                    catch (Exception failure) { cleanupPending = true; cleanupErrors.Add(new { action = "closeMetadataOperation", code = "IO_ERROR", message = withoutServerPath(failure.Message) }); }
                }
                if (op == "updateMetadata" && prepared == null)
                {
                    try { prepared = metadataDocument(metadataOperationPath(folder, operationId, "prepared.json")); }
                    catch (Exception failure)
                    { cleanupPending = true; cleanupErrors.Add(new { action = "readMetadataResponseFacts", code = "IO_ERROR", message = withoutServerPath(failure.Message) }); }
                }
                respond(new { file = prepared == null ? null : metadataFile(folder, path, prepared.Value<long>("byteLength"), (Newtonsoft.Json.Linq.JObject)prepared["record"]),
                    metadataReceipt = receipt, cleanupPending, cleanupErrors, timings = timers,
                    closed });
                return true;
            }
        }
    }
    catch (Exception failure)
    {
        var details = new System.Data.DataSet("MetadataOperation"); var table = details.Tables.Add("MetadataOperation");
        foreach (var name in new[] { "OperationId", "Phase", "ExceptionType", "Code" }) table.Columns.Add(name, typeof(string));
        table.Columns.Add("HResult", typeof(int)); table.Columns.Add("ElapsedPhaseMs", typeof(double));
        table.Rows.Add(operationId, phase, failure.GetType().FullName, failure.Data["Ferry.v1.Code"] as string ?? "", failure.HResult, clock.Elapsed.TotalMilliseconds);
        failure.Data["Ferry.v1.ErrorData"] = details; throw;
    }
}
