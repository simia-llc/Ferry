// Immutable evidence and reader records. Shared by optional source providers.
// The owner is durable before bytes; the completion record is published last.
// Each source supplies evidenceSources, evidenceAuthorizeSelection and, when needed, evidenceAuthorizeResource
// and evidenceReleaseSource; the builder adds empty defaults for the last two.
var evidenceSelection = a["selection"] as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject();
// On-premises sessions can omit TenantID. UserData is scoped to the receiving deployment;
// preserve the supplied tenant value in the principal and every retained ownership record.
if (String.IsNullOrEmpty(Session.UserID) || String.IsNullOrEmpty(Session.CompanyID))
    throw fault("ACCESS_DENIED", "Evidence requires an authenticated company and user.");
string evidencePrincipal = digest(new Newtonsoft.Json.Linq.JObject { ["tenant"] = Convert.ToString(Session.TenantID), ["company"] = Session.CompanyID, ["user"] = Session.UserID });
Ice.Customization.Sandbox.FilePath evidencePath(string kind, string id, string leaf)
{
    if (kind != "capture" && kind != "reader") throw fault("INVALID_REQUEST", "Invalid evidence resource kind.");
    if (!new[] { "", "owner.json", "ready.json", "closed.json", "source-closed.json", "writer.lock", "source.bin", "data.jsonl", "index.bin", "snapshot.bin" }.Contains(leaf))
        throw fault("INVALID_REQUEST", "Invalid evidence resource part.");
    return new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryEvidence", evidenceProviderName, evidencePrincipal, kind, guid(id), leaf));
}
void evidenceLock(string kind, string id, bool create, Action action)
{
    var directory = evidencePath(kind, id, "");
    if (create) native.Directory.CreateDirectory(directory);
    if (!native.Directory.Exists(directory)) throw fault("NOT_FOUND", "Owned evidence resource does not exist.");
    owned(() => native.File.Open(evidencePath(kind, id, "writer.lock"), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None), ignored => action());
}
bool evidenceExists(string kind, string id, string leaf) => native.File.Exists(evidencePath(kind, id, leaf));
void evidenceRecord(string kind, string id, string leaf, Newtonsoft.Json.Linq.JObject document)
{
    var saved = owner(guid(id), document); saved["kind"] = kind; saved["provider"] = evidenceProviderName;
    saved["document"] = document.DeepClone(); saved["stateHash"] = digest(saved);
    writeBytes(evidencePath(kind, id, leaf), System.Text.Encoding.UTF8.GetBytes(saved.ToString(Newtonsoft.Json.Formatting.None)));
}
Newtonsoft.Json.Linq.JObject evidenceLoad(string kind, string id, string leaf)
{
    var saved = load(evidencePath(kind, id, leaf));
    if (saved.Value<string>("id") != guid(id) || saved.Value<string>("kind") != kind || saved.Value<string>("provider") != evidenceProviderName)
        throw fault("INTEGRITY", "Evidence resource identity mismatch.");
    return saved["document"] as Newtonsoft.Json.Linq.JObject ?? throw fault("INTEGRITY", "Evidence resource document is missing.");
}
Newtonsoft.Json.Linq.JObject evidenceOwner(string kind, string id)
{
    if (!evidenceExists(kind, id, "owner.json")) throw fault("RECOVERY_REQUIRED", "Evidence owner is missing; unjournaled content is not adopted.");
    return evidenceLoad(kind, id, "owner.json");
}
Newtonsoft.Json.Linq.JObject evidenceReady(string kind, string id)
{
    var intent = evidenceOwner(kind, id);
    evidenceAuthorizeSelection(intent["selection"] as Newtonsoft.Json.Linq.JObject ?? throw fault("INTEGRITY", "Evidence source authority is missing."));
    if (evidenceExists(kind, id, "closed.json")) { evidenceLoad(kind, id, "closed.json"); throw fault("CAPTURE_CLOSED", "This evidence resource is closed."); }
    if (!evidenceExists(kind, id, "ready.json")) throw fault("CAPTURE_INCOMPLETE", "Evidence creation was not completed; inspect or close the original identity.");
    var ready = evidenceLoad(kind, id, "ready.json");
    evidenceAuthorizeResource(kind, id, ready);
    return ready;
}
// A caller that already admitted ready passes it, so the source re-check runs once per access.
Newtonsoft.Json.Linq.JObject evidencePart(string id, string representation, Newtonsoft.Json.Linq.JObject admittedReady = null)
{
    var ready = admittedReady ?? evidenceReady("capture", id);
    var parts = ready["artifacts"] as Newtonsoft.Json.Linq.JArray;
    var part = parts?.OfType<Newtonsoft.Json.Linq.JObject>().SingleOrDefault(item => item.Value<string>("representation") == representation);
    if (part == null) throw fault("NOT_FOUND", "Selected evidence representation is unavailable.");
    var path = evidencePath("capture", id, part.Value<string>("leaf"));
    if (!native.File.Exists(path) || size(path) != part.Value<long>("byteLength") || hashFile(path) != part.Value<string>("sha256")) throw fault("INTEGRITY", "Captured evidence part is missing or changed.");
    return (Newtonsoft.Json.Linq.JObject)part.DeepClone();
}
Newtonsoft.Json.Linq.JObject evidenceFile(string id, Newtonsoft.Json.Linq.JObject part)
{
    return new Newtonsoft.Json.Linq.JObject { ["fileName"] = part["fileName"].DeepClone(), ["kind"] = "file",
        ["location"] = new Newtonsoft.Json.Linq.JObject { ["captureId"] = Guid.Parse(id).ToString("D"), ["representation"] = part["representation"].DeepClone() },
        ["byteLength"] = part["byteLength"].DeepClone(), ["revision"] = part["sha256"].DeepClone(), ["contentSha256"] = part["sha256"].DeepClone(),
        ["provider"] = new Newtonsoft.Json.Linq.JObject { ["representation"] = part["representation"].DeepClone(), ["consistency"] = "stable-after-capture" } };
}
Newtonsoft.Json.Linq.JObject evidenceReceipt(string id, Newtonsoft.Json.Linq.JObject ready)
{
    var result = (Newtonsoft.Json.Linq.JObject)ready.DeepClone();
    result["captureId"] = Guid.Parse(id).ToString("D"); result["ready"] = true;
    foreach (var part in ((Newtonsoft.Json.Linq.JArray)result["artifacts"]).OfType<Newtonsoft.Json.Linq.JObject>()) { part.Remove("leaf"); part["captureId"] = Guid.Parse(id).ToString("D"); }
    return result;
}
Newtonsoft.Json.Linq.JObject evidenceArtifact(string id, string leaf, string representation, string fileName)
{
    var path = evidencePath("capture", id, leaf);
    return new Newtonsoft.Json.Linq.JObject { ["leaf"] = leaf, ["representation"] = representation, ["fileName"] = fileName,
        ["byteLength"] = size(path), ["sha256"] = hashFile(path) };
}
Newtonsoft.Json.Linq.JObject evidenceCapture(string id, Newtonsoft.Json.Linq.JObject selection, Func<Newtonsoft.Json.Linq.JObject> build)
{
    Newtonsoft.Json.Linq.JObject result = null;
    evidenceLock("capture", id, true, () =>
    {
        if (evidenceExists("capture", id, "owner.json"))
        {
            var retained = evidenceOwner("capture", id);
            if (retained.Value<string>("selectionDigest") != digest(selection)) throw fault("CONFLICT", "Capture identity has a different selection.");
            result = evidenceReceipt(id, evidenceReady("capture", id)); return;
        }
        // A crash before owner publication may leave only the coordination file. Refuse any payload/receipt remnants.
        foreach (var leaf in new[] { "source.bin", "data.jsonl", "index.bin", "ready.json", "closed.json", "source-closed.json" })
            if (evidenceExists("capture", id, leaf)) throw fault("RECOVERY_REQUIRED", "Unowned evidence content cannot be adopted.");
        evidenceRecord("capture", id, "owner.json", new Newtonsoft.Json.Linq.JObject { ["selection"] = selection.DeepClone(), ["selectionDigest"] = digest(selection), ["startedUtc"] = DateTime.UtcNow.ToString("o") });
        var ready = build();
        ready["selectionDigest"] = digest(selection); ready["finishedUtc"] = DateTime.UtcNow.ToString("o");
        if (!(ready["artifacts"] is Newtonsoft.Json.Linq.JArray)) throw fault("INTEGRITY", "Evidence build omitted its completed parts.");
        evidenceRecord("capture", id, "ready.json", ready);
        result = evidenceReceipt(id, ready);
    });
    return result;
}
void evidenceClose(string kind, string id)
{
    evidenceLock(kind, id, false, () =>
    {
        var intent = evidenceOwner(kind, id);
        if (evidenceExists(kind, id, "closed.json")) { evidenceLoad(kind, id, "closed.json"); return; }
        if (kind == "capture") evidenceReleaseSource(id, intent["selection"] as Newtonsoft.Json.Linq.JObject ?? throw fault("INTEGRITY", "Capture source intent is missing."));
        // Only exact known payloads are removed; ownership and coordination records remain.
        foreach (var leaf in kind == "reader" ? new[] { "snapshot.bin" } : new[] { "source.bin", "data.jsonl", "index.bin" })
            if (evidenceExists(kind, id, leaf)) native.File.Delete(evidencePath(kind, id, leaf));
        evidenceRecord(kind, id, "closed.json", new Newtonsoft.Json.Linq.JObject { ["closed"] = true, ["closedUtc"] = DateTime.UtcNow.ToString("o") });
    });
}
Newtonsoft.Json.Linq.JObject evidenceBeginReader(string parentCaptureId, string representation, string snapshot)
{
    Newtonsoft.Json.Linq.JObject result = null;
    var selectedLocation = new Newtonsoft.Json.Linq.JObject { ["captureId"] = Guid.Parse(parentCaptureId).ToString("D"), ["representation"] = representation };
    if (evidenceExists("reader", snapshot, "owner.json"))
    {
        evidenceLock("reader", snapshot, false, () =>
        {
            if (evidenceOwner("reader", snapshot).Value<string>("selectionDigest") != digest(selectedLocation)) throw fault("CONFLICT", "Reader identity is bound to another representation.");
            result = evidenceReady("reader", snapshot); var retainedPath = evidencePath("reader", snapshot, "snapshot.bin");
            if (!native.File.Exists(retainedPath) || size(retainedPath) != result.Value<long>("byteLength") || hashFile(retainedPath) != result.Value<string>("contentSha256")) throw fault("INTEGRITY", "Retained reader payload is missing or changed.");
        });
        return result;
    }
    // Parent remains locked until the child owns a complete copy; later parent closure cannot invalidate it.
    evidenceLock("capture", parentCaptureId, false, () =>
    {
        var part = evidencePart(parentCaptureId, representation);
        evidenceLock("reader", snapshot, true, () =>
        {
            if (evidenceExists("reader", snapshot, "owner.json"))
            {
                if (evidenceOwner("reader", snapshot).Value<string>("selectionDigest") != digest(selectedLocation)) throw fault("CONFLICT", "Reader identity is bound to another representation.");
                result = evidenceReady("reader", snapshot); return;
            }
            if (evidenceExists("reader", snapshot, "snapshot.bin") || evidenceExists("reader", snapshot, "ready.json") || evidenceExists("reader", snapshot, "closed.json"))
                throw fault("RECOVERY_REQUIRED", "Reader payload has no admitted owner.");
            evidenceRecord("reader", snapshot, "owner.json", new Newtonsoft.Json.Linq.JObject { ["selectionDigest"] = digest(selectedLocation), ["location"] = selectedLocation.DeepClone(), ["selection"] = evidenceOwner("capture", parentCaptureId)["selection"].DeepClone() });
            var output = evidencePath("reader", snapshot, "snapshot.bin");
            owned(() => native.File.OpenRead(evidencePath("capture", parentCaptureId, part.Value<string>("leaf"))), input =>
                owned(() => native.File.Open(output, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None), destination =>
                    io.Copy((System.IO.Stream)input, (System.IO.Stream)destination, Int64.MaxValue, 65536)));
            if (size(output) != part.Value<long>("byteLength") || hashFile(output) != part.Value<string>("sha256")) throw fault("INTEGRITY", "Evidence reader copy failed verification.");
            result = new Newtonsoft.Json.Linq.JObject { ["snapshotId"] = Guid.Parse(snapshot).ToString("D"), ["location"] = selectedLocation,
                ["byteLength"] = part["byteLength"].DeepClone(), ["contentSha256"] = part["sha256"].DeepClone(), ["revision"] = part["sha256"].DeepClone() };
            evidenceRecord("reader", snapshot, "ready.json", result);
        });
    });
    return result;
}
bool evidenceHandleStorage()
{
    string parentCaptureId = a["location"]?.Value<string>("captureId") ?? a.Value<string>("captureId");
    string representation = a["location"]?.Value<string>("representation");
    if (op == "capture.status")
    {
        evidenceLock("capture", parentCaptureId, false, () =>
        {
            evidenceOwner("capture", parentCaptureId);
            if (evidenceExists("capture", parentCaptureId, "closed.json")) { evidenceLoad("capture", parentCaptureId, "closed.json"); respond(new { captureId = Guid.Parse(parentCaptureId).ToString("D"), ready = false, closed = true }); }
            else if (evidenceExists("capture", parentCaptureId, "ready.json")) { var ready = evidenceReady("capture", parentCaptureId); foreach (var item in ((Newtonsoft.Json.Linq.JArray)ready["artifacts"]).OfType<Newtonsoft.Json.Linq.JObject>()) evidencePart(parentCaptureId, item.Value<string>("representation"), ready); respond(evidenceReceipt(parentCaptureId, ready)); }
            else respond(new { captureId = Guid.Parse(parentCaptureId).ToString("D"), ready = false, incomplete = true });
        }); return true;
    }
    if (op == "capture.close")
    {
        evidenceClose("capture", parentCaptureId);
        // A provider that holds an upstream reader reports that release, including a pending one.
        var closedReceipt = new Newtonsoft.Json.Linq.JObject { ["captureId"] = Guid.Parse(parentCaptureId).ToString("D"), ["closed"] = true };
        if (evidenceExists("capture", parentCaptureId, "source-closed.json")) closedReceipt["sourceRelease"] = evidenceLoad("capture", parentCaptureId, "source-closed.json");
        respond(closedReceipt); return true;
    }
    if (op == "stat")
    {
        if (String.IsNullOrEmpty(representation))
        {
            var ready = evidenceReady("capture", parentCaptureId);
            respond(new { exists = true, file = new { fileName = Guid.Parse(parentCaptureId).ToString("D"), kind = "directory", location = new { captureId = Guid.Parse(parentCaptureId).ToString("D") }, revision = digest(ready["artifacts"]) } }); return true;
        }
        var part = evidencePart(parentCaptureId, representation); respond(new { exists = true, file = evidenceFile(parentCaptureId, part) }); return true;
    }
    if (op == "list")
    {
        if (!String.IsNullOrEmpty(representation)) throw fault("NOT_FOUND", "An evidence representation is a file, not a directory.");
        int pageSize = evidenceInt(a, "pageSize", 1), offset = 0;
        string kind = a.Value<string>("kind") ?? "both", filter = a.Value<string>("nameContains") ?? "", cursor = a.Value<string>("cursor");
        if (!new[] { "both", "file", "directory" }.Contains(kind)) throw fault("INVALID_REQUEST", "Listing kind must be file, directory or both.");
        bool recursive = evidenceFlag(a, "recursive"); var ready = evidenceReady("capture", parentCaptureId);
        string binding = digest(new Newtonsoft.Json.Linq.JObject { ["captureId"] = Guid.Parse(parentCaptureId).ToString("D"), ["artifacts"] = ready["artifacts"].DeepClone(), ["kind"] = kind, ["nameContains"] = filter, ["recursive"] = recursive });
        if (!String.IsNullOrEmpty(cursor))
        {
            var parts = cursor.Split(':');
            if (parts.Length != 2 || parts[0] != binding || !Int32.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out offset) || offset < 0) throw fault("CONFLICT", "The evidence listing cursor belongs to another selection.");
        }
        var matches = ((Newtonsoft.Json.Linq.JArray)ready["artifacts"]).OfType<Newtonsoft.Json.Linq.JObject>().Where(part => kind != "directory" && (part.Value<string>("fileName") ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(part => part.Value<string>("fileName"), StringComparer.Ordinal).ToArray();
        if (offset > matches.Length) throw fault("INVALID_REQUEST", "The evidence listing cursor is beyond this captured directory.");
        var files = matches.Skip(offset).Take(pageSize).Select(part => evidenceFile(parentCaptureId, part)).ToArray();
        int next = checked(offset + files.Length);
        respond(new { files, nextCursor = next < matches.Length ? binding + ":" + next.ToString(System.Globalization.CultureInfo.InvariantCulture) : null, consistency = "immutable captured-artifact directory" }); return true;
    }
    if (op == "read.begin") { respond(evidenceBeginReader(parentCaptureId, representation, a.Value<string>("snapshotId"))); return true; }
    if (op == "read.status" || op == "read" || op == "read.acquire" || op == "read.close")
    {
        string snapshot = a.Value<string>("snapshotId");
        var selected = new Newtonsoft.Json.Linq.JObject { ["captureId"] = Guid.Parse(parentCaptureId).ToString("D"), ["representation"] = representation };
        if (evidenceOwner("reader", snapshot).Value<string>("selectionDigest") != digest(selected)) throw fault("CONFLICT", "Reader selection differs from its owner.");
        if (op == "read.close") { evidenceClose("reader", snapshot); respond(new { snapshotId = Guid.Parse(snapshot).ToString("D"), closed = true }); return true; }
        evidenceLock("reader", snapshot, false, () =>
        {
            var ready = evidenceReady("reader", snapshot); var path = evidencePath("reader", snapshot, "snapshot.bin");
            if (!native.File.Exists(path) || size(path) != ready.Value<long>("byteLength")) throw fault("INTEGRITY", "Reader payload changed.");
            if (op == "read.status") { respond(ready); return; }
            if (op == "read.acquire") { nativeCapabilities = snapshotCopy(() => native.File.OpenRead(path), ready.Value<long>("byteLength"), ready.Value<string>("contentSha256")); return; }
            long offset; int length;
            if (!Int64.TryParse(a["offset"]?.ToString(), out offset) || offset < 0 || !Int32.TryParse(a["length"]?.ToString(), out length) || length < 1)
                throw fault("INVALID_REQUEST", "Read offset/length must fit native nonnegative Int64/positive Int32.");
            if (offset > ready.Value<long>("byteLength")) throw fault("INVALID_REQUEST", "Read begins beyond EOF.");
            byte[] bytes = range(path, offset, length); oBase64 = Convert.ToBase64String(bytes);
            respond(new { offset, bytesRead = bytes.Length, sha256 = sha(bytes), contentSha256 = ready.Value<string>("contentSha256"), revision = ready.Value<string>("revision") });
        });
        return true;
    }
    return false;
}
