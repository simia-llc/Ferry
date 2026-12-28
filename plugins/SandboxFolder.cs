// FerryPlugin_SandboxFolder — Epicor Function custom-code body (Kind 2).
// In-process core; the builder supplies Ferry's typed boundary and Silica acquisition adapters.
// References: Newtonsoft.Json.dll and Silica (contract 2).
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
// Native I/O messages can name a physical server path. Replace absolute paths before a message reaches the caller.
Func<string, string> withoutServerPath = text => text == null ? null : System.Text.RegularExpressions.Regex.Replace(text,
    @"'(?:[A-Za-z]:[\\/]|\\\\|/)[^']*'|(?<![\w'/])(?:[A-Za-z]:\\|\\\\)[^\s']+", "'(server path)'");
oResult = ""; oBase64 = "";
if (iArguments == null) throw ferryError("INVALID_REQUEST", "Sandbox folder arguments are required.");
if (!String.IsNullOrEmpty(iBase64)) throw ferryError("INVALID_REQUEST", "Sandbox folder plugin does not accept inline file bytes.");
var a = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(iArguments,
    new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
if (a == null) throw ferryError("INVALID_REQUEST", "Sandbox arguments must be an object.");
var op = iOperation ?? "";
Action<object> respond = value => oResult = Newtonsoft.Json.JsonConvert.SerializeObject(value);
// Acquire typed capabilities once for this Function invocation; never cache across requests.
var native = GetSilica();
var io = GetSilicaIO();
var reportedCleanup = new System.Collections.Generic.HashSet<Exception>();
Action<Func<IDisposable>, Action<IDisposable>, string> useOwned = (acquire, work, resource) =>
{
    try { io.UseOwned(acquire, work); }
    catch (Exception primary)
    {
        var failures = primary.Data["Silica.CleanupFailures"] as System.Collections.Generic.List<Exception>;
        if (failures != null)
        {
            var records = primary.Data["Ferry.v1.CleanupErrors"] as System.Data.DataTable;
            foreach (var secondary in failures)
            {
                if (!reportedCleanup.Add(secondary)) continue;
                if (records == null)
                {
                    records = new System.Data.DataTable("CleanupErrors");
                    foreach (var column in new[] { "Action", "Resource", "Code", "Message" }) records.Columns.Add(column, typeof(string));
                    primary.Data["Ferry.v1.CleanupErrors"] = records;
                }
                records.Rows.Add("dispose", resource, "IO_ERROR", withoutServerPath(secondary.Message));
            }
        }
        throw;
    }
};
Func<Ice.Customization.Sandbox.FilePath, long> fileLength = path =>
{
    long length = 0;
    useOwned(() => native.File.OpenRead(path), resource => length = ((System.IO.Stream)resource).Length, path.Subpath);
    return length;
};
Func<Ice.Customization.Sandbox.FilePath, Ice.Customization.Sandbox.FilePath, long> copyFile = (source, destination) =>
{
    long copied = 0;
    useOwned(() => native.File.OpenRead(source), input =>
        useOwned(() => native.File.Open(destination, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None), output =>
        {
            // long.MaxValue: copy to end of stream; no total-size limit is imposed.
            copied = io.Copy((System.IO.Stream)input, (System.IO.Stream)output, long.MaxValue, 65536);
            ((System.IO.Stream)output).Flush();
        }, destination.Subpath), source.Subpath);
    return copied;
};
Func<byte[], string> sha = bytes => { using (var d = System.Security.Cryptography.SHA256.Create())
    return BitConverter.ToString(d.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); };
Func<Ice.Customization.Sandbox.FilePath, string> fileHash = path =>
{
    string digest = null;
    using (var hash = System.Security.Cryptography.SHA256.Create())
        useOwned(() => native.File.OpenRead(path), resource =>
            digest = BitConverter.ToString(hash.ComputeHash((System.IO.Stream)resource)).Replace("-", "").ToLowerInvariant(), path.Subpath);
    return digest;
};
Func<string, Ice.Customization.Sandbox.ServerFolder> rootOf = name =>
{
    if (Enum.GetNames(typeof(Ice.Customization.Sandbox.ServerFolder))
        .Contains(name, StringComparer.Ordinal))
        return (Ice.Customization.Sandbox.ServerFolder)Enum.Parse(
            typeof(Ice.Customization.Sandbox.ServerFolder), name);
    throw ferryError("INVALID_REQUEST", "Unsupported Sandbox folder.");
};
Func<string, bool, string[]> partsOf = (value, allowRoot) =>
{
    if (value == null) throw ferryError("INVALID_REQUEST", "Sandbox path is required.");
    if (value.Length == 0) {
        if (allowRoot) return new string[0];
        throw ferryError("INVALID_REQUEST", "A file path is required.");
    }
    if (value[0] == '/' || value.IndexOf('\\') >= 0 || value.IndexOf(':') >= 0 ||
        value.Any(c => char.IsControl(c))) throw ferryError("INVALID_REQUEST", "Unsafe Sandbox path.");
    var parts = value.Split('/');
    // Windows ignores a trailing dot or space, so "FerrySandbox." opens FerrySandbox.
    if (parts.Any(part => part.Length == 0 || part == "." || part == ".." || part.EndsWith(".") || part.EndsWith(" ")))
        throw ferryError("INVALID_REQUEST", "Unsafe Sandbox path.");
    // A short 8.3 name such as FERRYS~1 can alias a protected root. Protected roots are top-level only.
    if (parts[0].IndexOf('~') >= 0) throw ferryError("INVALID_REQUEST", "Unsafe Sandbox path.");
    return parts;
};
// Publication journals and metadata live beside their selected root. Every UserData
// top-level name that starts with "Ferry" is reserved for Ferry host and provider state.
Func<string, string, bool> protectedRoot = (folder, leaf) =>
    new[] { "FerrySandbox", "FerrySandboxMetadata", "FerrySandboxMetadataOperations" }.Contains(leaf, StringComparer.OrdinalIgnoreCase) ||
    folder == "UserData" && leaf.StartsWith("Ferry", StringComparison.OrdinalIgnoreCase);
// The file system folds case, so sidecar identity folds case the same way.
Func<string, string, bool> samePath = (left, right) =>
    left != null && right != null && String.Equals(left.ToUpperInvariant(), right.ToUpperInvariant(), StringComparison.Ordinal);
// Returns the existing sidecar directory, or null. Sidecars written before case folding
// are keyed by the exact path; they stay in use while no case-folded directory exists.
Func<string, string, Ice.Customization.Sandbox.FilePath> metadataExisting = (folder, path) =>
{
    var folded = sandboxPath(rootOf(folder), "FerrySandboxMetadata", Session.CompanyID,
        sha(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
    if (native.Directory.Exists(folded)) return folded;
    if (path.ToUpperInvariant() == path) return null;
    var exact = sandboxPath(rootOf(folder), "FerrySandboxMetadata", Session.CompanyID,
        sha(System.Text.Encoding.UTF8.GetBytes(path)));
    return native.Directory.Exists(exact) ? exact : null;
};
Func<string, string, Ice.Customization.Sandbox.FilePath> metadataDirectory = (folder, path) =>
    metadataExisting(folder, path) ?? sandboxPath(rootOf(folder), "FerrySandboxMetadata", Session.CompanyID,
        sha(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
Func<string, string, Newtonsoft.Json.Linq.JObject> metadataFor = (folder, path) =>
{
    var directory = metadataExisting(folder, path);
    if (directory == null) return null;
    foreach (var candidate in native.Directory.GetFiles(directory)
        .Where(p => p.Subpath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(p => p.Subpath.Replace('\\', '/'), StringComparer.Ordinal))
    {
        try
        {
            var record = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(native.File.ReadAllText(candidate), new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
            if (record.Value<string>("folder") == folder && samePath(record.Value<string>("path"), path))
                return record;
        }
        catch (Newtonsoft.Json.JsonException) { } // Interrupted JSON is not a complete record; native access/I/O failures propagate.
    }
    return null;
};
// Private sidecar storage; callers use updateMetadata, never this persistence format.
Action<string, string, Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject>> changeMetadata = (folder, path, change) =>
{
    var directory = metadataDirectory(folder, path);
    native.Directory.CreateDirectory(directory);
    using (var writer = native.File.Open(new Ice.Customization.Sandbox.FilePath(directory, "writer.lock"),
        System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
    {
        var record = change(metadataFor(folder, path));
        if (record == null) return;
        var leaf = metadataNextLeaf(directory);
        var stateFile = new Ice.Customization.Sandbox.FilePath(directory, leaf);
        using (var output = native.File.Open(stateFile, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write))
        using (var textWriter = new System.IO.StreamWriter(output, new System.Text.UTF8Encoding(false)))
            textWriter.Write(record.ToString(Newtonsoft.Json.Formatting.None));
        foreach (var oldFile in native.Directory.GetFiles(directory))
            if (oldFile.Subpath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                oldFile.Subpath.Replace('\\', '/') != stateFile.Subpath.Replace('\\', '/'))
            {
                metadataRetainWitness(folder, path, metadataRawRecord(oldFile));
                native.File.Delete(oldFile);
            }
    }
};
Action<Newtonsoft.Json.Linq.JObject> recordPublication = state =>
{
    // Legacy receipts have no event time. Do not invent historical attribution.
    if (state.Value<string>("publishedAt") == null) return;
    changeMetadata(state.Value<string>("folder"), state.Value<string>("path"), old =>
    {
        if (old != null && (old.Value<string>("publicationId") == state.Value<string>("operationId") ||
            String.CompareOrdinal(old.Value<string>("publishedAt"), state.Value<string>("publishedAt")) > 0)) return null;
        return new Newtonsoft.Json.Linq.JObject {
            ["folder"] = state["folder"].DeepClone(), ["path"] = state["path"].DeepClone(),
            ["note"] = null, ["source"] = null,
            ["publicationId"] = state["operationId"].DeepClone(),
            ["publishedAt"] = state["publishedAt"].DeepClone(), ["publishedBy"] = state["user"].DeepClone(),
            ["publishedSha256"] = state["sha256"].DeepClone()
        };
    });
};
Func<Newtonsoft.Json.Linq.JObject, bool, Tuple<string, string, Ice.Customization.Sandbox.FilePath>> address =
    (value, allowRoot) =>
{
    if (value == null) throw ferryError("INVALID_REQUEST", "Sandbox location is required.");
    var name = value.Value<string>("folder") ?? "";
    var relative = value.Value<string>("path");
    var parts = partsOf(relative, allowRoot);
    if(parts.Length>0&&protectedRoot(name,parts[0]))throw ferryError("INVALID_REQUEST","This Sandbox path contains maintained Ferry state.");
    return Tuple.Create(name, relative, sandboxPath(rootOf(name), parts));
};
Func<string, string, long?, object> info = (folder, path, length) =>
{
    var metadata = length.HasValue ? metadataFor(folder, path) : null;
    return new {
        location = new { folder, path }, kind = length.HasValue ? "file" : "directory",
        fileName = path.Length == 0 ? "" : path.Substring(path.LastIndexOf('/') + 1),
        contentType = (string)null, byteLength = length,
        revision = (string)null, createdAt = (DateTime?)null, modifiedAt = (DateTime?)null,
        createdBy = (string)null, modifiedBy = (string)null,
        provider = new { note = metadata?.Value<string>("note"),
            source = metadata?.Value<string>("source"),
            publishedAt = metadata?.Value<string>("publishedAt"), publishedBy = metadata?.Value<string>("publishedBy"),
            publishedSha256 = metadata?.Value<string>("publishedSha256"),
            metadataUpdatedAt = metadata?.Value<string>("metadataUpdatedAt"), metadataUpdatedBy = metadata?.Value<string>("metadataUpdatedBy"),
            metadataOperationId = metadata?.Value<string>("metadataOperationId") }
    };
};
__SANDBOX_METADATA__
Func<Guid, string, Ice.Customization.Sandbox.FilePath> snapshotPath = (id, leaf) =>
    sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerrySandbox", Session.CompanyID, id.ToString("N"), leaf);
Func<Ice.Customization.Sandbox.ServerFolder, Guid, string, Ice.Customization.Sandbox.FilePath> journalPath =
    (folder, id, leaf) => sandboxPath(folder,
        "FerrySandbox", Session.CompanyID, id.ToString("N"), leaf);
Func<Ice.Customization.Sandbox.ServerFolder, Guid, Newtonsoft.Json.Linq.JObject> journalState = (folder, id) =>
{
    var stateFile = journalPath(folder, id, "publication.json");
    if (!native.File.Exists(stateFile)) return null;
    var state = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
        native.File.ReadAllText(stateFile), new Newtonsoft.Json.JsonSerializerSettings {
            DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
    var claimed = state.Value<string>("stateHash") ?? "";
    state.Remove("stateHash");
    if (claimed != sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None))) ||
        state.Value<string>("company") != Session.CompanyID ||
        state.Value<string>("user") != Session.UserID ||
        state.Value<string>("operationId") != id.ToString("N"))
        throw ferryError("INTEGRITY", "Sandbox publication journal is corrupt or inaccessible.");
    return state;
};
// A closed read snapshot keeps its receipts so that a late request finds it closed. The next sweep removes them.
// closing.json without a payload means read.close finished; owner.json alone would be a begin still in progress.
Action<Guid> removeClosedSnapshot = id =>
{
    var directory = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerrySandbox", Session.CompanyID, id.ToString("N"));
    var receipts =new[] { "closing.json", "owner.json", "writer.lock" };
    Func<bool> isClosed = () =>
    {
        if (native.Directory.GetDirectories(directory).Any()) return false;
        var leaves = native.Directory.GetFiles(directory).Select(file =>
            System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/'))).ToArray();
        return leaves.Contains("closing.json") && leaves.All(leaf => receipts.Contains(leaf, StringComparer.Ordinal));
    };
    if (!isClosed()) return;
    using (var writer = native.File.Open(snapshotPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate,
        System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
    {
        if (!isClosed()) return;
        // closing.json goes last: interrupted here, the next sweep still recognizes a closed snapshot.
        if (native.File.Exists(snapshotPath(id, "owner.json"))) native.File.Delete(snapshotPath(id, "owner.json"));
        native.File.Delete(snapshotPath(id, "closing.json"));
    }
    native.File.Delete(snapshotPath(id, "writer.lock"));
    native.Directory.Delete(directory);
};
// Runs before a publication, not before every request. Each check costs a round trip to the Epicor network share.
// Checking every closed snapshot on every Sandbox call would slow each call noticeably.
Action pruneCompletedJournal = () =>
{
    foreach (var folder in new[] { Ice.Customization.Sandbox.ServerFolder.UserData,
        Ice.Customization.Sandbox.ServerFolder.CompanyData })
    {
        try
        {
            var root = sandboxPath(folder, "FerrySandbox", Session.CompanyID);
            if (!native.Directory.Exists(root)) continue;
            foreach (var directory in native.Directory.GetDirectories(root))
            {
                var name = System.IO.Path.GetFileName(directory.Subpath.TrimEnd('/', '\\'));
                Guid id;
                if (!Guid.TryParseExact(name, "N", out id)) continue;
                var stateFile = journalPath(folder, id, "publication.json");
                if (!native.File.Exists(stateFile))
                {
                    if (folder != Ice.Customization.Sandbox.ServerFolder.UserData) continue;
                    try { removeClosedSnapshot(id); }
                    catch (System.IO.IOException) { } // Another request holds it; a later sweep tries again.
                    continue;
                }
                // The host still holds this operation's staging copy, so the publication may not be finished.
                var stage = sandboxPath(
                    Ice.Customization.Sandbox.ServerFolder.UserData,
                    "Ferry", Session.CompanyID, id.ToString("N"), "data.partial");
                if (native.File.Exists(stage)) continue;
                var lockFile = journalPath(folder, id, "writer.lock");
                try
                {
                    using (var writer = native.File.Open(lockFile, System.IO.FileMode.OpenOrCreate,
                        System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                    {
                        var state = journalState(folder, id);
                        if (state == null || state.Value<string>("status") != "complete" && state.Value<string>("status") != "notCommitted") continue;
                        var content = journalPath(folder, id, "data.partial");
                        if (native.File.Exists(content)) native.File.Delete(content);
                        native.File.Delete(stateFile);
                    }
                    if (native.File.Exists(lockFile)) native.File.Delete(lockFile);
                    if (native.Directory.Exists(directory)) native.Directory.Delete(directory);
                    return; // Bound cleanup to one completed publication per call.
                }
                catch { continue; } // Another caller or node may be using this journal.
            }
        }
        catch { continue; } // Maintenance must not deny a valid file request.
    }
};
Action<Ice.Customization.Sandbox.ServerFolder, Guid, Newtonsoft.Json.Linq.JObject> saveJournal = (folder, id, state) =>
{
    state.Remove("stateHash");
    state["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None)));
    native.File.WriteAllText(journalPath(folder, id, "publication.json"),
        state.ToString(Newtonsoft.Json.Formatting.None));
    state.Remove("stateHash");
};
Func<Guid, string, Newtonsoft.Json.Linq.JObject> snapshotRecord = (id, leaf) =>
{
    var stateFile = snapshotPath(id, leaf);
    if (!native.File.Exists(stateFile)) throw ferryError("NOT_FOUND", "Sandbox read snapshot not found.");
    var state = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
        native.File.ReadAllText(stateFile), new Newtonsoft.Json.JsonSerializerSettings {
            DateParseHandling = Newtonsoft.Json.DateParseHandling.None });
    var claimed = state.Value<string>("stateHash") ?? "";
    state.Remove("stateHash");
    if (claimed != sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None))) ||
        state.Value<string>("snapshotId") != id.ToString("N") ||
        state.Value<string>("company") != Session.CompanyID || state.Value<string>("user") != Session.UserID)
        throw ferryError("INTEGRITY", "Sandbox read snapshot is corrupt or inaccessible.");
    return state;
};
Func<Guid, Newtonsoft.Json.Linq.JObject> snapshotState = id => snapshotRecord(id, "state.json");
if (op == "describe")
{
    var sandboxOperations = new[] { "stat", "list", "read.acquire", "read", "read.begin", "read.status", "read.close",
        "publish", "reconcile", "updateMetadata", "metadata.status", "metadata.reconcile", "metadata.close", "delete", "directory.ensure", "directory.remove" };
    respond(new { contractVersion = 1, name = "Epicor Sandbox folders",
        operations = sandboxOperations,
        operationEffects = sandboxOperations.Select(operation => new { operation,
            effect = new[] { "stat", "list", "read.acquire", "read", "read.status", "metadata.status" }.Contains(operation) ? "read" :
                new[] { "read.begin", "read.close", "metadata.reconcile", "metadata.close" }.Contains(operation) ? "ownedState" :
                operation == "publish" || operation == "reconcile" ? "publication" : "nativeMutation" }).ToArray(),
        locationFields = new object[] {
            new { name = "folder", type = "enum", required = true },
            new { name = "path", type = "string", required = true } },
        metadataFields = new object[] {
            new { name = "provider.note", type = "string", editable = true, filterable = false },
            new { name = "provider.source", type = "string", editable = true, filterable = false },
            new { name = "provider.publishedAt", type = "datetime", editable = false, filterable = false },
            new { name = "provider.publishedBy", type = "string", editable = false, filterable = false },
            new { name = "provider.publishedSha256", type = "string", editable = false, filterable = false },
            new { name = "provider.metadataUpdatedAt", type = "datetime", editable = false, filterable = false },
            new { name = "provider.metadataUpdatedBy", type = "string", editable = false, filterable = false },
            new { name = "provider.metadataOperationId", type = "string", editable = false, filterable = false } },
        enums = new { folder = Enum.GetNames(typeof(Ice.Customization.Sandbox.ServerFolder)) },
        capabilities = new { rangeRead = true, readSnapshot = true, recursiveListing = true,
            publication = "streaming", objectSizeLimit = "unknown",
            replacement = new[] { "fail", "overwrite" }, conditionalReplacement = false, metadataRecoveryVersion = 1 } });
    return;
}
if (op == "publish") pruneCompletedJournal();
var location = op == "list" ? (a["location"] as Newtonsoft.Json.Linq.JObject ??
    new Newtonsoft.Json.Linq.JObject { ["folder"] = a.Value<string>("folder"),
        ["path"] = a.Value<string>("path") ?? "" }) : a["location"] as Newtonsoft.Json.Linq.JObject;
var target = address(location, op == "list" || op == "stat");
if (metadataHandle(target.Item1, target.Item2, target.Item3)) return;
if (op == "stat")
{
    if (a.Value<bool?>("validateOnly") == true)
    {
        if (target.Item2.Length == 0) throw ferryError("INVALID_REQUEST", "A destination file path is required.");
        if (!new[] { "fail", "overwrite" }.Contains(a.Value<string>("onExists"))) throw ferryError("INVALID_REQUEST", "Sandbox supports fail or explicit overwrite.");
        if (location.Value<string>("expectedRevision") != null) throw ferryError("INVALID_REQUEST", "Sandbox cannot enforce an expected revision.");
        if ((a.Value<string>("onExists") == "fail" && native.File.Exists(target.Item3)) || native.Directory.Exists(target.Item3))
            throw ferryError("CONFLICT", "Sandbox destination already exists.");
        respond(new { valid = true }); return;
    }
    if (native.File.Exists(target.Item3))
    {
        long size = fileLength(target.Item3);
        respond(new { exists = true, file = info(target.Item1, target.Item2, size) }); return;
    }
    if (native.Directory.Exists(target.Item3))
    { respond(new { exists = true, file = info(target.Item1, target.Item2, null) }); return; }
    respond(new { exists = false }); return;
}
if (op == "list")
{
    int pageSize = a.Value<int?>("pageSize") ?? 0;
    if (pageSize < 1) throw ferryError("INVALID_REQUEST", "A positive pageSize is required.");
    bool recursive = a.Value<bool?>("recursive") ?? false;
    string kind = a.Value<string>("kind") ?? "both";
    if (kind != "file" && kind != "directory" && kind != "both")
        throw ferryError("INVALID_REQUEST", "Invalid file kind filter.");
    string nameContains = a.Value<string>("nameContains") ?? "";
    string cursor=a.Value<string>("cursor")??"";
    string binding=sha(System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(new{folder=target.Item1,path=target.Item2,recursive,kind,nameContains})));
    var selection=listingPage(binding,pageSize,cursor);
    if (!native.Directory.Exists(target.Item3))
        throw ferryError("NOT_FOUND", "Sandbox directory not found.");
    Func<string, bool> reserved = leaf => protectedRoot(target.Item1,leaf);
    // The Epicor sandbox enumeration refuses a whole directory when one child name is not a
    // valid sandbox subpath (12.2: IOException "Invalid subpath '#BROWSER>…'").
    // Directories and files are enumerated separately so one refusal cannot hide the other kind;
    // each refusal is reported as an incomplete listing. Missing directories still fail.
    var unlisted=new System.Collections.Generic.List<string>();System.IO.IOException firstRefusal=null;
    Func<Func<Ice.Customization.Sandbox.FilePath[]>,string,string,Ice.Customization.Sandbox.FilePath[]> enumerate=(call,relative,what)=>{
        try{return call();}
        catch(System.IO.DirectoryNotFoundException){throw;}
        catch(System.IO.FileNotFoundException){throw;}
        catch(System.IO.IOException failure){if(firstRefusal==null)firstRefusal=failure;unlisted.Add((relative.Length==0?"(root)":relative)+" "+what+": "+withoutServerPath(failure.Message));return null;}
    };
    Action<Ice.Customization.Sandbox.FilePath,string> walk=null;
    walk=(directory,relative)=>{
        Action<Ice.Customization.Sandbox.FilePath,bool> visit=(child,isDirectory)=>{
            string leaf=System.IO.Path.GetFileName(child.Subpath.TrimEnd('/','\\'));if(relative.Length==0&&reserved(leaf))return;
            string path=relative.Length==0?leaf:relative+"/"+leaf;
            bool matches=(kind=="both"||(isDirectory?kind=="directory":kind=="file"))&&leaf.IndexOf(nameContains,StringComparison.OrdinalIgnoreCase)>=0;
            if(matches)selection.Consider(path,()=>info(target.Item1,path,isDirectory?(long?)null:fileLength(child)));
            if(recursive&&isDirectory)walk(child,path);
        };
        // A non-recursive files-only listing never needs the directory enumeration, and a
        // directories-only listing never needs the file enumeration.
        bool wantDirectories=kind!="file"||recursive,wantFiles=kind!="directory";
        var directories=wantDirectories?enumerate(()=>native.Directory.GetDirectories(directory),relative,"directories"):new Ice.Customization.Sandbox.FilePath[0];
        var files=wantFiles?enumerate(()=>native.Directory.GetFiles(directory),relative,"files"):new Ice.Customization.Sandbox.FilePath[0];
        // Nothing requested could be enumerated for the selected directory: that is a failure, not a partial page.
        // The same HResult keeps the bridge's classification; only the server path is removed from the message.
        if(relative==target.Item2&&(!wantDirectories||directories==null)&&(!wantFiles||files==null))
            throw new System.IO.IOException(withoutServerPath(firstRefusal.Message),firstRefusal.HResult);
        if(directories!=null)foreach(var child in directories)visit(child,true);
        if(files!=null)foreach(var child in files)visit(child,false);
    };
    walk(target.Item3,target.Item2);
    if(unlisted.Count==0)respond(new{files=selection.Files(),nextCursor=selection.Cursor()});
    else respond(new{files=selection.Files(),nextCursor=selection.Cursor(),incomplete=true,
        incompleteReason="The sandbox refused to enumerate part of this directory, usually because an entry name is not a valid sandbox path. Not listed: "+String.Join("; ",unlisted)});
    return;
}
if (op == "directory.ensure" || op == "directory.remove")
{
    if (target.Item2.Length == 0) throw ferryError("INVALID_REQUEST", "Select an exact non-root directory.");
    if (native.File.Exists(target.Item3)) throw ferryError("CONFLICT", "A file occupies the directory path.");
    if (op == "directory.ensure") {
        string parents = a.Value<string>("parents");
        if (parents != "require" && parents != "create") throw ferryError("INVALID_REQUEST", "Explicit parents policy required.");
        int slash = target.Item2.LastIndexOf('/');
        var parent = sandboxPath(rootOf(target.Item1), slash < 0 ? "" : target.Item2.Substring(0, slash));
        if (parents == "require" && !native.Directory.Exists(parent)) throw ferryError("NOT_FOUND", "Parent directory is absent.");
        bridgeNativeEffectInvoked = true; native.Directory.CreateDirectory(target.Item3);
        respond(new { ensured = true, location = new { folder = target.Item1, path = target.Item2 }, exclusiveCreation = false }); return;
    }
    bool directoryExisted = native.Directory.Exists(target.Item3);
    if (directoryExisted)
    {
        // Check emptiness with the same native listing before any change, so a non-empty directory is a definite refusal.
        // A listing refusal usually means a child name the sandbox cannot address, so the directory is not empty.
        bool removalBlocked;
        try { removalBlocked = native.Directory.GetDirectories(target.Item3).Any() || native.Directory.GetFiles(target.Item3).Any(); }
        catch (System.IO.DirectoryNotFoundException) { throw ferryError("NOT_FOUND", "Sandbox directory '" + target.Item2 + "' disappeared; nothing was removed."); }
        catch (System.IO.FileNotFoundException) { throw ferryError("NOT_FOUND", "Sandbox directory '" + target.Item2 + "' disappeared; nothing was removed."); }
        catch (System.IO.IOException) { removalBlocked = true; }
        if (removalBlocked) throw ferryError("CONFLICT", "Sandbox directory '" + target.Item2 + "' is not empty; nothing was removed.");
        bridgeNativeEffectInvoked = true;
        // Empty-only backend primitive, never recursive. A child that arrives after the check makes this delete fail.
        // Native messages can name the physical server path, so the caller sees only its relative path.
        try { native.Directory.Delete(target.Item3); }
        catch (Exception) { throw ferryError("OPERATION_UNCERTAIN", "Sandbox directory '" + target.Item2 + "' could not be removed; its state is uncertain."); }
    }
    respond(new { removed = directoryExisted, location = new { folder = target.Item1, path = target.Item2 } }); return;
}
if (op == "read.status")
{
    Guid snapshotId;
    if (!Guid.TryParse(a.Value<string>("snapshotId"), out snapshotId) || snapshotId == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable read snapshot GUID is required.");
    var snapshot = snapshotState(snapshotId);
    if (snapshot.Value<string>("folder") != target.Item1 || snapshot.Value<string>("path") != target.Item2)
        throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
    using (var content = native.File.OpenRead(snapshotPath(snapshotId, "content.partial")))
        if (content.Length != snapshot.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot length changed.");
    respond(snapshot); return;
}
if (op == "read.begin")
{
    Guid id;
    if (!Guid.TryParse(a.Value<string>("snapshotId"), out id) || id == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable read snapshot GUID is required.");
    var directory = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerrySandbox", Session.CompanyID, id.ToString("N"));
    native.Directory.CreateDirectory(directory);
    using (var writer = native.File.Open(snapshotPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate,
        System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
    {
        if (native.File.Exists(snapshotPath(id, "owner.json"))) {
            var owner = snapshotRecord(id, "owner.json");
            if (!(owner.Value<string>("folder") == target.Item1 && owner.Value<string>("path") == target.Item2)) throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
        }
        if (native.File.Exists(snapshotPath(id, "closing.json")))
            throw ferryError("CONFLICT", "Read snapshot is closing or closed; retain its identity for cleanup.");
        if (native.File.Exists(snapshotPath(id, "state.json")))
        {
            var existing = snapshotState(id);
            if (existing.Value<string>("folder") != target.Item1 ||
                existing.Value<string>("path") != target.Item2 ||
                !native.File.Exists(snapshotPath(id, "content.partial")))
                throw ferryError("CONFLICT", "Sandbox read snapshot belongs to another source.");
            respond(existing); return;
        }
        if (!native.File.Exists(snapshotPath(id, "owner.json"))) {
            if (native.Directory.GetDirectories(directory).Any() || native.Directory.GetFiles(directory).Any(file =>
                System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/')) != "writer.lock"))
                throw ferryError("RECOVERY_REQUIRED", "Unowned snapshot resources must be preserved.");
            var owner = new Newtonsoft.Json.Linq.JObject {
                ["snapshotId"] = id.ToString("N"), ["folder"] = target.Item1, ["path"] = target.Item2,
                ["company"] = Session.CompanyID, ["user"] = Session.UserID };
            owner["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(owner.ToString(Newtonsoft.Json.Formatting.None)));
            native.File.WriteAllText(snapshotPath(id, "owner.json"), owner.ToString(Newtonsoft.Json.Formatting.None));
            snapshotRecord(id, "owner.json");
        }
        if (!native.File.Exists(target.Item3)) throw ferryError("NOT_FOUND", "Sandbox source file not found.");
        var content = snapshotPath(id, "content.partial");
        if (native.File.Exists(content)) native.File.Delete(content);
        long bytes = copyFile(target.Item3, content);
        var state = new Newtonsoft.Json.Linq.JObject {
            ["snapshotId"] = id.ToString("N"), ["folder"] = target.Item1, ["path"] = target.Item2,
            ["company"] = Session.CompanyID, ["user"] = Session.UserID,
            ["byteLength"] = bytes, ["contentSha256"] = fileHash(content), ["revision"] = null };
        state["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None)));
        native.File.WriteAllText(snapshotPath(id, "state.json"), state.ToString(Newtonsoft.Json.Formatting.None));
        respond(state); return;
    }
}
if (op == "read.close")
{
    Guid id;
    if (!Guid.TryParse(a.Value<string>("snapshotId"), out id) || id == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable read snapshot GUID is required.");
    var directory = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "FerrySandbox", Session.CompanyID, id.ToString("N"));
    if (!native.Directory.Exists(directory)) { respond(new { closed = true }); return; }
    // The stable writer and ownership/closing receipts remain after payload cleanup, and the
    // publication sweep removes them. Never unlink a coordination lock while holding this close open.
    using (var closeLock = native.File.Open(snapshotPath(id, "writer.lock"),
        System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
    {
        var state = snapshotRecord(id, native.File.Exists(snapshotPath(id, "owner.json")) ? "owner.json" : "state.json");
        if (!(state.Value<string>("folder") == target.Item1 && state.Value<string>("path") == target.Item2)) throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
        var allowed = new[] { "content.partial", "state.json", "owner.json", "closing.json", "writer.lock" };
        if (native.Directory.GetDirectories(directory).Any() || native.Directory.GetFiles(directory).Any(file =>
            !allowed.Contains(System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/')), StringComparer.Ordinal)))
            throw ferryError("RECOVERY_REQUIRED", "Unknown snapshot resources prevent cleanup.");
        if (!native.File.Exists(snapshotPath(id, "owner.json"))) {
            state["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None)));
            native.File.WriteAllText(snapshotPath(id, "owner.json"), state.ToString(Newtonsoft.Json.Formatting.None));
        }
        state = snapshotRecord(id, "owner.json");
        // Retry a torn closing checkpoint from the intact immutable owner.
        state["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None)));
        native.File.WriteAllText(snapshotPath(id, "closing.json"), state.ToString(Newtonsoft.Json.Formatting.None));
        snapshotRecord(id, "closing.json"); // Read back: throws if the closing receipt did not land intact.
        foreach (var leaf in new[] { "content.partial", "state.json" }) {
            var child = snapshotPath(id, leaf);
            if (native.File.Exists(child)) native.File.Delete(child);
        }
    }
    respond(new { closed = true }); return;
}

if (op == "read" || op == "read.acquire")
{
    if(op=="read.acquire"&&String.IsNullOrEmpty(a.Value<string>("snapshotId")))throw ferryError("INVALID_REQUEST","Snapshot required for native acquisition.");
    long offset = a.Value<long?>("offset") ?? -1;
    int length = a.Value<int?>("length") ?? -1;
    if (op != "read.acquire" && (offset < 0 || length < 1)) throw ferryError("INVALID_REQUEST", "Invalid Sandbox read range.");
    var snapshotText = a.Value<string>("snapshotId") ?? "";
    Ice.Customization.Sandbox.FilePath source = target.Item3;
    string contentHash = null;
    if (snapshotText.Length > 0)
    {
        Guid id;
        if (!Guid.TryParse(snapshotText, out id) || id == Guid.Empty)
            throw ferryError("INVALID_REQUEST", "Invalid Sandbox read snapshot ID.");
        var state = snapshotState(id);
        if (state.Value<string>("folder") != target.Item1 || state.Value<string>("path") != target.Item2)
            throw ferryError("CONFLICT", "Sandbox read snapshot belongs to another source.");
        source = snapshotPath(id, "content.partial");
        contentHash = state.Value<string>("contentSha256");
        if(op=="read.acquire"){nativeCapabilities=snapshotCopy(()=>native.File.OpenRead(source),state.Value<long>("byteLength"),contentHash);return;}
    }
    if (!native.File.Exists(source)) throw ferryError("NOT_FOUND", "Sandbox source file not found.");
    long total = 0;
    byte[] part = null;
    useOwned(() => native.File.OpenRead(source), resource =>
    {
        var stream = (System.IO.Stream)resource;
        total = stream.Length;
        int count = (int)Math.Max(0L, Math.Min((long)length, total - Math.Min(offset, total)));
        part = io.ReadRange(stream, offset, count, length);
        if (part.Length != count) throw ferryError("INTEGRITY", "Short Sandbox read.");
    }, source.Subpath);
    oBase64 = Convert.ToBase64String(part);
    respond(new { offset, byteLength = total, bytesRead = part.Length, sha256 = sha(part),
        contentSha256 = contentHash, revision = (string)null,
        location = new { folder = target.Item1, path = target.Item2 } });
    return;
}
if (op == "delete")
{
    if (target.Item2.Length == 0) throw ferryError("INVALID_REQUEST", "An exact Sandbox file path is required.");
    if (a.Value<string>("expectedRevision") != null)
        throw ferryError("INVALID_REQUEST", "Sandbox revision-guarded deletion is unavailable.");
    // Guarded delete: the expected length and SHA-256 go together. They are checked under the file's metadata lock,
    // just before the delete. A writer outside Ferry does not take that lock, so the check is not atomic.
    var expectedByteLength = a.Value<long?>("expectedByteLength");
    var expectedSha256 = (a.Value<string>("expectedSha256") ?? "").ToLowerInvariant();
    if (expectedByteLength.HasValue != (expectedSha256.Length > 0) || expectedByteLength < 0 ||
        expectedSha256.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(expectedSha256, "^[a-f0-9]{64}$"))
        throw ferryError("INVALID_REQUEST", "A guarded delete names the expected length and SHA-256 together.");
    if (!native.File.Exists(target.Item3)) { respond(new { deleted = false }); return; }
    var metadata = metadataDirectory(target.Item1, target.Item2);
    using (var metadataWriter = metadataLock(metadata, true))
    {
        if (expectedByteLength.HasValue)
        {
            long currentLength = -1; string currentHash = null;
            using (var hash = System.Security.Cryptography.SHA256.Create())
                useOwned(() => native.File.OpenRead(target.Item3), resource =>
                {
                    var stream = (System.IO.Stream)resource; currentLength = stream.Length;
                    currentHash = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                }, target.Item3.Subpath);
            if (currentLength != expectedByteLength.Value || currentHash != expectedSha256)
                throw ferryError("CONFLICT", "Sandbox file content changed.");
        }
        foreach (var candidate in native.Directory.GetFiles(metadata).Where(p => p.Subpath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            var record = metadataRawRecord(candidate);
            if (record?.Value<string>("folder") != target.Item1 || !samePath(record.Value<string>("path"), target.Item2))
                throw ferryError("RECOVERY_REQUIRED", "Unrecognized private metadata record was retained.");
            metadataRetainWitness(target.Item1, target.Item2, record);
        }
        bridgeNativeEffectInvoked = true; native.File.Delete(target.Item3);
        foreach (var child in native.Directory.GetFiles(metadata).Where(p => p.Subpath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            native.File.Delete(child);
        // Keep the stable writer; removing a lock path permits overlapping old/new handles.
    }
    respond(new { deleted = true, location = new { folder = target.Item1, path = target.Item2 } }); return;
}
if (op == "reconcile" || op == "publish")
{
    var operationText = a.Value<string>("operationId") ?? "";
    Guid operationId;
    if (!Guid.TryParse(operationText, out operationId) || operationId == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable operation GUID is required.");
    if (target.Item2.Length == 0) throw ferryError("INVALID_REQUEST", "A destination file path is required.");
    string publicationPolicy = a.Value<string>("onExists") ?? "fail";
    if (!new[] { "fail", "overwrite" }.Contains(publicationPolicy) || location.Value<string>("expectedRevision") != null)
        throw ferryError("INVALID_REQUEST", "Sandbox supports fail or explicit overwrite without an expected revision.");
    long expectedLength = a.Value<long?>("byteLength") ?? -1;
    string expectedHash = a.Value<string>("sha256") ?? "";
    if (expectedLength < 0 || !System.Text.RegularExpressions.Regex.IsMatch(expectedHash, "^[a-f0-9]{64}$"))
        throw ferryError("INVALID_REQUEST", "Invalid Sandbox publication facts.");
    var folder = rootOf(target.Item1);
    var publicationDir = sandboxPath(folder,
        "FerrySandbox", Session.CompanyID, operationId.ToString("N"));
    var publicationLock = journalPath(folder, operationId, "writer.lock");
    var temporary = journalPath(folder, operationId, "data.partial");
    Func<Newtonsoft.Json.Linq.JObject, bool> sameFacts = state =>
        state != null && state.Value<string>("folder") == target.Item1 &&
        state.Value<string>("path") == target.Item2 &&
        state.Value<long?>("byteLength") == expectedLength &&
        state.Value<string>("sha256") == expectedHash && (state.Value<string>("onExists") ?? "fail") == publicationPolicy;
    Func<object> completeReceipt = () => new {
        status = "complete", destination = new { location = new { folder = target.Item1, path = target.Item2 } },
        byteLength = expectedLength, sha256 = expectedHash, destinationVerified = true,
        verification = "Sandbox destination SHA-256 readback" };
    if (op == "reconcile")
    {
        var state = journalState(folder, operationId);
        if (state == null)
        { respond(new { status = "unknown" }); return; }
        if (!sameFacts(state)) { respond(new { status = "unknown" }); return; }
        if (state.Value<string>("status") == "complete" &&
            native.File.Exists(target.Item3))
        {
            if (fileLength(target.Item3) != expectedLength) { respond(new { status = "unknown" }); return; }
            if (fileHash(target.Item3) == expectedHash) { recordPublication(state); respond(completeReceipt()); return; }
        }
        if (state.Value<string>("status") == "notCommitted") { respond(new { status = "notCommitted" }); return; }
        if (state.Value<string>("status") != "ready" && state.Value<string>("status") != "intent")
        { respond(new { status = "unknown" }); return; }
        // A live publisher holds this lock until its move is verified. A busy lock proves nothing.
        System.IO.Stream settleLock;
        try { settleLock = native.File.Open(publicationLock, System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
        catch (System.IO.IOException) { respond(new { status = "unknown" }); return; }
        using (settleLock)
        {
            state = journalState(folder, operationId);
            if (!sameFacts(state)) { respond(new { status = "unknown" }); return; }
            string journalPhase = state.Value<string>("status");
            // Ready precedes the intent record, so this operation never started its move.
            bool provenNotCommitted = journalPhase == "ready" || journalPhase == "notCommitted";
            if (journalPhase == "intent" && native.File.Exists(temporary))
            {
                // A same-volume move is a rename and leaves no source. A cross-volume move
                // copies first, so the destination must also be absent or unchanged.
                if (!native.File.Exists(target.Item3)) provenNotCommitted = true;
                else if (state.Value<bool?>("priorExists") == true &&
                    fileLength(target.Item3) == state.Value<long>("priorLength") &&
                    fileHash(target.Item3) == state.Value<string>("priorSha256")) provenNotCommitted = true;
            }
            if (!provenNotCommitted) { respond(new { status = "unknown" }); return; }
            if (journalPhase != "notCommitted") { state["status"] = "notCommitted"; saveJournal(folder, operationId, state); }
            // The journal records the outcome first, so a failed delete leaves a temporary the sweep removes.
            if (native.File.Exists(temporary)) native.File.Delete(temporary);
        }
        respond(new { status = "notCommitted" }); return;
    }
    if (a.Value<string>("stagingRef") != operationText)
        throw ferryError("INVALID_REQUEST", "Staging reference does not match the operation.");
    var stage = sandboxPath(Ice.Customization.Sandbox.ServerFolder.UserData,
        "Ferry", Session.CompanyID, operationId.ToString("N"), "data.partial");
    if (!native.File.Exists(stage)) throw ferryError("NOT_FOUND", "Ferry staging file not found.");
    if (fileLength(stage) != expectedLength) throw ferryError("INTEGRITY", "Ferry staging length mismatch.");
    if (fileHash(stage) != expectedHash) throw ferryError("INTEGRITY", "Ferry staging SHA-256 mismatch.");
    // Refuse an occupied destination before this operation creates any journal state.
    if (!native.File.Exists(journalPath(folder, operationId, "publication.json")) &&
        ((publicationPolicy == "fail" && native.File.Exists(target.Item3)) || native.Directory.Exists(target.Item3)))
        throw ferryError("CONFLICT", "Sandbox destination '" + target.Item2 + "' already exists; nothing was published.");
    native.Directory.CreateDirectory(publicationDir);
    using (var writer = native.File.Open(publicationLock, System.IO.FileMode.OpenOrCreate,
        System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
    {
        var state = journalState(folder, operationId);
        if (state != null && !sameFacts(state))
            throw ferryError("CONFLICT", "Operation ID belongs to another Sandbox destination.");
        if (state != null && state.Value<string>("status") == "complete")
        {
            if (!native.File.Exists(target.Item3)) throw ferryError("CONFLICT", "Published Sandbox file disappeared.");
            if (fileLength(target.Item3) != expectedLength) throw ferryError("CONFLICT", "Published Sandbox file changed.");
            if (fileHash(target.Item3) != expectedHash) throw ferryError("CONFLICT", "Published Sandbox file changed.");
            recordPublication(state); respond(completeReceipt()); return;
        }
        // Without an intent record this operation never moved anything, so an occupied destination is a definite refusal.
        // An intent record means a move may have run; that case falls through to the uncertain refusal below.
        bool moveMayHaveRun = state != null && state.Value<string>("status") == "intent";
        if (!moveMayHaveRun && ((publicationPolicy == "fail" && native.File.Exists(target.Item3)) || native.Directory.Exists(target.Item3)))
            throw ferryError("CONFLICT", "Sandbox destination '" + target.Item2 + "' already exists; nothing was published.");
        // A settled notCommitted attempt has no effect, so the host may retry it from its staging copy.
        if (state == null || state.Value<string>("status") == "notCommitted")
        {
            if (native.File.Exists(temporary)) native.File.Delete(temporary);
            copyFile(stage, temporary);
            if (fileLength(temporary) != expectedLength) throw ferryError("INTEGRITY", "Sandbox temporary length mismatch.");
            if (fileHash(temporary) != expectedHash) throw ferryError("INTEGRITY", "Sandbox temporary SHA-256 mismatch.");
            state = new Newtonsoft.Json.Linq.JObject {
                ["operationId"] = operationId.ToString("N"), ["company"] = Session.CompanyID,
                ["user"] = Session.UserID, ["folder"] = target.Item1, ["path"] = target.Item2,
                ["byteLength"] = expectedLength, ["sha256"] = expectedHash, ["onExists"] = publicationPolicy, ["status"] = "ready" };
            saveJournal(folder, operationId, state);
        }
        if (state.Value<string>("status") == "intent")
            throw ferryError("PUBLICATION_UNCERTAIN", "Reconcile the previous Sandbox publication before continuing.");
        if (state.Value<string>("status") != "ready" || !native.File.Exists(temporary))
            throw ferryError("INVALID_REQUEST", "Sandbox publication is not ready.");
        var destinationParts = partsOf(target.Item2, false);
        var parent = sandboxPath(folder, destinationParts.Take(destinationParts.Length - 1).ToArray());
        bridgeNativeEffectInvoked = true; native.Directory.CreateDirectory(parent);
        // Record the destination's prior facts so reconcile can prove an interrupted move changed nothing.
        bool priorExists = native.File.Exists(target.Item3);
        state["priorExists"] = priorExists;
        if (priorExists) { state["priorLength"] = fileLength(target.Item3); state["priorSha256"] = fileHash(target.Item3); }
        // Intent precedes the filesystem mutation; an interrupted move is never replayed.
        state["status"] = "intent"; saveJournal(folder, operationId, state);
        if (publicationPolicy == "overwrite") native.File.Move(temporary, target.Item3, true);
        else native.File.Move(temporary, target.Item3); // Native no-replace move: fails if the destination exists.
        if (fileLength(target.Item3) != expectedLength) throw ferryError("INTEGRITY", "Sandbox destination length mismatch.");
        if (fileHash(target.Item3) != expectedHash)
            throw ferryError("INTEGRITY", "Sandbox destination SHA-256 mismatch.");
        state["status"] = "complete";
        state["publishedAt"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        saveJournal(folder, operationId, state);
        recordPublication(state);
        respond(completeReceipt()); return;
    }
}
throw ferryError("INVALID_REQUEST", "Unknown Sandbox folder operation.");
