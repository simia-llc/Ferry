// Native-only, request-owned ZIP reader. No archive directory, lease journal or
// persistent snapshot is created. Durable archive operations remain separate.
if (op == "archive.read.acquire")
{
    if (a["expectedByteLength"]?.Type != Newtonsoft.Json.Linq.JTokenType.Integer || a.Value<long>("expectedByteLength") < 0 || a["expectedSha256"]?.Type != Newtonsoft.Json.Linq.JTokenType.String
        || !System.Text.RegularExpressions.Regex.IsMatch(a.Value<string>("expectedSha256") ?? "", "^[a-f0-9]{64}$"))
        throw fault("INVALID_REQUEST", "Expected immutable archive length and SHA256 are required.");
    string id = guid(a.Value<string>("requestId"));
    var source = a["source"] as Newtonsoft.Json.Linq.JObject;
    var descriptor = ordinary(source);
    if (!((Newtonsoft.Json.Linq.JArray)descriptor["operations"]).Any(v => (string)v == "read.request.acquire")) throw fault("INVALID_CONTRACT", "Source does not support a request-owned snapshot.");
    string user = Session.UserID, company = Session.CompanyID, tenant = Convert.ToString(Session.TenantID);
    bool released = false;
    byte[] content = null;
    Action check = () =>
    {
        if (released || Session.UserID != user || Session.CompanyID != company || Convert.ToString(Session.TenantID) != tenant) throw fault("ACCESS_DENIED", "Request archive is released or belongs to another caller.");
    };
    using (var request = typedRequest(new Newtonsoft.Json.Linq.JObject { ["plugin"] = source["plugin"].DeepClone(), ["pluginOperation"] = "read.request.acquire", ["location"] = source["location"].DeepClone() }))
    {
        var reply = EfxLib.Ferry.Dispatch("plugin.call", request, "");
        if (!reply.oSuccess) throw fault(reply.oErrorCode, reply.oErrorMessage);
        var snapshot = reply.oData?.Tables["SnapshotCopy"];
        var facts = reply.oData?.Tables["RequestSnapshot"];
        if (facts == null || facts.Rows.Count != 1 || !facts.Columns.Contains("Release") || !(facts.Rows[0]["Release"] is Action)) throw fault("INVALID_CONTRACT", "Request snapshot release capability missing.");
        var release = (Action)facts.Rows[0]["Release"];
        long length = 0;
        string archiveDigest = null;
        Exception requestCaptureFailure = null;
        try
        {
            if (reply.oData.Tables.Count != 2 || snapshot == null || snapshot.Rows.Count != 1 || snapshot.Columns.Count != 4 || facts.Columns.Count != 3) throw fault("INVALID_CONTRACT", "Request snapshot carrier missing.");
            if (!snapshot.Columns.Contains("ContractVersion") || !snapshot.Columns.Contains("ByteLength") || !snapshot.Columns.Contains("Sha256") || !snapshot.Columns.Contains("Copy") ||
                !(snapshot.Rows[0]["ContractVersion"] is int version) || version != 1 || !(snapshot.Rows[0]["ByteLength"] is long count) || count < 0 ||
                !(snapshot.Rows[0]["Sha256"] is string hash) || !System.Text.RegularExpressions.Regex.IsMatch(hash, "^[a-f0-9]{64}$") ||
                !(snapshot.Rows[0]["Copy"] is Func<System.IO.Stream, Action<long>, long> copy)) throw fault("INVALID_CONTRACT", "Request snapshot facts differ.");
            length = count;
            archiveDigest = hash;
            string expectedId = source["location"].Value<string>("id");
            if (!facts.Columns.Contains("SourceId") || !facts.Columns.Contains("Revision") || !(facts.Rows[0]["SourceId"] is string capturedId) || String.IsNullOrEmpty(capturedId) ||
                expectedId != null && (Guid.TryParse(expectedId, out var expectedGuid) && Guid.TryParse(capturedId, out var capturedGuid) ? expectedGuid != capturedGuid : expectedId != capturedId) ||
                source["expectedRevision"] != null && (string)facts.Rows[0]["Revision"] != source.Value<string>("expectedRevision")) throw fault("CONFLICT", "Source snapshot identity/revision differs.");
            if (length != a.Value<long>("expectedByteLength") || archiveDigest != a.Value<string>("expectedSha256")) throw fault("INTEGRITY", "Source differs from expected immutable facts.");
            // FileStore is already a CLR byte[] boundary. This carrier does not impose a
            // smaller archive limit or promise streaming for whole-object providers.
            if (length > Int32.MaxValue) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Request buffer exceeds CLR byte-array representation.");
            content = new byte[checked((int)length)];
            using (var output = new System.IO.MemoryStream(content, true))
            {
                if (copy(output, n => check()) != length || output.Position != length) throw fault("INTEGRITY", "Incomplete request snapshot.");
            }
            if (sha(content) != archiveDigest) throw fault("INTEGRITY", "Request snapshot hash differs.");
        }
        catch (Exception failure) { requestCaptureFailure = failure; throw; }
        finally
        {
            try { release(); }
            catch (Exception cleanup)
            {
                if (requestCaptureFailure == null) throw;
                var errors = requestCaptureFailure.Data["Ferry.v1.CleanupErrors"] as System.Data.DataTable;
                if (errors == null)
                {
                    errors = new System.Data.DataTable("CleanupErrors");
                    foreach (var field in new[] { "Action", "Resource", "Code", "Message" }) errors.Columns.Add(field, typeof(string));
                    requestCaptureFailure.Data["Ferry.v1.CleanupErrors"] = errors;
                }
                errors.Rows.Add("release", "request source snapshot", "IO_ERROR", cleanup.Message);
            }
        }
        Newtonsoft.Json.Linq.JArray index;
        using (var input = new System.IO.MemoryStream(content, false)) index = indexZipStream(input);
        var entries = index.Cast<Newtonsoft.Json.Linq.JObject>().Where(e => !e.Value<bool>("directory")).ToDictionary(e => e.Value<string>("name"), StringComparer.Ordinal);
        using (var input = new System.IO.MemoryStream(content, false)) using (var zip = zipReader(input))
        {
            foreach (Newtonsoft.Json.Linq.JObject row in index)
            {
                check();
                var entry = indexedEntry(zip, row);
                if (entry == null) throw fault("INTEGRITY", "Entry missing.");
                using (var stream = entry.Open())
                {
                    var actual = copyEntry(stream, null, row.Value<long>("byteLength"), check);
                    if (actual.Length != row.Value<long>("byteLength") || actual.Crc != (uint)row.Value<long>("crc")) throw fault("INTEGRITY", "Entry length/CRC differs.");
                    row["sha256"] = actual.Hash;
                }
            }
        }
        var views = new System.Collections.Generic.Dictionary<Guid, (string Path, bool Closed)>();
        Func<string, Guid, (long ByteLength, string Sha256, Func<System.IO.Stream, Action<long>, long> Copy)> open = (path, viewId) =>
        {
            check();
            guid(viewId.ToString("D"));
            if (!entries.TryGetValue(path, out var row)) throw fault("NOT_FOUND", "Request entry missing.");
            if (views.TryGetValue(viewId, out var prior) && (prior.Path != path || prior.Closed)) throw fault("CONFLICT", "Request entry identity changed or closed.");
            views[viewId] = (path, false);
            long entryLength = row.Value<long>("byteLength");
            string hash = row.Value<string>("sha256");
            Action active = () =>
            {
                check();
                if (!views.TryGetValue(viewId, out var view) || view.Closed || view.Path != path) throw fault("CONFLICT", "Request entry closed.");
            };
            Func<System.IO.Stream, Action<long>, long> copy = (destination, progress) =>
            {
                active();
                if (destination == null || !destination.CanWrite) throw new ArgumentException("Writable destination required.");
                using (var input = new System.IO.MemoryStream(content, false)) using (var zip = zipReader(input)) using (var stream = indexedEntry(zip, row).Open())
                {
                    var actual = copyEntry(stream, destination, entryLength, active, progress);
                    active();
                    if (actual.Length != entryLength || actual.Crc != (uint)row.Value<long>("crc") || actual.Hash != hash) throw fault("INTEGRITY", "Request entry content differs.");
                    return actual.Length;
                }
            };
            return (entryLength, hash, copy);
        };
        Action<string, Guid> close = (path, viewId) =>
        {
            check();
            guid(viewId.ToString("D"));
            if (views.TryGetValue(viewId, out var view))
            {
                if (view.Path != path) throw fault("CONFLICT", "Request entry location differs.");
                views[viewId] = (path, true);
            }
        };
        Action closeReader = () => { check(); released = true; views.Clear(); content = null; };
        var data = new System.Data.DataSet("FerryRequestArchive");
        var reader = data.Tables.Add("ArchiveEntryReader");
        reader.Columns.Add("ContractVersion", typeof(int));
        reader.Columns.Add("ArchiveId", typeof(string));
        foreach (var name in new[] { "Open", "Close", "Release" }) reader.Columns.Add(name, typeof(object));
        reader.Rows.Add(1, id, open, close, closeReader);
        var inventory = data.Tables.Add("Files");
        foreach (var name in new[] { "Kind", "Location__ArchiveId", "Location__View", "Location__Path", "Provider__ContentSha256" }) inventory.Columns.Add(name, typeof(string));
        inventory.Columns.Add("ByteLength", typeof(long));
        inventory.Columns.Add("Provider__Verified", typeof(bool));
        foreach (Newtonsoft.Json.Linq.JObject row in tree(index)) inventory.Rows.Add(row.Value<bool>("directory") ? "directory" : "file", id, "entry", row.Value<string>("name"), row.Value<string>("sha256") ?? "", row.Value<long>("byteLength"), true);
        nativeCapabilities = data;
        return;
    } // using request
}
