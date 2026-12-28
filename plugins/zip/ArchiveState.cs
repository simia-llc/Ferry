// Synchronous archive attempts coordinated by stable per-artifact locks.
var archiveRoot = new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData, "Ferry/" + Session.CompanyID + "/_archives");
native.Directory.CreateDirectory(archiveRoot);
Ice.Customization.Sandbox.FilePath operationDir(string id) => new Ice.Customization.Sandbox.FilePath(archiveRoot, id);
Ice.Customization.Sandbox.FilePath archivePath(string id, string leaf) => new Ice.Customization.Sandbox.FilePath(operationDir(id), leaf);
Newtonsoft.Json.Linq.JObject stateFor(string id)
{
    var p = archivePath(id, "state.json");
    var tmp = archivePath(id, "state.json.tmp");
    if (!native.File.Exists(p) && !native.File.Exists(tmp)) throw fault("NOT_FOUND", "Archive operation not found.");
    var state = load(native.File.Exists(p) ? p : tmp);
    if (state.Value<string>("id") != id) throw fault("INTEGRITY", "Archive state identity mismatch.");
    return state;
}
// Only UUID operation journals can represent archive.save. read-UUID journals
// are independent snapshots; their reads/close use their own owned state and bytes.
// Parent locking serializes snapshot creation with close. Do not load retained
// snapshot history to discover unfinished saves.
Newtonsoft.Json.Linq.JObject[] ownedArchiveOperations()
{
    var records = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
    foreach (var dir in native.Directory.GetDirectories(archiveRoot))
    {
        string id = nativeLeaf(dir);
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-f0-9]{32}$")) continue;
        var p = archivePath(id, "state.json");
        var tmp = archivePath(id, "state.json.tmp");
        if (!native.File.Exists(p) && !native.File.Exists(tmp)) continue;
        var state = loadIfOwned(native.File.Exists(p) ? p : tmp);
        if (state != null)
        {
            if (state.Value<string>("id") != id) throw fault("INTEGRITY", "Archive state identity mismatch.");
            records.Add(state);
        }
    }
    return records.ToArray();
}
// Journals record linked saves under the parent lock before the save is admitted.
// A journal written before linkedSaveIds existed has no list, so every owned operation is scanned instead.
Newtonsoft.Json.Linq.JObject[] linkedSaves(Newtonsoft.Json.Linq.JObject parent)
{
    if (parent.Property("linkedSaveIds") == null) return ownedArchiveOperations();
    var ids = parent["linkedSaveIds"] as Newtonsoft.Json.Linq.JArray;
    if (ids == null) throw fault("INTEGRITY", "Invalid linked-save inventory.");
    var records = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
    var unique = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    foreach (var value in ids)
    {
        string id = value.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)value : null;
        if (id == null || guid(id) != id || !unique.Add(id)) throw fault("INTEGRITY", "Invalid linked-save identity.");
        // The link precedes directory/admission creation. Absence under the parent
        // lock means no save started; a later attempt must revalidate the ready parent.
        if (!native.Directory.Exists(operationDir(id))) continue;
        var state = stateFor(id);
        if (state["facts"]?.Value<string>("archiveId") != parent.Value<string>("id") || !new[] { "SaveAs", "ReplaceOriginal" }.Contains(state["facts"]?.Value<string>("saveMode"))) throw fault("INTEGRITY", "Linked save belongs to another archive.");
        records.Add(state);
    }
    return records.ToArray();
}
void putState(Newtonsoft.Json.Linq.JObject state) => save(archivePath(state.Value<string>("id"), "state.json"), state);
void resource(Newtonsoft.Json.Linq.JObject state, string leaf)
{
    var resources = (Newtonsoft.Json.Linq.JArray)state["resources"];
    if (!resources.Any(n => (string)n == leaf)) { resources.Add(leaf); putState(state); }
}
var cancellationClock = System.Diagnostics.Stopwatch.StartNew();
long nextCancellationCheck = 0;
void tick(Newtonsoft.Json.Linq.JObject state)
{
    long now = cancellationClock.ElapsedMilliseconds;
    if (now < nextCancellationCheck) return;
    nextCancellationCheck = now + 250;
    if (native.File.Exists(archivePath(state.Value<string>("id"), "cancel.json"))) throw fault("CANCELLED", "Archive attempt canceled.");
}
Newtonsoft.Json.Linq.JObject captureOwned(Newtonsoft.Json.Linq.JObject state, Newtonsoft.Json.Linq.JObject source, string leaf, long ceiling = long.MaxValue, Newtonsoft.Json.Linq.JObject plannedLease = null)
{
    var lease = plannedLease;
    if (lease == null)
    {
        resource(state, leaf);
        lease = new Newtonsoft.Json.Linq.JObject { ["source"] = source.DeepClone(), ["snapshotId"] = Guid.NewGuid().ToString("N") };
        ((Newtonsoft.Json.Linq.JArray)state["sources"]).Add(lease);
        putState(state);
    }
    var result = capture(source, lease.Value<string>("snapshotId"), archivePath(state.Value<string>("id"), leaf), ceiling, () => tick(state), selected =>
    {
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(lease["source"], selected)) { lease["source"] = selected.DeepClone(); putState(state); }
    });
    lease["closed"] = true;
    putState(state);
    return result;
}
Newtonsoft.Json.Linq.JObject readyResult(Newtonsoft.Json.Linq.JObject state)
{
    var id = state.Value<string>("id");
    return new Newtonsoft.Json.Linq.JObject
    {
        ["archiveId"] = id, ["requestId"] = id, ["phase"] = state["phase"].DeepClone(), ["byteLength"] = state["byteLength"]?.DeepClone(), ["sha256"] = state["sha256"]?.DeepClone(),
        ["retentionDeadline"] = state["retentionDeadline"]?.DeepClone(), ["location"] = new Newtonsoft.Json.Linq.JObject { ["archiveId"] = id, ["view"] = "archive" },
        ["rootLocation"] = new Newtonsoft.Json.Linq.JObject { ["archiveId"] = id, ["view"] = "entry", ["path"] = "" }, ["backing"] = state["backing"]?.DeepClone(),
        ["receipt"] = state["receipt"]?.DeepClone(), ["cleanupPending"] = state.Value<bool?>("cleanupPending") ?? false
    };
}
void closeSavedTransfer(Newtonsoft.Json.Linq.JObject state)
{
    if (state["uploadId"] == null || state["receipt"] == null || state.Value<bool?>("uploadClosed") == true) return;
    try
    {
        var closed = hostCall("upload.close", new Newtonsoft.Json.Linq.JObject { ["requestId"] = state["uploadId"].DeepClone() }).Value;
        if (closed.Value<string>("phase") != "closed") throw fault("CLEANUP_PENDING", "Host did not confirm transfer closure.");
        state["uploadClosed"] = true;
        state["receipt"]["cleanupPending"] = false;
        state["cleanupPending"] = false;
        putState(state);
    }
    catch (Exception e)
    {
        if (e.Data["Ferry.v1.Code"] as string == "NOT_FOUND") { state["uploadClosed"] = true; state["receipt"]["cleanupPending"] = false; state["cleanupPending"] = false; }
        else { state["receipt"]["cleanupPending"] = true; state["cleanupPending"] = true; }
        putState(state);
    }
}
Newtonsoft.Json.Linq.JObject finishSave(Newtonsoft.Json.Linq.JObject state, Newtonsoft.Json.Linq.JObject receipt)
{
    long expected = state.Value<long?>("archiveByteLength") ?? stateFor(state["facts"].Value<string>("archiveId")).Value<long>("byteLength");
    if (receipt == null || receipt.Value<bool?>("destinationVerified") != true || receipt.Value<long?>("byteLength") != expected || receipt.Value<string>("sha256") != state["facts"].Value<string>("sha256")
        || receipt.Value<string>("stagedSha256") != state["facts"].Value<string>("sha256") || receipt.Value<string>("transferId") != state.Value<string>("uploadId")
        || receipt["destination"]?.Value<string>("plugin") != state["facts"]["destination"].Value<string>("plugin") || !(receipt["destination"]?["location"] is Newtonsoft.Json.Linq.JObject))
        throw fault("PUBLICATION_UNCERTAIN", "Save receipt verification failed.");
    state["archiveByteLength"] = expected;
    state["receipt"] = receipt.DeepClone();
    state["phase"] = "saved";
    putState(state);
    closeSavedTransfer(state);
    return (Newtonsoft.Json.Linq.JObject)state["receipt"];
}
void cleanupArchive(Newtonsoft.Json.Linq.JObject state)
{
    if (new[] { "saving", "uncertain" }.Contains(state.Value<string>("phase"))) throw fault("PUBLICATION_UNCERTAIN", "Reconcile save before closing.");
    var id = state.Value<string>("id");
    // archive.save takes a UUID archiveId; entry snapshots are read-<UUID> and cannot be a save source,
    // so only archive operations check for unresolved linked saves.
    if (!id.StartsWith("read-", StringComparison.Ordinal))
        foreach (var candidate in linkedSaves(state))
        {
            if (candidate.Value<string>("id") == id) continue;
            if (candidate["facts"]?.Value<string>("archiveId") == id && new[] { "admitting", "staging", "saving", "uncertain" }.Contains(candidate.Value<string>("phase"))) throw fault("PUBLICATION_UNCERTAIN", "Archive is retained for an unresolved linked save.");
        }
    closeSavedTransfer(state);
    if (state.Value<bool?>("cleanupPending") == true && state["receipt"] != null) throw fault("IO_ERROR", "Linked saved transfer cleanup is pending.");
    // An unpublished save still owns a host transfer and its staged bytes. Cancel and close it first.
    // Any phase past ready may have published, so it requires reconciliation instead.
    if (state["uploadId"] != null && state["receipt"] == null && state.Value<bool?>("uploadClosed") != true)
    {
        var transferRequest = new Newtonsoft.Json.Linq.JObject { ["requestId"] = state["uploadId"].DeepClone() };
        string linkedPhase = null;
        try { linkedPhase = hostCall("upload.status", transferRequest).Value.Value<string>("phase"); }
        catch (Exception e) { if (e.Data["Ferry.v1.Code"] as string != "NOT_FOUND") throw; }
        if (linkedPhase != null && linkedPhase != "closed")
        {
            if (!new[] { "transfer", "verifying", "ready", "cancelled" }.Contains(linkedPhase)) throw fault("PUBLICATION_UNCERTAIN", "Reconcile save before closing.");
            if (linkedPhase != "cancelled" && hostCall("upload.cancel", (Newtonsoft.Json.Linq.JObject)transferRequest.DeepClone()).Value.Value<string>("phase") != "cancelled") throw fault("CLEANUP_PENDING", "Host did not confirm transfer cancellation.");
            if (hostCall("upload.close", (Newtonsoft.Json.Linq.JObject)transferRequest.DeepClone()).Value.Value<string>("phase") != "closed") throw fault("CLEANUP_PENDING", "Host did not confirm transfer closure.");
        }
        state["uploadClosed"] = true;
        putState(state);
    }
    state["phase"] = "closing";
    state["cleanupPending"] = true;
    putState(state);
    foreach (Newtonsoft.Json.Linq.JObject lease in (Newtonsoft.Json.Linq.JArray)state["sources"])
    {
        if (lease.Value<bool?>("closed") != true)
        {
            var closed = sourceCall((Newtonsoft.Json.Linq.JObject)lease["source"], "read.close", new Newtonsoft.Json.Linq.JObject { ["snapshotId"] = lease["snapshotId"].DeepClone() }).Value;
            if (closed.Value<bool?>("closed") != true) throw fault("CLEANUP_PENDING", "Provider did not confirm capture closure.");
            lease["closed"] = true;
            putState(state);
        }
    }
    var allowed = new System.Collections.Generic.HashSet<string>(((Newtonsoft.Json.Linq.JArray)state["resources"]).Values<string>().Concat(new[] { "state.json", "state.json.tmp", "cancel.json", "cancel.json.tmp" }), StringComparer.Ordinal);
    if (native.Directory.GetFiles(operationDir(id)).Any(f => !allowed.Contains(nativeLeaf(f))) || native.Directory.GetDirectories(operationDir(id)).Length > 0) throw fault("INTEGRITY", "Unknown archive resources; cleanup refused.");
    foreach (var leaf in allowed.Where(n => n != "state.json")) if (native.File.Exists(archivePath(id, leaf))) native.File.Delete(archivePath(id, leaf));
    state["phase"] = "closed";
    state["cleanupPending"] = false;
    state["resources"] = new Newtonsoft.Json.Linq.JArray();
    state["closedUtc"] = DateTime.UtcNow.ToString("o");
    putState(state);
}
Newtonsoft.Json.Linq.JObject admit(string id, Newtonsoft.Json.Linq.JObject facts, Action<Newtonsoft.Json.Linq.JObject> initialize = null)
{
    if (native.Directory.Exists(operationDir(id)))
    {
        var prior = stateFor(id);
        if (prior.Value<string>("requestHash") != digest(facts)) throw fault("CONFLICT", "Request ID facts changed.");
        return prior;
    }
    native.Directory.CreateDirectory(operationDir(id));
    var state = owner(id, facts);
    state["resources"] = new Newtonsoft.Json.Linq.JArray();
    state["sources"] = new Newtonsoft.Json.Linq.JArray();
    state["startedUtc"] = DateTime.UtcNow.ToString("o");
    state["retentionDeadline"] = null;
    if (!id.StartsWith("read-", StringComparison.Ordinal)) state["linkedSaveIds"] = new Newtonsoft.Json.Linq.JArray();
    initialize?.Invoke(state);
    putState(state);
    return state;
}
Newtonsoft.Json.Linq.JObject requireReady(string id)
{
    var s = stateFor(id);
    if (s.Value<string>("phase") != "ready") throw fault("CONFLICT", "Archive is not ready.");
    if (s.Value<string>("retentionDeadline") != null && DateTime.Parse(s.Value<string>("retentionDeadline"), null, System.Globalization.DateTimeStyles.RoundtripKind) < DateTime.UtcNow) throw fault("NOT_FOUND", "Archive retention expired.");
    if (size(archivePath(id, "archive.zip")) != s.Value<long>("byteLength")) throw fault("INTEGRITY", "Archive length changed.");
    return s;
}
Newtonsoft.Json.Linq.JObject zipInfo(Newtonsoft.Json.Linq.JObject state, Newtonsoft.Json.Linq.JObject entry)
{
    bool whole = entry == null;
    string name = whole ? state.Value<string>("fileName") : entry.Value<string>("name");
    bool directory = !whole && entry.Value<bool>("directory");
    var loc = new Newtonsoft.Json.Linq.JObject { ["archiveId"] = state.Value<string>("id"), ["view"] = whole ? "archive" : "entry" };
    if (!whole) loc["path"] = name;
    return Newtonsoft.Json.Linq.JObject.FromObject(new
    {
        location = loc, kind = directory ? "directory" : "file", fileName = whole ? name : name.TrimEnd('/').Split('/').Last(),
        byteLength = directory ? (long?)null : whole ? state.Value<long>("byteLength") : entry.Value<long>("byteLength"),
        revision = whole ? state.Value<string>("sha256") : digest(new Newtonsoft.Json.Linq.JObject { ["archiveSha256"] = state["sha256"].DeepClone(), ["path"] = name }),
        contentType = whole ? "application/zip" : (string)null,
        provider = new { archiveId = state.Value<string>("id"), path = whole ? null : name, verified = whole || entry["sha256"] != null, contentSha256 = directory ? null : whole ? state.Value<string>("sha256") : entry.Value<string>("sha256") }
    });
}
