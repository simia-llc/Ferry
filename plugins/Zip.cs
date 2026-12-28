// FerryZip: complete immutable artifacts; one shared engine for create/open/edit.
oResult = "";
oBase64 = "";
var a = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
    iArguments ?? "{}",
    new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }
);
string op = iOperation ?? "";
Action<object> respond = value => oResult = Newtonsoft.Json.JsonConvert.SerializeObject(value);
void describe()
{
    respond(
        new
        {
            contractVersion = 1,
            name = "Managed ZIP archives",
            operations = new[]
            {
                "stat",
                "list",
                "read.acquire",
                "read.session.acquire",
                "read.entries.acquire",
                "read.begin",
                "read.status",
                "read",
                "read.close",
                "archive.read.acquire",
                "archive.create",
                "archive.open",
                "archive.edit",
                "archive.save",
                "archive.status",
                "archive.reconcile",
                "archive.cancel",
                "archive.close",
            },
            locationFields = new[]
            {
                new
                {
                    name = "archiveId",
                    type = "string",
                    required = true,
                },
                new
                {
                    name = "view",
                    type = "string",
                    required = true,
                },
                new
                {
                    name = "path",
                    type = "string",
                    required = false,
                },
            },
            metadataFields = new object[0],
            enums = new
            {
                saveMode = new[] { "SaveAs", "ReplaceOriginal" },
                namePolicy = new[] { "exact", "portable" },
                compression = new[] { "Optimal", "Fastest", "NoCompression" },
            },
            capabilities = new
            {
                archive = true,
                rangeRead = false,
                readSnapshot = true,
                snapshotRequired = true,
                recursiveListing = true,
                wholeObjectBuffering = false,
                publication = "explicit archive.save",
                conditionalReplacement = false,
                zip64 = true,
                maxArchiveBytes = (long?)null,
                maxEntryBytes = (long?)null,
                maxTotalBytes = (long?)null,
                maxTemporaryBytes = (long?)null,
                maxEntries = (int?)null,
                maxSources = (int?)null,
                maxNameBytes = (int)UInt16.MaxValue,
                maxReadBytes = Int32.MaxValue,
                maxOwnerRecords = (int?)null,
                readyHours = (int?)null,
                receiptDays = (int?)null,
                workSeconds = (int?)null,
                retention = "explicit close; recovery receipts retained",
                defaultTransferChunkBytes = 1048576,
            },
        }
    );
}
// Static empty descriptors need neither filesystem nor stream capabilities.
// Nonempty requests retain the existing option validation below.
if (op == "describe" && a.Count == 0 && String.IsNullOrEmpty(iBase64))
{
    describe();
    return;
}
__OWNED_IO__
__ARCHIVE_ENGINE__
if (!String.IsNullOrEmpty(iBase64))
    throw fault("INVALID_REQUEST", "Archive operations accept source references, not inline bytes.");
if (op == "describe")
{
    describe();
    return;
}
if (
    !new[]
    {
        "stat",
        "list",
        "read.acquire",
        "read.session.acquire",
        "read.entries.acquire",
        "read.begin",
        "read.status",
        "read",
        "read.close",
        "archive.read.acquire",
        "archive.create",
        "archive.open",
        "archive.edit",
        "archive.save",
        "archive.status",
        "archive.reconcile",
        "archive.cancel",
        "archive.close",
    }.Contains(op)
)
    throw fault("INVALID_REQUEST", "Unsupported archive operation.");
__ARCHIVE_REQUEST_READER__
__ARCHIVE_STATE__
__ARCHIVE_SNAPSHOTS__
__ARCHIVE_SESSION__
__ARCHIVE_ENTRY_READER__
if (op == "archive.cancel")
{
    var id = guid(a.Value<string>("requestId"));
    var state = stateFor(id);
    if (new[] { "saving", "uncertain", "saved" }.Contains(state.Value<string>("phase")))
        throw fault("PUBLICATION_UNCERTAIN", "Publication must be reconciled before cancellation.");
    save(archivePath(id, "cancel.json"), owner(id, (Newtonsoft.Json.Linq.JObject)state["facts"]));
    respond(
        new
        {
            requestId = id,
            cancellationRequested = true,
            phase = state.Value<string>("phase"),
        }
    );
    return;
}
// Coordinate only the addressed artifact(s), including an edit/save parent. Stable
// lock files stay outside removable operation directories to avoid lock identity races.
var lockIds = new System.Collections.Generic.SortedSet<string>(StringComparer.Ordinal);
if (a.Value<string>("requestId") != null)
    lockIds.Add(guid(a.Value<string>("requestId")));
if (a.Value<string>("archiveId") != null && op != "archive.edit")
    lockIds.Add(guid(a.Value<string>("archiveId")));
if (a["location"]?.Value<string>("archiveId") != null)
    lockIds.Add(guid(a["location"].Value<string>("archiveId")));
if (a.Value<string>("snapshotId") != null)
    lockIds.Add("read-" + guid(a.Value<string>("snapshotId")));
var lockNames = lockIds.ToArray();
Action<int, Action> withLocks = null;
withLocks = (index, work) =>
{
    if (index == lockNames.Length)
    {
        work();
        return;
    }
    owned(
        () =>
            native.File.Open(
                new Ice.Customization.Sandbox.FilePath(archiveRoot, "lock-" + lockNames[index]),
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.None
            ),
        g => withLocks(index + 1, work)
    );
};
withLocks(0, () =>
{
    if (op == "archive.create" || op == "archive.open" || op == "archive.edit")
    {
        var id = guid(a.Value<string>("requestId"));
        var facts = (Newtonsoft.Json.Linq.JObject)a.DeepClone();
        facts.Remove("requestId");
        facts["operation"] = op;
        // Validate the entire request and final names before capture or construction.
        var sourceRows = a["sources"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
        var sourceLocations =
            a["sourceLocations"] as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject();
        var sources = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(
            StringComparer.Ordinal
        );
        if (sourceRows.Count > sourceCountLimit)
            throw fault("ARCHIVE_LIMIT", "Too many sources.");
        foreach (Newtonsoft.Json.Linq.JObject row in sourceRows)
        {
            string key = row.Value<string>("sourceKey");
            if (
                !System.Text.RegularExpressions.Regex.IsMatch(key ?? "", "^s[0-9]+$")
                || sources.ContainsKey(key)
                || !(sourceLocations[key] is Newtonsoft.Json.Linq.JObject)
            )
                throw fault("INVALID_REQUEST", "Invalid source identity.");
            var source = new Newtonsoft.Json.Linq.JObject
            {
                ["plugin"] = row["plugin"]?.DeepClone(),
                ["location"] = sourceLocations[key].DeepClone(),
            };
            if (row.Value<string>("expectedRevision") != null)
                source["expectedRevision"] = row["expectedRevision"].DeepClone();
            sources.Add(key, source);
        }
        if (sourceLocations.Properties().Count() != sources.Count)
            throw fault("INVALID_REQUEST", "Unknown source-location keys.");
        var manifest = new Newtonsoft.Json.Linq.JArray();
        Newtonsoft.Json.Linq.JObject original = null;
        var used = new System.Collections.Generic.HashSet<string>();
        if (op == "archive.create")
        {
            if (!(a["entries"] is Newtonsoft.Json.Linq.JArray))
                throw fault("INVALID_REQUEST", "Entries collection required.");
            if (((Newtonsoft.Json.Linq.JArray)a["entries"]).Count > entryCountLimit)
                throw fault("ARCHIVE_LIMIT", "Too many entries.");
            foreach (Newtonsoft.Json.Linq.JObject item in (Newtonsoft.Json.Linq.JArray)a["entries"])
            {
                string kind = item.Value<string>("kind"),
                    name = item.Value<string>("entryName"),
                    source = item.Value<string>("sourceKey");
                bool directory = kind == "directory";
                if (
                    kind != "file" && !directory
                    || directory && source != null
                    || !directory && (source == null || !sources.ContainsKey(source))
                )
                    throw fault("INVALID_REQUEST", "Invalid entry/source facts.");
                if (source != null)
                    used.Add(source);
                manifest.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["name"] = safeName(name, directory),
                        ["directory"] = directory,
                        ["sourceKey"] = source,
                        ["byteLength"] = directory ? 0 : (long?)null,
                    }
                );
            }
            names(manifest);
        }
        else if (op == "archive.edit")
        {
            string editParent = guid(a.Value<string>("archiveId"));
            if (editParent == id)
                throw fault("INVALID_REQUEST", "An immutable edit requires a different output ID.");
            owned(
                () =>
                    native.File.Open(
                        new Ice.Customization.Sandbox.FilePath(archiveRoot, "lock-" + editParent),
                        System.IO.FileMode.OpenOrCreate,
                        System.IO.FileAccess.ReadWrite,
                        System.IO.FileShare.None
                    ),
                parentGuard => original = requireReady(editParent)
            );
            if (a.Value<string>("expectedArchiveSha256") != original.Value<string>("sha256"))
                throw fault("CONFLICT", "Expected archive hash required and must match.");
            if (!(a["changes"] is Newtonsoft.Json.Linq.JArray))
                throw fault("INVALID_REQUEST", "Changes collection required.");
            if (((Newtonsoft.Json.Linq.JArray)a["changes"]).Count > entryCountLimit)
                throw fault("ARCHIVE_LIMIT", "Too many changes.");
            var existing = tree((Newtonsoft.Json.Linq.JArray)original["index"])
                .Cast<Newtonsoft.Json.Linq.JObject>()
                .ToDictionary(r => r.Value<string>("name"), r => r, StringComparer.Ordinal);
            var consumed = new System.Collections.Generic.HashSet<string>();
            var produced = new Newtonsoft.Json.Linq.JArray();
            var changeIds = new System.Collections.Generic.HashSet<string>();
            var addedOriginalNames = new System.Collections.Generic.HashSet<string>();
            foreach (Newtonsoft.Json.Linq.JObject change in (Newtonsoft.Json.Linq.JArray)a["changes"])
            {
                string name = change.Value<string>("entryName"),
                    action = change.Value<string>("action"),
                    source = change.Value<string>("sourceKey"),
                    changeId = change.Value<string>("changeId");
                if (
                    String.IsNullOrEmpty(changeId)
                    || !changeIds.Add(changeId)
                    || !new[] { "add", "replace", "rename", "delete" }.Contains(action)
                )
                    throw fault("INVALID_REQUEST", "Invalid or duplicate change.");
                if (String.IsNullOrEmpty(name))
                    throw fault("INVALID_REQUEST", "Change " + quoted(changeId) + " requires an entryName.");
                if (action == "add")
                {
                    bool dir = change.Value<string>("kind") == "directory";
                    if (
                        change.Value<string>("kind") != "file" && !dir
                        || dir && source != null
                        || !dir && (source == null || !sources.ContainsKey(source))
                    )
                        throw fault("CONFLICT", "Invalid addition.");
                    if (existing.ContainsKey(name))
                        addedOriginalNames.Add(name);
                    if (source != null)
                        used.Add(source);
                    produced.Add(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["name"] = safeName(name, dir),
                            ["directory"] = dir,
                            ["sourceKey"] = source,
                            ["byteLength"] = dir ? 0 : (long?)null,
                        }
                    );
                    continue;
                }
                if (!existing.ContainsKey(name))
                    throw fault("NOT_FOUND", "Changed entry does not exist.");
                var selected = existing[name];
                bool directory = selected.Value<bool>("directory");
                var expanded = existing
                    .Keys.Where(n => n == name || directory && n.StartsWith(name, StringComparison.Ordinal))
                    .ToArray();
                if (directory && expanded.Length > 1 && change.Value<bool?>("recursive") != true)
                    throw fault("INVALID_REQUEST", "Nonempty directory changes require Recursive.");
                if (directory && action == "replace")
                {
                    if (
                        change.Value<string>("kind") != "directory"
                        || source != null
                        || change.Value<string>("newEntryName") != null
                    )
                        throw fault(
                            "INVALID_REQUEST",
                            "Directory replacement requires kind directory and additions in the same batch."
                        );
                    foreach (string oldName in expanded)
                        if (!consumed.Add(oldName))
                            throw fault("CONFLICT", "Overlapping changes consume the same original entry.");
                    produced.Add(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["name"] = name,
                            ["directory"] = true,
                            ["byteLength"] = 0,
                        }
                    );
                    continue;
                }
                if (
                    action == "replace" && (source == null || !sources.ContainsKey(source))
                    || action != "replace" && source != null
                )
                    throw fault("INVALID_REQUEST", "Invalid change source.");
                string newName =
                    action == "rename" ? safeName(change.Value<string>("newEntryName"), directory) : null;
                if (action != "rename" && change.Value<string>("newEntryName") != null)
                    throw fault("INVALID_REQUEST", "NewEntryName is only for rename.");
                foreach (string selectedName in expanded)
                {
                    if (!consumed.Add(selectedName))
                        throw fault("CONFLICT", "Overlapping changes consume the same original entry.");
                    if (action == "delete")
                        continue;
                    var result = (Newtonsoft.Json.Linq.JObject)existing[selectedName].DeepClone();
                    result["originalName"] = selectedName;
                    if (action == "rename")
                        result["name"] = newName + selectedName.Substring(name.Length);
                    if (action == "replace")
                    {
                        result["sourceKey"] = source;
                        result.Remove("originalName");
                        used.Add(source);
                    }
                    produced.Add(result);
                }
            }
            if (addedOriginalNames.Any(n => !consumed.Contains(n)))
                throw fault("CONFLICT", "Addition requires original name to be vacated by this batch.");
            foreach (var row in existing.Where(p => !consumed.Contains(p.Key)))
            {
                var retained = (Newtonsoft.Json.Linq.JObject)row.Value.DeepClone();
                retained["originalName"] = row.Key;
                manifest.Add(retained);
            }
            foreach (var row in produced)
                manifest.Add(row);
            names(manifest);
        }
        else
        {
            if (sources.Count != 0)
                throw fault("INVALID_REQUEST", "Open takes one ordinary source.");
            ordinary(a["source"] as Newtonsoft.Json.Linq.JObject);
        }
        if (op != "archive.open")
        {
            manifest = tree(manifest);
            names(manifest);
        }
        if (op != "archive.open" && used.Count != sources.Count)
            throw fault("INVALID_REQUEST", "Unused or missing sources.");
        // Open has no intervening side effect between admission and capture: persist
        // the complete recovery inventory once before the source snapshot can exist.
        bool newOpen = false;
        Newtonsoft.Json.Linq.JObject openLease = null;
        string fileName = a.Value<string>("fileName") ?? "archive.zip";
        if (
            op == "archive.open"
            && (String.IsNullOrEmpty(fileName) || fileName.Any(c => char.IsControl(c) || c == '/' || c == '\\'))
        )
            throw fault("INVALID_REQUEST", "Invalid output filename.");
        Action<Newtonsoft.Json.Linq.JObject> prepareOpen = record =>
        {
            record["attempted"] = true;
            record["fileName"] = fileName;
            record["phase"] = "capturing";
            ((Newtonsoft.Json.Linq.JArray)record["resources"]).Add("archive.zip");
            openLease = new Newtonsoft.Json.Linq.JObject
            {
                ["source"] = a["source"].DeepClone(),
                ["snapshotId"] = Guid.NewGuid().ToString("N"),
            };
            ((Newtonsoft.Json.Linq.JArray)record["sources"]).Add(openLease);
        };
        var state = admit(id, facts, record =>
        {
            if (op == "archive.open")
            {
                prepareOpen(record);
                newOpen = true;
            }
        });
        if (state.Value<string>("phase") == "ready")
        {
            if (hashFile(archivePath(id, "archive.zip")) != state.Value<string>("sha256"))
                throw fault("INTEGRITY", "Completed archive changed.");
            respond(readyResult(state));
            return;
        }
        // A prior creating state is never resumed, even if its file has a footer.
        if (!newOpen && state["attempted"] != null)
            throw fault("CONFLICT", "Prior incomplete attempt requires close and a fresh ID.");
        if (op == "archive.open")
        {
            if (!newOpen)
            {
                prepareOpen(state);
                putState(state);
            }
        }
        else
        {
            state["attempted"] = true;
            state["fileName"] = a.Value<string>("fileName") ?? "archive.zip";
            if (
                String.IsNullOrEmpty(state.Value<string>("fileName"))
                || state.Value<string>("fileName").Any(c => char.IsControl(c) || c == '/' || c == '\\')
            )
                throw fault("INVALID_REQUEST", "Invalid output filename.");
            putState(state);
        }
        try
        {
            resource(state, "archive.zip");
            if (op == "archive.open")
            {
                var captured = captureOwned(
                    state,
                    (Newtonsoft.Json.Linq.JObject)a["source"],
                    "archive.zip",
                    archiveBytesLimit,
                    openLease
                );
                state["backing"] = new Newtonsoft.Json.Linq.JObject
                {
                    ["source"] = captured["source"].DeepClone(),
                    ["revision"] = captured["revision"]?.DeepClone(),
                };
                state["index"] = indexZip(archivePath(id, "archive.zip"));
                verifyEntries(archivePath(id, "archive.zip"), (Newtonsoft.Json.Linq.JArray)state["index"], () =>
                    tick(state)
                );
            }
            else
            {
                if (original != null)
                    state["backing"] = original["backing"]?.DeepClone();
                var captures = new System.Collections.Generic.Dictionary<
                    string,
                    Newtonsoft.Json.Linq.JObject
                >();
                int number = 0;
                state["phase"] = "capturing";
                putState(state);
                foreach (var pair in sources)
                {
                    string leaf = "input-" + (number++) + ".bin";
                    var captured = captureOwned(state, pair.Value, leaf, entryBytesLimit);
                    captured["content"] = leaf;
                    captures.Add(pair.Key, captured);
                }
                var originalByName =
                    original == null
                        ? null
                        : ((Newtonsoft.Json.Linq.JArray)original["index"])
                            .Cast<Newtonsoft.Json.Linq.JObject>()
                            .ToDictionary(e => e.Value<string>("name"), StringComparer.Ordinal);
                Action<System.IO.Compression.ZipArchive> prepareEntries = originalReader =>
                {
                    foreach (Newtonsoft.Json.Linq.JObject row in manifest)
                    {
                        if (row.Value<bool>("directory"))
                        {
                            row["byteLength"] = 0;
                            continue;
                        }
                        string source = row.Value<string>("sourceKey");
                        if (source != null)
                        {
                            row["content"] = captures[source]["content"].DeepClone();
                            row["byteLength"] = captures[source]["byteLength"].DeepClone();
                            row["sha256"] = captures[source]["sha256"].DeepClone();
                        }
                        else
                        {
                            string leaf = "input-" + (number++) + ".bin";
                            resource(state, leaf);
                            var input = originalByName[row.Value<string>("originalName")];
                            var extracted = extractFromZip(originalReader, input, archivePath(id, leaf), () =>
                                tick(state)
                            );
                            row["content"] = leaf;
                            row["byteLength"] = extracted["byteLength"].DeepClone();
                            row["sha256"] = extracted["sha256"].DeepClone();
                        }
                    }
                };
                if (original == null)
                    prepareEntries(null);
                else
                    owned(
                        () =>
                            native.File.Open(
                                new Ice.Customization.Sandbox.FilePath(
                                    archiveRoot,
                                    "lock-" + original.Value<string>("id")
                                ),
                                System.IO.FileMode.OpenOrCreate,
                                System.IO.FileAccess.ReadWrite,
                                System.IO.FileShare.None
                            ),
                        parentGuard =>
                        {
                            var current = requireReady(original.Value<string>("id"));
                            if (current.Value<string>("sha256") != original.Value<string>("sha256"))
                                throw fault("CONFLICT", "Edit source changed during capture.");
                            owned(
                                () =>
                                    native.File.OpenRead(
                                        archivePath(original.Value<string>("id"), "archive.zip")
                                    ),
                                input =>
                                    owned(
                                        () => zipReader((System.IO.Stream)input),
                                        reader => prepareEntries((System.IO.Compression.ZipArchive)reader)
                                    )
                            );
                        }
                    );
                // Consistent explicit parent directory generation for both creation and edits.
                manifest = tree(manifest);
                names(manifest);
                state["phase"] = "building";
                putState(state);
                state["index"] = buildZip(
                    archivePath(id, "archive.zip"),
                    manifest,
                    leaf => archivePath(id, leaf),
                    () => tick(state)
                );
                state["manifestHash"] = digest(manifest);
            }
            state["phase"] = "verifying";
            putState(state);
            state["byteLength"] = size(archivePath(id, "archive.zip"));
            state["sha256"] = hashFile(archivePath(id, "archive.zip"));
            state["phase"] = "ready";
            putState(state);
            // Only a durable verified receipt permits completed-result recovery.
            foreach (
                string leaf in ((Newtonsoft.Json.Linq.JArray)state["resources"])
                    .Values<string>()
                    .Where(n => n != "archive.zip")
                    .ToArray()
            )
                if (native.File.Exists(archivePath(id, leaf)))
                    try
                    {
                        native.File.Delete(archivePath(id, leaf));
                    }
                    catch
                    {
                        state["cleanupPending"] = true;
                        putState(state);
                    }
            respond(readyResult(state));
        }
        catch (Exception e)
        {
            string failedPhase = e.Data["Ferry.v1.Code"] as string == "CANCELLED" ? "cancelled" : "failed";
            state["phase"] = failedPhase;
            try
            {
                putState(state);
                cleanupArchive(state);
                state["phase"] = failedPhase;
                putState(state);
            }
            catch (Exception secondary)
            {
                var errors = new System.Data.DataTable("CleanupErrors");
                foreach (var c in new[] { "Action", "Resource", "Code", "Message" })
                    errors.Columns.Add(c, typeof(string));
                errors.Rows.Add("archive.close", id, "IO_ERROR", secondary.Message);
                e.Data["Ferry.v1.CleanupErrors"] = errors;
            }
            throw;
        }
        return;
    }
    if (op == "archive.status" || op == "archive.close")
    {
        var id = guid(a.Value<string>("requestId") ?? a.Value<string>("archiveId"));
        var state = stateFor(id);
        if (op == "archive.close")
        {
            cleanupArchive(state);
            respond(new { closed = true, requestId = id });
            return;
        }
        respond(readyResult(state));
        return;
    }
    if (op == "archive.save" || op == "archive.reconcile")
    {
        var id = guid(a.Value<string>("requestId"));
        var archiveId = guid(a.Value<string>("archiveId"));
        string saveMode = a.Value<string>("saveMode"),
            savePolicy = a.Value<string>("onExists") ?? (saveMode == "ReplaceOriginal" ? "overwrite" : "fail");
        if (
            !new[] { "SaveAs", "ReplaceOriginal" }.Contains(saveMode)
            || !new[] { "fail", "replace", "overwrite" }.Contains(savePolicy)
        )
            throw fault("INVALID_REQUEST", "Invalid save mode or destination publication policy.");
        var requestedDestination = a["destination"] as Newtonsoft.Json.Linq.JObject;
        var destination =
            requestedDestination == null
                ? null
                : (Newtonsoft.Json.Linq.JObject)requestedDestination.DeepClone();
        Newtonsoft.Json.Linq.JObject state = null,
            archive = null;
        // Bind retries to the caller's request, while retaining the fully resolved publication target.
        // This also permits receipt recovery after the original archive has been closed.
        if (native.Directory.Exists(operationDir(id)))
        {
            state = stateFor(id);
            var prior = state["facts"] as Newtonsoft.Json.Linq.JObject;
            if (
                prior == null
                || prior.Value<string>("archiveId") != archiveId
                || prior.Value<string>("saveMode") != saveMode
            )
                throw fault("CONFLICT", "Save request facts changed.");
            // Save states from older builds stored only the resolved destination and policy.
            bool hasRequestedFacts = prior.Property("requestedDestination") != null;
            var boundDestination = hasRequestedFacts ? prior["requestedDestination"] : prior["destination"];
            if (
                !Newtonsoft.Json.Linq.JToken.DeepEquals(
                    boundDestination,
                    (Newtonsoft.Json.Linq.JToken)requestedDestination
                        ?? Newtonsoft.Json.Linq.JValue.CreateNull()
                )
            )
                throw fault("CONFLICT", "Save destination changed.");
            var boundPolicy = hasRequestedFacts ? prior["requestedOnExists"] : prior["onExists"];
            if (
                hasRequestedFacts
                    ? !Newtonsoft.Json.Linq.JToken.DeepEquals(
                        boundPolicy,
                        a["onExists"] ?? Newtonsoft.Json.Linq.JValue.CreateNull()
                    )
                    : (
                        a["onExists"] != null
                        && a.Value<string>("onExists") != (prior.Value<string>("onExists") ?? "fail")
                    )
            )
                throw fault("CONFLICT", "Save policy changed.");
            destination = (Newtonsoft.Json.Linq.JObject)prior["destination"].DeepClone();
            savePolicy = prior.Value<string>("onExists") ?? "fail";
        }
        if (state == null && saveMode == "ReplaceOriginal")
        {
            var parentForSave = requireReady(archiveId);
            var backing = parentForSave["backing"]?["source"] as Newtonsoft.Json.Linq.JObject;
            if (backing == null)
                throw fault("INVALID_REQUEST", "Archive has no backing source; use SaveAs.");
            if (destination == null)
            {
                destination = (Newtonsoft.Json.Linq.JObject)backing.DeepClone();
                destination.Remove("expectedRevision");
            }
            else
            {
                if (backing.Value<string>("plugin") != destination.Value<string>("plugin"))
                    throw fault("INVALID_REQUEST", "Save-back destination must be the original provider.");
                var originalLocation = backing["location"] as Newtonsoft.Json.Linq.JObject;
                var requestedLocation = destination["location"] as Newtonsoft.Json.Linq.JObject;
                if (
                    originalLocation == null
                    || requestedLocation == null
                    || originalLocation
                        .Properties()
                        .Any(p => !Newtonsoft.Json.Linq.JToken.DeepEquals(p.Value, requestedLocation[p.Name]))
                )
                    throw fault("INVALID_REQUEST", "Save-back must retain the original location identity.");
            }
        }
        if (destination == null)
            throw fault("INVALID_REQUEST", "Explicit SaveAs destination required.");
        // The host phase separates a definite refusal from an uncertain publication.
        // Transfer, verifying and ready mean no destination write started. Unknown status stays uncertain.
        string linkedTransferPhase()
        {
            try
            {
                return hostCall(
                    "upload.status",
                    new Newtonsoft.Json.Linq.JObject { ["requestId"] = state["uploadId"].DeepClone() }
                )
                    .Value.Value<string>("phase");
            }
            catch
            {
                return null;
            }
        }
        bool linkedNotPublishing(string transferPhase) =>
            new[] { "transfer", "verifying", "ready" }.Contains(transferPhase);
        if (
            state != null
            && state["receipt"] != null
            && new[] { "saved", "closed" }.Contains(state.Value<string>("phase"))
        )
        {
            closeSavedTransfer(state);
            respond(
                op == "archive.reconcile"
                    ? (object)new { status = "complete", receipt = state["receipt"] }
                    : state["receipt"]
            );
            return;
        }
        if (op == "archive.reconcile")
        {
            if (state == null)
                throw fault("NOT_FOUND", "Save operation not found.");
            if (state["uploadId"] == null)
            {
                respond(new { status = "notCommitted" });
                return;
            }
            if (linkedNotPublishing(linkedTransferPhase()))
            {
                if (new[] { "saving", "uncertain" }.Contains(state.Value<string>("phase")))
                {
                    state["phase"] = "staging";
                    putState(state);
                }
                respond(new { status = "notCommitted" });
                return;
            }
            var answer = hostCall(
                "upload.reconcile",
                new Newtonsoft.Json.Linq.JObject { ["requestId"] = state["uploadId"].DeepClone() }
            ).Value;
            if (answer.Value<string>("status") == "complete")
                answer["receipt"] = finishSave(state, (Newtonsoft.Json.Linq.JObject)answer["receipt"]);
            else if (answer.Value<string>("status") == "notCommitted")
            {
                state["phase"] = "staging";
                putState(state);
            }
            respond(answer);
            return;
        }
        archive = requireReady(archiveId);
        var registry = hostCall("plugins.list", new Newtonsoft.Json.Linq.JObject()).Value;
        var descriptor = registry["plugins"]?[destination.Value<string>("plugin")];
        if (
            descriptor == null
            || descriptor["capabilities"]?.Value<bool?>("archive") == true
            || !((Newtonsoft.Json.Linq.JArray)descriptor["operations"]).Any(x => (string)x == "publish")
        )
            throw fault("INVALID_REQUEST", "Ordinary publication-capable destination required.");
        if (saveMode == "ReplaceOriginal" && state == null)
        {
            var supported = descriptor["capabilities"]?["replacement"] as Newtonsoft.Json.Linq.JArray;
            if (
                a["onExists"] == null
                && supported != null
                && !supported.Any(x => (string)x == "overwrite")
                && supported.Any(x => (string)x == "replace")
            )
                savePolicy = "replace";
            if (savePolicy == "replace")
            {
                var observed = sourceCall(destination, "stat", new Newtonsoft.Json.Linq.JObject()).Value;
                var file = observed["file"] as Newtonsoft.Json.Linq.JObject;
                if (observed.Value<bool?>("exists") != true || file?.Value<string>("revision") == null)
                    throw fault("CONFLICT", "Backing target has no current replacement revision.");
                var admittedRevision = archive["backing"]?["revision"];
                if (
                    admittedRevision == null
                    || admittedRevision.Type == Newtonsoft.Json.Linq.JTokenType.Null
                    || !Newtonsoft.Json.Linq.JToken.DeepEquals(admittedRevision, file["revision"])
                )
                    throw fault("CONFLICT", "Backing revision changed since archive capture.");
                var destinationLocation = (Newtonsoft.Json.Linq.JObject)destination["location"];
                destinationLocation["expectedRevision"] = file["revision"].DeepClone();
                destinationLocation["fileName"] = file["fileName"].DeepClone();
            }
        }
        // Persist parent ownership of the save ID before any save admission/publication.
        if (archive.Property("linkedSaveIds") != null)
        {
            var links = archive["linkedSaveIds"] as Newtonsoft.Json.Linq.JArray;
            if (links == null)
                throw fault("INTEGRITY", "Invalid linked-save inventory.");
            if (!links.Any(x => (string)x == id))
            {
                links.Add(id);
                putState(archive);
            }
        }
        if (state == null)
        {
            var facts = new Newtonsoft.Json.Linq.JObject
            {
                ["archiveId"] = archiveId,
                ["sha256"] = archive["sha256"].DeepClone(),
                ["destination"] = destination.DeepClone(),
                ["saveMode"] = saveMode,
                ["onExists"] = savePolicy,
                ["requestedDestination"] =
                    requestedDestination == null
                        ? Newtonsoft.Json.Linq.JValue.CreateNull()
                        : requestedDestination.DeepClone(),
                ["requestedOnExists"] = a["onExists"]?.DeepClone() ?? Newtonsoft.Json.Linq.JValue.CreateNull(),
            };
            state = admit(id, facts);
            state["archiveByteLength"] = archive["byteLength"].DeepClone();
            putState(state);
        }
        if (new[] { "saving", "uncertain" }.Contains(state.Value<string>("phase")))
            throw fault("PUBLICATION_UNCERTAIN", "Reconcile this save before continuing.");
        if (state["uploadId"] == null)
        {
            state["uploadId"] = Guid.NewGuid().ToString("N");
            state["phase"] = "admitting";
            putState(state);
        }
        string uploadId = state.Value<string>("uploadId");
        Newtonsoft.Json.Linq.JObject transfer;
        if (state["admitted"] == null)
        {
            transfer = hostCall(
                "upload.begin",
                new Newtonsoft.Json.Linq.JObject
                {
                    ["requestId"] = uploadId,
                    ["source"] = new Newtonsoft.Json.Linq.JObject
                    {
                        ["fileName"] = archive["fileName"].DeepClone(),
                        ["byteLength"] = archive["byteLength"].DeepClone(),
                        ["sha256"] = archive["sha256"].DeepClone(),
                    },
                    ["destination"] = destination.DeepClone(),
                    ["onExists"] = savePolicy,
                    ["requestedChunkBytes"] = transferChunkBytes,
                }
            ).Value;
            state["admitted"] = true;
            state["phase"] = "staging";
            putState(state);
        }
        else
            transfer = hostCall(
                "upload.status",
                new Newtonsoft.Json.Linq.JObject { ["requestId"] = uploadId }
            ).Value;
        if (new[] { "publishing", "uncertain" }.Contains(transfer.Value<string>("phase")))
        {
            state["phase"] = "uncertain";
            putState(state);
            throw fault("PUBLICATION_UNCERTAIN", "Linked transfer requires reconciliation.");
        }
        if (new[] { "complete", "closed" }.Contains(transfer.Value<string>("phase")))
        {
            respond(finishSave(state, (Newtonsoft.Json.Linq.JObject)transfer["receipt"]));
            return;
        }
        if (transfer.Value<string>("phase") == "transfer")
        {
            var acquired = EfxLib.Ferry.Dispatch(
                "upload.acquire",
                typedRequest(new Newtonsoft.Json.Linq.JObject { ["requestId"] = uploadId }),
                ""
            );
            if (!acquired.oSuccess)
                throw fault(acquired.oErrorCode, acquired.oErrorMessage);
            var table = acquired.oData?.Tables["StageCopy"];
            if (
                table == null
                || table.Rows.Count != 1
                || !table.Columns.Contains("ContractVersion")
                || !table.Columns.Contains("Copy")
                || !(table.Rows[0]["ContractVersion"] is int)
                || (int)table.Rows[0]["ContractVersion"] != 1
                || !(table.Rows[0]["Copy"] is Func<System.IO.Stream, Action<long>, long>)
            )
                throw fault("INVALID_CONTRACT", "Invalid native staging capability.");
            var stage = (Func<System.IO.Stream, Action<long>, long>)table.Rows[0]["Copy"];
            owned(
                () => native.File.OpenRead(archivePath(archiveId, "archive.zip")),
                input =>
                {
                    if (stage((System.IO.Stream)input, n => tick(state)) != archive.Value<long>("byteLength"))
                        throw fault("INTEGRITY", "Native staging length mismatch.");
                }
            );
        }
        state["phase"] = "saving";
        putState(state);
        try
        {
            var receipt = hostCall(
                "upload.publish",
                new Newtonsoft.Json.Linq.JObject { ["requestId"] = uploadId }
            ).Value;
            while (receipt.Value<string>("status") == "pending")
            {
                var progress = hostCall(
                    "upload.advance",
                    new Newtonsoft.Json.Linq.JObject { ["requestId"] = uploadId }
                ).Value;
                if (progress.Value<string>("phase") == "ready")
                    receipt = hostCall(
                        "upload.publish",
                        new Newtonsoft.Json.Linq.JObject { ["requestId"] = uploadId }
                    ).Value;
            }
            respond(finishSave(state, receipt));
        }
        catch (Exception e)
        {
            // A refusal before the host reached publishing returns the save to staging, so it can retry, cancel or close.
            if (linkedNotPublishing(linkedTransferPhase()))
            {
                state["phase"] = "staging";
                try
                {
                    putState(state);
                }
                catch { }
                throw;
            }
            state["phase"] = "uncertain";
            try
            {
                putState(state);
            }
            catch { }
            e.Data["Ferry.v1.Uncertain"] = true;
            throw;
        }
        return;
    }
    var location = a["location"] as Newtonsoft.Json.Linq.JObject;
    if (
        location == null
        || location.Properties().Any(p => !new[] { "archiveId", "view", "path" }.Contains(p.Name))
    )
        throw fault("INVALID_REQUEST", "ZIP location required.");
    var parentId = guid(location.Value<string>("archiveId"));
    string view = location.Value<string>("view"),
        selectedPath = location.Value<string>("path") ?? "";
    if (view != "archive" && view != "entry" || view == "archive" && location.Property("path") != null)
        throw fault("INVALID_REQUEST", "Invalid ZIP view.");
    if (op == "read.status" || op == "read.close" || op == "read" || op == "read.acquire")
    {
        var snapshotId = "read-" + guid(a.Value<string>("snapshotId"));
        if (!native.Directory.Exists(operationDir(snapshotId)) && op == "read.close")
        {
            respond(new { closed = true });
            return;
        }
        var snapshot = stateFor(snapshotId);
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(snapshot["location"], location))
            throw fault("CONFLICT", "Snapshot location changed.");
        if (op == "read.close")
        {
            cleanupArchive(snapshot);
            respond(new { closed = true });
            return;
        }
        if (snapshot.Value<string>("phase") != "ready")
            throw fault("NOT_FOUND", "Snapshot is not ready.");
        if (op == "read.status")
        {
            if (size(archivePath(snapshotId, "content.bin")) != snapshot.Value<long>("byteLength"))
                throw fault("INTEGRITY", "Snapshot length changed.");
            respond(
                new
                {
                    snapshotId = a.Value<string>("snapshotId"),
                    location,
                    byteLength = snapshot.Value<long>("byteLength"),
                    contentSha256 = snapshot.Value<string>("sha256"),
                    revision = snapshot.Value<string>("revision"),
                }
            );
            return;
        }
        if (op == "read.acquire")
        {
            nativeCapabilities = snapshotCopy(
                () => native.File.OpenRead(archivePath(snapshotId, "content.bin")),
                snapshot.Value<long>("byteLength"),
                snapshot.Value<string>("sha256")
            );
            return;
        }
        long offset = a.Value<long?>("offset") ?? -1;
        int length = a.Value<int?>("length") ?? 0;
        if (offset < 0 || length < 1)
            throw fault("INVALID_REQUEST", "Invalid snapshot range.");
        var bytes = range(archivePath(snapshotId, "content.bin"), offset, length);
        oBase64 = Convert.ToBase64String(bytes);
        respond(
            new
            {
                location,
                offset,
                bytesRead = bytes.Length,
                byteLength = snapshot.Value<long>("byteLength"),
                sha256 = sha(bytes),
                contentSha256 = snapshot.Value<string>("sha256"),
                revision = snapshot.Value<string>("revision"),
            }
        );
        return;
    }
    if (op == "read.begin")
    {
        var begun = beginArchiveSnapshot(location, a.Value<string>("snapshotId"));
        respond(
            new
            {
                snapshotId = a.Value<string>("snapshotId"),
                location,
                byteLength = begun.Value<long>("byteLength"),
                contentSha256 = begun.Value<string>("sha256"),
                revision = begun.Value<string>("revision"),
            }
        );
        return;
    }
    var parent = requireReady(parentId);
    var entries = tree((Newtonsoft.Json.Linq.JArray)parent["index"]);
    var entry =
        view == "archive"
            ? null
            : entries
                .Cast<Newtonsoft.Json.Linq.JObject>()
                .SingleOrDefault(r => r.Value<string>("name") == selectedPath);
    if (op == "list")
    {
        if (view != "entry" || selectedPath.Length > 0 && (entry == null || !entry.Value<bool>("directory")))
            throw fault("NOT_FOUND", "Archive directory not found.");
        bool recursive = a.Value<bool?>("recursive") ?? false;
        string kind = a.Value<string>("kind") ?? "both",
            filter = a.Value<string>("nameContains") ?? "";
        int page = a.Value<int?>("pageSize") ?? 0,
            offset = 0;
        if (page < 1 || !new[] { "both", "file", "directory" }.Contains(kind))
            throw fault("INVALID_REQUEST", "Invalid listing options.");
        string binding = digest(
            new Newtonsoft.Json.Linq.JObject
            {
                ["archive"] = parent["sha256"].DeepClone(),
                ["path"] = selectedPath,
                ["recursive"] = recursive,
                ["kind"] = kind,
                ["filter"] = filter,
            }
        );
        string cursor = a.Value<string>("cursor");
        if (!String.IsNullOrEmpty(cursor))
        {
            var parts = cursor.Split(':');
            if (parts.Length != 2 || parts[0] != binding || !int.TryParse(parts[1], out offset) || offset < 0)
                throw fault("CONFLICT", "Cursor binding changed.");
        }
        var matches = entries
            .Cast<Newtonsoft.Json.Linq.JObject>()
            .Where(r =>
                r.Value<string>("name") != selectedPath
                && r.Value<string>("name").StartsWith(selectedPath, StringComparison.Ordinal)
            )
            .Where(r =>
                recursive || !r.Value<string>("name").Substring(selectedPath.Length).TrimEnd('/').Contains('/')
            )
            .Select(r => zipInfo(parent, r))
            .Where(r =>
                (kind == "both" || r.Value<string>("kind") == kind)
                && (r.Value<string>("fileName") ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
            )
            .Skip(offset)
            .Take(page == Int32.MaxValue ? page : page + 1)
            .ToArray();
        respond(
            new
            {
                files = matches.Take(page).ToArray(),
                nextCursor = matches.Length > page ? binding + ":" + (offset + page) : null,
            }
        );
        return;
    }
    if (op == "stat")
    {
        if (a.Value<bool?>("validateOnly") == true)
            throw fault("INVALID_REQUEST", "Use explicit archive.save.");
        if (view == "entry" && selectedPath == "")
        {
            respond(
                new
                {
                    exists = true,
                    file = new
                    {
                        location,
                        kind = "directory",
                        fileName = "",
                        byteLength = (long?)null,
                        revision = parent.Value<string>("sha256"),
                    },
                }
            );
            return;
        }
        respond(
            view == "entry" && entry == null
                ? (object)new { exists = false }
                : new { exists = true, file = zipInfo(parent, entry) }
        );
        return;
    }
    throw fault("INVALID_REQUEST", "Unsupported archive operation for this selection.");
});
