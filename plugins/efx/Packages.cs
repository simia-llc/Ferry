Func<byte[], Newtonsoft.Json.Linq.JObject> inspectNativePackage = bytes =>
{
    // A native EFXB file starts with the bytes EF 01, followed by the publisher's BSON. Json.NET reads it; there is no custom serializer.
    if (bytes.Length >= 2 && bytes[0] == 0xef && bytes[1] == 1)
    {
        using (var stream = new System.IO.MemoryStream(bytes, 2, bytes.Length - 2, false))
        using (var reader = new Newtonsoft.Json.Bson.BsonDataReader(stream))
            return Newtonsoft.Json.Linq.JObject.Load(reader);
    }
    string text = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    return parseObject(text);
};
Func<string, string, Tuple<byte[], Newtonsoft.Json.Linq.JObject>> unwrapInput = (id, selectedPath) =>
{
    var state = loadOwned(id, "input.json");
    if (state.Value<bool?>("sealed") != true || state.Value<bool?>("closed") == true)
        throw ferryError("INPUT_INCOMPLETE", "A retained sealed input is required.");
    using (var stream = Sandbox.IO.File.OpenRead(ownedPath(id, "input.bin")))
    {
        using (var hash = System.Security.Cryptography.SHA256.Create())
            if (
                stream.Length != state["facts"].Value<long>("byteLength")
                || BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant()
                    != state["facts"].Value<string>("sha256")
            )
                throw ferryError("INTEGRITY", "Sealed input bytes changed.");
        stream.Position = 0;
        bool zip = stream.ReadByte() == 0x50 && stream.ReadByte() == 0x4b;
        stream.Position = 0;
        if (!zip)
            return Tuple.Create(verifiedInput(id), (Newtonsoft.Json.Linq.JObject)null);
        using (
            var archive = new System.IO.Compression.ZipArchive(
                stream,
                System.IO.Compression.ZipArchiveMode.Read,
                true
            )
        )
        {
            var names = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            var directories = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName,
                    pathName = name.EndsWith("/", StringComparison.Ordinal)
                        ? name.Substring(0, name.Length - 1)
                        : name;
                bool directory = name.EndsWith("/", StringComparison.Ordinal);
                if (directory && entry.Length != 0)
                    throw ferryError(
                        "PACKAGE_INTEGRITY",
                        "Structural wrapper directories must have no content."
                    );
                if (directory)
                    directories.Add(name);
                if (
                    !names.Add(name)
                    || name.StartsWith("/", StringComparison.Ordinal)
                    || name.Contains("\\")
                    || name.Any(ch => ch < 32)
                    || pathName
                        .Split('/')
                        .Any(segment => segment.Length == 0 || segment == "." || segment == "..")
                )
                    throw ferryError("PACKAGE_INTEGRITY", "Duplicate, ambiguous or traversing wrapper path.");
            }
            var manifestEntry = archive.GetEntry("manifest.json");
            if (manifestEntry == null)
                throw ferryError("PACKAGE_INTEGRITY", "A wrapper needs its manifest.");
            Newtonsoft.Json.Linq.JObject manifest;
            using (
                var reader = new System.IO.StreamReader(manifestEntry.Open(), System.Text.Encoding.UTF8, true)
            )
                manifest = parseObject(reader.ReadToEnd());
            if (manifest.Value<string>("schema") != "efx-package/1")
                throw ferryError("PACKAGE_PROFILE", "Unsupported wrapper schema.");
            var features = manifest["requiredFeatures"] as Newtonsoft.Json.Linq.JArray;
            if (
                features != null
                && features.Any(feature =>
                    !new[] { "native-payloads", "derived-views", "explicit-dependencies" }.Contains(
                        (string)feature
                    )
                )
            )
                throw ferryError("PACKAGE_PROFILE", "Unsupported required wrapper feature.");
            var payloads = manifest["payloads"] as Newtonsoft.Json.Linq.JArray;
            var items = manifest["items"] as Newtonsoft.Json.Linq.JArray;
            if (
                payloads == null
                || payloads.Any(payload => !(payload is Newtonsoft.Json.Linq.JObject))
                || items == null
                || !(manifest["dependencies"] is Newtonsoft.Json.Linq.JArray)
            )
                throw ferryError(
                    "PACKAGE_INTEGRITY",
                    "Wrapper collections are missing or contain invalid records."
                );
            if (
                String.IsNullOrEmpty(manifest.Value<string>("profile"))
                || manifest["complete"]?.Type != Newtonsoft.Json.Linq.JTokenType.Boolean
                || !System.Text.RegularExpressions.Regex.IsMatch(
                    manifest.Value<string>("selectionDigest") ?? "",
                    "^[a-f0-9]{64}$"
                )
            )
                throw ferryError("PACKAGE_INTEGRITY", "Invalid wrapper profile facts.");
            var itemIds = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (
                    !(item is Newtonsoft.Json.Linq.JObject)
                    || String.IsNullOrEmpty(item.Value<string>("libraryId"))
                    || !itemIds.Add(item.Value<string>("libraryId"))
                    || String.IsNullOrEmpty(item.Value<string>("captureId"))
                    || !new[] { "captured", "failed", "notInvoked" }.Contains(item.Value<string>("status"))
                    || String.IsNullOrEmpty(item.Value<string>("nativeSourceView"))
                    || !(item["options"] is Newtonsoft.Json.Linq.JObject)
                )
                    throw ferryError("PACKAGE_INTEGRITY", "Invalid or duplicate wrapper item.");
            }
            if (
                manifest.Value<bool>("complete")
                && items.Any(item => item.Value<string>("status") != "captured")
            )
                throw ferryError("PACKAGE_INTEGRITY", "Complete wrapper includes an unsuccessful item.");
            foreach (var edge in (Newtonsoft.Json.Linq.JArray)manifest["dependencies"])
                if (
                    !(edge is Newtonsoft.Json.Linq.JObject)
                    || !itemIds.Contains(edge.Value<string>("from"))
                    || String.IsNullOrEmpty(edge.Value<string>("to"))
                )
                    throw ferryError("PACKAGE_INTEGRITY", "Invalid dependency edge.");
            foreach (var item in items.Where(item => item.Value<string>("status") == "captured"))
                if (
                    !payloads.Any(payload =>
                        payload.Value<string>("libraryId") == item.Value<string>("libraryId")
                        && payload.Value<string>("role") == "native"
                    )
                )
                    throw ferryError("PACKAGE_INTEGRITY", "Captured item lacks its native payload.");
            var declared = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
            {
                "manifest.json",
            };
            byte[] selected = null;
            foreach (var payload in payloads.OfType<Newtonsoft.Json.Linq.JObject>())
            {
                string path = payload.Value<string>("path");
                if (
                    !new[] { "native", "derived" }.Contains(payload.Value<string>("role"))
                    || !new[] { "efxj", "efxb" }.Contains(payload.Value<string>("nativeFormat"))
                    || !new[] { 0, 1 }.Contains(payload.Value<int>("nativeMode"))
                    || String.IsNullOrEmpty(payload.Value<string>("provenance"))
                    || !System.Text.RegularExpressions.Regex.IsMatch(
                        payload.Value<string>("byteLength") ?? "",
                        "^(0|[1-9][0-9]*)$"
                    )
                    || !System.Text.RegularExpressions.Regex.IsMatch(
                        payload.Value<string>("sha256") ?? "",
                        "^[a-f0-9]{64}$"
                    )
                )
                    throw ferryError("PACKAGE_INTEGRITY", "Invalid payload facts.");
                if (path == null || !declared.Add(path) || !names.Contains(path))
                    throw ferryError("PACKAGE_INTEGRITY", "Missing or duplicate declared payload.");
                var item = items.SingleOrDefault(row =>
                    row.Value<string>("libraryId") == payload.Value<string>("libraryId")
                );
                if (
                    item == null
                    || item.Value<string>("status") != "captured"
                    || item.Value<string>("captureId") != payload.Value<string>("captureId")
                )
                    throw ferryError(
                        "PACKAGE_INTEGRITY",
                        "Payload provenance does not identify a successful capture."
                    );
                if (
                    optionInt((Newtonsoft.Json.Linq.JObject)item["options"], "Mode")
                        != payload.Value<int>("nativeMode")
                    || optionInt((Newtonsoft.Json.Linq.JObject)item["options"], "Format")
                        != (payload.Value<string>("nativeFormat") == "efxj" ? 1 : 0)
                )
                    throw ferryError("PACKAGE_INTEGRITY", "Payload options disagree with capture facts.");
                string identity = Uri.EscapeDataString(payload.Value<string>("libraryId"));
                if (!path.StartsWith("libraries/" + identity + "/", StringComparison.Ordinal))
                    throw ferryError("PACKAGE_INTEGRITY", "Payload identity path is ambiguous.");
                var entry = archive.GetEntry(path);
                using (var content = entry.Open())
                using (var hash = System.Security.Cryptography.SHA256.Create())
                    if (
                        entry.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            != payload.Value<string>("byteLength")
                        || BitConverter.ToString(hash.ComputeHash(content)).Replace("-", "").ToLowerInvariant()
                            != payload.Value<string>("sha256")
                    )
                        throw ferryError("PACKAGE_INTEGRITY", "Wrapper payload length or hash is invalid.");
                if (path == selectedPath)
                {
                    if (payload.Value<string>("role") != "native")
                        throw ferryError(
                            "PACKAGE_INTEGRITY",
                            "Only an explicitly selected native payload can be imported."
                        );
                    if (entry.Length > Int32.MaxValue)
                        throw ferryError(
                            "NATIVE_REPRESENTATION",
                            "This native payload exceeds the native byte[] integer representation."
                        );
                    using (var content = entry.Open())
                    using (var output = new System.IO.MemoryStream())
                    {
                        content.CopyTo(output);
                        selected = output.ToArray();
                    }
                    string actualFormat =
                        selected.Length >= 2 && selected[0] == 0xef && selected[1] == 1 ? "efxb" : "efxj";
                    if (payload.Value<string>("nativeFormat") != actualFormat)
                        throw ferryError(
                            "PACKAGE_INTEGRITY",
                            "Native payload format disagrees with its manifest."
                        );
                    var native = inspectNativePackage(selected);
                    if (native.Value<string>("LibraryId") != payload.Value<string>("libraryId"))
                        throw ferryError(
                            "PACKAGE_INTEGRITY",
                            "Native payload library identity disagrees with its manifest."
                        );
                    string mode = native.Value<string>("Mode");
                    if (
                        (
                            mode == "Backup" ? 0
                            : mode == "Package" ? 1
                            : -1
                        ) != payload.Value<int>("nativeMode")
                    )
                        throw ferryError(
                            "PACKAGE_INTEGRITY",
                            "Native payload mode disagrees with its manifest."
                        );
                }
            }
            // Ferry ZIP materializes parent directory entries. Their declaration is the exact parent path of a declared payload, with zero content.
            foreach (string directory in directories)
            {
                if (!declared.Any(path => path.StartsWith(directory, StringComparison.Ordinal)))
                    throw ferryError("PACKAGE_INTEGRITY", "An undeclared structural directory is present.");
                declared.Add(directory);
            }
            if (!declared.SetEquals(names))
                throw ferryError("PACKAGE_INTEGRITY", "The wrapper contains undeclared entries.");
            if (selectedPath != null && selected == null)
                throw ferryError("PACKAGE_INTEGRITY", "The selected native payload is missing.");
            return Tuple.Create(selected, manifest);
        }
    }
};
