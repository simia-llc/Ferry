// FerryPlugin_FileStore - Epicor Function custom-code body (Kind 2).
// Signature: iOperation, iArguments, iBase64 -> oResult, oBase64 (all String).
// References: Newtonsoft.Json.dll; ICE.FileStore (Updatable).
// Use the ServerFolder/string constructor shared by older and newer Sandbox hosts.
Ice.Customization.Sandbox.FilePath sandboxPath(Ice.Customization.Sandbox.ServerFolder root, params string[] segments)
{
    return new Ice.Customization.Sandbox.FilePath(root, String.Join("/", segments));
}
Func<string, string, Exception> ferryError = (code, message) =>
{
    if (String.IsNullOrEmpty(code) || !System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z][A-Z0-9_]*$")) code = "OPERATION_FAILED";
    var error = new Ice.BLException(message);
    error.Data["Ferry.v1.Code"] = code;
    error.Data["Ferry.v1.Retryable"] = false;
    error.Data["Ferry.v1.Uncertain"] = code == "PUBLICATION_UNCERTAIN";
    return error;
};
oResult = ""; oBase64 = "";
if (iArguments == null) throw ferryError("INVALID_REQUEST", "Ferry arguments are required.");
if (!String.IsNullOrEmpty(iBase64)) throw ferryError("INVALID_REQUEST", "FileStore plugin does not accept inline file bytes.");
var a = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(iArguments,
    new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
if (a == null) throw ferryError("INVALID_REQUEST", "FileStore arguments must be an object.");
var op = iOperation ?? "";
Func<byte[], string> sha = bytes => { using (var d = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(d.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); };
Func<string, bool> goodHash = value => value != null && System.Text.RegularExpressions.Regex.IsMatch(value, "^[a-f0-9]{64}$");
Action<object> respond = value => oResult = Newtonsoft.Json.JsonConvert.SerializeObject(value);
Func<Newtonsoft.Json.Linq.JObject, bool, Newtonsoft.Json.Linq.JObject> checkLocation = (value, publishing) =>
{
    if (value == null) throw ferryError("INVALID_REQUEST", "FileStore location is required.");
    string id = value.Value<string>("id") ?? "", name = value.Value<string>("fileName") ?? "";
    Guid parsed;
    if (id.Length > 0 && (!Guid.TryParse(id, out parsed) || parsed == Guid.Empty)) throw ferryError("INVALID_REQUEST", "Invalid FileStore ID.");
    if (name.Any(c => char.IsControl(c) || c == '/' || c == '\\')) throw ferryError("INVALID_REQUEST", "Invalid FileStore filename.");
    if (publishing && name.Length == 0) throw ferryError("INVALID_REQUEST", "FileStore filename is required for publication.");
    if (!publishing && id.Length == 0 && name.Length == 0) throw ferryError("INVALID_REQUEST", "FileStore ID or filename is required.");
    string foreign = value.Value<string>("foreignSysRowID") ?? "";
    if (foreign.Length > 0 && (!Guid.TryParse(foreign, out parsed) || parsed == Guid.Empty)) throw ferryError("INVALID_REQUEST", "Invalid foreignSysRowID.");
    return value;
};
// Row security codes. "" and "SEC000" are open, so ordinary rows need no service call.
// Any other code is decided by the Epicor FileStore service, which enforces SecCode for the caller.
// One decision per distinct code per Function call; a refused probe denies every row with that code.
var secCodeDecisions = new System.Collections.Generic.Dictionary<string, Exception>(StringComparer.OrdinalIgnoreCase);
Func<string, bool> openSecCode = code => String.IsNullOrWhiteSpace(code) || String.Equals(code.Trim(), "SEC000", StringComparison.OrdinalIgnoreCase);
Func<Guid, string, bool> secCodeAllows = (rowId, code) =>
{
    if (openSecCode(code)) return true;
    Exception refusal;
    if (!secCodeDecisions.TryGetValue(code.Trim(), out refusal))
    {
        // The probe reads this row through FileStoreSvc. Any refusal fails closed; its message is kept for diagnosis.
        try { this.CallService<Ice.Contracts.FileStoreSvcContract>(svc => { string probeName; svc.ReadAllBytes(rowId, out probeName); }); }
        catch (Exception failure) { refusal = failure; }
        secCodeDecisions[code.Trim()] = refusal;
    }
    return refusal == null;
};
Action<Guid, string> requireSecCode = (rowId, code) =>
{
    if (secCodeAllows(rowId, code)) return;
    var denied = ferryError("ACCESS_DENIED", "This FileStore row's security code does not admit the caller.");
    denied.Data["Ferry.v1.EpicorMessage"] = secCodeDecisions[code.Trim()].Message;
    throw denied;
};
Func<Newtonsoft.Json.Linq.JObject, Ice.Tables.FileStore> resolveRow = value =>
{
    checkLocation(value, false);
    var idText = value.Value<string>("id") ?? "";
    if (idText.Length > 0)
    {
        var id = Guid.Parse(idText);
        return Db.FileStore.FirstOrDefault(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID && r.SysRowID == id);
    }
    var name = value.Value<string>("fileName");
    var schema = value.Value<string>("relatedToSchemaName") ?? "";
    var table = value.Value<string>("relatedToTable") ?? "";
    var foreign = value.Value<string>("foreignSysRowID") ?? "";
    var foreignId = foreign.Length == 0 ? Guid.Empty : Guid.Parse(foreign);
    var rows = Db.FileStore.Where(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID &&
        r.FileName == name && (r.RelatedToSchemaName ?? "") == schema && (r.RelatedToTable ?? "") == table &&
        r.ForeignSysRowID == foreignId).Take(2).ToList();
    if (rows.Count > 1) throw ferryError("INVALID_REQUEST", "Ambiguous FileStore location; use exact ID.");
    return rows.Count == 0 ? null : rows[0];
};
// Every row a caller selects passes its security code check before any read or change.
Func<Newtonsoft.Json.Linq.JObject, Ice.Tables.FileStore> resolve = value =>
{
    var found = resolveRow(value);
    if (found != null) requireSecCode(found.SysRowID, found.SecCode);
    return found;
};
// Any signed-in user can call this Function directly, so writes to an existing row never rely on the
// database context alone. Delete and content replacement go through the Epicor FileStore service as the
// caller, which applies the Epicor rules. Name and association changes have no service equivalent;
// they need only the row's security code, like every other operation.
Func<Exception, Exception> nativeRefusal = failure =>
{
    var refused = ferryError("ACCESS_DENIED", "The Epicor FileStore service refused this change.");
    refused.Data["Ferry.v1.EpicorMessage"] = failure.Message;
    return refused;
};
if (op == "describe")
{
    respond(new {
        contractVersion = 1, name = "Epicor FileStore", operations = new[] { "stat", "read.request.acquire", "read.acquire", "read", "read.begin", "read.status", "read.close", "publish", "reconcile", "list", "list.aggregate", "updateMetadata", "delete", "rename" },
        operationEffects = new[] {
            new { operation = "stat", effect = "read" }, new { operation = "list", effect = "read" }, new { operation = "list.aggregate", effect = "read" },
            new { operation = "read", effect = "read" }, new { operation = "read.status", effect = "read" },
            new { operation = "read.request.acquire", effect = "ownedState" }, new { operation = "read.acquire", effect = "ownedState" },
            new { operation = "read.begin", effect = "ownedState" }, new { operation = "read.close", effect = "ownedState" },
            new { operation = "publish", effect = "publication" }, new { operation = "reconcile", effect = "ownedState" },
            new { operation = "updateMetadata", effect = "nativeMutation" }, new { operation = "delete", effect = "nativeMutation" }, new { operation = "rename", effect = "nativeMutation" }
        },
        locationFields = new object[] {
            new { name = "id", type = "guid", required = false },
            new { name = "fileName", type = "string", required = false },
            new { name = "fileType", type = "string", required = false },
            new { name = "expectedRevision", type = "string", required = false },
            new { name = "relatedToSchemaName", type = "string", required = false },
            new { name = "relatedToTable", type = "string", required = false },
            new { name = "foreignSysRowID", type = "guid", required = false }
        }, metadataFields = new object[] {
            new { name = "category", type = "string", editable = true, filterable = true },
            new { name = "fileType", type = "string", editable = true, filterable = false },
            new { name = "secCode", type = "string", editable = false, filterable = false },
            new { name = "relatedToSchemaName", type = "string", editable = true, filterable = true },
            new { name = "relatedToTable", type = "string", editable = true, filterable = true },
            new { name = "foreignSysRowID", type = "guid", editable = true, filterable = true }
        },
        enums = new {}, capabilities = new { rangeRead = false, readSnapshot = true, recursiveListing = false, publication = "whole-object",
            // The Epicor FileStore service stamps UTC whatever the server's zone (12.2), and this plugin does too.
            // Rows written in the server's local time can't be told apart.
            recordedClockOffsetMinutes = 0,
            wholeObjectBuffering = true, objectSizeLimit = "unknown", replacement = new[] { "fail", "replace" } }
    });
    return;
}
__FILESTORE_AGGREGATE__
var location = op == "list" ? null : checkLocation(a["location"] as Newtonsoft.Json.Linq.JObject, op == "publish" || a.Value<bool?>("validateOnly") == true);
// A native request-owned snapshot: no disk resource or recovery identity.
if(op=="read.request.acquire"){
 var row=resolve(location);if(row==null)throw ferryError("NOT_FOUND","FileStore row not found.");
 byte[] requestContent=(byte[])(row.Content??new byte[0]).Clone();long length=requestContent.LongLength;string digest=sha(requestContent);
 string readerUser=Session.UserID,readerCompany=Session.CompanyID,readerTenant=Convert.ToString(Session.TenantID);bool released=false;
 Action check=()=>{if(released||Session.UserID!=readerUser||Session.CompanyID!=readerCompany||Convert.ToString(Session.TenantID)!=readerTenant)throw ferryError("ACCESS_DENIED","Request snapshot is released or belongs to another caller.");};
 var data=snapshotCopy(()=>{check();return new System.IO.MemoryStream(requestContent,false);},length,digest);
 var copy=(Func<System.IO.Stream,Action<long>,long>)data.Tables["SnapshotCopy"].Rows[0]["Copy"];
 data.Tables["SnapshotCopy"].Rows[0]["Copy"]=(Func<System.IO.Stream,Action<long>,long>)((destination,progress)=>{check();long copied=copy(destination,n=>{check();progress?.Invoke(n);check();});check();return copied;});
 var facts=data.Tables.Add("RequestSnapshot");facts.Columns.Add("SourceId",typeof(string));facts.Columns.Add("Revision",typeof(string));facts.Columns.Add("Release",typeof(object));
 Action release=()=>{check();released=true;requestContent=null;};facts.Rows.Add(row.SysRowID.ToString(),Convert.ToBase64String(row.SysRevID??new byte[0]),release);
 nativeCapabilities=data;return;
}
Func<Ice.Tables.FileStore, object> fileInfo = row => new {
    location = new { id = row.SysRowID.ToString() }, kind = "file", fileName = row.FileName,
    contentType = (string)null,
    byteLength = (long)(row.Content == null ? 0 : row.Content.Length), revision = Convert.ToBase64String(row.SysRevID ?? new byte[0]),
    createdAt = row.CreatedOn, modifiedAt = row.ModifiedOn,
    createdBy = row.CreatedBy, modifiedBy = row.ModifiedBy,
    provider = new { category = row.Category, fileType = row.FileType, secCode = row.SecCode,
        relatedToSchemaName = row.RelatedToSchemaName, relatedToTable = row.RelatedToTable,
        foreignSysRowID = row.ForeignSysRowID == Guid.Empty ? "" : row.ForeignSysRowID.ToString() }
};
Func<Guid, string, Ice.Customization.Sandbox.FilePath> snapshotPath = (id, leaf) =>
    sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerryStorage", Session.CompanyID, id.ToString("N"), leaf);
var cacheUser = sha(System.Text.Encoding.UTF8.GetBytes(Session.UserID));
Func<Guid, string, Ice.Customization.Sandbox.FilePath> cachePath = (id, leaf) =>
    sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerryStorageCache", Session.CompanyID, cacheUser, id.ToString("N"), leaf);
Action pruneExpiredCache = () =>
{
    var root = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerryStorageCache", Session.CompanyID, cacheUser);
    if (!Sandbox.IO.Directory.Exists(root)) return;
    foreach (var directory in Sandbox.IO.Directory.GetDirectories(root))
    {
        var name = System.IO.Path.GetFileName(directory.Subpath.TrimEnd('/', '\\'));
        Guid id;
        if (!Guid.TryParseExact(name, "N", out id)) continue;
        var stateFile = cachePath(id, "state.json");
        if (!Sandbox.IO.File.Exists(stateFile)) continue;
        try
        {
            using (var cacheLock = Sandbox.IO.File.Open(cachePath(id, "writer.lock"),
                System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
            {
                if (!Sandbox.IO.File.Exists(stateFile)) continue;
                var state = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
                    Sandbox.IO.File.ReadAllText(stateFile), new Newtonsoft.Json.JsonSerializerSettings {
                        DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
                DateTime last;
                int retention = state.Value<int?>("retentionMinutes") ?? -1;
                if (state.Value<string>("company") != Session.CompanyID ||
                    state.Value<string>("user") != Session.UserID ||
                    state.Value<string>("sourceId") != id.ToString() || retention < 0 ||
                    !DateTime.TryParse(state.Value<string>("lastAccessUtc"),
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out last) ||
                    last > DateTime.UtcNow || (DateTime.UtcNow - last).TotalMinutes < retention) continue;
                var contentFile = cachePath(id, "content.partial");
                if (Sandbox.IO.File.Exists(contentFile)) Sandbox.IO.File.Delete(contentFile);
                Sandbox.IO.File.Delete(stateFile);
                return; // Bound cleanup work to one expired cache per plugin call.
            }
        }
        catch { continue; } // Cache maintenance never blocks the requested operation.
    }
};
if (op == "rename")
{
    if ((a.Value<string>("namePolicy") ?? "") != "provider") throw ferryError("UNSUPPORTED_POLICY", "FileStore rename requires provider duplicate-name semantics.");
    if (String.IsNullOrEmpty(location.Value<string>("id"))) throw ferryError("INVALID_REQUEST", "Rename requires an exact FileStore ID.");
    var renameName = a.Value<string>("newName");
    if (String.IsNullOrEmpty(renameName) || renameName.Any(c => Char.IsControl(c) || c == '/' || c == '\\')) throw ferryError("INVALID_REQUEST", "Invalid FileStore name.");
    var renameRow = resolve(location);
    if (renameRow == null) throw ferryError("NOT_FOUND", "FileStore row not found.");
    if (String.IsNullOrEmpty(a.Value<string>("expectedRevision")) || a.Value<string>("expectedRevision") != Convert.ToBase64String(renameRow.SysRevID ?? new byte[0])) throw ferryError("CONFLICT", "Expected FileStore revision required.");
    if (renameRow.FileName == renameName) { respond(new { renamed = false, noOp = true, location, revision = Convert.ToBase64String(renameRow.SysRevID ?? new byte[0]) }); return; }
    renameRow.FileName = renameName; renameRow.ModifiedBy = Session.UserID; renameRow.ModifiedOn = DateTime.UtcNow; bridgeNativeEffectInvoked = true; Db.SaveChanges();
    respond(new { renamed = true, location, revision = Convert.ToBase64String(renameRow.SysRevID ?? new byte[0]), conditionEnforcement = "observedPrecheck" }); return;
}
// Only independent range reads use this cache. Snapshot and metadata operations
// must not scan unrelated cache history on their critical path.
if (op == "read" && String.IsNullOrEmpty(a.Value<string>("snapshotId"))) pruneExpiredCache();
Func<Guid, string, Newtonsoft.Json.Linq.JObject> snapshotRecord = (id, leaf) =>
{
    var statePath = snapshotPath(id, leaf);
    if (!Sandbox.IO.File.Exists(statePath)) throw ferryError("NOT_FOUND", "FileStore read snapshot not found.");
    var state = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
        Sandbox.IO.File.ReadAllText(statePath), new Newtonsoft.Json.JsonSerializerSettings {
            DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
    var claimed = state.Value<string>("stateHash") ?? "";
    state.Remove("stateHash");
    if (claimed != sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None))) ||
        state.Value<string>("snapshotId") != id.ToString("N") ||
        state.Value<string>("company") != Session.CompanyID || state.Value<string>("user") != Session.UserID)
        throw ferryError("INTEGRITY", "FileStore read snapshot is corrupt or inaccessible.");
    return state;
};
Func<Guid, Newtonsoft.Json.Linq.JObject> snapshotState = id => snapshotRecord(id, "state.json");
// Filename identity: the exact filename and association tuple that resolve uses.
Func<string, string, string, Guid, string> sourceNameKey = (fileName, schema, table, foreign) =>
    Newtonsoft.Json.JsonConvert.SerializeObject(new[] { fileName ?? "", schema ?? "", table ?? "", foreign == Guid.Empty ? "" : foreign.ToString() });
Func<Newtonsoft.Json.Linq.JObject, string> locationNameKey = value =>
{
    string foreignText = value.Value<string>("foreignSysRowID") ?? "";
    return sourceNameKey(value.Value<string>("fileName"), value.Value<string>("relatedToSchemaName"),
        value.Value<string>("relatedToTable"), foreignText.Length == 0 ? Guid.Empty : Guid.Parse(foreignText));
};
// A snapshot records its row ID and filename identity, so later calls can use either form.
Func<Newtonsoft.Json.Linq.JObject, bool> snapshotMatchesSource = state => {
    Guid sourceId;
    if (Guid.TryParse(location.Value<string>("id"), out sourceId)) return sourceId.ToString() == state.Value<string>("sourceId");
    return state.Value<string>("sourceName") != null && state.Value<string>("sourceName") == locationNameKey(location);
};
Action<Guid> removeClosedSnapshot = id =>
{
    var directory = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerryStorage", Session.CompanyID, id.ToString("N"));
    var receipts = new[] { "closing.json", "owner.json", "writer.lock" };
    // closing.json without content means read.close finished; owner.json alone is a begin still in progress.
    Func<bool> isClosed = () =>
    {
        if (Sandbox.IO.Directory.GetDirectories(directory).Any()) return false;
        var leaves = Sandbox.IO.Directory.GetFiles(directory).Select(file =>
            System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/'))).ToArray();
        return leaves.Contains("closing.json") && leaves.All(leaf => receipts.Contains(leaf, StringComparer.Ordinal));
    };
    if (!isClosed()) return;
    using (var writer = Sandbox.IO.File.Open(snapshotPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate,
        System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
    {
        if (!isClosed()) return;
        // closing.json goes last: interrupted here, the next sweep still recognizes a closed snapshot.
        if (Sandbox.IO.File.Exists(snapshotPath(id, "owner.json"))) Sandbox.IO.File.Delete(snapshotPath(id, "owner.json"));
        Sandbox.IO.File.Delete(snapshotPath(id, "closing.json"));
    }
    Sandbox.IO.File.Delete(snapshotPath(id, "writer.lock"));
    Sandbox.IO.Directory.Delete(directory);
};
// Runs before a publication, as in Sandbox, so ordinary reads do not pay for the scan.
Action pruneClosedSnapshots = () =>
{
    try
    {
        var snapshotRoot = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData, "FerryStorage", Session.CompanyID);
        if (!Sandbox.IO.Directory.Exists(snapshotRoot)) return;
        foreach (var candidate in Sandbox.IO.Directory.GetDirectories(snapshotRoot))
        {
            Guid closedId;
            if (!Guid.TryParseExact(System.IO.Path.GetFileName(candidate.Subpath.TrimEnd('/', '\\')), "N", out closedId)) continue;
            try { removeClosedSnapshot(closedId); }
            catch (System.IO.IOException) { } // Another request holds it; a later sweep tries again.
        }
    }
    catch { } // Maintenance must not deny a valid publication.
};
if (op == "read.status")
{
    Guid snapshotId;
    if (!Guid.TryParse(a.Value<string>("snapshotId"), out snapshotId) || snapshotId == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable read snapshot GUID is required.");
    var snapshot = snapshotState(snapshotId);
    if (!snapshotMatchesSource(snapshot))
        throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
    using (var contentStream = Sandbox.IO.File.OpenRead(snapshotPath(snapshotId, "content.partial")))
        if (contentStream.Length != snapshot.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot length changed.");
    respond(snapshot); return;
}
if (op == "read.begin")
{
    Guid snapshotId;
    if (!Guid.TryParse(a.Value<string>("snapshotId"), out snapshotId) || snapshotId == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable read snapshot GUID is required.");
    var directory = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerryStorage", Session.CompanyID, snapshotId.ToString("N"));
    // A missing row creates no snapshot resources. The check repeats under the lock.
    if (!Sandbox.IO.Directory.Exists(directory) && resolve(location) == null) throw ferryError("NOT_FOUND", "FileStore row not found.");
    Sandbox.IO.Directory.CreateDirectory(directory);
    using (var lockFile = Sandbox.IO.File.Open(snapshotPath(snapshotId, "writer.lock"),
        System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
    {
        if (Sandbox.IO.File.Exists(snapshotPath(snapshotId, "owner.json"))) {
            var owner = snapshotRecord(snapshotId, "owner.json");
            if (!snapshotMatchesSource(owner)) throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
        }
        if (Sandbox.IO.File.Exists(snapshotPath(snapshotId, "closing.json")))
            throw ferryError("CONFLICT", "Read snapshot is closing or closed; retain its identity for cleanup.");
        if (Sandbox.IO.File.Exists(snapshotPath(snapshotId, "state.json")))
        {
            var existing = snapshotState(snapshotId);
            if (!snapshotMatchesSource(existing) ||
                !Sandbox.IO.File.Exists(snapshotPath(snapshotId, "content.partial")))
                throw ferryError("CONFLICT", "Read snapshot belongs to another source or its bytes are missing.");
            respond(existing); return;
        }
        var row = resolve(location);
        if (row == null) throw ferryError("NOT_FOUND", "FileStore row not found.");
        // A filename request keeps its own text; an ID request records the row's filename tuple.
        string sourceName = String.IsNullOrEmpty(location.Value<string>("id")) ? locationNameKey(location) :
            sourceNameKey(row.FileName, row.RelatedToSchemaName, row.RelatedToTable, row.ForeignSysRowID);
        if (!Sandbox.IO.File.Exists(snapshotPath(snapshotId, "owner.json"))) {
            if (Sandbox.IO.Directory.GetDirectories(directory).Any() || Sandbox.IO.Directory.GetFiles(directory).Any(file =>
                System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/')) != "writer.lock"))
                throw ferryError("RECOVERY_REQUIRED", "Unowned snapshot resources must be preserved.");
            var owner = new Newtonsoft.Json.Linq.JObject {
                ["snapshotId"] = snapshotId.ToString("N"), ["sourceId"] = row.SysRowID.ToString(), ["sourceName"] = sourceName,
                ["company"] = Session.CompanyID, ["user"] = Session.UserID };
            owner["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(owner.ToString(Newtonsoft.Json.Formatting.None)));
            Sandbox.IO.File.WriteAllText(snapshotPath(snapshotId, "owner.json"), owner.ToString(Newtonsoft.Json.Formatting.None));
        }
        // A retried begin must capture the owner's row, even when a filename now resolves elsewhere.
        var admitted = snapshotRecord(snapshotId, "owner.json");
        if (admitted.Value<string>("sourceId") != row.SysRowID.ToString()) throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
        sourceName = admitted.Value<string>("sourceName") ?? sourceName;
        var bytes = row.Content ?? new byte[0]; // FileStore's native whole-object boundary.
        var snapshotContentPath = snapshotPath(snapshotId, "content.partial");
        if (Sandbox.IO.File.Exists(snapshotContentPath)) Sandbox.IO.File.Delete(snapshotContentPath); // No snapshot state was acknowledged.
        using (var stream = Sandbox.IO.File.Open(snapshotContentPath, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write))
        { stream.Write(bytes, 0, bytes.Length); stream.Flush(); }
        var state = new Newtonsoft.Json.Linq.JObject {
            ["snapshotId"] = snapshotId.ToString("N"), ["sourceId"] = row.SysRowID.ToString(), ["sourceName"] = sourceName,
            ["company"] = Session.CompanyID, ["user"] = Session.UserID,
            ["byteLength"] = (long)bytes.Length, ["contentSha256"] = sha(bytes),
            ["revision"] = Convert.ToBase64String(row.SysRevID ?? new byte[0]) };
        state["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None)));
        Sandbox.IO.File.WriteAllText(snapshotPath(snapshotId, "state.json"), state.ToString(Newtonsoft.Json.Formatting.None));
        respond(state); return;
    }
}
if (op == "read.close")
{
    Guid snapshotId;
    if (!Guid.TryParse(a.Value<string>("snapshotId"), out snapshotId) || snapshotId == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable read snapshot GUID is required.");
    var directory = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerryStorage", Session.CompanyID, snapshotId.ToString("N"));
    if (!Sandbox.IO.Directory.Exists(directory)) { respond(new { closed = true }); return; }
    // The stable writer and ownership/closing receipts remain after payload
    // cleanup. Never unlink a coordination lock while another request can open it.
    bool unowned = false;
    using (var closeLock = Sandbox.IO.File.Open(snapshotPath(snapshotId, "writer.lock"),
        System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
    {
        // No owner or state: a begin stopped before admission, or a sweep stopped after removing the owner.
        if (!Sandbox.IO.File.Exists(snapshotPath(snapshotId, "owner.json")) && !Sandbox.IO.File.Exists(snapshotPath(snapshotId, "state.json")))
        {
            if (Sandbox.IO.Directory.GetDirectories(directory).Any() || Sandbox.IO.Directory.GetFiles(directory).Any(file =>
                !new[] { "writer.lock", "closing.json" }.Contains(System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/')), StringComparer.Ordinal)))
                throw ferryError("RECOVERY_REQUIRED", "Unknown snapshot resources prevent cleanup.");
            if (Sandbox.IO.File.Exists(snapshotPath(snapshotId, "closing.json")))
            {
                // A closing receipt still binds its caller and source.
                if (!snapshotMatchesSource(snapshotRecord(snapshotId, "closing.json"))) throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
                Sandbox.IO.File.Delete(snapshotPath(snapshotId, "closing.json"));
            }
            unowned = true;
        }
        else
        {
            var state = snapshotRecord(snapshotId, Sandbox.IO.File.Exists(snapshotPath(snapshotId, "owner.json")) ? "owner.json" : "state.json");
            if (!snapshotMatchesSource(state)) throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
            var allowed = new[] { "content.partial", "state.json", "owner.json", "closing.json", "writer.lock" };
            if (Sandbox.IO.Directory.GetDirectories(directory).Any() || Sandbox.IO.Directory.GetFiles(directory).Any(file =>
                !allowed.Contains(System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/')), StringComparer.Ordinal)))
                throw ferryError("RECOVERY_REQUIRED", "Unknown snapshot resources prevent cleanup.");
            if (!Sandbox.IO.File.Exists(snapshotPath(snapshotId, "owner.json"))) {
                state["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None)));
                Sandbox.IO.File.WriteAllText(snapshotPath(snapshotId, "owner.json"), state.ToString(Newtonsoft.Json.Formatting.None));
            }
            state = snapshotRecord(snapshotId, "owner.json");
            // Retry a torn closing checkpoint from the intact immutable owner.
            state["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None)));
            Sandbox.IO.File.WriteAllText(snapshotPath(snapshotId, "closing.json"), state.ToString(Newtonsoft.Json.Formatting.None));
            snapshotRecord(snapshotId, "closing.json"); // Read back: throws if the closing receipt did not land intact.
            foreach (var leaf in new[] { "content.partial", "state.json" }) {
                var child = snapshotPath(snapshotId, leaf);
                if (Sandbox.IO.File.Exists(child)) Sandbox.IO.File.Delete(child);
            }
        }
    }
    if (unowned)
    {
        // Delete the lock only after release. A lock another request holds cannot be deleted, so it stays.
        try { Sandbox.IO.File.Delete(snapshotPath(snapshotId, "writer.lock")); Sandbox.IO.Directory.Delete(directory); }
        catch (System.IO.IOException) { }
    }
    respond(new { closed = true }); return;
}

if (op == "stat")
{
    if (a.Value<bool?>("validateOnly") == true)
    {
        if (a.Value<string>("onExists") == "replace")
        {
            if (String.IsNullOrEmpty(location.Value<string>("id"))) throw ferryError("INVALID_REQUEST", "Replacement requires exact FileStore ID.");
            var current = resolve(location);
            if (current == null) throw ferryError("INVALID_REQUEST", "FileStore replacement target disappeared.");
            var revision = location.Value<string>("expectedRevision");
            if (String.IsNullOrEmpty(revision)) throw ferryError("INVALID_REQUEST", "Replacement requires the FileStore revision from stat.");
            if (revision != Convert.ToBase64String(current.SysRevID ?? new byte[0])) throw ferryError("CONFLICT", "FileStore revision changed.");
        }
        respond(new { valid = true }); return;
    }
    var metadataQuery = Db.FileStore.Where(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID);
    var lookupId = location.Value<string>("id") ?? "";
    if (lookupId.Length > 0)
    {
        var exactId = Guid.Parse(lookupId);
        metadataQuery = metadataQuery.Where(r => r.SysRowID == exactId);
    }
    else
    {
        var lookupName = location.Value<string>("fileName");
        var lookupSchema = location.Value<string>("relatedToSchemaName") ?? "";
        var lookupTable = location.Value<string>("relatedToTable") ?? "";
        var foreignText = location.Value<string>("foreignSysRowID") ?? "";
        var foreignKey = foreignText.Length == 0 ? Guid.Empty : Guid.Parse(foreignText);
        metadataQuery = metadataQuery.Where(r => r.FileName == lookupName &&
            (r.RelatedToSchemaName ?? "") == lookupSchema && (r.RelatedToTable ?? "") == lookupTable &&
            r.ForeignSysRowID == foreignKey);
    }
    var metadataRows = metadataQuery.Take(2).Select(r => new {
        r.SysRowID, r.FileName, r.SysRevID, r.CreatedOn, r.ModifiedOn,
        r.CreatedBy, r.ModifiedBy, r.Category, r.FileType, r.SecCode,
        r.RelatedToSchemaName, r.RelatedToTable, r.ForeignSysRowID,
        SizeBytes = (r.Content == null ? (long?)null : (long?)r.Content.Length)
    }).ToList();
    if (metadataRows.Count > 1) throw ferryError("INVALID_REQUEST", "Ambiguous FileStore location; use exact ID.");
    if (metadataRows.Count == 0) { respond(new { exists = false }); return; }
    var metadata = metadataRows[0];
    requireSecCode(metadata.SysRowID, metadata.SecCode);
    respond(new { exists = true, file = new {
        location = new { id = metadata.SysRowID.ToString() }, kind = "file", fileName = metadata.FileName,
        contentType = (string)null, byteLength = metadata.SizeBytes ?? 0L,
        revision = Convert.ToBase64String(metadata.SysRevID ?? new byte[0]),
        createdAt = metadata.CreatedOn, modifiedAt = metadata.ModifiedOn,
        createdBy = metadata.CreatedBy, modifiedBy = metadata.ModifiedBy,
        provider = new { category = metadata.Category, fileType = metadata.FileType, secCode = metadata.SecCode,
            relatedToSchemaName = metadata.RelatedToSchemaName, relatedToTable = metadata.RelatedToTable,
            foreignSysRowID = metadata.ForeignSysRowID == Guid.Empty ? "" : metadata.ForeignSysRowID.ToString() }
    } });
    return;
}
if (op == "list")
{
    int pageSize = a.Value<int?>("pageSize") ?? 0;
    if (pageSize < 1) throw ferryError("INVALID_REQUEST", "A positive pageSize is required.");
    string kind = a.Value<string>("kind") ?? "both";
    if (kind != "file" && kind != "directory" && kind != "both")
        throw ferryError("INVALID_REQUEST", "Invalid file kind filter.");
    string nameContains = a.Value<string>("nameContains") ?? "";
    if (kind == "directory")
    { respond(new { files = new object[0], nextCursor = (string)null }); return; }
    string cursorText = a.Value<string>("cursor") ?? "";
    int offset = 0;
    if (cursorText.Length > 0 && (!Int32.TryParse(cursorText, out offset) || offset < 0))
        throw ferryError("INVALID_REQUEST", "Invalid FileStore cursor.");
    string prefix = a.Value<string>("fileNamePrefix") ?? "";
    string category = a.Value<string>("category");
    string schema = a.Value<string>("relatedToSchemaName");
    string table = a.Value<string>("relatedToTable");
    string foreignText = a.Value<string>("foreignSysRowID") ?? "";
    Guid foreign = Guid.Empty;
    if (foreignText.Length > 0 && (!Guid.TryParse(foreignText, out foreign) || foreign == Guid.Empty))
        throw ferryError("INVALID_REQUEST", "Invalid foreignSysRowID filter.");
    var query = Db.FileStore.Where(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID);
    if (prefix.Length > 0) query = query.Where(r => r.FileName.StartsWith(prefix));
    if (nameContains.Length > 0)
    {
        string needle = nameContains.ToLowerInvariant();
        query = query.Where(r => r.FileName.ToLower().Contains(needle));
    }
    if (category != null) query = query.Where(r => r.Category == category);
    if (schema != null) query = query.Where(r => r.RelatedToSchemaName == schema);
    if (table != null) query = query.Where(r => r.RelatedToTable == table);
    if (foreignText.Length > 0) query = query.Where(r => r.ForeignSysRowID == foreign);
    var rows = query.OrderBy(r => r.SysRowID).Skip(offset).Take(pageSize)
        .Select(r => new { r.SysRowID, r.FileName, r.SysRevID, r.CreatedOn, r.ModifiedOn,
            r.CreatedBy, r.ModifiedBy, r.Category, r.FileType, r.SecCode,
            r.RelatedToSchemaName, r.RelatedToTable, r.ForeignSysRowID,
            SizeBytes = (r.Content == null ? (long?)null : (long?)r.Content.Length) }).ToList();
    bool hasMore = rows.Count == pageSize && query.OrderBy(r => r.SysRowID).Skip(offset + rows.Count).Take(1).Any();
    // A row the caller may not use is left out silently. The cursor still counts it, so paging neither repeats nor skips rows.
    respond(new { files = rows.Where(r => secCodeAllows(r.SysRowID, r.SecCode)).Select(r => new {
        location = new { id = r.SysRowID.ToString() }, kind = "file", fileName = r.FileName,
        contentType = (string)null,
        byteLength = r.SizeBytes ?? 0L, revision = Convert.ToBase64String(r.SysRevID ?? new byte[0]),
        createdAt = r.CreatedOn, modifiedAt = r.ModifiedOn, createdBy = r.CreatedBy, modifiedBy = r.ModifiedBy,
        provider = new { category = r.Category, fileType = r.FileType, secCode = r.SecCode,
            relatedToSchemaName = r.RelatedToSchemaName, relatedToTable = r.RelatedToTable,
            foreignSysRowID = r.ForeignSysRowID == Guid.Empty ? "" : r.ForeignSysRowID.ToString() }
    }).ToArray(), nextCursor = hasMore ? (offset + rows.Count).ToString() : null });
    return;
}
if (op == "updateMetadata")
{
    string id = location.Value<string>("id") ?? "";
    if (id.Length == 0) throw ferryError("INVALID_REQUEST", "Exact FileStore ID is required for metadata update.");
    var patch = a["patch"] as Newtonsoft.Json.Linq.JObject;
    if (patch == null || !patch.Properties().Any()) throw ferryError("INVALID_REQUEST", "A metadata patch is required.");
    var row = resolve(location);
    if (row == null) throw ferryError("NOT_FOUND", "FileStore row not found.");
    if (a.Value<string>("expectedRevision") != Convert.ToBase64String(row.SysRevID ?? new byte[0])) throw ferryError("CONFLICT", "FileStore revision changed.");
    foreach (var property in patch.Properties())
    {
        if (property.Name != "fileName" && property.Name != "provider") throw ferryError("INVALID_REQUEST", "Unknown common metadata field.");
    }
    string revisedName = null;
    if (patch.Property("fileName") != null)
    {
        if (patch["fileName"].Type != Newtonsoft.Json.Linq.JTokenType.String) throw ferryError("INVALID_REQUEST", "Filename must be a string.");
        revisedName = patch.Value<string>("fileName") ?? "";
        checkLocation(new Newtonsoft.Json.Linq.JObject { ["id"] = id, ["fileName"] = revisedName }, true);
    }
    var provider = patch["provider"] as Newtonsoft.Json.Linq.JObject;
    if (patch.Property("provider") != null && provider == null) throw ferryError("INVALID_REQUEST", "Invalid provider metadata.");
    // Validate the entire patch before touching an EF tracked entity. A failed
    // request must not leave an earlier property change for a later SaveChanges.
    if (provider != null) foreach (var property in provider.Properties())
    {
        if (!new[] { "category", "fileType", "relatedToSchemaName", "relatedToTable", "foreignSysRowID" }.Contains(property.Name)) throw ferryError("INVALID_REQUEST", "Unsupported FileStore metadata field.");
        if (property.Value.Type != Newtonsoft.Json.Linq.JTokenType.String && property.Value.Type != Newtonsoft.Json.Linq.JTokenType.Null) throw ferryError("INVALID_REQUEST", "FileStore metadata values must be strings or null.");
        if (property.Name == "foreignSysRowID") {
            string foreignValue = (string)property.Value ?? ""; Guid foreignId;
            if (foreignValue.Length > 0 && (!Guid.TryParse(foreignValue, out foreignId) || foreignId == Guid.Empty)) throw ferryError("INVALID_REQUEST", "Invalid foreignSysRowID.");
        }
    }
    if (revisedName != null) row.FileName = revisedName;
    if (provider != null) foreach (var property in provider.Properties())
    {
        switch (property.Name)
        {
            case "category": row.Category = (string)property.Value ?? ""; break;
            case "fileType": row.FileType = (string)property.Value ?? ""; break;
            case "relatedToSchemaName": row.RelatedToSchemaName = (string)property.Value ?? ""; break;
            case "relatedToTable": row.RelatedToTable = (string)property.Value ?? ""; break;
            case "foreignSysRowID":
                var value = (string)property.Value ?? ""; Guid parsed = Guid.Empty;
                if (value.Length > 0 && (!Guid.TryParse(value, out parsed) || parsed == Guid.Empty)) throw ferryError("INVALID_REQUEST", "Invalid foreignSysRowID.");
                row.ForeignSysRowID = value.Length == 0 ? Guid.Empty : parsed; break;
            default: throw ferryError("INVALID_REQUEST", "Unsupported FileStore metadata field.");
        }
    }
    row.ModifiedBy = Session.UserID; row.ModifiedOn = DateTime.UtcNow; bridgeNativeEffectInvoked = true; Db.SaveChanges();
    respond(new { file = fileInfo(row) }); return;
}
if (op == "read" || op == "read.acquire")
{
    if(op=="read.acquire"&&String.IsNullOrEmpty(a.Value<string>("snapshotId")))throw ferryError("INVALID_REQUEST","Snapshot required for native acquisition.");
    long offset = a.Value<long?>("offset") ?? -1;
    int length = a.Value<int?>("length") ?? -1;
    if (op != "read.acquire" && (offset < 0 || length < 1)) throw ferryError("INVALID_REQUEST", "Invalid FileStore read range.");
    int cacheMinutes = a.Value<int?>("cacheMinutes") ?? 5;
    if (cacheMinutes < 0) throw ferryError("INVALID_REQUEST", "cacheMinutes cannot be negative.");
    var snapshotText = a.Value<string>("snapshotId") ?? "";
    if (snapshotText.Length > 0)
    {
        Guid readSnapshotId;
        if (!Guid.TryParse(snapshotText, out readSnapshotId) || readSnapshotId == Guid.Empty)
            throw ferryError("INVALID_REQUEST", "Invalid FileStore read snapshot ID.");
        var snapshot = snapshotState(readSnapshotId);
        if (!snapshotMatchesSource(snapshot))
            throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
        if(op=="read.acquire"){nativeCapabilities=snapshotCopy(()=>Sandbox.IO.File.OpenRead(snapshotPath(readSnapshotId,"content.partial")),snapshot.Value<long>("byteLength"),snapshot.Value<string>("contentSha256"));return;}
        long total = snapshot.Value<long>("byteLength");
        int snapshotCount = (int)Math.Max(0L, Math.Min((long)length, total - Math.Min(offset, total)));
        var snapshotPart = new byte[snapshotCount];
        using (var stream = Sandbox.IO.File.OpenRead(snapshotPath(readSnapshotId, "content.partial")))
        {
            if (stream.Length != total) throw ferryError("INTEGRITY", "Read snapshot length changed.");
            stream.Seek(offset, System.IO.SeekOrigin.Begin);
            int got = 0;
            while (got < snapshotCount)
            {
                int read = stream.Read(snapshotPart, got, snapshotCount - got);
                if (read <= 0) throw ferryError("INTEGRITY", "Short FileStore snapshot read.");
                got += read;
            }
        }
        oBase64 = Convert.ToBase64String(snapshotPart);
        respond(new { offset, byteLength = total, bytesRead = snapshotCount, sha256 = sha(snapshotPart),
            contentSha256 = snapshot.Value<string>("contentSha256"), revision = snapshot.Value<string>("revision"),
            location = new { id = snapshot.Value<string>("sourceId") } });
        return;
    }
    var exactText = location.Value<string>("id") ?? "";
    if (exactText.Length > 0 && cacheMinutes > 0)
    {
        var exactId = Guid.Parse(exactText);
        var metadata = Db.FileStore.Where(r => r.TenantID == Session.TenantID &&
            r.Company == Session.CompanyID && r.SysRowID == exactId)
            .Select(r => new { r.SysRowID, r.SysRevID, r.SecCode,
                SizeBytes = r.Content == null ? (long?)null : (long?)r.Content.Length }).FirstOrDefault();
        if (metadata == null) throw ferryError("NOT_FOUND", "FileStore row not found.");
        requireSecCode(metadata.SysRowID, metadata.SecCode);
        var currentRevision = Convert.ToBase64String(metadata.SysRevID ?? new byte[0]);
        var currentLength = metadata.SizeBytes ?? 0L;
        var cacheDirectory = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
            "FerryStorageCache", Session.CompanyID, cacheUser, exactId.ToString("N"));
        Sandbox.IO.Directory.CreateDirectory(cacheDirectory);
        var lockFile = cachePath(exactId, "writer.lock");
        var stateFile = cachePath(exactId, "state.json");
        var contentFile = cachePath(exactId, "content.partial");
        // Returns the cache record when it matches the current row and has not expired, otherwise null.
        Func<Newtonsoft.Json.Linq.JObject> currentCache = () =>
        {
            Newtonsoft.Json.Linq.JObject record = null;
            if (Sandbox.IO.File.Exists(stateFile) && Sandbox.IO.File.Exists(contentFile))
            {
                try
                {
                    record = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
                        Sandbox.IO.File.ReadAllText(stateFile), new Newtonsoft.Json.JsonSerializerSettings {
                            DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
                }
                catch { record = null; }
            }
            DateTime lastAccess;
            bool reusable = record != null && record.Value<string>("company") == Session.CompanyID &&
                record.Value<string>("user") == Session.UserID &&
                record.Value<string>("sourceId") == exactId.ToString() &&
                record.Value<string>("revision") == currentRevision &&
                record.Value<long?>("byteLength") == currentLength &&
                DateTime.TryParse(record.Value<string>("lastAccessUtc"),
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out lastAccess) &&
                lastAccess <= DateTime.UtcNow &&
                (DateTime.UtcNow - lastAccess).TotalMinutes < cacheMinutes;
            if (reusable)
            {
                using (var check = Sandbox.IO.File.OpenRead(contentFile))
                    reusable = check.Length == currentLength;
            }
            return reusable ? record : null;
        };
        int rangeCount = (int)Math.Max(0L, Math.Min((long)length,
            currentLength - Math.Min(offset, currentLength)));
        Func<byte[]> cachedRange = () =>
        {
            var rangeBytes = new byte[rangeCount];
            using (var input = Sandbox.IO.File.OpenRead(contentFile))
            {
                input.Seek(offset, System.IO.SeekOrigin.Begin);
                int received = 0;
                while (received < rangeCount)
                {
                    int n = input.Read(rangeBytes, received, rangeCount - received);
                    if (n <= 0) throw ferryError("INTEGRITY", "Short FileStore cache read.");
                    received += n;
                }
            }
            return rangeBytes;
        };
        Newtonsoft.Json.Linq.JObject cached;
        byte[] range = null;
        // Readers of a current cache share the lock, so same-user range reads run together.
        // A rebuild takes it exclusively, so no reader can see a partly written cache.
        using (var sharedLock = Sandbox.IO.File.Open(lockFile,
            System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.Read, System.IO.FileShare.Read))
        {
            cached = currentCache();
            if (cached != null)
            {
                range = cachedRange();
                // Refresh the idle time by atomic replacement. Another reader can block it; that only shortens retention.
                cached["lastAccessUtc"] = DateTime.UtcNow.ToString("o");
                cached["retentionMinutes"] = cacheMinutes;
                var refreshed = cachePath(exactId, "state." + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    Sandbox.IO.File.WriteAllText(refreshed, cached.ToString(Newtonsoft.Json.Formatting.None));
                    Sandbox.IO.File.Move(refreshed, stateFile, true);
                }
                catch (Exception refreshFailure) when (refreshFailure is System.IO.IOException || refreshFailure is UnauthorizedAccessException)
                {
                    try { if (Sandbox.IO.File.Exists(refreshed)) Sandbox.IO.File.Delete(refreshed); }
                    catch (Exception) { } // The prune pass does not need this temporary; it holds no content.
                }
            }
        }
        if (cached == null)
        {
            using (var cacheLock = Sandbox.IO.File.Open(lockFile,
                System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
            {
                cached = currentCache();
                if (cached == null)
                {
                    if (Sandbox.IO.File.Exists(stateFile)) Sandbox.IO.File.Delete(stateFile);
                    if (Sandbox.IO.File.Exists(contentFile)) Sandbox.IO.File.Delete(contentFile);
                    var source = Db.FileStore.FirstOrDefault(r => r.TenantID == Session.TenantID &&
                        r.Company == Session.CompanyID && r.SysRowID == exactId);
                    if (source == null) throw ferryError("NOT_FOUND", "FileStore row not found.");
                    if (Convert.ToBase64String(source.SysRevID ?? new byte[0]) != currentRevision)
                        throw ferryError("CONFLICT", "FileStore revision changed during read; retry.");
                    var sourceBytes = source.Content ?? new byte[0]; // Native FileStore whole-object boundary.
                    using (var output = Sandbox.IO.File.Open(contentFile,
                        System.IO.FileMode.CreateNew, System.IO.FileAccess.Write))
                    { output.Write(sourceBytes, 0, sourceBytes.Length); output.Flush(); }
                    cached = new Newtonsoft.Json.Linq.JObject {
                        ["company"] = Session.CompanyID, ["user"] = Session.UserID,
                        ["sourceId"] = exactId.ToString(), ["revision"] = currentRevision,
                        ["byteLength"] = (long)sourceBytes.Length, ["contentSha256"] = sha(sourceBytes) };
                }
                cached["lastAccessUtc"] = DateTime.UtcNow.ToString("o");
                cached["retentionMinutes"] = cacheMinutes;
                Sandbox.IO.File.WriteAllText(stateFile, cached.ToString(Newtonsoft.Json.Formatting.None));
                range = cachedRange();
            }
        }
        oBase64 = Convert.ToBase64String(range);
        respond(new { offset, byteLength = currentLength, bytesRead = rangeCount,
            sha256 = sha(range), contentSha256 = cached.Value<string>("contentSha256"),
            revision = currentRevision, location = new { id = exactId.ToString() } });
        return;
    }
    var row = resolve(location);
    if (row == null) throw ferryError("NOT_FOUND", "FileStore row not found.");
    var bytes = row.Content ?? new byte[0];
    var count = (int)Math.Max(0L, Math.Min((long)length, (long)bytes.Length - Math.Min(offset, (long)bytes.Length)));
    var part = new byte[count];
    if (count > 0) Buffer.BlockCopy(bytes, (int)offset, part, 0, count);
    oBase64 = Convert.ToBase64String(part);
    respond(new { offset, byteLength = (long)bytes.Length, bytesRead = count, sha256 = sha(part),
        contentSha256 = sha(bytes), revision = Convert.ToBase64String(row.SysRevID ?? new byte[0]), location = new { id = row.SysRowID.ToString() } });
    return;
}
if (op == "delete")
{
    var id = location.Value<string>("id") ?? "";
    if (id.Length == 0) throw ferryError("INVALID_REQUEST", "Exact FileStore ID is required for delete.");
    // Guarded delete: the caller may name the revision and the content (length and SHA-256 together) it expects.
    // Both are checked here, in the same call and just before the delete, but not in one database step with it.
    var expectedByteLength = a.Value<long?>("expectedByteLength");
    var expectedSha256 = (a.Value<string>("expectedSha256") ?? "").ToLowerInvariant();
    if (expectedByteLength.HasValue != (expectedSha256.Length > 0) || expectedByteLength < 0 || expectedSha256.Length > 0 && !goodHash(expectedSha256))
        throw ferryError("INVALID_REQUEST", "A guarded delete names the expected length and SHA-256 together.");
    var row = resolve(location);
    if (row == null) { respond(new { deleted = false }); return; }
    var expectedRevision = a.Value<string>("expectedRevision");
    if (expectedRevision != null && expectedRevision != Convert.ToBase64String(row.SysRevID ?? new byte[0]))
        throw ferryError("CONFLICT", "FileStore revision changed.");
    if (expectedByteLength.HasValue)
    {
        var current = row.Content ?? new byte[0];
        if (current.LongLength != expectedByteLength.Value || sha(current) != expectedSha256)
            throw ferryError("CONFLICT", "FileStore content changed.");
    }
    var deleteId = row.SysRowID;
    bridgeNativeEffectInvoked = true;
    Exception deleteFailure = null;
    try { this.CallService<Ice.Contracts.FileStoreSvcContract>(svc => svc.Delete(deleteId)); }
    catch (Exception failure) { deleteFailure = failure; }
    // Decide from the row itself: a refusal leaves it in place, and a reply lost after commit does not.
    var stillThere = Db.FileStore.Where(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID && r.SysRowID == deleteId).Select(r => r.SysRowID).Any();
    if (stillThere && deleteFailure != null) { bridgeNativeEffectInvoked = false; throw nativeRefusal(deleteFailure); } // Re-read: certainly not deleted.
    if (stillThere) throw ferryError("INTEGRITY", "FileStore row is still present after delete.");
    respond(new { deleted = true, id });
    return;
}
Func<Ice.Tables.FileStore, bool> matchesCreationTarget = row =>
    row.FileName == location.Value<string>("fileName") &&
    (row.RelatedToSchemaName ?? "") == (location.Value<string>("relatedToSchemaName") ?? "") &&
    (row.RelatedToTable ?? "") == (location.Value<string>("relatedToTable") ?? "") &&
    (row.FileType ?? "") == (location.Value<string>("fileType") ?? "") &&
    row.ForeignSysRowID == (String.IsNullOrEmpty(location.Value<string>("foreignSysRowID")) ? Guid.Empty : Guid.Parse(location.Value<string>("foreignSysRowID")));
if (op == "reconcile")
{
    var reconcileOperationText = a.Value<string>("operationId") ?? "";
    Guid reconcileOperationId;
    if (!Guid.TryParse(reconcileOperationText, out reconcileOperationId) || reconcileOperationId == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable operation GUID is required.");
    var reconcileOnExists = a.Value<string>("onExists") ?? "fail";
    var reconcileHash = a.Value<string>("sha256") ?? "";
    var reconcileLength = a.Value<long?>("byteLength") ?? -1;
    if (!goodHash(reconcileHash) || reconcileLength < 0) throw ferryError("INVALID_REQUEST", "Invalid reconciliation facts.");
    Ice.Tables.FileStore reconcileCandidate = null;
    if (reconcileOnExists == "fail")
    {
        var reconcileMarker = "Ferry." + reconcileOperationId.ToString("N");
        var reconcileRows = Db.FileStore.Where(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID && r.Category == reconcileMarker).Take(2).ToList();
        if (reconcileRows.Count > 1) { respond(new { status = "unknown" }); return; }
        // Marker absence alone cannot prove that a prior write never committed: a
        // later delete or metadata edit can remove the marker.
        if (reconcileRows.Count == 0)
        {
            // Fail policy never replaces, and it refuses while any row holds the same name and association.
            // One such row with other bytes means this create did not land. A deleted and replaced result is indistinguishable.
            var reconcileSchema = location.Value<string>("relatedToSchemaName") ?? "";
            var reconcileTable = location.Value<string>("relatedToTable") ?? "";
            var reconcileForeignText = location.Value<string>("foreignSysRowID") ?? "";
            var reconcileForeignId = reconcileForeignText.Length == 0 ? Guid.Empty : Guid.Parse(reconcileForeignText);
            var reconcileName = location.Value<string>("fileName");
            var occupants = Db.FileStore.Where(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID && r.FileName == reconcileName &&
                (r.RelatedToSchemaName ?? "") == reconcileSchema && (r.RelatedToTable ?? "") == reconcileTable &&
                r.ForeignSysRowID == reconcileForeignId).Take(2).ToList();
            if (occupants.Count == 1)
            {
                var occupantContent = occupants[0].Content ?? new byte[0];
                if (occupantContent.LongLength != reconcileLength || sha(occupantContent) != reconcileHash)
                { respond(new { status = "notCommitted" }); return; }
            }
            // No occupant, several occupants, or an occupant with the staged bytes and no marker cannot be attributed.
            respond(new { status = "unknown" }); return;
        }
        reconcileCandidate = reconcileRows[0];
        if (!matchesCreationTarget(reconcileCandidate)) { respond(new { status = "unknown" }); return; }
    }
    else if (reconcileOnExists == "replace")
    {
        if (String.IsNullOrEmpty(location.Value<string>("id")) ||
            String.IsNullOrEmpty(location.Value<string>("expectedRevision")))
            throw ferryError("INVALID_REQUEST", "Replacement reconciliation requires exact ID and expected revision.");
        reconcileCandidate = resolve(location);
        if (reconcileCandidate == null) { respond(new { status = "unknown" }); return; }
        if (reconcileCandidate.FileName != location.Value<string>("fileName")) { respond(new { status = "unknown" }); return; }
        if (Convert.ToBase64String(reconcileCandidate.SysRevID ?? new byte[0]) == location.Value<string>("expectedRevision"))
        { respond(new { status = "notCommitted" }); return; }
    }
    else throw ferryError("INVALID_REQUEST", "Invalid replacement policy.");
    var reconcileContent = reconcileCandidate.Content ?? new byte[0];
    if (reconcileContent.LongLength != reconcileLength || sha(reconcileContent) != reconcileHash)
    { respond(new { status = "unknown" }); return; }
    respond(new { status = "complete", destination = new { location = new { id = reconcileCandidate.SysRowID.ToString() } },
        byteLength = reconcileContent.LongLength, sha256 = reconcileHash, destinationVerified = true,
        revision = Convert.ToBase64String(reconcileCandidate.SysRevID ?? new byte[0]),
        attribution = reconcileOnExists == "fail" ? "operationMarker" : "observedEquivalentState",
        verification = "FileStore row content SHA-256 readback" });
    return;
}
if (op != "publish") throw ferryError("INVALID_REQUEST", "Unknown Ferry FileStore operation.");
pruneClosedSnapshots();
var operationText = a.Value<string>("operationId") ?? "";
Guid operationId;
if (!Guid.TryParse(operationText, out operationId) || operationId == Guid.Empty) throw ferryError("INVALID_REQUEST", "A stable operation GUID is required.");
var onExists = a.Value<string>("onExists") ?? "fail";
if (onExists != "fail" && onExists != "replace") throw ferryError("INVALID_REQUEST", "Invalid replacement policy.");
long expectedLength = a.Value<long?>("byteLength") ?? -1;
string expectedHash = a.Value<string>("sha256") ?? "";
if (expectedLength < 0 || expectedLength > int.MaxValue || !goodHash(expectedHash))
    throw ferryError("INVALID_REQUEST", "FileStore publication length cannot be represented by a native byte array, or hash is invalid.");
var stagingRef = a.Value<string>("stagingRef") ?? "";
if (stagingRef != operationText) throw ferryError("INVALID_REQUEST", "Staging reference does not match the operation.");
var stage = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
    "Ferry", Session.CompanyID, operationId.ToString("N"), "data.partial");
if (!Sandbox.IO.File.Exists(stage)) throw ferryError("NOT_FOUND", "Ferry staging file was not found.");
byte[] content;
using (var stream = Sandbox.IO.File.OpenRead(stage))
{
    if (stream.Length != expectedLength) throw ferryError("INTEGRITY", "Ferry staging length mismatch.");
    content = new byte[(int)expectedLength];
    int got = 0;
    while (got < content.Length)
    {
        int n = stream.Read(content, got, content.Length - got);
        if (n <= 0) throw ferryError("INTEGRITY", "Short Ferry staging read.");
        got += n;
    }
}
if (sha(content) != expectedHash) throw ferryError("INTEGRITY", "Ferry staging SHA-256 mismatch.");
Ice.Tables.FileStore target = null;
string publishName = location.Value<string>("fileName");
string marker = "Ferry." + operationId.ToString("N");
if (onExists == "replace")
{
    if (String.IsNullOrEmpty(location.Value<string>("id"))) throw ferryError("INVALID_REQUEST", "Replacement requires exact FileStore ID.");
    target = resolve(location);
    if (target == null) throw ferryError("INVALID_REQUEST", "FileStore replacement target disappeared.");
    if (target.FileName != publishName) throw ferryError("INVALID_REQUEST", "FileStore replacement filename changed.");
    var expectedRevision = location.Value<string>("expectedRevision");
    if (String.IsNullOrEmpty(expectedRevision)) throw ferryError("INVALID_REQUEST", "Replacement requires the FileStore revision from stat.");
    if (expectedRevision != Convert.ToBase64String(target.SysRevID ?? new byte[0])) throw ferryError("CONFLICT", "FileStore revision changed.");
}
else
{
    var publishSchema = location.Value<string>("relatedToSchemaName") ?? "";
    var publishTable = location.Value<string>("relatedToTable") ?? "";
    var publishForeignText = location.Value<string>("foreignSysRowID") ?? "";
    var publishForeignId = publishForeignText.Length == 0 ? Guid.Empty : Guid.Parse(publishForeignText);
    var prior = Db.FileStore.Where(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID && r.Category == marker).Take(2).ToList();
    if (prior.Count > 1) throw ferryError("INVALID_REQUEST", "Duplicate FileStore operation marker.");
    if (prior.Count == 1)
    {
        target = prior[0];
        if (!matchesCreationTarget(target)) throw ferryError("CONFLICT", "FileStore operation identity conflict.");
    }
    else
    {
        var sameName = Db.FileStore.Any(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID && r.FileName == publishName &&
            (r.RelatedToSchemaName ?? "") == publishSchema &&
            (r.RelatedToTable ?? "") == publishTable &&
            r.ForeignSysRowID == publishForeignId);
        if (sameName) throw ferryError("CONFLICT", "FileStore target exists.");
        target = new Ice.Tables.FileStore {
            TenantID = Session.TenantID, Company = Session.CompanyID,
            FileName = publishName, Category = marker,
            FileType = location.Value<string>("fileType") ?? "", SecCode = "", Content = content, RelatedToSchemaName = publishSchema,
            RelatedToTable = publishTable,
            ForeignSysRowID = publishForeignId,
            CreatedBy = Session.UserID, ModifiedBy = Session.UserID, CreatedOn = DateTime.UtcNow, ModifiedOn = DateTime.UtcNow
        };
        Db.AddObject(target); bridgeNativeEffectInvoked = true; Db.SaveChanges();
    }
}
if (onExists == "replace" && sha(target.Content ?? new byte[0]) != expectedHash)
{
    // Through the service as the caller; it replaces only the bytes, so the row keeps its security code.
    var replaceId = target.SysRowID;
    bridgeNativeEffectInvoked = true;
    Exception replaceFailure = null;
    try { this.CallService<Ice.Contracts.FileStoreSvcContract>(svc => svc.WriteAllBytes(replaceId, content)); }
    catch (Exception failure) { replaceFailure = failure; }
    if (replaceFailure != null)
    {
        var current = Db.FileStore.Where(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID && r.SysRowID == replaceId).Select(r => r.Content).FirstOrDefault();
        // Re-read: the bytes did not change. A missing row stays uncertain (it may have been deleted meanwhile).
        if (current != null && sha(current) != expectedHash) { bridgeNativeEffectInvoked = false; throw nativeRefusal(replaceFailure); }
        if (current == null) throw nativeRefusal(replaceFailure);
    }
}
// Project scalar fields so EF cannot satisfy readback with the tracked entity.
var confirmed = Db.FileStore.Where(r => r.TenantID == Session.TenantID && r.Company == Session.CompanyID && r.SysRowID == target.SysRowID).Select(r => new { r.SysRowID, r.Content, r.SysRevID }).FirstOrDefault();
if (confirmed == null || sha(confirmed.Content ?? new byte[0]) != expectedHash) throw ferryError("INTEGRITY", "FileStore destination readback failed.");
respond(new { status = "complete", destination = new { location = new { id = confirmed.SysRowID.ToString() } },
    byteLength = (long)(confirmed.Content == null ? 0 : confirmed.Content.Length), sha256 = expectedHash,
    revision = Convert.ToBase64String(confirmed.SysRevID ?? new byte[0]),
    destinationVerified = true, verification = "FileStore row content SHA-256 readback" });
