// Native-only behavior, retained solely for the acquiring request. No service
// callback, live stream, cross-request cache or new persistent resource is held.
if (op == "read.session.acquire")
{
    string parentId = guid(a.Value<string>("archiveId"));
    string sessionUser = Session.UserID, sessionCompany = Session.CompanyID, sessionTenant = Convert.ToString(Session.TenantID);
    bool released = false;
    Action checkOwner = () =>
    {
        if (released || Session.UserID != sessionUser || Session.CompanyID != sessionCompany || Convert.ToString(Session.TenantID) != sessionTenant) throw fault("ACCESS_DENIED", "Snapshot session is released or belongs to another caller.");
    };
    Action<Guid, Action> locked = (snapshot, work) =>
    {
        checkOwner();
        string readId = "read-" + guid(snapshot.ToString("D"));
        var sessionLockNames = new[] { parentId, readId }.OrderBy(n => n, StringComparer.Ordinal).ToArray();
        owned(() => native.File.Open(new Ice.Customization.Sandbox.FilePath(archiveRoot, "lock-" + sessionLockNames[0]), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None), first =>
            owned(() => native.File.Open(new Ice.Customization.Sandbox.FilePath(archiveRoot, "lock-" + sessionLockNames[1]), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None), second => work()));
    };
    Func<string, Newtonsoft.Json.Linq.JObject> locationFor = path => new Newtonsoft.Json.Linq.JObject { ["archiveId"] = parentId, ["view"] = "entry", ["path"] = path };
    // Admission is read-only: native caller ownership and the parent ready state
    // are checked again for each addressed snapshot operation.
    requireReady(parentId);
    Func<string, Guid, (long ByteLength, string Sha256, Func<System.IO.Stream, Action<long>, long> Copy)> open = (path, snapshot) =>
    {
        (long ByteLength, string Sha256, Func<System.IO.Stream, Action<long>, long> Copy) result = default;
        locked(snapshot, () =>
        {
            var state = beginArchiveSnapshot(locationFor(path), snapshot.ToString("D"));
            string readId = "read-" + snapshot.ToString("N");
            long length = state.Value<long>("byteLength");
            string snapshotDigest = state.Value<string>("sha256");
            var carrier = snapshotCopy(() => { checkOwner(); return native.File.OpenRead(archivePath(readId, "content.bin")); }, length, snapshotDigest);
            var copy = (Func<System.IO.Stream, Action<long>, long>)carrier.Tables["SnapshotCopy"].Rows[0]["Copy"];
            result = (length, snapshotDigest, copy);
        });
        return result;
    };
    Action<string, Guid> close = (path, snapshot) => locked(snapshot, () =>
    {
        string readId = "read-" + snapshot.ToString("N");
        if (!native.Directory.Exists(operationDir(readId))) return;
        var state = stateFor(readId);
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(state["location"], locationFor(path))) throw fault("CONFLICT", "Snapshot location changed.");
        cleanupArchive(state);
    });
    var session = new System.Data.DataSet("FerryNativeArchiveSession");
    var table = session.Tables.Add("ArchiveSnapshotSession");
    table.Columns.Add("ContractVersion", typeof(int));
    table.Columns.Add("ArchiveId", typeof(string));
    foreach (var name in new[] { "Open", "Close", "Release" }) table.Columns.Add(name, typeof(object));
    Action release = () => { checkOwner(); released = true; };
    table.Rows.Add(1, parentId, open, close, release);
    nativeCapabilities = session;
    return;
}
