// FerryPlugin_FileTransfer — Epicor Function custom-code body (Kind 2).
// Signature: iOperation, iArguments, iBase64 -> oResult, oBase64 (all String).
// References: Newtonsoft.Json.dll; ICE:Lib:FileTransfer; ICE:Lib:ServerPath.
Func<string, string, Exception> ferryError = (code, message) =>
{
    if (String.IsNullOrEmpty(code) || !System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z][A-Z0-9_]*$"))
        code = "OPERATION_FAILED";
    var error = new Ice.BLException(message);
    error.Data["Ferry.v1.Code"] = code;
    error.Data["Ferry.v1.Retryable"] = false;
    error.Data["Ferry.v1.Uncertain"] = code == "PUBLICATION_UNCERTAIN";
    return error;
};
// Native I/O messages can name a physical server path. Replace absolute paths before a message reaches the caller.
Func<string, string> withoutServerPath = text =>
    text == null
        ? null
        : System.Text.RegularExpressions.Regex.Replace(
            text,
            @"'(?:[A-Za-z]:[\\/]|\\\\|/)[^']*'|(?<![\w'/])(?:[A-Za-z]:\\|\\\\)[^\s']+",
            "'(server path)'"
        );
oResult = "";
oBase64 = "";
if (iArguments == null)
    throw ferryError("INVALID_REQUEST", "FileTransfer arguments are required.");
if (!String.IsNullOrEmpty(iBase64))
    throw ferryError("INVALID_REQUEST", "FileTransfer plugin does not accept inline file bytes.");
var a = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
    iArguments,
    new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }
);
if (a == null)
    throw ferryError("INVALID_REQUEST", "FileTransfer arguments must be an object.");
var op = iOperation ?? "";
Action<object> respond = value => oResult = Newtonsoft.Json.JsonConvert.SerializeObject(value);
Func<byte[], string> sha = bytes =>
{
    using (var hash = System.Security.Cryptography.SHA256.Create())
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
};
Func<string, Epicor.ServiceModel.Utilities.SpecialFolder> rootOf = name =>
{
    if (
        Enum.GetNames(typeof(Epicor.ServiceModel.Utilities.SpecialFolder))
            .Contains(name, StringComparer.Ordinal)
    )
        return (Epicor.ServiceModel.Utilities.SpecialFolder)
            Enum.Parse(typeof(Epicor.ServiceModel.Utilities.SpecialFolder), name);
    throw ferryError("INVALID_REQUEST", "Unsupported FileTransfer folder.");
};
// Windows removes a trailing '.' or ' ' from a segment and resolves 8.3 short names.
// Refuse both forms so "Ferry." or "FERRYF~1" cannot alias protected state. Protected
// roots are top-level names, so '~' is refused in the first segment only.
Func<string, bool> unsafePath = value =>
    value[0] == '/'
    || value[0] == '#'
    || value.IndexOf('\\') >= 0
    || value.IndexOf(':') >= 0
    || value.Any(c => char.IsControl(c))
    || value.Split('/')[0].IndexOf('~') >= 0
    || value
        .Split('/')
        .Any(segment =>
            segment.Length == 0
            || segment == "."
            || segment == ".."
            || segment.EndsWith(".", StringComparison.Ordinal)
            || segment.EndsWith(" ", StringComparison.Ordinal)
        );
Func<string, bool, string> safePath = (value, allowRoot) =>
{
    if (value == null)
        throw ferryError("INVALID_REQUEST", "FileTransfer path is required.");
    if (value.Length == 0)
    {
        if (allowRoot)
            return "";
        throw ferryError("INVALID_REQUEST", "A file path is required.");
    }
    if (unsafePath(value))
        throw ferryError("INVALID_REQUEST", "Unsafe FileTransfer path.");
    return value;
};
// Match the maintained state-root rule used by the Sandbox provider. Sandbox journals
// and sidecars follow their selected root. Every UserData top-level name starting
// with "Ferry" is reserved, so new providers are protected without a list change.
Func<string, string, bool> protectedRoot = (folder, leaf) =>
    new[] { "FerrySandbox", "FerrySandboxMetadata", "FerrySandboxMetadataOperations" }.Contains(
        leaf,
        StringComparer.OrdinalIgnoreCase
    )
    || folder == "UserData" && leaf.StartsWith("Ferry", StringComparison.OrdinalIgnoreCase);
Func<
    Newtonsoft.Json.Linq.JObject,
    bool,
    Tuple<string, string, Epicor.ServiceModel.Utilities.SpecialFolder>
> address = (value, allowRoot) =>
{
    if (value == null)
        throw ferryError("INVALID_REQUEST", "FileTransfer location is required.");
    var folder = value.Value<string>("folder") ?? "";
    var path = safePath(value.Value<string>("path"), allowRoot);
    if (path.Length > 0 && protectedRoot(folder, path.Split('/')[0]))
        throw ferryError("INVALID_REQUEST", "This FileTransfer path contains maintained Ferry state.");
    return Tuple.Create(folder, path, rootOf(folder));
};
Func<string, string, long?, object, string, string, object> info = (
    folder,
    path,
    length,
    modified,
    fileVersion,
    productVersion
) =>
    new
    {
        location = new { folder, path },
        kind = length.HasValue ? "file" : "directory",
        fileName = path.Length == 0 ? "" : path.Substring(path.LastIndexOf('/') + 1),
        contentType = (string)null,
        byteLength = length,
        revision = (string)null,
        createdAt = (DateTime?)null,
        modifiedAt = modified,
        createdBy = (string)null,
        modifiedBy = (string)null,
        provider = new { fileVersion, productVersion },
    };
Func<Guid, string, Ice.Customization.Sandbox.FilePath> snapshotPath = (id, leaf) =>
    new Ice.Customization.Sandbox.FilePath(
        Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryFileTransfer", Session.CompanyID, id.ToString("N"), leaf)
    );
Func<Guid, string, Newtonsoft.Json.Linq.JObject> snapshotRecord = (id, leaf) =>
{
    var stateFile = snapshotPath(id, leaf);
    if (!Sandbox.IO.File.Exists(stateFile))
        throw ferryError("NOT_FOUND", "FileTransfer read snapshot not found.");
    var state = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
        Sandbox.IO.File.ReadAllText(stateFile),
        new Newtonsoft.Json.JsonSerializerSettings
        {
            DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
        }
    );
    var claimed = state.Value<string>("stateHash") ?? "";
    state.Remove("stateHash");
    if (
        claimed != sha(System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None)))
        || state.Value<string>("snapshotId") != id.ToString("N")
        || state.Value<string>("company") != Session.CompanyID
        || state.Value<string>("user") != Session.UserID
    )
        throw ferryError("INTEGRITY", "FileTransfer read snapshot is corrupt or inaccessible.");
    return state;
};
Func<Guid, Newtonsoft.Json.Linq.JObject> snapshotState = id => snapshotRecord(id, "state.json");
if (op == "describe")
{
    respond(
        new
        {
            contractVersion = 1,
            name = "Epicor FileTransfer",
            operations = new[]
            {
                "stat",
                "list",
                "read.acquire",
                "read",
                "read.begin",
                "read.status",
                "read.close",
                "delete",
                "publish",
                "reconcile",
            },
            locationFields = new object[]
            {
                new
                {
                    name = "folder",
                    type = "enum",
                    required = true,
                },
                new
                {
                    name = "path",
                    type = "string",
                    required = true,
                },
            },
            metadataFields = new object[]
            {
                new
                {
                    name = "fileVersion",
                    type = "string",
                    editable = false,
                    filterable = false,
                },
                new
                {
                    name = "productVersion",
                    type = "string",
                    editable = false,
                    filterable = false,
                },
            },
            enums = new { folder = Enum.GetNames(typeof(Epicor.ServiceModel.Utilities.SpecialFolder)) },
            capabilities = new
            {
                rangeRead = false,
                readSnapshot = true,
                recursiveListing = true,
                wholeObjectBuffering = true,
                objectSizeLimit = "unknown",
                publication = "native overwrite with independent readback",
                replacement = new[] { "overwrite" },
                conditionalReplacement = false,
                atomicCreateOnly = false,
            },
        }
    );
    return;
}
var location =
    op == "list"
        ? (
            a["location"] as Newtonsoft.Json.Linq.JObject
            ?? new Newtonsoft.Json.Linq.JObject
            {
                ["folder"] = a.Value<string>("folder"),
                ["path"] = a.Value<string>("path") ?? "",
            }
        )
        : a["location"] as Newtonsoft.Json.Linq.JObject;
var target = address(location, op == "list" || op == "stat");
if (op == "stat")
{
    if (a.Value<bool?>("validateOnly") == true)
    {
        if (
            target.Item2.Length == 0
            || a.Value<string>("onExists") != "overwrite"
            || location.Value<string>("expectedRevision") != null
        )
            throw ferryError(
                "INVALID_REQUEST",
                "FileTransfer requires a file path and explicit onExists overwrite; conditional replacement is not supported by UploadFile."
            );
        // Do not impose a folder allowlist or require pre-existing destination read access.
        // UploadFile enforces native folder configuration, permissions and path support.
        respond(new { valid = true });
        return;
    }
    if (target.Item2.Length == 0)
    {
        this.CallService<Ice.Contracts.ServerPathSvcContract>(svc =>
        {
            // Proves the root folder is configured and readable; a native refusal propagates.
            foreach (var child in svc.GetFolderContents(target.Item3, "", true, false))
            {
                break;
            }
        });
        respond(new { exists = true, file = info(target.Item1, "", null, null, null, null) });
        return;
    }
    bool exists = false;
    this.CallService<Ice.Contracts.FileTransferSvcContract>(svc =>
        exists = svc.FileExists(target.Item3, target.Item2)
    );
    if (!exists)
    {
        bool directoryExists = false;
        object directoryModified = null;
        var slash = target.Item2.LastIndexOf('/');
        var parent = slash < 0 ? "" : target.Item2.Substring(0, slash);
        this.CallService<Ice.Contracts.ServerPathSvcContract>(svc =>
        {
            // The native listing refuses a missing directory and names its server path in the error.
            // After a refusal, walk up with successful listings only. A proven missing ancestor means the target is absent.
            Func<string, bool> ancestorPresent = null;
            ancestorPresent = ancestorPath =>
            {
                if (ancestorPath.Length == 0)
                    return true;
                int ancestorCut = ancestorPath.LastIndexOf('/');
                string ancestorParent = ancestorCut < 0 ? "" : ancestorPath.Substring(0, ancestorCut);
                try
                {
                    return svc.GetFolderContents(target.Item3, ancestorParent, true, false)
                        .Any(ancestorEntry =>
                            !ancestorEntry.IsFile
                            && ancestorEntry.FullName != null
                            && ancestorEntry.FullName.Replace('\\', '/') == ancestorPath
                        );
                }
                catch (Exception) when (ancestorParent.Length > 0)
                {
                    if (!ancestorPresent(ancestorParent))
                        return false;
                    throw;
                }
            };
            try
            {
                foreach (var parentEntry in svc.GetFolderContents(target.Item3, parent, true, false))
                    if (
                        !parentEntry.IsFile
                        && parentEntry.FullName != null
                        && parentEntry.FullName.Replace('\\', '/') == target.Item2
                    )
                    {
                        directoryExists = true;
                        directoryModified = parentEntry.LastWriteTimeUtc;
                        break;
                    }
            }
            catch (Exception) when (parent.Length > 0)
            {
                // An existing parent whose listing still fails is a real failure, so the original error stays.
                if (ancestorPresent(parent))
                    throw;
            }
        });
        respond(
            directoryExists
                ? (object)
                    new
                    {
                        exists = true,
                        file = info(target.Item1, target.Item2, null, directoryModified, null, null),
                    }
                : new { exists = false }
        );
        return;
    }
    long? size = null;
    object modified = null;
    string fileVersion = null,
        productVersion = null;
    this.CallService<Ice.Contracts.FileTransferSvcContract>(svc =>
    {
        var details = svc.GetFileDetails(target.Item3, target.Item2);
        size =
            details.ContainsKey("SizeInByte") && details["SizeInByte"] != null
                ? (long?)Convert.ToInt64(details["SizeInByte"])
                : null;
        modified = details.ContainsKey("ModifiedDate") ? details["ModifiedDate"] : null;
        fileVersion =
            details.ContainsKey("FileVersion") && details["FileVersion"] != null
                ? Convert.ToString(details["FileVersion"])
                : null;
        productVersion =
            details.ContainsKey("ProductVersion") && details["ProductVersion"] != null
                ? Convert.ToString(details["ProductVersion"])
                : null;
    });
    respond(
        new
        {
            exists = true,
            file = info(target.Item1, target.Item2, size, modified, fileVersion, productVersion),
        }
    );
    return;
}
if (op == "list")
{
    int pageSize = a.Value<int?>("pageSize") ?? 0;
    if (pageSize < 1)
        throw ferryError("INVALID_REQUEST", "A positive pageSize is required.");
    bool recursive = a.Value<bool?>("recursive") ?? false;
    string kind = a.Value<string>("kind") ?? "both";
    if (kind != "file" && kind != "directory" && kind != "both")
        throw ferryError("INVALID_REQUEST", "Invalid file kind filter.");
    string nameContains = a.Value<string>("nameContains") ?? "";
    string cursor = a.Value<string>("cursor") ?? "";
    string binding = sha(
        System.Text.Encoding.UTF8.GetBytes(
            Newtonsoft.Json.JsonConvert.SerializeObject(
                new
                {
                    folder = target.Item1,
                    path = target.Item2,
                    recursive,
                    kind,
                    nameContains,
                }
            )
        )
    );
    var selection = listingPage(binding, pageSize, cursor);
    Func<string, bool> reserved = first => protectedRoot(target.Item1, first);
    long omitted = 0;
    // Keep the typed service inside its supported callback lifetime and acquire it
    // once for the complete walk, not once per visited directory.
    this.CallService<Ice.Contracts.ServerPathSvcContract>(svc =>
    {
        Action<string> walk = null;
        walk = relative =>
        {
            foreach (var child in svc.GetFolderContents(target.Item3, relative, true, false))
            {
                string path = child.FullName.Replace('\\', '/');
                if (path == relative)
                    continue;
                if (relative.Length > 0 && !path.StartsWith(relative + "/", StringComparison.Ordinal))
                    throw ferryError("INVALID_REQUEST", "FileTransfer returned a path outside the directory.");
                if (relative.Length == 0 && reserved(path.Split('/')[0]))
                    continue;
                bool directory = !child.IsFile;
                string leaf = path.Substring(path.LastIndexOf('/') + 1);
                long? length = directory ? (long?)null : child.Length;
                object modified = child.LastWriteTimeUtc;
                bool matches =
                    (kind == "both" || (directory ? kind == "directory" : kind == "file"))
                    && leaf.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0;
                // One native name this provider cannot address (a leading '#', ':', '\', control
                // characters) must not hide its siblings. Stat, read and delete still refuse it,
                // so it is counted as omitted instead of listed, and its subtree is not walked.
                if (unsafePath(path))
                {
                    if (matches || (recursive && directory))
                        omitted = checked(omitted + 1);
                    continue;
                }
                if (matches)
                    selection.Consider(path, () => info(target.Item1, path, length, modified, null, null));
                if (recursive && directory)
                    walk(path);
            }
        };
        walk(target.Item2);
    });
    if (omitted == 0)
        respond(new { files = selection.Files(), nextCursor = selection.Cursor() });
    else
        respond(
            new
            {
                files = selection.Files(),
                nextCursor = selection.Cursor(),
                incomplete = true,
                omittedEntries = omitted,
                incompleteReason = omitted == 1
                    ? "1 native entry has a name FileTransfer cannot address (for example a leading '#', ':' or '\\'); it is not listed."
                    : omitted
                        + " native entries have names FileTransfer cannot address (for example a leading '#', ':' or '\\'); they are not listed.",
            }
        );
    return;
}
if (op == "read.status")
{
    Guid snapshotId;
    if (!Guid.TryParse(a.Value<string>("snapshotId"), out snapshotId) || snapshotId == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable read snapshot GUID is required.");
    var snapshot = snapshotState(snapshotId);
    if (snapshot.Value<string>("folder") != target.Item1 || snapshot.Value<string>("path") != target.Item2)
        throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
    using (var content = Sandbox.IO.File.OpenRead(snapshotPath(snapshotId, "content.partial")))
        if (content.Length != snapshot.Value<long>("byteLength"))
            throw ferryError("INTEGRITY", "Snapshot length changed.");
    respond(snapshot);
    return;
}
if (op == "read.begin")
{
    Guid id;
    if (!Guid.TryParse(a.Value<string>("snapshotId"), out id) || id == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable read snapshot GUID is required.");
    var directory = new Ice.Customization.Sandbox.FilePath(
        Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryFileTransfer", Session.CompanyID, id.ToString("N"))
    );
    Sandbox.IO.Directory.CreateDirectory(directory);
    using (
        var writer = Sandbox.IO.File.Open(
            snapshotPath(id, "writer.lock"),
            System.IO.FileMode.OpenOrCreate,
            System.IO.FileAccess.ReadWrite,
            System.IO.FileShare.None
        )
    )
    {
        if (Sandbox.IO.File.Exists(snapshotPath(id, "owner.json")))
        {
            var owner = snapshotRecord(id, "owner.json");
            if (!(owner.Value<string>("folder") == target.Item1 && owner.Value<string>("path") == target.Item2))
                throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
        }
        if (Sandbox.IO.File.Exists(snapshotPath(id, "closing.json")))
            throw ferryError(
                "CONFLICT",
                "Read snapshot is closing or closed; retain its identity for cleanup."
            );
        if (Sandbox.IO.File.Exists(snapshotPath(id, "state.json")))
        {
            var existing = snapshotState(id);
            if (
                existing.Value<string>("folder") != target.Item1
                || existing.Value<string>("path") != target.Item2
                || !Sandbox.IO.File.Exists(snapshotPath(id, "content.partial"))
            )
                throw ferryError("CONFLICT", "FileTransfer read snapshot belongs to another source.");
            respond(existing);
            return;
        }
        if (!Sandbox.IO.File.Exists(snapshotPath(id, "owner.json")))
        {
            if (
                Sandbox.IO.Directory.GetDirectories(directory).Any()
                || Sandbox
                    .IO.Directory.GetFiles(directory)
                    .Any(file => System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/')) != "writer.lock")
            )
                throw ferryError("RECOVERY_REQUIRED", "Unowned snapshot resources must be preserved.");
            var owner = new Newtonsoft.Json.Linq.JObject
            {
                ["snapshotId"] = id.ToString("N"),
                ["folder"] = target.Item1,
                ["path"] = target.Item2,
                ["company"] = Session.CompanyID,
                ["user"] = Session.UserID,
            };
            owner["stateHash"] = sha(
                System.Text.Encoding.UTF8.GetBytes(owner.ToString(Newtonsoft.Json.Formatting.None))
            );
            Sandbox.IO.File.WriteAllText(
                snapshotPath(id, "owner.json"),
                owner.ToString(Newtonsoft.Json.Formatting.None)
            );
            snapshotRecord(id, "owner.json");
        }
        byte[] content = null;
        this.CallService<Ice.Contracts.FileTransferSvcContract>(svc =>
            content = svc.DownloadFile(target.Item3, target.Item2)
        );
        if (content == null)
            throw ferryError("INVALID_REQUEST", "FileTransfer returned no file bytes.");
        var snapshotFile = snapshotPath(id, "content.partial");
        if (Sandbox.IO.File.Exists(snapshotFile))
            Sandbox.IO.File.Delete(snapshotFile);
        using (
            var output = Sandbox.IO.File.Open(
                snapshotFile,
                System.IO.FileMode.CreateNew,
                System.IO.FileAccess.Write,
                System.IO.FileShare.None
            )
        )
        {
            output.Write(content, 0, content.Length);
            output.Flush();
        }
        var state = new Newtonsoft.Json.Linq.JObject
        {
            ["snapshotId"] = id.ToString("N"),
            ["folder"] = target.Item1,
            ["path"] = target.Item2,
            ["company"] = Session.CompanyID,
            ["user"] = Session.UserID,
            ["byteLength"] = (long)content.Length,
            ["contentSha256"] = sha(content),
            ["revision"] = null,
        };
        state["stateHash"] = sha(
            System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None))
        );
        Sandbox.IO.File.WriteAllText(
            snapshotPath(id, "state.json"),
            state.ToString(Newtonsoft.Json.Formatting.None)
        );
        respond(state);
        return;
    }
}
if (op == "read.close")
{
    Guid id;
    if (!Guid.TryParse(a.Value<string>("snapshotId"), out id) || id == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "A stable read snapshot GUID is required.");
    var directory = new Ice.Customization.Sandbox.FilePath(
        Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryFileTransfer", Session.CompanyID, id.ToString("N"))
    );
    if (!Sandbox.IO.Directory.Exists(directory))
    {
        respond(new { closed = true });
        return;
    }
    // The stable writer and ownership/closing receipts remain after payload
    // cleanup. Never unlink a coordination lock while another request can open it.
    using (
        var closeLock = Sandbox.IO.File.Open(
            snapshotPath(id, "writer.lock"),
            System.IO.FileMode.OpenOrCreate,
            System.IO.FileAccess.ReadWrite,
            System.IO.FileShare.None
        )
    )
    {
        var state = snapshotRecord(
            id,
            Sandbox.IO.File.Exists(snapshotPath(id, "owner.json")) ? "owner.json" : "state.json"
        );
        if (!(state.Value<string>("folder") == target.Item1 && state.Value<string>("path") == target.Item2))
            throw ferryError("CONFLICT", "Read snapshot belongs to another source.");
        var allowed = new[] { "content.partial", "state.json", "owner.json", "closing.json", "writer.lock" };
        if (
            Sandbox.IO.Directory.GetDirectories(directory).Any()
            || Sandbox
                .IO.Directory.GetFiles(directory)
                .Any(file =>
                    !allowed.Contains(
                        System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/')),
                        StringComparer.Ordinal
                    )
                )
        )
            throw ferryError("RECOVERY_REQUIRED", "Unknown snapshot resources prevent cleanup.");
        if (!Sandbox.IO.File.Exists(snapshotPath(id, "owner.json")))
        {
            state["stateHash"] = sha(
                System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None))
            );
            Sandbox.IO.File.WriteAllText(
                snapshotPath(id, "owner.json"),
                state.ToString(Newtonsoft.Json.Formatting.None)
            );
        }
        state = snapshotRecord(id, "owner.json");
        // Retry a torn closing checkpoint from the intact immutable owner.
        state["stateHash"] = sha(
            System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None))
        );
        Sandbox.IO.File.WriteAllText(
            snapshotPath(id, "closing.json"),
            state.ToString(Newtonsoft.Json.Formatting.None)
        );
        snapshotRecord(id, "closing.json"); // Read back: throws if the closing receipt did not land intact.
        foreach (var leaf in new[] { "content.partial", "state.json" })
        {
            var child = snapshotPath(id, leaf);
            if (Sandbox.IO.File.Exists(child))
                Sandbox.IO.File.Delete(child);
        }
    }
    respond(new { closed = true });
    return;
}

if (op == "read" || op == "read.acquire")
{
    if (op == "read.acquire" && String.IsNullOrEmpty(a.Value<string>("snapshotId")))
        throw ferryError("INVALID_REQUEST", "Snapshot required for native acquisition.");
    long offset = a.Value<long?>("offset") ?? -1;
    int length = a.Value<int?>("length") ?? -1;
    if (op != "read.acquire" && (offset < 0 || length < 1))
        throw ferryError("INVALID_REQUEST", "Invalid FileTransfer read range.");
    var snapshotText = a.Value<string>("snapshotId") ?? "";
    if (snapshotText.Length > 0)
    {
        Guid id;
        if (!Guid.TryParse(snapshotText, out id) || id == Guid.Empty)
            throw ferryError("INVALID_REQUEST", "Invalid FileTransfer read snapshot ID.");
        var state = snapshotState(id);
        if (state.Value<string>("folder") != target.Item1 || state.Value<string>("path") != target.Item2)
            throw ferryError("CONFLICT", "FileTransfer read snapshot belongs to another source.");
        var snapshotFile = snapshotPath(id, "content.partial");
        if (op == "read.acquire")
        {
            nativeCapabilities = snapshotCopy(
                () => Sandbox.IO.File.OpenRead(snapshotFile),
                state.Value<long>("byteLength"),
                state.Value<string>("contentSha256")
            );
            return;
        }
        long total;
        byte[] part;
        using (var input = Sandbox.IO.File.OpenRead(snapshotFile))
        {
            total = input.Length;
            if (total != state.Value<long>("byteLength"))
                throw ferryError("INTEGRITY", "FileTransfer snapshot length changed.");
            int count = (int)Math.Max(0L, Math.Min((long)length, total - Math.Min(offset, total)));
            part = new byte[count];
            input.Seek(offset, System.IO.SeekOrigin.Begin);
            int received = 0;
            while (received < count)
            {
                int n = input.Read(part, received, count - received);
                if (n <= 0)
                    throw ferryError("INTEGRITY", "Short FileTransfer snapshot read.");
                received += n;
            }
        }
        oBase64 = Convert.ToBase64String(part);
        respond(
            new
            {
                offset,
                byteLength = total,
                bytesRead = part.Length,
                sha256 = sha(part),
                contentSha256 = state.Value<string>("contentSha256"),
                revision = (string)null,
                location = new { folder = target.Item1, path = target.Item2 },
            }
        );
        return;
    }
    byte[] bytes = null;
    this.CallService<Ice.Contracts.FileTransferSvcContract>(svc =>
        bytes = svc.DownloadFile(target.Item3, target.Item2)
    );
    if (bytes == null)
        throw ferryError("INVALID_REQUEST", "FileTransfer returned no file bytes.");
    int rangeCount = (int)
        Math.Max(0L, Math.Min((long)length, (long)bytes.Length - Math.Min(offset, (long)bytes.Length)));
    var range = new byte[rangeCount];
    if (rangeCount > 0)
        Buffer.BlockCopy(bytes, (int)offset, range, 0, rangeCount);
    oBase64 = Convert.ToBase64String(range);
    respond(
        new
        {
            offset,
            byteLength = (long)bytes.Length,
            bytesRead = rangeCount,
            sha256 = sha(range),
            contentSha256 = sha(bytes),
            revision = (string)null,
            location = new { folder = target.Item1, path = target.Item2 },
        }
    );
    return;
}
if (op == "publish" || op == "reconcile")
{
    Guid publicationId;
    if (
        !Guid.TryParse(a.Value<string>("operationId"), out publicationId)
        || publicationId == Guid.Empty
        || target.Item2.Length == 0
        || a.Value<string>("onExists") != "overwrite"
        || location.Value<string>("expectedRevision") != null
    )
        throw ferryError(
            "INVALID_REQUEST",
            "FileTransfer requires a stable operation ID, file path and explicit onExists overwrite without an expected revision."
        );
    long expectedLength = a.Value<long?>("byteLength") ?? -1;
    string expectedHash = a.Value<string>("sha256") ?? "";
    if (expectedLength < 0 || !System.Text.RegularExpressions.Regex.IsMatch(expectedHash, "^[a-f0-9]{64}$"))
        throw ferryError("INVALID_REQUEST", "Invalid FileTransfer publication facts.");
    Func<string> ownedTransferPhase = () =>
    {
        var statusReply = EfxLib.Ferry.Dispatch(
            "upload.status",
            typedRequest(new Newtonsoft.Json.Linq.JObject { ["requestId"] = publicationId.ToString("N") }),
            ""
        );
        if (!statusReply.oSuccess)
            throw ferryError(statusReply.oErrorCode, statusReply.oErrorMessage);
        var transfer = decodeData(statusReply.oData, "upload.status", statusReply.oNextCursor);
        if (
            transfer["source"]?.Value<long?>("byteLength") != expectedLength
            || transfer["source"]?.Value<string>("sha256") != expectedHash
            || transfer.Value<string>("onExists") != "overwrite"
            || !Newtonsoft.Json.Linq.JToken.DeepEquals(transfer["destination"]?["location"], location)
        )
            throw ferryError("ACCESS_DENIED", "A matching caller-owned Ferry transfer is required.");
        return transfer.Value<string>("phase");
    };
    Func<string, Ice.Customization.Sandbox.FilePath> publicationPath =
        leaf => new Ice.Customization.Sandbox.FilePath(
            Ice.Customization.Sandbox.ServerFolder.UserData,
            String.Join(
                "/",
                "FerryFileTransfer",
                Session.CompanyID,
                "uploads",
                publicationId.ToString("N"),
                leaf
            )
        );
    var publicationDirectory = new Ice.Customization.Sandbox.FilePath(
        Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryFileTransfer", Session.CompanyID, "uploads", publicationId.ToString("N"))
    );
    Sandbox.IO.Directory.CreateDirectory(publicationDirectory);
    using (
        var publicationLock = Sandbox.IO.File.Open(
            publicationPath("writer.lock"),
            System.IO.FileMode.OpenOrCreate,
            System.IO.FileAccess.ReadWrite,
            System.IO.FileShare.None
        )
    )
    {
        var journal = publicationPath("state.json");
        Newtonsoft.Json.Linq.JObject publicationState = null;
        if (Sandbox.IO.File.Exists(journal))
        {
            try
            {
                publicationState = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
                    Sandbox.IO.File.ReadAllText(journal),
                    new Newtonsoft.Json.JsonSerializerSettings
                    {
                        DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
                    }
                );
            }
            catch
            {
                throw ferryError(
                    "PUBLICATION_UNCERTAIN",
                    "FileTransfer publication journal cannot be read; retain the same operation ID."
                );
            }
            string journalHash = publicationState.Value<string>("stateHash");
            publicationState.Remove("stateHash");
            if (
                journalHash
                != sha(
                    System.Text.Encoding.UTF8.GetBytes(
                        publicationState.ToString(Newtonsoft.Json.Formatting.None)
                    )
                )
            )
                throw ferryError(
                    "PUBLICATION_UNCERTAIN",
                    "FileTransfer publication journal failed integrity verification."
                );
            if (
                publicationState.Value<string>("company") != Session.CompanyID
                || publicationState.Value<string>("user") != Session.UserID
            )
                throw ferryError("ACCESS_DENIED", "FileTransfer publication belongs to another caller.");
            if (
                publicationState.Value<string>("operationId") != publicationId.ToString("N")
                || publicationState.Value<string>("folder") != target.Item1
                || publicationState.Value<string>("path") != target.Item2
                || publicationState.Value<long?>("byteLength") != expectedLength
                || publicationState.Value<string>("sha256") != expectedHash
                || publicationState.Value<string>("onExists") != "overwrite"
            )
                throw ferryError("CONFLICT", "FileTransfer operation ID belongs to different immutable facts.");
        }
        Func<bool> verifyDestination = () =>
        {
            byte[] observed = null;
            this.CallService<Ice.Contracts.FileTransferSvcContract>(svc =>
                observed = svc.DownloadFile(target.Item3, target.Item2)
            );
            return observed != null && observed.LongLength == expectedLength && sha(observed) == expectedHash;
        };
        Func<object> publicationReceipt = () =>
            new
            {
                status = "complete",
                destination = new { location = new { folder = target.Item1, path = target.Item2 } },
                byteLength = expectedLength,
                sha256 = expectedHash,
                destinationVerified = true,
                verification = "FileTransfer destination SHA-256 readback",
                writeSemantics = "unconditional native overwrite",
            };
        Action savePublication = () =>
        {
            publicationState.Remove("stateHash");
            publicationState["stateHash"] = sha(
                System.Text.Encoding.UTF8.GetBytes(publicationState.ToString(Newtonsoft.Json.Formatting.None))
            );
            Sandbox.IO.File.WriteAllText(journal, publicationState.ToString(Newtonsoft.Json.Formatting.None));
        };
        if (op == "reconcile" || publicationState != null)
        {
            // Publish writes the journal under this lock before UploadFile. No journal means no
            // native write started. The host then leaves publishing, so a delayed publish fails its phase check.
            if (publicationState == null)
            {
                ownedTransferPhase(); // Ownership check only; throws unless the caller owns a matching transfer.
                respond(new { status = "notCommitted" });
                return;
            }
            // After an uncertain UploadFile call, matching bytes alone cannot attribute the
            // write to this operation. Only a previously recorded successful readback settles it.
            if (publicationState.Value<string>("status") == "complete" && verifyDestination())
            {
                respond(publicationReceipt());
                return;
            }
            if (op == "reconcile")
            {
                respond(new { status = "unknown" });
                return;
            }
            throw ferryError(
                "PUBLICATION_UNCERTAIN",
                "FileTransfer publication was attempted; reconcile the same ID rather than overwriting again."
            );
        }
        Guid stagingId;
        if (!Guid.TryParse(a.Value<string>("stagingRef"), out stagingId) || stagingId != publicationId)
            throw ferryError("INVALID_REQUEST", "Staging reference does not match the FileTransfer operation.");
        var stagingFile = new Ice.Customization.Sandbox.FilePath(
            Ice.Customization.Sandbox.ServerFolder.UserData,
            String.Join("/", "Ferry", Session.CompanyID, publicationId.ToString("N"), "data.partial")
        );
        byte[] publicationBytes;
        using (var input = Sandbox.IO.File.OpenRead(stagingFile))
        {
            if (input.Length != expectedLength)
                throw ferryError("INTEGRITY", "FileTransfer staging length mismatch.");
            // The native UploadFile signature requires one CLR byte[]. This is a representation
            // boundary, not an invented capacity guarantee; allocation can fail below it.
            if (expectedLength > Int32.MaxValue)
                throw ferryError(
                    "INVALID_REQUEST",
                    "Native UploadFile requires a single byte array; this payload exceeds its Int32 length representation."
                );
            publicationBytes = new byte[(int)expectedLength];
            int received = 0;
            while (received < publicationBytes.Length)
            {
                int count = input.Read(publicationBytes, received, publicationBytes.Length - received);
                if (count <= 0)
                    throw ferryError("INTEGRITY", "FileTransfer staging ended early.");
                received += count;
            }
        }
        if (sha(publicationBytes) != expectedHash)
            throw ferryError("INTEGRITY", "FileTransfer staging SHA-256 mismatch.");
        // The host authenticates ownership and keeps the transfer writer lock during publication.
        // Recheck after buffering: cancellation/reconciliation must prevent a delayed native write.
        if (ownedTransferPhase() != "publishing")
            throw ferryError(
                "PUBLICATION_UNCERTAIN",
                "Transfer is not publishing; no native write was attempted."
            );
        publicationState = new Newtonsoft.Json.Linq.JObject
        {
            ["operationId"] = publicationId.ToString("N"),
            ["company"] = Session.CompanyID,
            ["user"] = Session.UserID,
            ["folder"] = target.Item1,
            ["path"] = target.Item2,
            ["byteLength"] = expectedLength,
            ["sha256"] = expectedHash,
            ["onExists"] = "overwrite",
            ["status"] = "attempting",
        };
        savePublication(); // Persist before the first native write; an uncertain call is never replayed.
        try
        {
            this.CallService<Ice.Contracts.FileTransferSvcContract>(svc =>
            {
                bridgeNativeEffectInvoked = true;
                svc.UploadFile(target.Item3, target.Item2, publicationBytes);
            });
            publicationBytes = null; // Release the buffer before verifyDestination downloads a second copy.
            if (!verifyDestination())
                throw ferryError(
                    "PUBLICATION_UNCERTAIN",
                    "Native upload returned but destination bytes do not match."
                );
            publicationState["status"] = "complete";
            savePublication();
            respond(publicationReceipt());
            return;
        }
        catch (Exception failure)
        {
            var uncertain = ferryError(
                "PUBLICATION_UNCERTAIN",
                "Native FileTransfer upload or verification did not complete: "
                    + withoutServerPath(failure.Message)
            );
            throw uncertain;
        }
    }
}
if (op == "delete")
{
    if (a.Value<string>("expectedRevision") != null)
        throw ferryError("INVALID_REQUEST", "FileTransfer revision-guarded deletion is unavailable.");
    // Guarded delete: the expected length and SHA-256 go together. The file is read back through the service
    // and compared just before the delete, in the same call. The service has no compare-and-delete, so this is not atomic.
    var expectedByteLength = a.Value<long?>("expectedByteLength");
    var expectedSha256 = (a.Value<string>("expectedSha256") ?? "").ToLowerInvariant();
    if (
        expectedByteLength.HasValue != (expectedSha256.Length > 0)
        || expectedByteLength < 0
        || expectedSha256.Length > 0
            && !System.Text.RegularExpressions.Regex.IsMatch(expectedSha256, "^[a-f0-9]{64}$")
    )
        throw ferryError("INVALID_REQUEST", "A guarded delete names the expected length and SHA-256 together.");
    bool existed = false,
        changed = false;
    this.CallService<Ice.Contracts.FileTransferSvcContract>(svc =>
    {
        existed = svc.FileExists(target.Item3, target.Item2);
        if (!existed)
            return;
        if (expectedByteLength.HasValue)
        {
            var current = svc.DownloadFile(target.Item3, target.Item2);
            if (
                current == null
                || current.LongLength != expectedByteLength.Value
                || sha(current) != expectedSha256
            )
            {
                changed = true;
                return;
            }
        }
        bridgeNativeEffectInvoked = true;
        svc.FileDelete(target.Item3, target.Item2);
    });
    if (changed)
        throw ferryError("CONFLICT", "FileTransfer file content changed.");
    respond(new { deleted = existed, location = new { folder = target.Item1, path = target.Item2 } });
    return;
}
throw ferryError("INVALID_REQUEST", "Unknown FileTransfer operation.");
