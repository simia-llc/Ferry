// Review JSON is derived content. Clone before converting integers; native digests and bytes stay untouched.
// Integers beyond +/-9007199254740991 (2^53-1, the largest exact JavaScript number) become decimal strings.
Func<Newtonsoft.Json.Linq.JToken, string, string, byte[]> reviewJson = (content, representation, sourceView) =>
{
    var copy = content.DeepClone();
    Action<Newtonsoft.Json.Linq.JToken> convert = null;
    convert = token => {
        if (token is Newtonsoft.Json.Linq.JObject obj) foreach (var property in obj.Properties().ToArray()) {
            if (property.Name == "SysRevID" && property.Value.Type != Newtonsoft.Json.Linq.JTokenType.Null) property.Value = property.Value.ToString();
            else if (property.Value.Type == Newtonsoft.Json.Linq.JTokenType.Integer) {
                decimal number;
                if (!Decimal.TryParse(property.Value.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out number) || number > 9007199254740991m || number < -9007199254740991m) property.Value = property.Value.ToString();
            } else convert(property.Value);
        }
        else if (token is Newtonsoft.Json.Linq.JArray array) for (int index = 0; index < array.Count; index++) {
            if (array[index].Type == Newtonsoft.Json.Linq.JTokenType.Integer) {
                decimal number;
                if (!Decimal.TryParse(array[index].ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out number) || number > 9007199254740991m || number < -9007199254740991m) array[index] = array[index].ToString();
            } else convert(array[index]);
        }
    };
    convert(copy);
    return System.Text.Encoding.UTF8.GetBytes(new Newtonsoft.Json.Linq.JObject {
        ["schema"] = "efx-review/2", ["representation"] = representation, ["nativeSourceView"] = sourceView,
        ["integerEncoding"] = "SysRevID-and-unsafe-integers-as-decimal-strings", ["content"] = copy
    }.ToString(Newtonsoft.Json.Formatting.Indented));
};
Func<Newtonsoft.Json.Linq.JObject, string, string, byte[]> viewBytes = (definition, selectedFunction, representation) =>
{
    var function = (definition["EfxFunction"] as Newtonsoft.Json.Linq.JArray)?.OfType<Newtonsoft.Json.Linq.JObject>()
        .SingleOrDefault(row => row.Value<string>("FunctionID") == selectedFunction);
    Newtonsoft.Json.Linq.JToken value = null;
    string text = null;
    if (representation == "definition.json") value = definition;
    else if (representation == "metadata.json")
    {
        value = String.IsNullOrEmpty(selectedFunction) ? definition["EfxLibrary"][0].DeepClone() : function?.DeepClone();
        if (value is Newtonsoft.Json.Linq.JObject) { ((Newtonsoft.Json.Linq.JObject)value).Remove("Body"); ((Newtonsoft.Json.Linq.JObject)value).Remove("Thumbnail"); }
    }
    else if (representation == "signature.json") value = new Newtonsoft.Json.Linq.JArray(definition["EfxFunctionSignature"].Where(row => row.Value<string>("FunctionID") == selectedFunction).Select(row => row.DeepClone()));
    else if (representation == "mappings.json") value = definition["EfxLibraryMapping"];
    else if (representation == "references/assemblies.json") value = definition["EfxRefAssembly"];
    else if (representation == "references/services.json") value = definition["EfxRefService"];
    else if (representation == "references/tables.json") value = definition["EfxRefTable"];
    else if (representation == "references/libraries.json") value = definition["EfxRefLibrary"];
    else if (representation == "source.cs" || representation == "usings.cs")
    {
        if (function == null || function.Value<int>("Kind") != 2) throw ferryError("REPRESENTATION_UNAVAILABLE", "Code views require a native custom-code Function.");
        var body = parseObject(function.Value<string>("Body"));
        text = body.Value<string>(representation == "source.cs" ? "Code" : "Usings");
        if (text == null) throw ferryError("INTEGRITY", "The native code body lacks the selected field.");
    }
    else if (representation == "workflow.json")
    {
        if (function == null || function.Value<int>("Kind") == 2) throw ferryError("REPRESENTATION_UNAVAILABLE", "Workflow JSON requires a widget Function.");
        string graph = null; this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => graph = svc.GetKineticFunction(definition["EfxLibrary"][0].Value<string>("LibraryID"), selectedFunction));
        value = normalizeWorkflow(parseObject(graph));
    }
    else if (representation == "workflow.native.xml")
    {
        if (function == null || function.Value<int>("Kind") == 2) throw ferryError("REPRESENTATION_UNAVAILABLE", "Native workflow views require a widget Function.");
        text = function.Value<string>("Body");
    }
    else if (representation == "thumbnail.bin")
    {
        if (function == null || function["Thumbnail"] == null || function["Thumbnail"].Type == Newtonsoft.Json.Linq.JTokenType.Null)
            throw ferryError("REPRESENTATION_UNAVAILABLE", "No native thumbnail is present.");
        return function["Thumbnail"].Type == Newtonsoft.Json.Linq.JTokenType.Bytes ? (byte[])function["Thumbnail"] : Convert.FromBase64String(function.Value<string>("Thumbnail"));
    }
    else throw ferryError("REPRESENTATION_UNAVAILABLE", "The representation is unavailable for this native definition.");
    if (text == null && value == null) throw ferryError("REPRESENTATION_UNAVAILABLE", "The selected native object does not exist.");
    // Native XAML is a .NET string with an XML encoding declaration. Preserve its text and honor that declaration in file bytes.
    if (representation == "workflow.native.xml" && text != null) { var declaration = System.Text.RegularExpressions.Regex.Match(text, "^<\\?xml[^>]*encoding=[\"\'](?<encoding>[^\"\']+)[\"\']"); var encoding = declaration.Success ? System.Text.Encoding.GetEncoding(declaration.Groups["encoding"].Value) : System.Text.Encoding.UTF8; return encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray(); }
    return text != null ? System.Text.Encoding.UTF8.GetBytes(text) : reviewJson(value, representation,
        representation == "workflow.json" ? "designer.GetKineticFunction" : "designer.GetLibrary");
};
var location = a["location"] as Newtonsoft.Json.Linq.JObject;
if (new[] { "list", "stat", "read.begin", "read.status", "read", "read.close", "read.acquire" }.Contains(op))
{
    if (location == null || location.Properties().Any(p => !new[] { "libraryId", "functionId", "representation", "captureId" }.Contains(p.Name)))
        throw ferryError("INVALID_REQUEST", "Use the complete structured Efx location.");
    libraryId = location.Value<string>("libraryId"); functionId = location.Value<string>("functionId");
    if (String.IsNullOrEmpty(libraryId)) throw ferryError("INVALID_REQUEST", "The exact libraryId is required.");
    if (op == "read.close")
    {
        string closeId = required("snapshotId");
        if (!Sandbox.IO.Directory.Exists(ownedPath(closeId, ""))) { respond(new { closed = true }); return; }
        withOwned(closeId, false, () => {
            var saved = loadOwned(closeId, "capture.json"); var facts = saved["facts"];
            if (facts?.Value<string>("libraryId") != libraryId || facts.Value<string>("functionId") != functionId || facts.Value<string>("representation") != (location.Value<string>("representation") ?? "metadata.json") || facts.Value<string>("captureId") != location.Value<string>("captureId")) throw ferryError("CONFLICT", "Snapshot location changed.");
            if (exists(closeId, "view.bin")) Sandbox.IO.File.Delete(ownedPath(closeId, "view.bin"));
            saved["closed"] = true; saveOwned(closeId, "capture.json", saved); respond(new { closed = true });
        });
        return;
    }
    var definition = getLibrary(libraryId); // Recheck native read access even for retained content.
    string representation = location.Value<string>("representation") ?? "metadata.json";
    string sourceCapture = location.Value<string>("captureId");
    Newtonsoft.Json.Linq.JObject capturedPackage = null;
    if (!String.IsNullOrEmpty(sourceCapture))
    {
        withOwned(sourceCapture, false, () => capturedPackage = loadOwned(sourceCapture, "capture.json"));
        if (capturedPackage.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "The source capture was closed.");
        if (capturedPackage["facts"].Value<string>("libraryId") != libraryId) throw ferryError("CONFLICT", "The source capture belongs to another library.");
        if (capturedPackage["definition"] is Newtonsoft.Json.Linq.JObject) definition = (Newtonsoft.Json.Linq.JObject)capturedPackage["definition"].DeepClone();
    }
    Newtonsoft.Json.Linq.JObject faithfulPackage = null;
    if (capturedPackage != null && capturedPackage["facts"].Value<string>("operation") == "export.capture")
    {
        var packageBytes = Sandbox.IO.File.ReadAllBytes(ownedPath(sourceCapture, "payload.bin"));
        if (packageBytes.LongLength != capturedPackage.Value<long>("byteLength") || sha(packageBytes) != capturedPackage.Value<string>("sha256")) throw ferryError("INTEGRITY", "Captured native package changed.");
        faithfulPackage = inspectNativePackage(packageBytes);
        var nativeLibrary = (Newtonsoft.Json.Linq.JObject)faithfulPackage["Library"].DeepClone();
        nativeLibrary["LibraryID"] = libraryId;
        var functions = nativeLibrary["Functions"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
        var signatures = new Newtonsoft.Json.Linq.JArray();
        foreach (var fn in functions.OfType<Newtonsoft.Json.Linq.JObject>()) { fn["LibraryID"] = libraryId; foreach (var signature in (fn["FunctionSignature"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>()) { var row = (Newtonsoft.Json.Linq.JObject)signature.DeepClone(); row["LibraryID"] = libraryId; row["FunctionID"] = fn["FunctionID"]; signatures.Add(row); } fn.Remove("FunctionSignature"); }
        definition = new Newtonsoft.Json.Linq.JObject { ["EfxLibrary"] = new Newtonsoft.Json.Linq.JArray(nativeLibrary), ["EfxFunction"] = functions, ["EfxFunctionSignature"] = signatures, ["EfxLibraryMapping"] = nativeLibrary["LibraryMappings"]?.DeepClone() ?? new Newtonsoft.Json.Linq.JArray() };
        var references = nativeLibrary["LibraryReferences"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
        foreach (var pair in new[] { new { table="EfxRefAssembly", kind=0 }, new { table="EfxRefTable", kind=1 }, new { table="EfxRefService", kind=2 }, new { table="EfxRefLibrary", kind=3 } }) definition[pair.table] = new Newtonsoft.Json.Linq.JArray(references.Where(reference => reference.Value<int>("ReferenceType") == pair.kind).Select(reference => reference.DeepClone()));
        nativeLibrary.Remove("Functions"); nativeLibrary.Remove("LibraryReferences"); nativeLibrary.Remove("LibraryMappings");
        if (representation == "workflow.json") throw ferryError("REPRESENTATION_UNAVAILABLE", "A faithful native XML package cannot produce workflow JSON without a separate native read. Use workflow.native.xml or an independent live JSON view.");
    }
    Func<byte[]> selectedViewBytes = () => {
        if (faithfulPackage != null && representation == "definition.json") return reviewJson(new Newtonsoft.Json.Linq.JObject { ["nativePackage"] = faithfulPackage }, representation, "ExportLibrary");
        var bytes = viewBytes(definition, functionId, representation);
        if (faithfulPackage != null && representation.EndsWith(".json")) {
            var review = parseObject(System.Text.Encoding.UTF8.GetString(bytes)); review["nativeSourceView"] = "ExportLibrary";
            return System.Text.Encoding.UTF8.GetBytes(review.ToString(Newtonsoft.Json.Formatting.Indented));
        }
        return bytes;
    };
    bool packageView = representation == "package.efxj" || representation == "package.efxb";
    if (packageView && (capturedPackage == null || capturedPackage["facts"].Value<string>("operation") != "export.capture" ||
        capturedPackage["facts"]["options"].Value<int>("Format") != (representation == "package.efxj" ? 1 : 0)))
        throw ferryError("REPRESENTATION_UNAVAILABLE", "The requested native package format needs its exact export capture.");
    Func<string, string, object> fileInfo = (fn, view) => new {
        location = new { libraryId, functionId = fn, representation = view, captureId = location.Value<string>("captureId") },
        kind = "file", fileName = view.Contains("/") ? view.Substring(view.LastIndexOf('/') + 1) : view,
        contentType = view.EndsWith(".json") ? "application/json" : view.EndsWith(".cs") ? "text/plain; charset=utf-8" : view.EndsWith(".xml") ? "application/xml" : (string)null,
        byteLength = (long?)null, revision = digest(definition), provider = new { nativeSourceView = faithfulPackage != null ? "ExportLibrary" : view == "workflow.json" ? "designer.GetKineticFunction" : "designer.GetLibrary", reviewSchema = view.EndsWith(".json") ? "efx-review/2" : null } };
    if (op == "list")
    {
        var files = new System.Collections.Generic.List<object>();
        if (String.IsNullOrEmpty(functionId))
        {
            foreach (var view in new[] { "metadata.json", "definition.json", "mappings.json", "references/assemblies.json", "references/services.json", "references/tables.json", "references/libraries.json" }) files.Add(fileInfo(null, view));
        }
        foreach (var fn in ((Newtonsoft.Json.Linq.JArray)definition["EfxFunction"]).OfType<Newtonsoft.Json.Linq.JObject>().Where(row => String.IsNullOrEmpty(functionId) || row.Value<string>("FunctionID") == functionId))
        {
            string id = fn.Value<string>("FunctionID"); files.Add(fileInfo(id, "metadata.json")); files.Add(fileInfo(id, "signature.json"));
            foreach (var view in fn.Value<int>("Kind") == 2 ? new[] { "source.cs", "usings.cs" } : faithfulPackage == null ? new[] { "workflow.native.xml", "workflow.json" } : new[] { "workflow.native.xml" }) files.Add(fileInfo(id, view));
            if (fn["Thumbnail"] != null && fn["Thumbnail"].Type != Newtonsoft.Json.Linq.JTokenType.Null) files.Add(fileInfo(id, "thumbnail.bin"));
        }
        respond(new { files, nextCursor = (string)null }); return;
    }
    if (op == "stat") { if (!packageView) selectedViewBytes(); respond(new { exists = true, file = fileInfo(functionId, representation) }); return; }
    string snapshot = required("snapshotId");
    if (!String.IsNullOrEmpty(sourceCapture) && ownedId(snapshot) == ownedId(sourceCapture)) throw ferryError("CONFLICT", "Snapshot and source capture need distinct identities.");
    withOwned(snapshot, op == "read.begin", () =>
    {
        var facts = new Newtonsoft.Json.Linq.JObject { ["libraryId"] = libraryId, ["functionId"] = functionId == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : new Newtonsoft.Json.Linq.JValue(functionId), ["representation"] = representation, ["captureId"] = sourceCapture == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : new Newtonsoft.Json.Linq.JValue(sourceCapture) };
        if (op == "read.begin")
        {
            if (!exists(snapshot, "capture.json"))
            {
                if (exists(snapshot, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted snapshot cannot be recreated under the same ID.");
                createIntent(snapshot, facts);
                byte[] bytes;
                if (packageView)
                {
                    bytes = Sandbox.IO.File.ReadAllBytes(ownedPath(sourceCapture, "payload.bin"));
                    if (bytes.LongLength != capturedPackage.Value<long>("byteLength") || sha(bytes) != capturedPackage.Value<string>("sha256")) throw ferryError("INTEGRITY", "Captured package bytes changed.");
                }
                else bytes = selectedViewBytes();
                writeBytes(snapshot, "view.bin", bytes);
                saveOwned(snapshot, "capture.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["byteLength"] = bytes.LongLength,
                    ["sha256"] = sha(bytes), ["revision"] = digest(definition), ["consistency"] = faithfulPackage != null ? "derived-from-one-faithful-native-package" : representation == "workflow.json" ? "separate-native-workflow-read" : "one-native-definition" });
            }
        }
        var saved = loadOwned(snapshot, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(saved["facts"], facts)) throw ferryError("CONFLICT", "The snapshot belongs to another location.");
        if (op == "read.begin" || op == "read.status")
        {
            if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot identity is closed; it cannot be regenerated.");
            using (var ioRetained = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
                if (ioRetained.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot length changed.");
            respond(new { snapshotId = snapshot, location, byteLength = saved.Value<long>("byteLength"),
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
            contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), location });
    });
    return;
}
