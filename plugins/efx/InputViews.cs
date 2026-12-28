var inputLocation = a["location"] as Newtonsoft.Json.Linq.JObject;
if (
    inputLocation?.Value<string>("inputId") != null
    && new[] { "stat", "list", "read.begin", "read.status", "read", "read.acquire", "read.close" }.Contains(op)
)
{
    if (inputLocation.Properties().Any(p => p.Name != "inputId"))
        throw ferryError("INVALID_REQUEST", "A staged-input location contains only inputId.");
    string inputId = inputLocation.Value<string>("inputId");
    if (op == "read.close")
    {
        string closeId = required("snapshotId");
        ownedId(inputId);
        if (ownedId(closeId) == ownedId(inputId))
            throw ferryError("CONFLICT", "Input and snapshot identities have separate roles.");
        if (!Sandbox.IO.Directory.Exists(ownedPath(closeId, "")))
        {
            respond(new { closed = true });
            return;
        }
        withOwned(closeId, false, () =>
        {
            var saved = loadOwned(closeId, "capture.json");
            if (
                saved["facts"]?.Value<string>("inputId") == null
                || ownedId(saved["facts"].Value<string>("inputId")) != ownedId(inputId)
            )
                throw ferryError("CONFLICT", "Snapshot belongs to another input.");
            if (exists(closeId, "view.bin"))
                Sandbox.IO.File.Delete(ownedPath(closeId, "view.bin"));
            saved["closed"] = true;
            saveOwned(closeId, "capture.json", saved);
            respond(new { closed = true });
        });
        return;
    }
    withOwned(inputId, false, () =>
    {
        var input = loadOwned(inputId, "input.json");
        if (input.Value<bool?>("sealed") != true || input.Value<bool?>("closed") == true)
            throw ferryError("INPUT_INCOMPLETE", "The immutable input is not available.");
        var file = new
        {
            location = inputLocation,
            kind = "file",
            fileName = "input.bin",
            contentType = (string)null,
            byteLength = input["facts"].Value<long>("byteLength"),
            revision = input["facts"].Value<string>("sha256"),
        };
        if (op == "stat")
        {
            respond(new { exists = true, file });
            return;
        }
        if (op == "list")
        {
            respond(new { files = new[] { file }, nextCursor = (string)null });
            return;
        }
        string snapshotId = required("snapshotId");
        if (ownedId(snapshotId) == ownedId(inputId))
            throw ferryError("CONFLICT", "Input and read-snapshot identities have separate roles.");
        withOwned(snapshotId, op == "read.begin", () =>
        {
            var facts = new Newtonsoft.Json.Linq.JObject
            {
                ["inputId"] = inputId,
                ["sha256"] = input["facts"]["sha256"],
            };
            if (op == "read.begin" && !exists(snapshotId, "capture.json"))
            {
                if (exists(snapshotId, "intent.json"))
                    throw ferryError(
                        "CAPTURE_INCOMPLETE",
                        "Interrupted read identity cannot regenerate content."
                    );
                createIntent(snapshotId, facts);
                using (var source = Sandbox.IO.File.OpenRead(ownedPath(inputId, "input.bin")))
                using (
                    var output = Sandbox.IO.File.Open(
                        ownedPath(snapshotId, "view.bin"),
                        System.IO.FileMode.CreateNew,
                        System.IO.FileAccess.Write,
                        System.IO.FileShare.None
                    )
                )
                    source.CopyTo(output);
                saveOwned(
                    snapshotId,
                    "capture.json",
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["facts"] = facts,
                        ["byteLength"] = input["facts"]["byteLength"],
                        ["sha256"] = input["facts"]["sha256"],
                    }
                );
            }
            var snapshot = loadOwned(snapshotId, "capture.json");
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(snapshot["facts"], facts))
                throw ferryError("CONFLICT", "Snapshot is bound to another immutable input.");
            if (snapshot.Value<bool?>("closed") == true)
                throw ferryError("CAPTURE_CLOSED", "Read snapshot is closed.");
            if (op == "read.begin" || op == "read.status")
            {
                using (var ioRetained = Sandbox.IO.File.OpenRead(ownedPath(snapshotId, "view.bin")))
                    if (ioRetained.Length != file.byteLength)
                        throw ferryError("INTEGRITY", "Snapshot length changed.");
                respond(
                    new
                    {
                        snapshotId,
                        location = inputLocation,
                        byteLength = file.byteLength,
                        revision = file.revision,
                        contentSha256 = file.revision,
                    }
                );
                return;
            }
            if (op == "read.acquire")
            {
                nativeCapabilities = snapshotCopy(
                    () => Sandbox.IO.File.OpenRead(ownedPath(snapshotId, "view.bin")),
                    file.byteLength,
                    file.revision
                );
                return;
            }
            long offset = a.Value<long?>("offset") ?? -1;
            int length = a.Value<int?>("length") ?? -1;
            if (offset < 0 || length < 1)
                throw ferryError("INVALID_REQUEST", "Invalid staged-input read range.");
            byte[] part;
            using (var source = Sandbox.IO.File.OpenRead(ownedPath(snapshotId, "view.bin")))
            {
                if (source.Length != file.byteLength)
                    throw ferryError("INTEGRITY", "Input snapshot length changed.");
                int count = (int)Math.Min((long)length, source.Length - Math.Min(offset, source.Length));
                part = new byte[count];
                source.Position = Math.Min(offset, source.Length);
                for (int got = 0; got < count; )
                {
                    int n = source.Read(part, got, count - got);
                    if (n == 0)
                        throw ferryError("INTEGRITY", "Short input snapshot.");
                    got += n;
                }
            }
            oBase64 = Convert.ToBase64String(part);
            respond(
                new
                {
                    location = inputLocation,
                    offset,
                    bytesRead = part.Length,
                    byteLength = file.byteLength,
                    revision = file.revision,
                    sha256 = sha(part),
                    contentSha256 = file.revision,
                }
            );
        });
    });
    return;
}
