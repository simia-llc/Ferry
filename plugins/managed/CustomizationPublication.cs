string publicationPolicy = a.Value<string>("onExists");
if (!new[] { "fail", "overwrite" }.Contains(publicationPolicy))
    throw fault("INVALID_REQUEST", "Select fail or explicit overwrite for Data or Symbols publication.");
var publicationId = guid(a.Value<string>("operationId"));
long expectedLength = a.Value<long?>("byteLength") ?? -1;
string expectedHash = a.Value<string>("sha256");
if (
    expectedLength < 0
    || expectedLength > Int32.MaxValue
    || !System.Text.RegularExpressions.Regex.IsMatch(expectedHash ?? "", "^[a-f0-9]{64}$")
)
    throw fault("INVALID_REQUEST", "Invalid publication facts.");
var facts = new Newtonsoft.Json.Linq.JObject
{
    ["location"] = location.DeepClone(),
    ["byteLength"] = expectedLength,
    ["sha256"] = expectedHash,
    ["onExists"] = publicationPolicy,
};
var pubDir = new Ice.Customization.Sandbox.FilePath(root, "publish-" + publicationId);
Func<string, Ice.Customization.Sandbox.FilePath> pubPath = n => new Ice.Customization.Sandbox.FilePath(
    pubDir,
    n
);
void putPublication(Newtonsoft.Json.Linq.JObject state)
{
    owned(
        () =>
            native.File.Open(
                publicationGuard,
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.None
            ),
        g => save(pubPath("state.json"), state)
    );
}
owned(
    () =>
    {
        IDisposable operationWriter = null;
        owned(
            () =>
                native.File.Open(
                    publicationGuard,
                    System.IO.FileMode.OpenOrCreate,
                    System.IO.FileAccess.ReadWrite,
                    System.IO.FileShare.None
                ),
            admission =>
            {
                if (!native.Directory.Exists(pubDir))
                {
                    native.Directory.CreateDirectory(pubDir);
                }
                // A directly addressed foreign journal must not acquire or create any of its resources.
                var existing =
                    native.File.Exists(pubPath("state.json")) ? pubPath("state.json")
                    : native.File.Exists(pubPath("state.json.tmp")) ? pubPath("state.json.tmp")
                    : null;
                if (existing != null)
                    load(existing);
                operationWriter = native.File.Open(
                    pubPath("writer.lock"),
                    System.IO.FileMode.OpenOrCreate,
                    System.IO.FileAccess.ReadWrite,
                    System.IO.FileShare.None
                );
            }
        );
        return operationWriter;
    },
    writer =>
    {
        var state =
            native.File.Exists(pubPath("state.json")) ? load(pubPath("state.json"))
            : native.File.Exists(pubPath("state.json.tmp")) ? load(pubPath("state.json.tmp"))
            : null;
        if (
            state != null
            && (
                state.Value<string>("id") != publicationId
                || state.Value<string>("requestHash") != digest(facts)
            )
        )
            throw fault("CONFLICT", "Publication request facts changed.");
        if (state != null && state.Value<string>("phase") == "complete")
        {
            respond(state["receipt"]);
            return;
        }
        if (state != null && state.Value<string>("phase") == "rejected" && op == "publish")
            throw fault("CONFLICT", "This insert attempt was rejected without committing.");
        if (op == "reconcile")
        {
            bool rejected = state != null && state.Value<string>("phase") == "rejected";
            if (state == null || state.Value<string>("phase") == "creating")
            {
                var transfer = hostCall(
                    "upload.status",
                    new Newtonsoft.Json.Linq.JObject { ["requestId"] = publicationId }
                ).Value;
                rejected = transfer.Value<string>("phase") == "uncertain";
                // The held publication guard excludes an insert; an uncertain host transfer forbids any delayed publisher at its mandatory admission recheck.
                if (rejected)
                {
                    if (
                        state != null
                        && create?["symbols"] is Newtonsoft.Json.Linq.JObject
                        && state["symbolsSnapshotId"] != null
                    )
                    {
                        var closed = sourceCall(
                            (Newtonsoft.Json.Linq.JObject)(state["symbolsSource"] ?? create["symbols"]),
                            "read.close",
                            new Newtonsoft.Json.Linq.JObject
                            {
                                ["snapshotId"] = state["symbolsSnapshotId"].DeepClone(),
                            }
                        ).Value;
                        if (closed.Value<bool?>("closed") != true)
                            throw fault("CLEANUP_PENDING", "Symbols capture closure is not confirmed.");
                    }
                    state = state ?? owner(publicationId, facts);
                    state["phase"] = "rejected";
                    putPublication(state);
                }
            }
            respond(new { status = rejected ? "notCommitted" : "unknown" });
            return;
        }
        if (state != null && new[] { "intent", "uncertain" }.Contains(state.Value<string>("phase")))
            throw fault("PUBLICATION_UNCERTAIN", "Write outcome requires reconciliation; no second write.");
        if (a.Value<string>("stagingRef") != a.Value<string>("operationId"))
            throw fault("INVALID_REQUEST", "Staging identity mismatch.");
        var status = hostCall(
            "upload.status",
            new Newtonsoft.Json.Linq.JObject { ["requestId"] = publicationId }
        ).Value;
        if (
            status.Value<string>("phase") != "publishing"
            || status["source"]?.Value<long>("byteLength") != expectedLength
            || status["source"]?.Value<string>("sha256") != expectedHash
            || !Newtonsoft.Json.Linq.JToken.DeepEquals(status["destination"]?["location"], location)
        )
            throw fault("ACCESS_DENIED", "Verified caller-owned publishing transfer required.");
        var stage = new Ice.Customization.Sandbox.FilePath(
            Ice.Customization.Sandbox.ServerFolder.UserData,
            String.Join("/", "Ferry", Session.CompanyID, publicationId, "data.partial")
        );
        if (size(stage) != expectedLength || hashFile(stage) != expectedHash)
            throw fault("INTEGRITY", "Staging bytes do not match verified transfer.");
        if (state == null)
        {
            state = owner(publicationId, facts);
            state["symbolsSnapshotId"] = Guid.NewGuid().ToString("N");
            putPublication(state);
        }
        byte[] symbols = null;
        if (create?["symbols"] != null)
        {
            if (!(create["symbols"] is Newtonsoft.Json.Linq.JObject))
                throw fault("INVALID_REQUEST", "Symbols needs a Ferry source.");
            if (state["symbols"] == null)
            {
                if (native.File.Exists(pubPath("symbols.bin")))
                    throw fault(
                        "CONFLICT",
                        "Interrupted Symbols preparation requires explicit reconciliation."
                    );
                var captured = capture(
                    (Newtonsoft.Json.Linq.JObject)create["symbols"],
                    state.Value<string>("symbolsSnapshotId"),
                    pubPath("symbols.bin"),
                    Int32.MaxValue,
                    () => { },
                    selected: canonicalSource =>
                    {
                        state["symbolsSource"] = canonicalSource.DeepClone();
                        putPublication(state);
                    }
                );
                state["symbols"] = captured;
                putPublication(state);
            }
            if (
                size(pubPath("symbols.bin")) != state["symbols"].Value<long>("byteLength")
                || hashFile(pubPath("symbols.bin")) != state["symbols"].Value<string>("sha256")
            )
                throw fault("INTEGRITY", "Symbols capture changed.");
            symbols = range(pubPath("symbols.bin"), 0, (int)state["symbols"].Value<long>("byteLength"));
        }
        // Source capture can outlive the caller. Recheck the host before any insert intent.
        status = hostCall(
            "upload.status",
            new Newtonsoft.Json.Linq.JObject { ["requestId"] = publicationId }
        ).Value;
        if (
            status.Value<string>("phase") != "publishing"
            || status["source"]?.Value<long>("byteLength") != expectedLength
            || status["source"]?.Value<string>("sha256") != expectedHash
            || !Newtonsoft.Json.Linq.JToken.DeepEquals(status["destination"]?["location"], location)
        )
            throw fault(
                "PUBLICATION_UNCERTAIN",
                "Publishing transfer changed during source capture; reconcile before insertion."
            );
        var data = range(stage, 0, (int)expectedLength);
        owned(
            () =>
                native.File.Open(
                    guard,
                    System.IO.FileMode.OpenOrCreate,
                    System.IO.FileAccess.ReadWrite,
                    System.IO.FileShare.None
                ),
            g =>
            {
                // This guard serializes this provider; explicit overwrite makes no external-writer CAS claim.
                var matches = Db
                    .CustomizationStore.Where(r =>
                        r.Folder == folder && r.Assembly == assembly && r.Version == version
                    )
                    .ToList();
                var record = matches.SingleOrDefault(r =>
                    String.Equals(r.Folder, folder, StringComparison.Ordinal)
                    && String.Equals(r.Assembly, assembly, StringComparison.Ordinal)
                    && String.Equals(r.Version, version, StringComparison.Ordinal)
                );
                // With fail, creation options describe a new record. They never rewrite an existing record's Symbols or metadata.
                bool payloadExists =
                        publicationPolicy == "fail"
                        && record != null
                        && (payload == "Data" ? record.Data : record.Symbols) != null,
                    optionsCollide =
                        publicationPolicy == "fail"
                        && record != null
                        && create != null
                        && create.Properties().Any();
                if (payloadExists || optionsCollide)
                {
                    state["phase"] = "rejected";
                    putPublication(state);
                    if (native.File.Exists(pubPath("symbols.bin")))
                        native.File.Delete(pubPath("symbols.bin"));
                    throw fault(
                        "CONFLICT",
                        payloadExists
                            ? "CustomizationStore payload already exists."
                            : "Creation options apply only to a new record; this record already exists."
                    );
                }
                state["phase"] = "intent";
                putPublication(state);
                // Until SaveChanges starts, no database write can exist, so a failure is a definite rejection.
                bool saveStarted = false;
                try
                {
                    bool inserting = record == null;
                    if (inserting)
                        record = new Ice.Tables.CustomizationStore
                        {
                            Folder = folder,
                            Assembly = assembly,
                            Version = version,
                            Data = null,
                            Symbols = null,
                            Info = null,
                            ForcePdbLoad = false,
                        };
                    if (payload == "Data")
                        record.Data = data;
                    else
                        record.Symbols = data;
                    if (create?.Property("symbols") != null)
                        record.Symbols = symbols;
                    if (create?.Property("info") != null)
                        record.Info = create.Value<string>("info");
                    if (create?.Property("forcePdbLoad") != null)
                        record.ForcePdbLoad = create.Value<bool>("forcePdbLoad");
                    record.ModifiedOn = DateTime.UtcNow; // Epicor stamps this column in UTC; so does every Ferry write.
                    string wantedInfo = record.Info;
                    bool wantedForce = record.ForcePdbLoad;
                    byte[] companion = payload == "Data" ? record.Symbols : record.Data;
                    string companionHash = companion == null ? null : sha(companion);
                    if (inserting)
                        Db.AddObject(record);
                    saveStarted = true;
                    bridgeNativeEffectInvoked = true;
                    Db.SaveChanges();
                    // Scalar projections force database readback instead of returning the tracked entity.
                    var confirmed = Db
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
                            r.Info,
                            r.ForcePdbLoad,
                        })
                        .Single();
                    var written = payload == "Data" ? confirmed.Data : confirmed.Symbols;
                    var other = payload == "Data" ? confirmed.Symbols : confirmed.Data;
                    if (
                        confirmed.Folder != folder
                        || confirmed.Assembly != assembly
                        || confirmed.Version != version
                        || written == null
                        || written.LongLength != expectedLength
                        || sha(written) != expectedHash
                        || confirmed.Info != wantedInfo
                        || confirmed.ForcePdbLoad != wantedForce
                        || companionHash == null && other != null
                        || companionHash != null && (other == null || sha(other) != companionHash)
                    )
                        throw fault("INTEGRITY", "CustomizationStore independent readback mismatch.");
                    var receipt = Newtonsoft.Json.Linq.JObject.FromObject(
                        new
                        {
                            status = "complete",
                            destination = new { location = key },
                            byteLength = expectedLength,
                            sha256 = expectedHash,
                            destinationVerified = true,
                            verification = "CustomizationStore scalar payload readback",
                            writeSemantics = publicationPolicy,
                            symbolsByteLength = confirmed.Symbols == null
                                ? (long?)null
                                : confirmed.Symbols.LongLength,
                            symbolsSha256 = confirmed.Symbols == null ? null : sha(confirmed.Symbols),
                        }
                    );
                    state["receipt"] = receipt;
                    state["phase"] = "complete";
                    putPublication(state);
                    respond(receipt);
                }
                catch (Exception e)
                {
                    if (state.Value<string>("phase") != "complete")
                    {
                        // A database outcome after SaveChanges starts cannot be proven, so it stays uncertain.
                        state["phase"] = saveStarted ? "uncertain" : "rejected";
                        try
                        {
                            putPublication(state);
                        }
                        catch { }
                        if (saveStarted)
                            e.Data["Ferry.v1.Uncertain"] = true;
                        // The captured Symbols copy is not recovery evidence; its facts stay in the journal.
                        try
                        {
                            if (native.File.Exists(pubPath("symbols.bin")))
                                native.File.Delete(pubPath("symbols.bin"));
                        }
                        catch (System.IO.IOException) { }
                    }
                    throw;
                }
            }
        );
        if (native.File.Exists(pubPath("symbols.bin")))
            native.File.Delete(pubPath("symbols.bin"));
    }
);
