// Shared owned I/O for the optional archive and CustomizationStore providers.
var native = GetSilica();
var io = GetSilicaIO();
// Native enumeration can return either separator, independently of this host OS.
// Extract only the leaf; keep exact case, ownership and resource allowlists intact.
string nativeLeaf(Ice.Customization.Sandbox.FilePath path)
{
    string subpath = path.Subpath;
    return subpath.Substring(Math.Max(subpath.LastIndexOf('/'), subpath.LastIndexOf('\\')) + 1);
}
Func<string, string, Exception> fault = (code, message) =>
{
    var e = new Ice.BLException(message);
    e.Data["Ferry.v1.Code"] = code;
    e.Data["Ferry.v1.Retryable"] = false;
    e.Data["Ferry.v1.Uncertain"] = code == "PUBLICATION_UNCERTAIN";
    return e;
};
Func<byte[], string> sha = bytes =>
{
    using (var h = System.Security.Cryptography.SHA256.Create())
        return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
};
string canonical(Newtonsoft.Json.Linq.JToken value)
{
    if (value is Newtonsoft.Json.Linq.JObject)
        return "{"
            + String.Join(
                ",",
                ((Newtonsoft.Json.Linq.JObject)value)
                    .Properties()
                    .OrderBy(p => p.Name, StringComparer.Ordinal)
                    .Select(p => Newtonsoft.Json.JsonConvert.SerializeObject(p.Name) + ":" + canonical(p.Value))
            )
            + "}";
    if (value is Newtonsoft.Json.Linq.JArray)
        return "[" + String.Join(",", ((Newtonsoft.Json.Linq.JArray)value).Select(canonical)) + "]";
    return value == null ? "null" : value.ToString(Newtonsoft.Json.Formatting.None);
}
Func<Newtonsoft.Json.Linq.JToken, string> digest = value =>
    sha(System.Text.Encoding.UTF8.GetBytes(canonical(value)));
Action<Func<IDisposable>, Action<IDisposable>> owned = (acquire, work) =>
{
    try
    {
        io.UseOwned(acquire, work);
    }
    catch (Exception e)
    {
        var cleanup = e.Data["Silica.CleanupFailures"] as System.Collections.Generic.List<Exception>;
        if (cleanup != null)
        {
            var t = new System.Data.DataTable("CleanupErrors");
            foreach (var c in new[] { "Action", "Resource", "Code", "Message" })
                t.Columns.Add(c, typeof(string));
            foreach (var c in cleanup)
                t.Rows.Add("dispose", "owned stream", "IO_ERROR", c.Message);
            e.Data["Ferry.v1.CleanupErrors"] = t;
        }
        throw;
    }
};
Func<Ice.Customization.Sandbox.FilePath, long> size = path =>
{
    long n = 0;
    owned(() => native.File.OpenRead(path), s => n = ((System.IO.Stream)s).Length);
    return n;
};
Func<Ice.Customization.Sandbox.FilePath, string> hashFile = path =>
{
    string value = null;
    using (var h = System.Security.Cryptography.SHA256.Create())
        owned(
            () => native.File.OpenRead(path),
            s =>
                value = BitConverter
                    .ToString(h.ComputeHash((System.IO.Stream)s))
                    .Replace("-", "")
                    .ToLowerInvariant()
        );
    return value;
};
Func<Ice.Customization.Sandbox.FilePath, Newtonsoft.Json.Linq.JObject> load = path =>
{
    var value = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
        native.File.ReadAllText(path),
        new Newtonsoft.Json.JsonSerializerSettings
        {
            DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
        }
    );
    var claimed = value.Value<string>("stateHash");
    value.Remove("stateHash");
    if (claimed != digest(value))
        throw fault("INTEGRITY", "Owned state checksum mismatch.");
    if (
        value.Value<string>("company") != Session.CompanyID
        || value.Value<string>("user") != Session.UserID
        || value.Value<string>("tenant") != Convert.ToString(Session.TenantID)
    )
        throw fault("ACCESS_DENIED", "Owned state belongs to another caller.");
    return value;
};
// Maintenance may skip another owner's valid record; directly addressed IDs remain strict.
Newtonsoft.Json.Linq.JObject loadIfOwned(Ice.Customization.Sandbox.FilePath path)
{
    try
    {
        return load(path);
    }
    catch (Exception e)
    {
        if (e.Data["Ferry.v1.Code"] as string == "ACCESS_DENIED")
            return null;
        throw;
    }
}
Action<Ice.Customization.Sandbox.FilePath, Newtonsoft.Json.Linq.JObject> save = (path, value) =>
{
    var v = (Newtonsoft.Json.Linq.JObject)value.DeepClone();
    v["stateHash"] = digest(v);
    var tmp = new Ice.Customization.Sandbox.FilePath(path.Folder, path.Subpath + ".tmp");
    if (native.File.Exists(tmp))
        native.File.Delete(tmp);
    native.File.WriteAllText(tmp, v.ToString(Newtonsoft.Json.Formatting.None));
    // Sandbox IFile exposes same-directory move with replacement. Retain the old
    // journal until the completed temporary record replaces it; do not introduce
    // a delete/move gap or extra target existence round trips.
    native.File.Move(tmp, path, true);
};
Newtonsoft.Json.Linq.JObject owner(string id, Newtonsoft.Json.Linq.JObject ownerFacts) =>
    new Newtonsoft.Json.Linq.JObject
    {
        ["id"] = id,
        ["tenant"] = Convert.ToString(Session.TenantID),
        ["company"] = Session.CompanyID,
        ["user"] = Session.UserID,
        ["facts"] = ownerFacts.DeepClone(),
        ["requestHash"] = digest(ownerFacts),
        ["phase"] = "creating",
    };
string guid(string text)
{
    Guid id;
    if (!Guid.TryParse(text, out id) || id == Guid.Empty)
        throw fault("INVALID_REQUEST", "A nonempty GUID is required.");
    return id.ToString("N");
}
byte[] range(Ice.Customization.Sandbox.FilePath path, long offset, int count)
{
    byte[] bytes = null;
    owned(
        () => native.File.OpenRead(path),
        s =>
            bytes = io.ReadRange(
                (System.IO.Stream)s,
                offset,
                (int)Math.Min(count, Math.Max(0, ((System.IO.Stream)s).Length - offset)),
                Math.Max(1, count)
            )
    );
    return bytes;
}
void writeBytes(Ice.Customization.Sandbox.FilePath path, byte[] bytes)
{
    owned(
        () =>
            native.File.Open(
                path,
                System.IO.FileMode.CreateNew,
                System.IO.FileAccess.Write,
                System.IO.FileShare.None
            ),
        s =>
        {
            ((System.IO.Stream)s).Write(bytes, 0, bytes.Length);
            ((System.IO.Stream)s).Flush();
        }
    );
}
(Newtonsoft.Json.Linq.JObject Value, byte[] Bytes) hostCall(
    string operation,
    Newtonsoft.Json.Linq.JObject arguments,
    byte[] bytes = null
)
{
    if (operation == "plugin.call" && arguments["arguments"] is Newtonsoft.Json.Linq.JObject)
    {
        var inner = (Newtonsoft.Json.Linq.JObject)arguments["arguments"];
        var flat = (Newtonsoft.Json.Linq.JObject)inner.DeepClone();
        flat["plugin"] = arguments["plugin"].DeepClone();
        flat["pluginOperation"] = arguments["pluginOperation"].DeepClone();
        arguments = flat;
    }
    var reply = EfxLib.Ferry.Dispatch(
        operation,
        typedRequest(arguments),
        bytes == null ? "" : Convert.ToBase64String(bytes)
    );
    if (!reply.oSuccess)
    {
        var e = fault(reply.oErrorCode, reply.oErrorMessage);
        e.Data["Ferry.v1.Uncertain"] = reply.oUncertain;
        e.Data["Ferry.v1.Retryable"] = reply.oRetryable;
        e.Data["Ferry.v1.EpicorMessage"] = reply.oEpicorMessage;
        if (reply.oErrorData != null && reply.oErrorData.Tables.Contains("CleanupErrors"))
            e.Data["Ferry.v1.CleanupErrors"] = reply.oErrorData.Tables["CleanupErrors"].Copy();
        throw e;
    }
    var decoded = decodeData(
        reply.oData,
        operation == "plugin.call" ? arguments.Value<string>("pluginOperation") : operation,
        reply.oNextCursor
    );
    if (operation == "plugins.list")
    {
        var registry = new Newtonsoft.Json.Linq.JObject();
        foreach (System.Data.DataRow row in reply.oData.Tables["Plugins"].Rows)
        {
            var desc = decodeRow(row);
            string id = desc.Value<string>("pluginId");
            desc.Remove("pluginId");
            var operations = new Newtonsoft.Json.Linq.JArray();
            foreach (System.Data.DataRow item in reply.oData.Tables["Operations"].Rows)
                if (Convert.ToString(item["PluginId"]) == id)
                    operations.Add(Convert.ToString(item["Value"]));
            desc["operations"] = operations;
            registry[id] = desc;
        }
        decoded["plugins"] = registry;
        if (reply.oData.Tables.Contains("CapabilityValues"))
            foreach (System.Data.DataRow row in reply.oData.Tables["CapabilityValues"].Rows)
            {
                var desc =
                    decoded["plugins"]?[Convert.ToString(row["PluginId"])] as Newtonsoft.Json.Linq.JObject;
                if (desc == null)
                    continue;
                var caps = desc["capabilities"] as Newtonsoft.Json.Linq.JObject;
                if (caps == null)
                {
                    caps = new Newtonsoft.Json.Linq.JObject();
                    desc["capabilities"] = caps;
                }
                string field = Convert.ToString(row["Field"]);
                var values = caps[field] as Newtonsoft.Json.Linq.JArray;
                if (values == null)
                {
                    values = new Newtonsoft.Json.Linq.JArray();
                    caps[field] = values;
                }
                values.Add(Convert.ToString(row["Value"]));
            }
    }
    return (decoded, Convert.FromBase64String(reply.oBase64 ?? ""));
}
(Newtonsoft.Json.Linq.JObject Value, byte[] Bytes) sourceCall(
    Newtonsoft.Json.Linq.JObject source,
    string operation,
    Newtonsoft.Json.Linq.JObject args
)
{
    args["location"] = source["location"].DeepClone();
    return hostCall(
        "plugin.call",
        new Newtonsoft.Json.Linq.JObject
        {
            ["plugin"] = source["plugin"].DeepClone(),
            ["pluginOperation"] = operation,
            ["arguments"] = args,
        }
    );
}
Newtonsoft.Json.Linq.JObject sourceRegistry = null;
Newtonsoft.Json.Linq.JObject ordinary(Newtonsoft.Json.Linq.JObject source)
{
    if (
        source == null
        || !(source["location"] is Newtonsoft.Json.Linq.JObject)
        || String.IsNullOrEmpty(source.Value<string>("plugin"))
    )
        throw fault("INVALID_REQUEST", "An ordinary Ferry file source is required.");
    if (sourceRegistry == null)
        sourceRegistry = hostCall("plugins.list", new Newtonsoft.Json.Linq.JObject()).Value;
    var desc = sourceRegistry["plugins"]?[source.Value<string>("plugin")];
    if (desc == null)
        throw fault("PLUGIN_UNAVAILABLE", "Source provider unavailable.");
    if (desc["capabilities"]?.Value<bool?>("readSnapshot") != true)
        throw fault("INVALID_REQUEST", "Stable source snapshots are required.");
    return (Newtonsoft.Json.Linq.JObject)desc;
}
Newtonsoft.Json.Linq.JObject capture(
    Newtonsoft.Json.Linq.JObject source,
    string snapshotId,
    Ice.Customization.Sandbox.FilePath output,
    long ceiling,
    Action captureProgress,
    Action<Newtonsoft.Json.Linq.JObject> selected = null
)
{
    ordinary(source); // Refuses a provider without stable snapshots.
    var stats = sourceCall(source, "stat", new Newtonsoft.Json.Linq.JObject()).Value;
    if (stats.Value<bool?>("exists") != true || stats["file"]?.Value<string>("kind") != "file")
        throw fault("NOT_FOUND", "Source file unavailable.");
    if (!(stats["file"]?["location"] is Newtonsoft.Json.Linq.JObject))
        throw fault("INTEGRITY", "Source stat omitted canonical identity.");
    source = (Newtonsoft.Json.Linq.JObject)source.DeepClone();
    source["location"] = stats["file"]["location"].DeepClone();
    selected?.Invoke(source);
    var known = stats["file"]?.Value<long?>("byteLength");
    if (known > ceiling)
        throw fault("ARCHIVE_LIMIT", "Source length exceeds the admitted limit.");
    var revision = stats["file"]?["revision"];
    if (
        source["expectedRevision"] != null
        && !Newtonsoft.Json.Linq.JToken.DeepEquals(revision, source["expectedRevision"])
    )
        throw fault("CONFLICT", "Source revision changed.");
    Exception primary = null;
    Newtonsoft.Json.Linq.JObject result = null;
    try
    {
        var snapshot = sourceCall(
            source,
            "read.begin",
            new Newtonsoft.Json.Linq.JObject { ["snapshotId"] = snapshotId }
        ).Value;
        var length = snapshot.Value<long?>("byteLength") ?? -1;
        var expected = snapshot.Value<string>("contentSha256");
        var capturedLocation = snapshot["location"] as Newtonsoft.Json.Linq.JObject;
        if (capturedLocation == null && snapshot["sourceId"] != null)
            capturedLocation = new Newtonsoft.Json.Linq.JObject { ["id"] = snapshot["sourceId"].DeepClone() };
        if (capturedLocation == null && snapshot["folder"] != null && snapshot["path"] != null)
            capturedLocation = new Newtonsoft.Json.Linq.JObject
            {
                ["folder"] = snapshot["folder"].DeepClone(),
                ["path"] = snapshot["path"].DeepClone(),
            };
        Guid returnedSnapshot;
        if (
            length < 0
            || length > ceiling
            || capturedLocation == null
            || !Newtonsoft.Json.Linq.JToken.DeepEquals(capturedLocation, source["location"])
            || !Guid.TryParse(snapshot.Value<string>("snapshotId"), out returnedSnapshot)
            || returnedSnapshot.ToString("N") != guid(snapshotId)
            || !Newtonsoft.Json.Linq.JToken.DeepEquals(snapshot["revision"], revision)
            || expected == null
            || !System.Text.RegularExpressions.Regex.IsMatch(expected, "^[a-f0-9]{64}$")
        )
            throw fault("INTEGRITY", "Invalid source snapshot facts.");
        // The completed snapshot is what gets captured and hash-checked. A source that grew between stat and snapshot
        // (for example a server log Epicor is still writing) captures the consistent prefix the snapshot holds.
        // Only a caller that pinned expectedRevision is refused when the length moved.
        if (
            source["expectedRevision"] != null
            && stats["file"]?.Value<long?>("byteLength") != null
            && stats["file"].Value<long>("byteLength") != length
        )
            throw fault("CONFLICT", "Source length changed during capture.");
        var request = typedRequest(
            new Newtonsoft.Json.Linq.JObject
            {
                ["plugin"] = source["plugin"].DeepClone(),
                ["pluginOperation"] = "read.acquire",
                ["location"] = source["location"].DeepClone(),
                ["snapshotId"] = snapshotId,
            }
        );
        var acquired = EfxLib.Ferry.Dispatch("plugin.call", request, "");
        if (!acquired.oSuccess)
        {
            var failure = fault(acquired.oErrorCode, acquired.oErrorMessage);
            failure.Data["Ferry.v1.Uncertain"] = acquired.oUncertain;
            failure.Data["Ferry.v1.Retryable"] = acquired.oRetryable;
            failure.Data["Ferry.v1.EpicorMessage"] = acquired.oEpicorMessage;
            if (acquired.oErrorData != null && acquired.oErrorData.Tables.Contains("CleanupErrors"))
                failure.Data["Ferry.v1.CleanupErrors"] = acquired.oErrorData.Tables["CleanupErrors"].Copy();
            throw failure;
        }
        var table = acquired.oData?.Tables["SnapshotCopy"];
        if (
            table == null
            || table.Rows.Count != 1
            || !table.Columns.Contains("Copy")
            || !table.Columns.Contains("ContractVersion")
            || !table.Columns.Contains("ByteLength")
            || !table.Columns.Contains("Sha256")
        )
            throw fault("INVALID_CONTRACT", "Snapshot-copy capability is missing.");
        var row = table.Rows[0];
        if (
            !(row["ContractVersion"] is int)
            || (int)row["ContractVersion"] != 1
            || !(row["ByteLength"] is long)
            || (long)row["ByteLength"] != length
            || row["Sha256"] as string != expected
            || !(row["Copy"] is Func<System.IO.Stream, Action<long>, long>)
        )
            throw fault("INVALID_CONTRACT", "Snapshot-copy capability does not match the admitted snapshot.");
        var copy = (Func<System.IO.Stream, Action<long>, long>)row["Copy"];
        owned(
            () =>
                native.File.Open(
                    output,
                    System.IO.FileMode.CreateNew,
                    System.IO.FileAccess.Write,
                    System.IO.FileShare.None
                ),
            s =>
            {
                var stream = (System.IO.Stream)s;
                if (copy(stream, n => captureProgress()) != length)
                    throw fault("INTEGRITY", "Incomplete source copy.");
                stream.Flush();
            }
        );
        if (size(output) != length || hashFile(output) != expected)
            throw fault("INTEGRITY", "Captured source hash mismatch.");
        result = new Newtonsoft.Json.Linq.JObject
        {
            ["byteLength"] = length,
            ["sha256"] = expected,
            ["revision"] = revision?.DeepClone(),
            ["source"] = source.DeepClone(),
        };
    }
    catch (Exception e)
    {
        primary = e;
        throw;
    }
    finally
    {
        try
        {
            var closed = sourceCall(
                source,
                "read.close",
                new Newtonsoft.Json.Linq.JObject { ["snapshotId"] = snapshotId }
            ).Value;
            if (closed.Value<bool?>("closed") != true)
                throw fault("CLEANUP_PENDING", "Provider did not confirm capture closure.");
        }
        catch (Exception e)
        {
            if (primary == null)
                throw;
            var t = primary.Data["Ferry.v1.CleanupErrors"] as System.Data.DataTable;
            if (t == null)
            {
                t = new System.Data.DataTable("CleanupErrors");
                foreach (var c in new[] { "Action", "Resource", "Code", "Message" })
                    t.Columns.Add(c, typeof(string));
                primary.Data["Ferry.v1.CleanupErrors"] = t;
            }
            t.Rows.Add("read.close", snapshotId, "IO_ERROR", e.Message);
        }
    }
    return result;
}
