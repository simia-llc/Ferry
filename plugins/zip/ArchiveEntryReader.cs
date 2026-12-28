// Request-scoped views over one already-owned immutable archive. Unlike public
// read snapshots these create no child files and cannot outlive the parent.
if (op == "read.entries.acquire")
{
    string parentId = guid(a.Value<string>("archiveId"));
    var admittedParent = requireReady(parentId);
    string parentHash = admittedParent.Value<string>("sha256");
    string readerUser = Session.UserID, readerCompany = Session.CompanyID, readerTenant = Convert.ToString(Session.TenantID);
    bool released = false;
    var views = new System.Collections.Generic.Dictionary<Guid, (string Path, bool Closed)>();
    Action checkOwner = () =>
    {
        if (released || Session.UserID != readerUser || Session.CompanyID != readerCompany || Convert.ToString(Session.TenantID) != readerTenant) throw fault("ACCESS_DENIED", "Archive entry reader is released or belongs to another caller.");
    };
    Action<Action> locked = work =>
    {
        checkOwner();
        owned(() => native.File.Open(new Ice.Customization.Sandbox.FilePath(archiveRoot, "lock-" + parentId), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None), guard => work());
    };
    Func<Newtonsoft.Json.Linq.JObject> currentParent = () =>
    {
        var parent = requireReady(parentId);
        if (parent.Value<string>("sha256") != parentHash) throw fault("INTEGRITY", "Archive entry reader parent changed.");
        return parent;
    };
    Func<string, Guid, (long ByteLength, string Sha256, Func<System.IO.Stream, Action<long>, long> Copy)> open = (path, viewId) =>
    {
        checkOwner();
        guid(viewId.ToString("D"));
        if (views.TryGetValue(viewId, out var prior) && (prior.Path != path || prior.Closed)) throw fault("CONFLICT", "Archive entry view identity changed or is closed.");
        Newtonsoft.Json.Linq.JObject entry = null;
        locked(() =>
        {
            var parent = currentParent();
            entry = ((Newtonsoft.Json.Linq.JArray)parent["index"]).Cast<Newtonsoft.Json.Linq.JObject>().SingleOrDefault(e => e.Value<string>("name") == path);
            if (entry == null || entry.Value<bool>("directory") || !System.Text.RegularExpressions.Regex.IsMatch(entry.Value<string>("sha256") ?? "", "^[a-f0-9]{64}$")) throw fault("INVALID_REQUEST", "Select a verified file entry.");
            entry = (Newtonsoft.Json.Linq.JObject)entry.DeepClone();
        });
        long length = entry.Value<long>("byteLength");
        if (length > entryBytesLimit) throw fault("ARCHIVE_LIMIT", "Entry exceeds the requested limit.");
        views[viewId] = (path, false);
        string expectedHash = entry.Value<string>("sha256");
        Func<System.IO.Stream, Action<long>, long> copy = (destination, progress) =>
        {
            checkOwner();
            if (!views.TryGetValue(viewId, out var view) || view.Closed || view.Path != path) throw fault("CONFLICT", "Archive entry view is closed.");
            if (destination == null || !destination.CanWrite) throw new ArgumentException("Writable destination required.");
            long copied = 0;
            locked(() =>
            {
                var parent = currentParent();
                owned(() => native.File.OpenRead(archivePath(parentId, "archive.zip")), input => owned(() => zipReader((System.IO.Stream)input), reader =>
                {
                    var actual = indexedEntry((System.IO.Compression.ZipArchive)reader, entry);
                    if (actual == null || actual.Length != length) throw fault("INTEGRITY", "Archive entry metadata changed.");
                    progress?.Invoke(0);
                    owned(() => actual.Open(), content =>
                    {
                        var result = copyEntry((System.IO.Stream)content, destination, length, () =>
                        {
                            checkOwner();
                            if (!views.TryGetValue(viewId, out var active) || active.Closed) throw fault("CONFLICT", "Archive entry view is closed.");
                            tick(parent);
                        }, progress);
                        if (result.Length != length || result.Crc != (uint)entry.Value<long>("crc") || result.Hash != expectedHash) throw fault("INTEGRITY", "Archive entry content changed.");
                        copied = result.Length;
                    });
                }));
            });
            return copied;
        };
        return (length, expectedHash, copy);
    };
    Action<string, Guid> close = (path, viewId) =>
    {
        checkOwner();
        guid(viewId.ToString("D"));
        if (views.TryGetValue(viewId, out var view))
        {
            if (view.Path != path) throw fault("CONFLICT", "Archive entry view location changed.");
            views[viewId] = (path, true);
        }
    };
    Action release = () => { checkOwner(); released = true; views.Clear(); };
    var carrier = new System.Data.DataSet("FerryNativeArchiveEntryReader");
    var table = carrier.Tables.Add("ArchiveEntryReader");
    table.Columns.Add("ContractVersion", typeof(int));
    table.Columns.Add("ArchiveId", typeof(string));
    foreach (var field in new[] { "Open", "Close", "Release" }) table.Columns.Add(field, typeof(object));
    table.Rows.Add(1, parentId, open, close, release);
    nativeCapabilities = carrier;
    return;
}
