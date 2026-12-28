// Review JSON is derived content. Clone before converting integers; native digests and bytes stay untouched.
// Integers beyond +/-9007199254740991 (2^53-1, the largest exact JavaScript number) become decimal strings.
Func<Newtonsoft.Json.Linq.JToken, string, string, byte[]> reviewJson = (content, representation, sourceView) =>
{
    var copy = content.DeepClone();
    Action<Newtonsoft.Json.Linq.JToken> convert = null;
    convert = token => {
        if (token is Newtonsoft.Json.Linq.JObject) foreach (var member in ((Newtonsoft.Json.Linq.JObject)token).Properties().ToArray()) {
            if (member.Name == "SysRevID" && member.Value.Type != Newtonsoft.Json.Linq.JTokenType.Null) member.Value = member.Value.ToString();
            else if (member.Value.Type == Newtonsoft.Json.Linq.JTokenType.Integer) {
                decimal number;
                if (!Decimal.TryParse(member.Value.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out number) || number > 9007199254740991m || number < -9007199254740991m) member.Value = member.Value.ToString();
            } else convert(member.Value);
        }
        else if (token is Newtonsoft.Json.Linq.JArray) { var items = (Newtonsoft.Json.Linq.JArray)token; for (int index = 0; index < items.Count; index++) {
            if (items[index].Type == Newtonsoft.Json.Linq.JTokenType.Integer) {
                decimal number;
                if (!Decimal.TryParse(items[index].ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out number) || number > 9007199254740991m || number < -9007199254740991m) items[index] = items[index].ToString();
            } else convert(items[index]);
        } }
    };
    convert(copy);
    return System.Text.Encoding.UTF8.GetBytes(new Newtonsoft.Json.Linq.JObject {
        ["schema"] = "bpm-review/1", ["representation"] = representation, ["nativeSourceView"] = sourceView,
        ["integerEncoding"] = "SysRevID-and-unsafe-integers-as-decimal-strings", ["content"] = copy
    }.ToString(Newtonsoft.Json.Formatting.Indented));
};
Func<Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JObject> directiveSummary = row =>
{
    var summary = (Newtonsoft.Json.Linq.JObject)row.DeepClone();
    foreach (string large in new[] { "Body", "Thumbnail", "CGCCode" }) summary.Remove(large);
    return summary;
};
var methodViews = new[] { "metadata.json", "arguments.json", "directives.json", "definition.json" };
// live: true for the current native method; false for a retained capture, which has no separate live JSON read.
Func<Newtonsoft.Json.Linq.JObject, string, string, bool, byte[]> viewBytes = (subset, selectedDirective, representation, live) =>
{
    if (String.IsNullOrEmpty(selectedDirective))
    {
        if (representation == "metadata.json") return reviewJson(subset["BpMethod"].Single(), representation, "BpMethodSvc.GetRowsEx");
        if (representation == "arguments.json") return reviewJson(subset["BpArgument"], representation, "BpMethodSvc.GetRowsEx");
        if (representation == "directives.json") return reviewJson(new Newtonsoft.Json.Linq.JArray(subset["BpDirective"].Select(directiveSummary)), representation, "BpMethodSvc.GetRowsEx");
        if (representation == "definition.json") return reviewJson(subset, representation, "BpMethodSvc.GetRowsEx");
        throw ferryError("REPRESENTATION_UNAVAILABLE", "The representation is unavailable for a BPM method.");
    }
    var selected = subset["BpDirective"].OfType<Newtonsoft.Json.Linq.JObject>().SingleOrDefault(row => String.Equals(row.Value<string>("DirectiveID"), selectedDirective, StringComparison.OrdinalIgnoreCase));
    if (selected == null) throw ferryError("NOT_FOUND", "The directive is not part of this method.");
    if (representation == "metadata.json") return reviewJson(directiveSummary(selected), representation, "BpMethodSvc.GetRowsEx");
    if (representation == "workflow.native.xml")
    {
        string xaml = selected.Value<string>("Body");
        if (String.IsNullOrEmpty(xaml) || !xaml.TrimStart().StartsWith("<", StringComparison.Ordinal)) throw ferryError("REPRESENTATION_UNAVAILABLE", "The stored directive body is not native XAML.");
        // Native XAML is a .NET string with an optional XML encoding declaration; honor it in file bytes.
        var declaration = System.Text.RegularExpressions.Regex.Match(xaml, "^<\\?xml[^>]*encoding=[\"\'](?<encoding>[^\"\']+)[\"\']");
        var encoding = declaration.Success ? System.Text.Encoding.GetEncoding(declaration.Groups["encoding"].Value) : System.Text.Encoding.UTF8;
        return encoding.GetPreamble().Concat(encoding.GetBytes(xaml)).ToArray();
    }
    if (representation == "workflow.json")
    {
        if (!live) throw ferryError("REPRESENTATION_UNAVAILABLE", "A retained capture has no separate native JSON read. Use workflow.native.xml or the live view.");
        return reviewJson(parseObject(liveWorkflow(Guid.Parse(selected.Value<string>("DirectiveID")))), representation, "BpMethodSvc.GetKineticDirective");
    }
    if (representation == "cgc.txt")
    {
        string generated = selected.Value<string>("CGCCode");
        if (String.IsNullOrEmpty(generated)) throw ferryError("REPRESENTATION_UNAVAILABLE", "The directive has no stored CGCCode text.");
        return System.Text.Encoding.UTF8.GetBytes(generated);
    }
    if (representation == "thumbnail.bin")
    {
        string encoded = selected.Value<string>("Thumbnail");
        if (String.IsNullOrEmpty(encoded)) throw ferryError("REPRESENTATION_UNAVAILABLE", "No native thumbnail is present.");
        try { return Convert.FromBase64String(encoded); }
        catch (FormatException) { throw ferryError("REPRESENTATION_UNAVAILABLE", "The stored thumbnail is not Base64 content."); }
    }
    throw ferryError("REPRESENTATION_UNAVAILABLE", "The representation is unavailable for a directive.");
};
if (new[] { "list", "stat", "read.begin", "read.status", "read", "read.close", "read.acquire" }.Contains(op))
{
    var viewLocation = a["location"] as Newtonsoft.Json.Linq.JObject;
    if (viewLocation == null || viewLocation.Properties().Any(p => !new[] { "source", "methodCode", "directiveId", "representation", "captureId" }.Contains(p.Name)))
        throw ferryError("INVALID_REQUEST", "Use the complete structured Bpm location.");
    string viewSource = viewLocation.Value<string>("source"), viewCode = viewLocation.Value<string>("methodCode");
    string viewDirective = viewLocation.Value<string>("directiveId"), viewCapture = viewLocation.Value<string>("captureId");
    string viewRepresentation = viewLocation.Value<string>("representation") ?? "metadata.json";
    bool packageView = viewRepresentation == "package.bpm";
    if (packageView ? (viewSource != null || viewCode != null || viewDirective != null || String.IsNullOrEmpty(viewCapture)) : (String.IsNullOrEmpty(viewSource) || String.IsNullOrEmpty(viewCode)))
        throw ferryError("INVALID_REQUEST", packageView ? "A package view is addressed by its export captureId alone." : "The exact source and methodCode are required.");
    // Absent identity parts are JSON nulls, which compare equal after the journal round trip.
    Func<string, Newtonsoft.Json.Linq.JToken> factOf = text => text == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : new Newtonsoft.Json.Linq.JValue(text);
    var viewFacts = new Newtonsoft.Json.Linq.JObject { ["source"] = factOf(viewSource), ["methodCode"] = factOf(viewCode), ["directiveId"] = factOf(viewDirective), ["representation"] = viewRepresentation, ["captureId"] = factOf(viewCapture) };
    if (op == "read.close")
    {
        string closeSnapshot = required("snapshotId");
        if (!Sandbox.IO.Directory.Exists(ownedPath(closeSnapshot, ""))) { respond(new { closed = true }); return; }
        withOwned(closeSnapshot, false, () => {
            var closing = loadOwned(closeSnapshot, "capture.json");
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(closing["facts"], viewFacts)) throw ferryError("CONFLICT", "Snapshot location changed.");
            if (exists(closeSnapshot, "view.bin")) Sandbox.IO.File.Delete(ownedPath(closeSnapshot, "view.bin"));
            closing["closed"] = true; saveOwned(closeSnapshot, "capture.json", closing); respond(new { closed = true });
        });
        return;
    }
    Newtonsoft.Json.Linq.JObject retained = null;
    if (!String.IsNullOrEmpty(viewCapture))
    {
        withOwned(viewCapture, false, () => retained = loadOwned(viewCapture, "capture.json"));
        if (retained.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "The source capture was closed.");
        string retainedOperation = retained["facts"].Value<string>("operation");
        if (packageView != (retainedOperation == "export.capture")) throw ferryError("REPRESENTATION_UNAVAILABLE", "package.bpm needs an export capture; method views need a method capture.");
        if (!packageView && (retained["facts"].Value<string>("source") != viewSource || retained["facts"].Value<string>("methodCode") != viewCode)) throw ferryError("CONFLICT", "The source capture belongs to another method.");
    }
    // Native read access is rechecked even when retained method content is served.
    var viewSubset = packageView ? null : getMethod(viewSource, viewCode);
    if (retained != null && !packageView) viewSubset = (Newtonsoft.Json.Linq.JObject)retained["definition"].DeepClone();
    string viewRevision = packageView ? retained.Value<string>("sha256") : methodDigest(viewSubset);
    Func<byte[]> selectedBytes = () => {
        if (!packageView) return viewBytes(viewSubset, viewDirective, viewRepresentation, retained == null);
        var packageBytes = Sandbox.IO.File.ReadAllBytes(ownedPath(viewCapture, "payload.bin"));
        if (packageBytes.LongLength != retained.Value<long>("byteLength") || sha(packageBytes) != retained.Value<string>("sha256")) throw ferryError("INTEGRITY", "Captured package bytes changed.");
        return packageBytes;
    };
    Func<string, string, object> fileInfo = (fileDirective, view) => new {
        location = new { source = viewSource, methodCode = viewCode, directiveId = fileDirective, representation = view, captureId = viewCapture },
        kind = "file", fileName = view,
        contentType = view.EndsWith(".json") ? "application/json" : view.EndsWith(".txt") ? "text/plain; charset=utf-8" : view.EndsWith(".xml") ? "application/xml" : (string)null,
        byteLength = (long?)null, revision = viewRevision,
        provider = new { nativeSourceView = packageView ? "BpMethodSvc.Export" : view == "workflow.json" ? "BpMethodSvc.GetKineticDirective" : "BpMethodSvc.GetRowsEx", reviewSchema = view.EndsWith(".json") ? "bpm-review/1" : null } };
    if (op == "list")
    {
        var files = new System.Collections.Generic.List<object>();
        if (packageView) files.Add(fileInfo(null, "package.bpm"));
        else
        {
            if (String.IsNullOrEmpty(viewDirective)) foreach (var view in methodViews) files.Add(fileInfo(null, view));
            foreach (var listed in viewSubset["BpDirective"].OfType<Newtonsoft.Json.Linq.JObject>().Where(row => String.IsNullOrEmpty(viewDirective) || String.Equals(row.Value<string>("DirectiveID"), viewDirective, StringComparison.OrdinalIgnoreCase)))
            {
                string listedId = listed.Value<string>("DirectiveID"), body = listed.Value<string>("Body") ?? "";
                files.Add(fileInfo(listedId, "metadata.json"));
                if (body.TrimStart().StartsWith("<", StringComparison.Ordinal)) files.Add(fileInfo(listedId, "workflow.native.xml"));
                if (retained == null && body.Length > 0) files.Add(fileInfo(listedId, "workflow.json"));
                if (!String.IsNullOrEmpty(listed.Value<string>("CGCCode"))) files.Add(fileInfo(listedId, "cgc.txt"));
                if (!String.IsNullOrEmpty(listed.Value<string>("Thumbnail"))) files.Add(fileInfo(listedId, "thumbnail.bin"));
            }
        }
        respond(new { files, nextCursor = (string)null }); return;
    }
    if (op == "stat") { selectedBytes(); respond(new { exists = true, file = fileInfo(viewDirective, viewRepresentation) }); return; }
    string snapshot = required("snapshotId");
    if (!String.IsNullOrEmpty(viewCapture) && ownedId(snapshot) == ownedId(viewCapture)) throw ferryError("CONFLICT", "Snapshot and source capture need distinct identities.");
    withOwned(snapshot, op == "read.begin", () =>
    {
        if (op == "read.begin" && !exists(snapshot, "capture.json"))
        {
            if (exists(snapshot, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted snapshot cannot be recreated under the same ID.");
            createIntent(snapshot, viewFacts);
            var snapshotBytes = selectedBytes();
            writeBytes(snapshot, "view.bin", snapshotBytes);
            saveOwned(snapshot, "capture.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = viewFacts, ["byteLength"] = snapshotBytes.LongLength,
                ["sha256"] = sha(snapshotBytes), ["revision"] = viewRevision, ["consistency"] = packageView ? "one-native-export" : retained != null ? "retained-method-capture" : viewRepresentation == "workflow.json" ? "separate-native-workflow-read" : "one-native-method-read" });
        }
        var saved = loadOwned(snapshot, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(saved["facts"], viewFacts)) throw ferryError("CONFLICT", "The snapshot belongs to another location.");
        if (op == "read.begin" || op == "read.status")
        {
            if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot identity is closed; it cannot be regenerated.");
            using (var retainedView = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
                if (retainedView.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot length changed.");
            respond(new { snapshotId = snapshot, location = viewLocation, byteLength = saved.Value<long>("byteLength"),
                contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), consistency = saved.Value<string>("consistency") }); return;
        }
        if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot content has been released.");
        if (op == "read.acquire")
        {
            nativeCapabilities = snapshotCopy(() => Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")), saved.Value<long>("byteLength"), saved.Value<string>("sha256")); return;
        }
        long offset = a.Value<long?>("offset") ?? -1; int length = a.Value<int?>("length") ?? -1;
        if (offset < 0 || length < 1) throw ferryError("INVALID_REQUEST", "Read needs a nonnegative offset and positive length.");
        byte[] part;
        using (var stream = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
        {
            if (stream.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot content length changed.");
            int count = (int)Math.Min((long)length, stream.Length - Math.Min(offset, stream.Length)); part = new byte[count]; stream.Position = Math.Min(offset, stream.Length);
            for (int received = 0; received < count;)
            { int n = stream.Read(part, received, count - received); if (n == 0) throw ferryError("INTEGRITY", "Short snapshot read."); received += n; }
        }
        oBase64 = Convert.ToBase64String(part); respond(new { offset, bytesRead = part.Length, byteLength = saved.Value<long>("byteLength"), sha256 = sha(part),
            contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), location = viewLocation });
    });
    return;
}
