// FerryPlugin_ServerReferences core. build-native.py wraps this in the ferry/2 typed boundary.
// Native services: ICE:BO:BpMethod and ICE:Lib:EcfTools. No direct database access.
Func<string, string, Exception> ferryError = (code, message) =>
{
    var error = new Ice.BLException(message);
    error.Data["Ferry.v1.Code"] = code;
    error.Data["Ferry.v1.Retryable"] = false;
    error.Data["Ferry.v1.Uncertain"] = false;
    return error;
};
oResult = ""; oBase64 = "";
if (!String.IsNullOrEmpty(iBase64)) throw ferryError("INVALID_REQUEST", "Server references accept no input bytes.");
var a = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(iArguments ?? "{}",
    new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
var op = iOperation ?? "";
Action<object> respond = value => oResult = Newtonsoft.Json.JsonConvert.SerializeObject(value);
Func<byte[], string> sha = bytes => { using (var hash = System.Security.Cryptography.SHA256.Create())
    return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); };
if (op == "describe")
{
    respond(new { contractVersion = 1, name = "Epicor server assembly references",
        operations = new[] { "stat", "list", "read.acquire", "read", "read.begin", "read.status", "read.close" },
        locationFields = new[] { new { name = "assemblyId", type = "string", required = true } },
        metadataFields = new[] {
            new { name = "name", type = "string", editable = false, filterable = false },
            new { name = "fileName", type = "string", editable = false, filterable = false },
            new { name = "version", type = "string", editable = false, filterable = false } },
        capabilities = new { rangeRead = false, readSnapshot = true, snapshotRequired = true,
            recursiveListing = false, wholeCatalogListing = true, wholeObjectBuffering = true, objectSizeLimit = "unknown",
            publication = "unavailable", replacement = new string[0],
            listingConsistency = "fresh catalog, ordinal name order, offset cursor" } });
    return;
}
if (!new[] { "stat", "list", "read.acquire", "read", "read.begin", "read.status", "read.close" }.Contains(op))
    throw ferryError("INVALID_REQUEST", "Unsupported plugin operation: " + op);
var location = a["location"] as Newtonsoft.Json.Linq.JObject;
string assemblyId = location == null ? null : location.Value<string>("assemblyId");
if (op != "list" && String.IsNullOrEmpty(assemblyId))
    throw ferryError("INVALID_REQUEST", "The exact catalog assemblyId is required.");
if (location != null && location.Properties().Any(p => p.Name != "assemblyId"))
    throw ferryError("INVALID_REQUEST", "Server reference locations contain only assemblyId.");
if (op == "list" && !String.IsNullOrEmpty(assemblyId))
    throw ferryError("INVALID_REQUEST", "List the flat catalog without an assembly location.");
Func<Newtonsoft.Json.Linq.JObject[]> catalog = () =>
{
    Newtonsoft.Json.Linq.JObject[] entries = null;
    this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
        entries = svc.GetAvailableReferences("Assemblies").Select(row =>
            Newtonsoft.Json.Linq.JObject.FromObject(row)).ToArray());
    if (entries == null || entries.Any(row => String.IsNullOrEmpty(row.Value<string>("Name"))))
        throw ferryError("INTEGRITY", "The reference catalog returned an invalid identifier.");
    return entries.OrderBy(row => row.Value<string>("Name"), StringComparer.Ordinal).ToArray();
};
Func<Newtonsoft.Json.Linq.JObject, object> info = row =>
{
    var metadata = new Newtonsoft.Json.Linq.JObject();
    foreach (var field in row.Properties())
    {
        if (!(field.Value is Newtonsoft.Json.Linq.JValue))
            throw ferryError("INTEGRITY", "Unexpected non-scalar reference metadata.");
        metadata[char.ToLowerInvariant(field.Name[0]) + field.Name.Substring(1)] = field.Value.DeepClone();
    }
    return new { location = new { assemblyId = row.Value<string>("Name") }, kind = "file",
        fileName = row.Value<string>("FileName"), contentType = (string)null,
        byteLength = (long?)null, revision = (string)null,
        createdAt = (DateTime?)null, modifiedAt = (DateTime?)null,
        createdBy = (string)null, modifiedBy = (string)null, provider = metadata };
};
if (op == "list")
{
    int pageSize = a.Value<int?>("pageSize") ?? 0;
    if (pageSize < 1) throw ferryError("INVALID_REQUEST", "A positive pageSize is required.");
    if (a.Value<bool?>("recursive") == true)
        throw ferryError("INVALID_REQUEST", "Server references are a flat catalog.");
    string kind = a.Value<string>("kind") ?? "both";
    if (kind != "file" && kind != "directory" && kind != "both")
        throw ferryError("INVALID_REQUEST", "Invalid file kind filter.");
    string nameContains = a.Value<string>("nameContains") ?? "";
    // The cursor carries a hash of the filter, so a page cannot continue a different listing.
    string binding = sha(System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(new { kind, nameContains })));
    int offset = 0;
    string cursor = a.Value<string>("cursor") ?? "";
    if (cursor.Length > 0)
    {
        int split = cursor.LastIndexOf(':');
        if (split < 0 || !Int32.TryParse(cursor.Substring(split + 1), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out offset) || offset < 0)
            throw ferryError("INVALID_REQUEST", "Invalid reference catalog cursor; restart the listing.");
        if (cursor.Substring(0, split) != binding) throw ferryError("CONFLICT", "Listing cursor arguments changed.");
    }
    var matches = catalog().Where(row => kind != "directory" &&
        (row.Value<string>("FileName") ?? "").IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0);
    var selected = matches.Skip(offset).Take(pageSize==Int32.MaxValue?pageSize:pageSize+1).ToArray();
    var page=selected.Take(pageSize).Select(info).ToArray();
    respond(new { files = page, nextCursor = selected.Length > pageSize ?
        binding + ":" + (offset + page.Length).ToString(System.Globalization.CultureInfo.InvariantCulture) : null });
    return;
}
if (op == "stat")
{
    if (a.Value<bool?>("validateOnly") == true)
        throw ferryError("INVALID_REQUEST", "Server reference publication is unavailable.");
    var entry = catalog().SingleOrDefault(row => row.Value<string>("Name") == assemblyId);
    respond(entry == null ? (object)new { exists = false } : new { exists = true, file = info(entry) });
    return;
}
Guid snapshotId;
if (!Guid.TryParse(a.Value<string>("snapshotId"), out snapshotId) || snapshotId == Guid.Empty)
    throw ferryError("INVALID_REQUEST", "A snapshotId is required; call read.begin before reading ranges.");
long offsetBytes = a.Value<long?>("offset") ?? -1;
int length = a.Value<int?>("length") ?? -1;
if (op == "read" && (offsetBytes < 0 || length < 1))
    throw ferryError("INVALID_REQUEST", "Read offset must be nonnegative and length must be positive.");
var directory = new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData,
    String.Join("/", "FerryServerReferences", Session.CompanyID, snapshotId.ToString("N")));
Func<string, Ice.Customization.Sandbox.FilePath> path = leaf =>
    new Ice.Customization.Sandbox.FilePath(directory, leaf);
Func<string, Newtonsoft.Json.Linq.JObject> loadState = leaf =>
{
    var state = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
        Sandbox.IO.File.ReadAllText(path(leaf)), new Newtonsoft.Json.JsonSerializerSettings {
            DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
    var claimed = state.Value<string>("stateHash");
    state.Remove("stateHash");
    if (claimed != sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None))) ||
        state.Value<string>("snapshotId") != snapshotId.ToString("N") ||
        state.Value<string>("company") != Session.CompanyID || state.Value<string>("user") != Session.UserID)
        throw ferryError("INTEGRITY", "Reference snapshot state is corrupt or inaccessible.");
    if (state["location"]?.Value<string>("assemblyId") != assemblyId)
        throw ferryError("CONFLICT", "Reference snapshot belongs to another assembly.");
    return state;
};
Action<string, Newtonsoft.Json.Linq.JObject> saveState = (leaf, state) =>
{
    var saved = (Newtonsoft.Json.Linq.JObject)state.DeepClone();
    saved["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(saved.ToString(Newtonsoft.Json.Formatting.None)));
    Sandbox.IO.File.WriteAllText(path(leaf), saved.ToString(Newtonsoft.Json.Formatting.None));
};
if (op == "read.begin") Sandbox.IO.Directory.CreateDirectory(directory);
else if (!Sandbox.IO.Directory.Exists(directory))
{
    if (op == "read.close") { respond(new { closed = true }); return; }
    throw ferryError("NOT_FOUND", "Reference snapshot not found.");
}
// Serialize creation, reads and closure. Cleanup also works after an interrupted begin.
// Let the shared typed boundary distinguish actual lock conflicts from other I/O failures.
// The stable lock, owner and closing receipts stay after close, as in FileTransfer.
// Never unlink a coordination lock that another request can still open.
using (var snapshotLock = Sandbox.IO.File.Open(path("writer.lock"),
    System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
{
    if (Sandbox.IO.File.Exists(path("owner.json"))) loadState("owner.json");
    if (op == "read.close")
    {
        var allowed = new[] { "content.partial", "state.json", "owner.json", "closing.json", "writer.lock" };
        if (Sandbox.IO.Directory.GetDirectories(directory).Any() || Sandbox.IO.Directory.GetFiles(directory).Any(file =>
            !allowed.Contains(System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/')), StringComparer.Ordinal)))
            throw ferryError("RECOVERY_REQUIRED", "Unknown snapshot resources prevent cleanup.");
        // A begin interrupted before its owner record still gets a receipt bound to this caller.
        if (!Sandbox.IO.File.Exists(path("owner.json")))
            saveState("owner.json", new Newtonsoft.Json.Linq.JObject {
                ["snapshotId"] = snapshotId.ToString("N"), ["location"] = new Newtonsoft.Json.Linq.JObject { ["assemblyId"] = assemblyId },
                ["company"] = Session.CompanyID, ["user"] = Session.UserID, ["revision"] = null });
        // Rewrite the closing receipt on every retry, so a torn checkpoint heals from the owner.
        saveState("closing.json", loadState("owner.json"));
        loadState("closing.json"); // Read back: throws if the closing receipt did not land intact.
        foreach (var leaf in new[] { "content.partial", "state.json" })
            if (Sandbox.IO.File.Exists(path(leaf))) Sandbox.IO.File.Delete(path(leaf));
        respond(new { closed = true }); return;
    }
    else if (op == "read.begin")
    {
        // A delayed begin retry must not recreate a snapshot the caller already closed.
        if (Sandbox.IO.File.Exists(path("closing.json")))
            throw ferryError("CONFLICT", "Reference snapshot is closed; begin a new snapshot ID.");
        if (Sandbox.IO.File.Exists(path("state.json")))
        {
            var existing = loadState("state.json");
            using (var content = Sandbox.IO.File.OpenRead(path("content.partial")))
                if (content.Length != existing.Value<long>("byteLength"))
                    throw ferryError("INTEGRITY", "Reference snapshot length changed.");
            respond(existing); return;
        }
        var state = new Newtonsoft.Json.Linq.JObject {
            ["snapshotId"] = snapshotId.ToString("N"), ["location"] = new Newtonsoft.Json.Linq.JObject { ["assemblyId"] = assemblyId },
            ["company"] = Session.CompanyID, ["user"] = Session.UserID, ["revision"] = null };
        saveState("owner.json", state);
        if (!catalog().Any(row => row.Value<string>("Name") == assemblyId))
            throw ferryError("NOT_FOUND", "Assembly identifier is absent from the reference catalog.");
        byte[] bytes = null;
        this.CallService<Ice.Contracts.EcfToolsSvcContract>(svc => bytes = svc.GetAssemblyBytes(assemblyId));
        // GetAssemblyBytes returns a whole byte[] (REST returnObj is Base64), or null when unavailable.
        if (bytes == null || bytes.Length == 0)
            throw ferryError("REFERENCE_UNAVAILABLE", "The assembly is listed, but GetAssemblyBytes returned no content.");
        if (Sandbox.IO.File.Exists(path("content.partial"))) Sandbox.IO.File.Delete(path("content.partial"));
        using (var content = Sandbox.IO.File.Open(path("content.partial"), System.IO.FileMode.CreateNew,
            System.IO.FileAccess.Write, System.IO.FileShare.None))
        { content.Write(bytes, 0, bytes.Length); content.Flush(); }
        state["byteLength"] = (long)bytes.Length;
        state["contentSha256"] = sha(bytes);
        saveState("state.json", state);
        respond(state); return;
    }
    else
    {
        if (!Sandbox.IO.File.Exists(path("state.json"))) throw ferryError("NOT_FOUND", "Reference snapshot is incomplete or closed.");
        var state = loadState("state.json");
        if(op=="read.status") {
            using(var content=Sandbox.IO.File.OpenRead(path("content.partial")))
                if(content.Length!=state.Value<long>("byteLength"))throw ferryError("INTEGRITY","Snapshot length changed.");
            respond(state);return;
        }
        if(op=="read.acquire"){nativeCapabilities=snapshotCopy(()=>Sandbox.IO.File.OpenRead(path("content.partial")),state.Value<long>("byteLength"),state.Value<string>("contentSha256"));return;}
        byte[] part;
        long total;
        using (var content = Sandbox.IO.File.OpenRead(path("content.partial")))
        {
            total = content.Length;
            if (total != state.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Reference snapshot length changed.");
            int count = (int)Math.Min((long)length, total - Math.Min(offsetBytes, total));
            part = new byte[count];
            if (count > 0) content.Seek(offsetBytes, System.IO.SeekOrigin.Begin);
            for (int received = 0; received < count;)
            {
                int n = content.Read(part, received, count - received);
                if (n <= 0) throw ferryError("INTEGRITY", "Short reference snapshot read.");
                received += n;
            }
        }
        oBase64 = Convert.ToBase64String(part);
        respond(new { offset = offsetBytes, bytesRead = part.Length, byteLength = total,
            sha256 = sha(part), contentSha256 = state.Value<string>("contentSha256"),
            revision = (string)null, location = new { assemblyId } });
        return;
    }
}
