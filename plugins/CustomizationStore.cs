// Ferry CustomizationStore: exact opaque keys, metadata-only browsing, snapshots and explicit exact-key mutations.
oResult = "";
oBase64 = "";
var a = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
    iArguments ?? "{}",
    new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }
);
var op = iOperation ?? "";
__OWNED_IO__
Action<object> respond = value => oResult = Newtonsoft.Json.JsonConvert.SerializeObject(value);
if (!String.IsNullOrEmpty(iBase64))
    throw fault("INVALID_REQUEST", "Inline bytes are not accepted.");
if (op == "describe")
{
    respond(
        new
        {
            contractVersion = 1,
            name = "CustomizationStore",
            operations = new[]
            {
                "stat",
                "list",
                "read.acquire",
                "read.begin",
                "read.status",
                "read",
                "read.close",
                "publish",
                "reconcile",
                "updateMetadata",
                "delete",
            },
            locationFields = new[]
            {
                new
                {
                    name = "view",
                    type = "string",
                    required = true,
                },
                new
                {
                    name = "folder",
                    type = "string",
                    required = false,
                },
                new
                {
                    name = "assembly",
                    type = "string",
                    required = false,
                },
                new
                {
                    name = "version",
                    type = "string",
                    required = false,
                },
                new
                {
                    name = "payload",
                    type = "string",
                    required = false,
                },
            },
            metadataFields = new[]
            {
                new
                {
                    name = "info",
                    type = "string",
                    editable = true,
                    filterable = false,
                },
                new
                {
                    name = "forcePdbLoad",
                    type = "boolean",
                    editable = true,
                    filterable = false,
                },
            },
            enums = new { payload = new[] { "Data", "Symbols" } },
            capabilities = new
            {
                rangeRead = false,
                readSnapshot = true,
                snapshotRequired = true,
                recursiveListing = true,
                wholeObjectBuffering = true,
                maxReadBytes = Int32.MaxValue,
                maxObjectBytes = (long)Int32.MaxValue,
                publication = "create or explicit overwrite",
                replacement = new[] { "fail", "overwrite" },
                conditionalReplacement = false,
                catalogScope = "shared CustomizationStore; reads follow the native visibility of each assembly's Function library, BPM method or updatable query (security managers read all); writes are for security managers only",
                // ModifiedOn is UTC: Epicor stamps it so, and Ferry's writes do too. Rows written by Ferry builds before 1.0.0 hold server local time.
                recordedClockOffsetMinutes = 0,
            },
        }
    );
    return;
}
if (
    !new[]
    {
        "stat",
        "list",
        "read.acquire",
        "read.begin",
        "read.status",
        "read",
        "read.close",
        "publish",
        "reconcile",
        "updateMetadata",
        "delete",
    }.Contains(op)
)
    throw fault("INVALID_REQUEST", "Unsupported operation.");
// Writes change the compiled assemblies the server runs, directly and with no native service check.
// Only security managers may write.
if (new[] { "publish", "reconcile", "updateMetadata", "delete" }.Contains(op) && !Session.SecurityManager)
    throw fault("ACCESS_DENIED", "Changing the CustomizationStore is available to Epicor security managers only.");
var location =
    a["location"] as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject { ["view"] = "root" };
var key = (Newtonsoft.Json.Linq.JObject)location.DeepClone();
key.Remove("create");
string view = key.Value<string>("view"),
    folder = key.Value<string>("folder"),
    assembly = key.Value<string>("assembly"),
    version = key.Value<string>("version"),
    payload = key.Value<string>("payload");
if (
    !new[] { "root", "folder", "file" }.Contains(view)
    || key.Properties().Any(p => !new[] { "view", "folder", "assembly", "version", "payload" }.Contains(p.Name))
)
    throw fault("INVALID_REQUEST", "Invalid CustomizationStore selection.");
if (
    view == "root" && key.Properties().Count() != 1
    || view == "folder" && (key.Property("folder") == null || key.Properties().Count() != 2)
    || view == "file"
        && (
            key.Properties().Count() != 5
            || key.Property("folder") == null
            || key.Property("assembly") == null
            || key.Property("version") == null
            || !new[] { "Data", "Symbols" }.Contains(payload)
        )
)
    throw fault("INVALID_REQUEST", "Exact Folder/Assembly/Version and payload are required.");
if (
    key.Properties()
        .Any(p =>
            p.Value.Type != Newtonsoft.Json.Linq.JTokenType.String
            && p.Value.Type != Newtonsoft.Json.Linq.JTokenType.Null
        )
)
    throw fault("INVALID_REQUEST", "Identity values must be strings or null.");
// Reads follow the native rule for the source each compiled assembly was built from
// (docs/CUSTOMIZATIONSTORE.md, "Who can read what"). Security managers read everything.
// A check that cannot complete denies. Decisions are cached for this call only.
var storeReadDecisions = new System.Collections.Generic.Dictionary<Tuple<string, string>, bool>();
var storeVisibleCache = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(StringComparer.Ordinal);
// The native REST dispatch checks the service code, then service.method (Ice.Manager.Security.CheckSecurityAccess).
// Ferry calls the service in process, so it makes the same two checks itself.
bool storeBpmServiceAllowed() =>
    Ice.Manager.Security.CheckSecurityAccess("BO.BpMethod")
    && Ice.Manager.Security.CheckSecurityAccess("BO.BpMethod.GetRowsEx");
// BpMethodSvc.GetRowsEx applies the native visibility filter for the source (BpMethod GetRowsWhereUpdater*).
// BO hides Base Processing directives from users without BPM Advanced User.
// BO also limits non-super-users to methods with Flags & 256.
// DQ shows only updatable, non-system queries of this company that the caller wrote or that are shared.
// No [BpMethod].[BusinessObject] = N'...' clause is sent, because that skips the DQ filter.
Newtonsoft.Json.Linq.JObject storeVisibleMethods(string source, string whereMethod)
{
    Newtonsoft.Json.Linq.JObject rows;
    // One native call per distinct selection per Ferry call: several Ubaq assemblies share one candidate query.
    if (storeVisibleCache.TryGetValue(source + "\n" + whereMethod, out rows))
        return rows;
    this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
    {
        bool morePages;
        rows = Newtonsoft.Json.Linq.JObject.FromObject(svc.GetRowsEx(source, whereMethod, "", 0, 0, out morePages));
    });
    storeVisibleCache[source + "\n" + whereMethod] = rows;
    return rows;
}
System.Collections.Generic.IEnumerable<Newtonsoft.Json.Linq.JObject> storeRows(Newtonsoft.Json.Linq.JObject tableset, string table) =>
    (tableset?[table] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>();
// The compiled Ubaq assembly name for a DQ method code: Ice.CO1/My_Query.Update -> Ice.Ubaq.CO1.My.Query.Update.
string storeUbaqAssembly(string code)
{
    int first = (code ?? "").IndexOf('.'),
        last = (code ?? "").LastIndexOf('.');
    if (first < 1 || last <= first + 1 || last == code.Length - 1)
        return null;
    return code.Substring(0, first) + ".Ubaq." + code.Substring(first + 1, last - first - 1).Replace('_', '.').Replace('/', '.')
        + "." + code.Substring(last + 1);
}
bool storeReadDecision(string f, string n)
{
    string[] parts = n.Split('.');
    if (f == ":Efx")
    {
        // efx.<library id>: readable when the Function designer returns that library to this caller.
        // GetLibrary can return an empty set without throwing, so the library row must be present.
        if (!n.StartsWith("efx.", StringComparison.OrdinalIgnoreCase) || n.Length == 4)
            return false;
        string libraryId = n.Substring(4);
        Newtonsoft.Json.Linq.JObject library = null;
        this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
            library = Newtonsoft.Json.Linq.JObject.FromObject(svc.GetLibrary(libraryId))
        );
        return storeRows(library, "EfxLibrary")
            .Any(row => String.Equals(row.Value<string>("LibraryID"), libraryId, StringComparison.OrdinalIgnoreCase));
    }
    if (f == "BO")
    {
        // <System>.Bpm.<rest> compiles method <System>.<rest>. Readable when the caller sees the method and
        // every directive stored for it, so a hidden Base Processing or other-company directive denies.
        if (parts.Length < 4 || parts.Any(p => p.Length == 0) || !String.Equals(parts[1], "Bpm", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!storeBpmServiceAllowed())
            return false;
        string code = parts[0] + "." + String.Join(".", parts.Skip(2));
        var visible = storeVisibleMethods("BO", "BpMethodCode = '" + code.Replace("'", "''") + "'");
        if (!storeRows(visible, "BpMethod").Any(row => String.Equals(row.Value<string>("BpMethodCode"), code, StringComparison.OrdinalIgnoreCase)))
            return false;
        // Compare directive identities, not counts: a directive swapped between the two reads is caught.
        var seen = new System.Collections.Generic.HashSet<Guid>();
        foreach (var row in storeRows(visible, "BpDirective"))
        {
            Guid id;
            if (String.Equals(row.Value<string>("BpMethodCode"), code, StringComparison.OrdinalIgnoreCase)
                && Guid.TryParse(row["DirectiveID"]?.ToString() ?? "", out id))
                seen.Add(id);
        }
        return Db.BpDirective.Where(row => row.Source == "BO" && row.BpMethodCode == code)
            .Select(row => row.DirectiveID)
            .ToList()
            .All(seen.Contains);
    }
    if (f == "Ubaq")
    {
        // The name is lossy (_ and / both become .), so map every stored DQ method forward. Readable only when
        // at least one method compiles to this name and the caller can see every one that does.
        if (parts.Length < 4 || parts.Any(p => p.Length == 0) || !String.Equals(parts[1], "Ubaq", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!storeBpmServiceAllowed())
            return false;
        string head = parts[0] + ".",
            tail = "." + parts[parts.Length - 1];
        var owners = Db.BpMethod.Where(row => row.Source == "DQ" && row.BpMethodCode.StartsWith(head) && row.BpMethodCode.EndsWith(tail))
            .Select(row => row.BpMethodCode)
            .ToList()
            .Where(code => String.Equals(storeUbaqAssembly(code), n, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (owners.Count == 0)
            return false;
        string pattern = (head + "%" + tail).Replace("'", "''");
        var visibleCodes = new System.Collections.Generic.HashSet<string>(
            storeRows(storeVisibleMethods("DQ", "BpMethodCode LIKE '" + pattern + "'"), "BpMethod").Select(row => row.Value<string>("BpMethodCode") ?? ""),
            StringComparer.OrdinalIgnoreCase
        );
        return owners.All(visibleCodes.Contains);
    }
    if (f == "DT")
        return storeBpmServiceAllowed();
    // Other folders (EI and any unmapped folder) have no traced owner: security managers only.
    return false;
}
bool storeReadAllowed(string f, string n)
{
    if (Session.SecurityManager)
        return true;
    var cacheKey = Tuple.Create(f ?? "", n ?? "");
    bool allowed;
    if (storeReadDecisions.TryGetValue(cacheKey, out allowed))
        return allowed;
    try
    {
        allowed = storeReadDecision(f ?? "", n ?? "");
    }
    catch (Exception)
    {
        // Epicor refuses some checks by throwing (for example the Function designer without designer rights).
        allowed = false;
    }
    storeReadDecisions[cacheKey] = allowed;
    return allowed;
}
// Project before enumeration. Never select an entity for metadata operations.
var metadata = Db
    .CustomizationStore.OrderBy(r => r.Folder)
    .ThenBy(r => r.Assembly)
    .ThenBy(r => r.Version)
    .Select(r => new
    {
        r.Folder,
        r.Assembly,
        r.Version,
        r.ModifiedOn,
        r.ForcePdbLoad,
        DataLength = r.Data == null ? (long?)null : (long)r.Data.Length,
        SymbolsLength = r.Symbols == null ? (long?)null : (long)r.Symbols.Length,
    });
Newtonsoft.Json.Linq.JObject fileInfo(
    string f,
    string n,
    string v,
    string p,
    long? len,
    long? symbols,
    DateTime modified,
    bool force,
    string info = null,
    bool hasData = true
)
{
    string display = n ?? "";
    if (!display.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        display += ".dll";
    if (p == "Symbols")
        display = display.Substring(0, display.Length - 4) + ".pdb";
    return Newtonsoft.Json.Linq.JObject.FromObject(
        new
        {
            location = new
            {
                view = "file",
                folder = f,
                assembly = n,
                version = v,
                payload = p,
            },
            kind = "file",
            fileName = display,
            byteLength = (long?)len,
            revision = (string)null,
            contentType = (string)null,
            modifiedAt = modified,
            createdAt = (DateTime?)null,
            createdBy = (string)null,
            modifiedBy = (string)null,
            provider = new
            {
                folder = f,
                assembly = n,
                version = v,
                payload = p,
                forcePdbLoad = force,
                hasSymbols = symbols.HasValue,
                relatedFolder = f,
                relatedAssembly = n,
                relatedVersion = v,
                relatedPayload = p == "Data" ? "Symbols" : "Data",
                relatedExists = p == "Symbols" ? hasData : symbols.HasValue,
                info,
            },
        }
    );
}
var create = location["create"] as Newtonsoft.Json.Linq.JObject;
if (location.Property("create") != null && create == null)
    throw fault("INVALID_REQUEST", "Creation options must be an object.");
if (
    create != null
    && (
        create.Properties().Any(p => !new[] { "info", "forcePdbLoad", "symbols" }.Contains(p.Name))
        || create["info"] != null
            && create["info"].Type != Newtonsoft.Json.Linq.JTokenType.String
            && create["info"].Type != Newtonsoft.Json.Linq.JTokenType.Null
        || create["forcePdbLoad"] != null
            && create["forcePdbLoad"].Type != Newtonsoft.Json.Linq.JTokenType.Boolean
        || payload == "Symbols" && create["symbols"] != null
    )
)
    throw fault("INVALID_REQUEST", "Invalid creation options.");
if (op == "list")
{
    if (view == "file" || create != null)
        throw fault("INVALID_REQUEST", "Browse root or a logical folder.");
    foreach (string scalar in new[] { "fileNamePrefix", "fileNameExact", "nameContains", "kind", "cursor" })
        if (a.Property(scalar) != null && a[scalar].Type != Newtonsoft.Json.Linq.JTokenType.String)
            throw fault("INVALID_REQUEST", "Listing predicates must be strings.");
    int page = a.Value<int?>("pageSize") ?? 0;
    long offset = 0;
    string cursor = a.Value<string>("cursor") ?? "",
        kind = a.Value<string>("kind") ?? "both",
        filter = a.Value<string>("nameContains") ?? "",
        prefix = a.Value<string>("fileNamePrefix") ?? "",
        exact = a.Value<string>("fileNameExact");
    bool recursive = a.Value<bool?>("recursive") ?? false;
    var listingFacts = new Newtonsoft.Json.Linq.JObject
    {
        ["location"] = key,
        ["kind"] = kind,
        ["nameContains"] = filter,
        ["fileNamePrefix"] = prefix,
        ["fileNameExact"] = exact,
        ["recursive"] = recursive,
    };
    string listingDigest = digest(listingFacts);
    if (cursor.Length > 0)
    {
        var parts = cursor.Split(':');
        if (
            parts.Length != 3
            || parts[0] != "c1"
            || parts[2] != listingDigest
            || !long.TryParse(
                parts[1],
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out offset
            )
            || offset < 0
        )
            throw fault(
                "INVALID_REQUEST",
                "Cursor belongs to another listing. Restart with the original filter facts."
            );
    }
    if (page < 1 || !new[] { "both", "file", "directory" }.Contains(kind))
        throw fault("INVALID_REQUEST", "Invalid listing options.");
    var results = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
    long matching = 0;
    bool found = false;
    Action<Newtonsoft.Json.Linq.JObject> emit = row =>
    {
        string display = row.Value<string>("fileName") ?? "";
        if (
            kind != "both" && row.Value<string>("kind") != kind
            || display.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
            || !display.StartsWith(prefix, StringComparison.Ordinal)
            || exact != null && !String.Equals(display, exact, StringComparison.Ordinal)
        )
            return;
        if (matching++ >= offset && results.Count <= page)
            results.Add(row);
    };
    // Native collations can fold case or accents. The final ordinal display-name predicates
    // deliberately run over metadata only; no payload is loaded to filter a filename.
    Action<string> emitFolderFiles = selectedFolder =>
    {
        var folderRows = metadata.Where(r => r.Folder == selectedFolder);
        // A non-manager's read check queries Epicor per assembly, so the folder reader closes first.
        foreach (var row in Session.SecurityManager ? folderRows.AsEnumerable() : folderRows.ToList())
        {
            if (!String.Equals(row.Folder, selectedFolder, StringComparison.Ordinal))
                continue;
            found = true;
            if (!storeReadAllowed(row.Folder, row.Assembly))
                continue;
            if (row.DataLength.HasValue)
                emit(
                    fileInfo(
                        row.Folder,
                        row.Assembly,
                        row.Version,
                        "Data",
                        row.DataLength,
                        row.SymbolsLength,
                        row.ModifiedOn,
                        row.ForcePdbLoad
                    )
                );
            if (row.SymbolsLength.HasValue)
                emit(
                    fileInfo(
                        row.Folder,
                        row.Assembly,
                        row.Version,
                        "Symbols",
                        row.SymbolsLength,
                        row.SymbolsLength,
                        row.ModifiedOn,
                        row.ForcePdbLoad,
                        null,
                        row.DataLength.HasValue
                    )
                );
            if (results.Count > page)
                break;
        }
    };
    // Dispose the folder reader before opening any per-folder query (MARS is unnecessary).
    if (view == "root")
        foreach (
            var f in Db
                .CustomizationStore.Select(r =>
                    Microsoft.EntityFrameworkCore.RelationalDbFunctionsExtensions.Collate(
                        Microsoft.EntityFrameworkCore.EF.Functions,
                        r.Folder,
                        "Latin1_General_100_BIN2"
                    )
                )
                .Distinct()
                .OrderBy(f => f)
                .ToList()
        )
        {
            emit(
                Newtonsoft.Json.Linq.JObject.FromObject(
                    new
                    {
                        location = new { view = "folder", folder = f },
                        kind = "directory",
                        fileName = f,
                        byteLength = (long?)null,
                        revision = (string)null,
                    }
                )
            );
            if (recursive && results.Count <= page)
                emitFolderFiles(f);
            if (results.Count > page)
                break;
        }
    else
    {
        emitFolderFiles(folder);
        if (!found)
            throw fault("NOT_FOUND", "Logical folder not found.");
    }
    respond(
        new
        {
            files = results.Take(page).ToArray(),
            nextCursor = results.Count > page
                ? "c1:"
                    + checked(offset + page).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ":"
                    + listingDigest
                : null,
            filterExecution = "native folder predicate; final ordinal display-name filtering over metadata",
            consistency = "fresh live listing per page",
        }
    );
    return;
}
if (op == "stat")
{
    if (a.Value<bool?>("validateOnly") == true)
    {
        if (view != "file" || !new[] { "fail", "overwrite" }.Contains(a.Value<string>("onExists")))
            throw fault(
                "INVALID_REQUEST",
                "Publication supports fail or explicit overwrite of Data or Symbols."
            );
        if (create?["symbols"] != null)
            ordinary((Newtonsoft.Json.Linq.JObject)create["symbols"]);
        respond(new { valid = true });
        return;
    }
    if (create != null)
        throw fault("INVALID_REQUEST", "Creation options are only for publication.");
    if (view != "file")
    {
        bool exists =
            view == "root"
            || Db.CustomizationStore.Where(r => r.Folder == folder)
                .Select(r => r.Folder)
                .AsEnumerable()
                .Any(f => String.Equals(f, folder, StringComparison.Ordinal));
        respond(
            exists
                ? (object)
                    new
                    {
                        exists = true,
                        file = new
                        {
                            location = key,
                            kind = "directory",
                            fileName = view == "root" ? "" : folder,
                            byteLength = (long?)null,
                            revision = (string)null,
                        },
                    }
                : new { exists = false }
        );
        return;
    }
    // Checked before the lookup, so a refused caller learns nothing about whether the file exists.
    if (!storeReadAllowed(folder, assembly))
        throw fault("ACCESS_DENIED", "Epicor does not let this caller see the source of this compiled assembly.");
    var selected = metadata
        .Where(r => r.Folder == folder && r.Assembly == assembly && r.Version == version)
        .Take(2)
        .ToList();
    if (selected.Count > 1)
        throw fault("CONFLICT", "Ambiguous store identity.");
    var selectedRow = selected.SingleOrDefault();
    if (
        selectedRow == null
        || selectedRow.Folder != folder
        || selectedRow.Assembly != assembly
        || selectedRow.Version != version
        || (payload == "Symbols" ? !selectedRow.SymbolsLength.HasValue : !selectedRow.DataLength.HasValue)
    )
    {
        respond(new { exists = false });
        return;
    }
    var info = Db
        .CustomizationStore.Where(c => c.Folder == folder && c.Assembly == assembly && c.Version == version)
        .Select(c => c.Info)
        .Single();
    respond(
        new
        {
            exists = true,
            file = fileInfo(
                selectedRow.Folder,
                selectedRow.Assembly,
                selectedRow.Version,
                payload,
                payload == "Data" ? selectedRow.DataLength : selectedRow.SymbolsLength,
                selectedRow.SymbolsLength,
                selectedRow.ModifiedOn,
                selectedRow.ForcePdbLoad,
                info,
                selectedRow.DataLength.HasValue
            ),
        }
    );
    return;
}
if (view != "file")
    throw fault("INVALID_REQUEST", "File selection required.");
// Closing an owned snapshot stays open: it only releases what the caller already holds.
if (new[] { "read.begin", "read.status", "read", "read.acquire" }.Contains(op) && !storeReadAllowed(folder, assembly))
    throw fault("ACCESS_DENIED", "Epicor does not let this caller see the source of this compiled assembly.");
var root = new Ice.Customization.Sandbox.FilePath(
    Ice.Customization.Sandbox.ServerFolder.UserData,
    String.Join("/", "Ferry", Session.CompanyID, "_customizationStore")
);
native.Directory.CreateDirectory(root);
var guard = new Ice.Customization.Sandbox.FilePath(root, "scope.lock");
if (op == "updateMetadata" || op == "delete")
{
    if (create != null || a.Value<string>("expectedRevision") != null)
        throw fault(
            "INVALID_REQUEST",
            "Mutation requires an exact key without creation options or an unsupported revision guard."
        );
    owned(
        () =>
            native.File.Open(
                guard,
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.None
            ),
        mutationLock =>
        {
            var candidates = Db
                .CustomizationStore.Where(r =>
                    r.Folder == folder && r.Assembly == assembly && r.Version == version
                )
                .ToList();
            var record = candidates.SingleOrDefault(r =>
                String.Equals(r.Folder, folder, StringComparison.Ordinal)
                && String.Equals(r.Assembly, assembly, StringComparison.Ordinal)
                && String.Equals(r.Version, version, StringComparison.Ordinal)
            );
            if (record == null)
            {
                if (op == "delete")
                {
                    respond(new { deleted = false, location = key });
                    return;
                }
                throw fault("NOT_FOUND", "CustomizationStore key not found.");
            }
            if (op == "delete")
            {
                string scope = a.Value<string>("deleteScope") ?? "payload";
                if (scope != "payload" && scope != "record")
                    throw fault("INVALID_REQUEST", "deleteScope must be payload or record.");
                // Guarded delete: the selected payload's length and SHA-256 go together. They are checked under the store lock,
                // just before the delete. Writers outside Ferry do not take that lock, so the check is not atomic.
                var expectedByteLength = a.Value<long?>("expectedByteLength");
                var expectedSha256 = (a.Value<string>("expectedSha256") ?? "").ToLowerInvariant();
                if (
                    expectedByteLength.HasValue != (expectedSha256.Length > 0)
                    || expectedByteLength < 0
                    || expectedSha256.Length > 0
                        && !System.Text.RegularExpressions.Regex.IsMatch(expectedSha256, "^[a-f0-9]{64}$")
                )
                    throw fault(
                        "INVALID_REQUEST",
                        "A guarded delete names the expected length and SHA-256 together."
                    );
                if (expectedByteLength.HasValue)
                {
                    if (scope == "record")
                        throw fault(
                            "INVALID_REQUEST",
                            "A guard covers one payload; a guarded delete removes that payload only."
                        );
                    var current = payload == "Data" ? record.Data : record.Symbols;
                    if (current == null)
                    {
                        respond(
                            new
                            {
                                deleted = false,
                                location = key,
                                deleteScope = scope,
                                recordDeleted = false,
                            }
                        );
                        return;
                    }
                    if (current.LongLength != expectedByteLength.Value || sha(current) != expectedSha256)
                        throw fault("CONFLICT", "CustomizationStore payload changed.");
                }
                bool existed = scope == "record" || (payload == "Data" ? record.Data : record.Symbols) != null;
                if (scope == "record")
                    Db.DeleteObject(record);
                else
                {
                    if (payload == "Data")
                        record.Data = null;
                    else
                        record.Symbols = null;
                    if (record.Data == null && record.Symbols == null)
                        Db.DeleteObject(record);
                    else
                        record.ModifiedOn = DateTime.UtcNow;
                }
                bridgeNativeEffectInvoked = true;
                Db.SaveChanges();
                var remaining = Db
                    .CustomizationStore.Where(r =>
                        r.Folder == folder && r.Assembly == assembly && r.Version == version
                    )
                    .Select(r => new
                    {
                        r.Folder,
                        r.Assembly,
                        r.Version,
                        r.Data,
                        r.Symbols,
                    })
                    .ToList()
                    .SingleOrDefault(r => r.Folder == folder && r.Assembly == assembly && r.Version == version);
                if (
                    remaining != null
                    && (scope == "record" || (payload == "Data" ? remaining.Data : remaining.Symbols) != null)
                )
                    throw fault("INTEGRITY", "Deleted payload remains in independent readback.");
                respond(
                    new
                    {
                        deleted = existed,
                        location = key,
                        deleteScope = scope,
                        recordDeleted = remaining == null,
                    }
                );
                return;
            }
            var patch = a["patch"] as Newtonsoft.Json.Linq.JObject;
            if (
                patch == null
                || patch.Properties().Any(p => !new[] { "info", "forcePdbLoad" }.Contains(p.Name))
            )
                throw fault("INVALID_REQUEST", "Only info and forcePdbLoad metadata are editable.");
            if (
                patch.Property("info") != null
                    && patch["info"].Type != Newtonsoft.Json.Linq.JTokenType.Null
                    && patch["info"].Type != Newtonsoft.Json.Linq.JTokenType.String
                || patch.Property("forcePdbLoad") != null
                    && patch["forcePdbLoad"].Type != Newtonsoft.Json.Linq.JTokenType.Boolean
            )
                throw fault("INVALID_REQUEST", "Invalid metadata value type.");
            if (patch.Property("info") != null)
                record.Info = patch.Value<string>("info");
            if (patch.Property("forcePdbLoad") != null)
                record.ForcePdbLoad = patch.Value<bool>("forcePdbLoad");
            record.ModifiedOn = DateTime.UtcNow;
            string wantedInfo = record.Info;
            bool wantedForce = record.ForcePdbLoad;
            bridgeNativeEffectInvoked = true;
            Db.SaveChanges();
            var confirmed = Db
                .CustomizationStore.Where(r =>
                    r.Folder == folder && r.Assembly == assembly && r.Version == version
                )
                .Select(r => new
                {
                    r.Info,
                    r.ForcePdbLoad,
                    r.ModifiedOn,
                    DataLength = r.Data == null ? (long?)null : (long)r.Data.Length,
                    SymbolsLength = r.Symbols == null ? (long?)null : (long)r.Symbols.Length,
                })
                .Single();
            if (confirmed.Info != wantedInfo || confirmed.ForcePdbLoad != wantedForce)
                throw fault("INTEGRITY", "Metadata readback mismatch.");
            // Return the updated fields and the independently observed payload metadata
            // the I/O coordinator needs. Do not load bytes.
            respond(
                new
                {
                    updated = true,
                    location = key,
                    info = confirmed.Info,
                    forcePdbLoad = confirmed.ForcePdbLoad,
                    revision = (string)null,
                    file = fileInfo(
                        folder,
                        assembly,
                        version,
                        payload,
                        payload == "Data" ? confirmed.DataLength : confirmed.SymbolsLength,
                        confirmed.SymbolsLength,
                        confirmed.ModifiedOn,
                        confirmed.ForcePdbLoad,
                        confirmed.Info,
                        confirmed.DataLength.HasValue
                    ),
                }
            );
        }
    );
    return;
}

// Scope guard coordinates writer acquisition and retirement, never ordinary source capture.
var publicationGuard = new Ice.Customization.Sandbox.FilePath(root, "publish.scope.lock");
Func<Guid, string> transferPhase = null;
// Snapshot reads never take this exclusive per-user guard. Other calls sweep only when it is free.
// A busy guard means another request is working; maintenance waits for a later call.
IDisposable maintenanceGuard = null;
if (op != "read" && op != "read.acquire" && op != "read.status")
    try
    {
        maintenanceGuard = native.File.Open(
            publicationGuard,
            System.IO.FileMode.OpenOrCreate,
            System.IO.FileAccess.ReadWrite,
            System.IO.FileShare.None
        );
    }
    catch (System.IO.IOException) { }
if (maintenanceGuard != null)
    owned(
        () => maintenanceGuard,
        maintenance =>
        {
            // Remove snapshot locks whose snapshot directory is gone. A held lock cannot be deleted, so it stays.
            foreach (
                var stale in native
                    .Directory.GetFiles(root)
                    .Where(f =>
                        System.Text.RegularExpressions.Regex.IsMatch(nativeLeaf(f), "^lock-[a-f0-9]{32}$")
                    )
            )
            {
                if (
                    native.Directory.Exists(
                        new Ice.Customization.Sandbox.FilePath(root, nativeLeaf(stale).Substring(5))
                    )
                )
                    continue;
                try
                {
                    native.File.Delete(stale);
                }
                catch (System.IO.IOException) { }
            }
            foreach (
                var dir in native
                    .Directory.GetDirectories(root)
                    .Where(d =>
                        System.Text.RegularExpressions.Regex.IsMatch(nativeLeaf(d), "^publish-[a-f0-9]{32}$")
                    )
            )
            {
                var receiptPath = new Ice.Customization.Sandbox.FilePath(dir, "state.json");
                if (!native.File.Exists(receiptPath) || loadIfOwned(receiptPath) == null)
                    continue;
                var writerPath = new Ice.Customization.Sandbox.FilePath(dir, "writer.lock");
                bool remove = false;
                try
                {
                    owned(
                        () =>
                            native.File.Open(
                                writerPath,
                                System.IO.FileMode.OpenOrCreate,
                                System.IO.FileAccess.ReadWrite,
                                System.IO.FileShare.None
                            ),
                        writer =>
                        {
                            var receipt = loadIfOwned(receiptPath);
                            if (
                                receipt == null
                                || !new[] { "complete", "rejected" }.Contains(receipt.Value<string>("phase"))
                            )
                                return;
                            if (transferPhase == null)
                            {
                                var acquired = EfxLib.Ferry.Dispatch(
                                    "upload.status.acquire",
                                    typedRequest(new Newtonsoft.Json.Linq.JObject()),
                                    ""
                                );
                                if (!acquired.oSuccess)
                                    throw fault(acquired.oErrorCode, acquired.oErrorMessage);
                                var table = acquired.oData?.Tables["TransferStatus"];
                                if (
                                    table == null
                                    || table.Rows.Count != 1
                                    || !table.Columns.Contains("ContractVersion")
                                    || !table.Columns.Contains("ReadPhase")
                                    || !(table.Rows[0]["ContractVersion"] is int)
                                    || (int)table.Rows[0]["ContractVersion"] != 1
                                    || !(table.Rows[0]["ReadPhase"] is Func<Guid, string>)
                                )
                                    throw fault("INVALID_CONTRACT", "Invalid transfer-status capability.");
                                transferPhase = (Func<Guid, string>)table.Rows[0]["ReadPhase"];
                            }
                            bool retired = false;
                            string phase = null;
                            try
                            {
                                phase = transferPhase(Guid.Parse(receipt.Value<string>("id")));
                            }
                            catch (Exception e)
                            {
                                if (e.Data["Ferry.v1.Code"] as string == "NOT_FOUND")
                                    retired = true;
                                else
                                    return;
                            }
                            if (!retired && phase != "closed")
                                return;
                            var allowed = new[]
                            {
                                "state.json",
                                "state.json.tmp",
                                "symbols.bin",
                                "writer.lock",
                            };
                            if (
                                native.Directory.GetFiles(dir).Any(f => !allowed.Contains(nativeLeaf(f)))
                                || native.Directory.GetDirectories(dir).Length > 0
                            )
                                return;
                            foreach (var leaf in allowed.Where(n => n != "state.json" && n != "writer.lock"))
                            {
                                var path = new Ice.Customization.Sandbox.FilePath(dir, leaf);
                                if (native.File.Exists(path))
                                    native.File.Delete(path);
                            }
                            native.File.Delete(receiptPath);
                            remove = true;
                        }
                    );
                }
                catch (System.IO.IOException)
                {
                    continue;
                }
                // Scope guard prevents another writer from acquiring/recreating this per-operation guard.
                if (remove)
                {
                    native.File.Delete(writerPath);
                    native.Directory.Delete(dir);
                }
            }
        }
    );

if (op == "read.status" || op == "read.begin" || op == "read" || op == "read.acquire" || op == "read.close")
{
    if (create != null)
        throw fault("INVALID_REQUEST", "Creation fields do not identify a snapshot.");
    var id = guid(a.Value<string>("snapshotId"));
    var dir = new Ice.Customization.Sandbox.FilePath(root, id);
    Func<string, Ice.Customization.Sandbox.FilePath> path = n => new Ice.Customization.Sandbox.FilePath(dir, n);
    var snapshotLock = new Ice.Customization.Sandbox.FilePath(root, "lock-" + id);
    // An absent snapshot needs no lock. Checking first avoids creating a lock file for it.
    if (op != "read.begin" && !native.Directory.Exists(dir))
    {
        if (op != "read.close")
            throw fault("NOT_FOUND", "Snapshot not found.");
        try
        {
            if (native.File.Exists(snapshotLock))
                native.File.Delete(snapshotLock);
        }
        catch (System.IO.IOException) { }
        respond(new { closed = true });
        return;
    }
    // Ready content is immutable, so readers share the lock. Begin and close still take it exclusively.
    bool sharedRead = op == "read" || op == "read.acquire" || op == "read.status";
    bool snapshotRemoved = false;
    owned(
        () =>
            sharedRead
                ? native.File.Open(
                    snapshotLock,
                    System.IO.FileMode.OpenOrCreate,
                    System.IO.FileAccess.Read,
                    System.IO.FileShare.Read
                )
                : native.File.Open(
                    snapshotLock,
                    System.IO.FileMode.OpenOrCreate,
                    System.IO.FileAccess.ReadWrite,
                    System.IO.FileShare.None
                ),
        g =>
        {
            bool exists = native.Directory.Exists(dir);
            if (!exists && op != "read.begin")
            {
                if (op == "read.close")
                {
                    respond(new { closed = true });
                    return;
                }
                throw fault("NOT_FOUND", "Snapshot not found.");
            }
            if (!exists)
                native.Directory.CreateDirectory(dir);
            Newtonsoft.Json.Linq.JObject state = null;
            foreach (var name in new[] { "closing.json", "owner.json" })
                if (native.File.Exists(path(name)))
                {
                    state = load(path(name));
                    break;
                }
            if (state == null && native.File.Exists(path("owner.json.tmp")))
                state = load(path("owner.json.tmp"));
            if (
                state != null
                && (state.Value<string>("id") != id || state.Value<string>("requestHash") != digest(key))
            )
                throw fault("CONFLICT", "Snapshot identity mismatch.");
            if (op == "read.close")
            {
                if (state == null)
                {
                    if (
                        native.Directory.GetFiles(dir).Length > 0
                        || native.Directory.GetDirectories(dir).Length > 0
                    )
                        throw fault("INTEGRITY", "Unknown snapshot ownership.");
                    native.Directory.Delete(dir);
                    snapshotRemoved = true;
                    respond(new { closed = true });
                    return;
                }
                // Refuse child directories before deleting any owned payload or journal.
                save(path("closing.json"), state);
                var allowed = new[]
                {
                    "owner.json",
                    "owner.json.tmp",
                    "ready.json",
                    "ready.json.tmp",
                    "content.bin",
                    "closing.json",
                    "closing.json.tmp",
                };
                if (
                    native.Directory.GetFiles(dir).Any(f => !allowed.Contains(nativeLeaf(f)))
                    || native.Directory.GetDirectories(dir).Length > 0
                )
                    throw fault("INTEGRITY", "Unknown snapshot resources.");
                foreach (var name in allowed.Where(n => n != "closing.json"))
                    if (native.File.Exists(path(name)))
                        native.File.Delete(path(name));
                native.File.Delete(path("closing.json"));
                native.Directory.Delete(dir);
                snapshotRemoved = true;
                respond(new { closed = true });
                return;
            }
            if (native.File.Exists(path("closing.json")) || native.File.Exists(path("closing.json.tmp")))
                throw fault("CONFLICT", "Snapshot close is incomplete.");
            if (op == "read.status")
            {
                if (!native.File.Exists(path("ready.json")))
                    throw fault("NOT_FOUND", "Snapshot is not ready.");
                var ready = load(path("ready.json"));
                if (
                    ready.Value<string>("requestHash") != digest(key)
                    || size(path("content.bin")) != ready.Value<long>("byteLength")
                )
                    throw fault("INTEGRITY", "Invalid ready snapshot.");
                respond(
                    new
                    {
                        snapshotId = id,
                        location = key,
                        byteLength = ready.Value<long>("byteLength"),
                        contentSha256 = ready.Value<string>("contentSha256"),
                        revision = (string)null,
                    }
                );
                return;
            }
            if (op == "read.begin")
            {
                if (native.File.Exists(path("ready.json")))
                {
                    var ready = load(path("ready.json"));
                    if (
                        ready.Value<string>("requestHash") != digest(key)
                        || size(path("content.bin")) != ready.Value<long>("byteLength")
                    )
                        throw fault("INTEGRITY", "Invalid ready snapshot.");
                    respond(
                        new
                        {
                            snapshotId = id,
                            location = key,
                            byteLength = ready.Value<long>("byteLength"),
                            contentSha256 = ready.Value<string>("contentSha256"),
                            revision = (string)null,
                        }
                    );
                    return;
                }
                if (state != null || native.Directory.GetFiles(dir).Length > 0)
                    throw fault("CONFLICT", "Incomplete snapshot must be closed before a new ID.");
                state = owner(id, key);
                state["location"] = key.DeepClone();
                state["snapshotId"] = id;
                state["revision"] = null;
                save(path("owner.json"), state);
                var selected =
                    payload == "Data"
                        ? Db
                            .CustomizationStore.Where(r =>
                                r.Folder == folder && r.Assembly == assembly && r.Version == version
                            )
                            .Select(r => new
                            {
                                r.Folder,
                                r.Assembly,
                                r.Version,
                                Bytes = r.Data,
                            })
                            .Take(2)
                            .ToList()
                        : Db
                            .CustomizationStore.Where(r =>
                                r.Folder == folder && r.Assembly == assembly && r.Version == version
                            )
                            .Select(r => new
                            {
                                r.Folder,
                                r.Assembly,
                                r.Version,
                                Bytes = r.Symbols,
                            })
                            .Take(2)
                            .ToList();
                if (
                    selected.Count != 1
                    || selected[0].Folder != folder
                    || selected[0].Assembly != assembly
                    || selected[0].Version != version
                )
                    throw fault(
                        selected.Count > 1 ? "CONFLICT" : "NOT_FOUND",
                        "Exact store identity unavailable."
                    );
                var bytes = selected[0].Bytes;
                if (bytes == null)
                    throw fault("REFERENCE_UNAVAILABLE", "Selected payload is absent.");
                writeBytes(path("content.bin"), bytes);
                state["byteLength"] = bytes.LongLength;
                state["contentSha256"] = sha(bytes);
                if (
                    size(path("content.bin")) != bytes.LongLength
                    || hashFile(path("content.bin")) != sha(bytes)
                )
                    throw fault("INTEGRITY", "Snapshot readback failed.");
                state["phase"] = "ready";
                save(path("ready.json"), state);
                respond(
                    new
                    {
                        snapshotId = id,
                        location = key,
                        byteLength = state.Value<long>("byteLength"),
                        contentSha256 = state.Value<string>("contentSha256"),
                        revision = (string)null,
                    }
                );
                return;
            }
            if (!native.File.Exists(path("ready.json")))
                throw fault("NOT_FOUND", "Snapshot is not ready.");
            state = load(path("ready.json"));
            if (op == "read.acquire")
            {
                nativeCapabilities = snapshotCopy(
                    () => native.File.OpenRead(path("content.bin")),
                    state.Value<long>("byteLength"),
                    state.Value<string>("contentSha256")
                );
                return;
            }
            long offset = a.Value<long?>("offset") ?? -1;
            int length = a.Value<int?>("length") ?? 0;
            if (offset < 0 || length < 1)
                throw fault("INVALID_REQUEST", "Invalid range.");
            if (size(path("content.bin")) != state.Value<long>("byteLength"))
                throw fault("INTEGRITY", "Snapshot length changed.");
            var part = range(path("content.bin"), offset, length);
            oBase64 = Convert.ToBase64String(part);
            respond(
                new
                {
                    location = key,
                    offset,
                    bytesRead = part.Length,
                    byteLength = state.Value<long>("byteLength"),
                    sha256 = sha(part),
                    contentSha256 = state.Value<string>("contentSha256"),
                    revision = (string)null,
                }
            );
        }
    );
    // Delete the lock only after release. A lock another request holds cannot be deleted, so it stays.
    if (snapshotRemoved)
        try
        {
            native.File.Delete(snapshotLock);
        }
        catch (System.IO.IOException) { }
    return;
}
__PUBLICATION__
