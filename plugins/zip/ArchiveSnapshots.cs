// Shared snapshot creation for the public operation and request-scoped native session.
Newtonsoft.Json.Linq.JObject beginArchiveSnapshot(Newtonsoft.Json.Linq.JObject location, string snapshotId)
{
    string parentId = guid(location.Value<string>("archiveId")), view = location.Value<string>("view"), selectedPath = location.Value<string>("path") ?? "";
    if (view != "entry" && view != "archive" || view == "archive" && location.Property("path") != null) throw fault("INVALID_REQUEST", "Invalid ZIP view.");
    string readId = "read-" + guid(snapshotId);
    if (native.Directory.Exists(operationDir(readId)))
    {
        var retained = stateFor(readId);
        if (retained.Value<string>("requestHash") != digest(location)) throw fault("CONFLICT", "Snapshot identity changed.");
        if (retained.Value<string>("phase") == "ready")
        {
            if (size(archivePath(readId, "content.bin")) != retained.Value<long>("byteLength")) throw fault("INTEGRITY", "Snapshot length changed.");
            return retained;
        }
    }
    var parent = requireReady(parentId);
    var entries = tree((Newtonsoft.Json.Linq.JArray)parent["index"]);
    var entry = view == "archive" ? null : entries.Cast<Newtonsoft.Json.Linq.JObject>().SingleOrDefault(r => r.Value<string>("name") == selectedPath);
    if (view == "entry" && (entry == null || entry.Value<bool>("directory"))) throw fault("INVALID_REQUEST", "Select a file to begin a snapshot.");
    // Persist the attempt, location and intended output together before opening content.
    // This single checkpoint is the recovery boundary for the snapshot.
    bool newlyAdmitted = false;
    Action<Newtonsoft.Json.Linq.JObject> prepare = state =>
    {
        state["attempted"] = true;
        state["location"] = location.DeepClone();
        var resources = (Newtonsoft.Json.Linq.JArray)state["resources"];
        if (!resources.Any(n => (string)n == "content.bin")) resources.Add("content.bin");
    };
    var readState = admit(readId, location, state => { prepare(state); newlyAdmitted = true; });
    if (readState.Value<string>("phase") == "ready") return readState;
    if (!newlyAdmitted)
    {
        if (readState["attempted"] != null) throw fault("CONFLICT", "Incomplete snapshot requires close.");
        prepare(readState);
        putState(readState);
    }
    try
    {
        Newtonsoft.Json.Linq.JObject verified;
        if (view == "archive")
        {
            owned(() => native.File.OpenRead(archivePath(parentId, "archive.zip")), input => owned(() => native.File.Open(archivePath(readId, "content.bin"), System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None), output => io.Copy((System.IO.Stream)input, (System.IO.Stream)output, archiveBytesLimit, 65536)));
            verified = new Newtonsoft.Json.Linq.JObject { ["byteLength"] = size(archivePath(readId, "content.bin")), ["sha256"] = hashFile(archivePath(readId, "content.bin")) };
            if (verified.Value<string>("sha256") != parent.Value<string>("sha256")) throw fault("INTEGRITY", "Captured archive changed.");
        }
        else verified = extractEntry(archivePath(parentId, "archive.zip"), entry, archivePath(readId, "content.bin"), () => tick(readState));
        readState["byteLength"] = verified["byteLength"].DeepClone();
        readState["sha256"] = verified["sha256"].DeepClone();
        readState["revision"] = zipInfo(parent, entry)["revision"].DeepClone();
        readState["phase"] = "ready";
        putState(readState);
        return readState;
    }
    // Record the failure if possible, but always rethrow the original error; a failed state write must not hide it.
    catch { readState["phase"] = "failed"; try { putState(readState); } catch { } throw; }
}
