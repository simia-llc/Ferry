if (op.StartsWith("input.", StringComparison.Ordinal))
{
    string inputId = required("inputId");
    withOwned(inputId, op == "input.begin", () =>
    {
        if (op == "input.begin")
        {
            long size = Int64.Parse(required("byteLength"), System.Globalization.CultureInfo.InvariantCulture);
            string checksum = required("sha256");
            if (size < 0 || !System.Text.RegularExpressions.Regex.IsMatch(checksum, "^[a-f0-9]{64}$")) throw ferryError("INVALID_REQUEST", "Input needs its exact length and SHA-256.");
            var inputFacts = new Newtonsoft.Json.Linq.JObject { ["kind"] = "input", ["byteLength"] = size, ["sha256"] = checksum };
            if (!exists(inputId, "intent.json"))
            {
                createIntent(inputId, inputFacts); writeBytes(inputId, "input.bin", new byte[0]);
                saveOwned(inputId, "input.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = inputFacts, ["acceptedBytes"] = 0L, ["sealed"] = false });
            }
            else if (!Newtonsoft.Json.Linq.JToken.DeepEquals(loadOwned(inputId, "intent.json")["facts"], inputFacts)) throw ferryError("CONFLICT", "Input ID has different immutable facts.");
            respond(loadOwned(inputId, "input.json")); return;
        }
        var state = loadOwned(inputId, "input.json");
        if (op == "input.write")
        {
            if (state.Value<bool>("sealed")) throw ferryError("CONFLICT", "A sealed input is immutable.");
            byte[] chunk = Convert.FromBase64String(iBase64 ?? "");
            long offset = Int64.Parse(required("offset"), System.Globalization.CultureInfo.InvariantCulture);
            if (offset < 0 || chunk.Length == 0 || offset > state.Value<long>("acceptedBytes") || chunk.LongLength > state["facts"].Value<long>("byteLength") - offset || sha(chunk) != required("chunkSha256")) throw ferryError("INTEGRITY", "Input range or chunk digest is invalid.");
            using (var stream = Sandbox.IO.File.Open(ownedPath(inputId, "input.bin"), System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
            {
                if (stream.Length != state.Value<long>("acceptedBytes")) throw ferryError("INPUT_INCOMPLETE", "Input checkpoint and bytes disagree; reconcile this input instead of appending.");
                stream.Position = offset;
                if (offset < stream.Length)
                {
                    if (chunk.LongLength > stream.Length - offset) throw ferryError("CONFLICT", "A repeated input chunk may not overlap new content.");
                    foreach (byte value in chunk) if (stream.ReadByte() != value) throw ferryError("CONFLICT", "Repeated input bytes differ.");
                }
                else { stream.Write(chunk, 0, chunk.Length); stream.Flush(); state["acceptedBytes"] = stream.Length; saveOwned(inputId, "input.json", state); }
            }
        }
        else if (op == "input.seal")
        {
            using (var stream = Sandbox.IO.File.OpenRead(ownedPath(inputId, "input.bin")))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                string actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                if (stream.Length != state["facts"].Value<long>("byteLength") || actual != state["facts"].Value<string>("sha256")) throw ferryError("INTEGRITY", "Staged input verification failed.");
            }
            state["sealed"] = true; saveOwned(inputId, "input.json", state);
        }
        else if (op == "input.close")
        {
            // Input closure retains the identity tombstone. It never imports or deletes directives.
            if (exists(inputId, "input.bin")) Sandbox.IO.File.Delete(ownedPath(inputId, "input.bin"));
            state["closed"] = true; saveOwned(inputId, "input.json", state);
        }
        else if (op != "input.status") throw ferryError("INVALID_REQUEST", "Unknown input operation.");
        respond(state);
    });
    return;
}
Func<string, byte[]> verifiedInput = id =>
{
    var inputState = loadOwned(id, "input.json");
    if (inputState.Value<bool?>("sealed") != true || inputState.Value<bool?>("closed") == true) throw ferryError("INPUT_INCOMPLETE", "Import requires a retained verified sealed input.");
    byte[] content;
    using (var stream = Sandbox.IO.File.OpenRead(ownedPath(id, "input.bin")))
    {
        // Native Import requires byte[]; Int32 is the native representation constraint.
        if (stream.Length > Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "The native import byte[] cannot represent this stream length.");
        content = new byte[(int)stream.Length];
        for (int received = 0; received < content.Length;)
        { int n = stream.Read(content, received, content.Length - received); if (n == 0) throw ferryError("INTEGRITY", "Short staged input read."); received += n; }
    }
    if (content.LongLength != inputState["facts"].Value<long>("byteLength") || sha(content) != inputState["facts"].Value<string>("sha256")) throw ferryError("INTEGRITY", "The sealed input changed.");
    return content;
};
// Inspection only: XML parsing of a native export confers no trust and invokes no native service.
// Native exports are ZIP archives holding BpMethod dataset XML. Any other input stays opaque.
Func<byte[], Newtonsoft.Json.Linq.JObject> inspectPackage = packageBytes =>
{
    var documents = new System.Collections.Generic.List<System.Tuple<string, System.Xml.Linq.XDocument>>();
    var entryNames = new Newtonsoft.Json.Linq.JArray();
    string format = "opaque";
    Func<byte[], System.Xml.Linq.XDocument> parseXml = xmlBytes =>
    {
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
        using (var memory = new System.IO.MemoryStream(xmlBytes)) using (var reader = System.Xml.XmlReader.Create(memory, settings)) return System.Xml.Linq.XDocument.Load(reader);
    };
    try
    {
        using (var memory = new System.IO.MemoryStream(packageBytes))
        using (var archive = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Read))
        {
            format = "zip";
            foreach (var entry in archive.Entries)
            {
                entryNames.Add(entry.FullName);
                if (entry.Length == 0) continue;
                using (var entryStream = entry.Open()) using (var copy = new System.IO.MemoryStream())
                {
                    entryStream.CopyTo(copy);
                    try { documents.Add(System.Tuple.Create(entry.FullName, parseXml(copy.ToArray()))); format = "zip-xml"; } catch (System.Xml.XmlException) { /* Not XML: the entry stays opaque. */ }
                }
            }
        }
    }
    catch (System.IO.InvalidDataException)
    {
        try { documents.Add(System.Tuple.Create("", parseXml(packageBytes))); format = "xml"; } catch (System.Xml.XmlException) { /* Not XML: the input stays opaque. */ }
    }
    Func<System.Xml.Linq.XElement, string, string> child = (element, name) => element.Elements().Where(e => e.Name.LocalName == name).Select(e => e.Value).FirstOrDefault();
    var directives = new Newtonsoft.Json.Linq.JArray(); var methods = new Newtonsoft.Json.Linq.JArray();
    foreach (var document in documents)
    {
        foreach (var element in document.Item2.Descendants().Where(e => e.Name.LocalName == "BpDirective" && child(e, "DirectiveID") != null))
            directives.Add(new Newtonsoft.Json.Linq.JObject { ["entry"] = document.Item1, ["directiveId"] = child(element, "DirectiveID"), ["source"] = child(element, "Source"),
                ["methodCode"] = child(element, "BpMethodCode"), ["name"] = child(element, "Name"), ["directiveGroup"] = child(element, "DirectiveGroup"), ["isEnabled"] = child(element, "IsEnabled"), ["hasWorkflowBody"] = !String.IsNullOrWhiteSpace(child(element, "Body")) });
        foreach (var element in document.Item2.Descendants().Where(e => e.Name.LocalName == "BpMethod" && child(e, "BpMethodCode") != null))
            methods.Add(new Newtonsoft.Json.Linq.JObject { ["entry"] = document.Item1, ["source"] = child(element, "Source"), ["methodCode"] = child(element, "BpMethodCode") });
    }
    return new Newtonsoft.Json.Linq.JObject { ["format"] = format, ["entries"] = entryNames, ["directives"] = directives, ["methods"] = methods,
        ["recognition"] = directives.Count > 0 ? "BpDirective/BpMethod dataset elements recognized by local XML name" : "no recognized directive rows; treat as opaque" };
};
// Existing directive identities among the package's methods, read by native method collections.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray> existingDirectives = package =>
{
    var found = new Newtonsoft.Json.Linq.JArray();
    foreach (var bySource in package["methods"].Concat(package["directives"]).Where(row => row.Value<string>("source") != null && row.Value<string>("methodCode") != null)
        .GroupBy(row => row.Value<string>("source"), StringComparer.Ordinal))
    {
        var codes = bySource.Select(row => row.Value<string>("methodCode")).Distinct(StringComparer.Ordinal).ToArray();
        Ice.Tablesets.BpDirectiveRow[] rows = null;
        this.CallService<Ice.Contracts.BpMethodSvcContract>(svc => rows = svc.GetDirectivesForMethodsCollection(bySource.Key, codes));
        foreach (var row in rows ?? new Ice.Tablesets.BpDirectiveRow[0])
            // Rows from this method can carry an empty Source; the queried source is authoritative.
            found.Add(new Newtonsoft.Json.Linq.JObject { ["directiveId"] = row.DirectiveID.ToString("D"), ["source"] = bySource.Key, ["methodCode"] = row.BpMethodCode, ["name"] = row.Name, ["directiveGroup"] = row.DirectiveGroup, ["isEnabled"] = row.IsEnabled });
    }
    return found;
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray, Newtonsoft.Json.Linq.JArray> duplicateDirectives = (package, existing) =>
    new Newtonsoft.Json.Linq.JArray(package["directives"].Where(incoming => existing.Any(present => String.Equals(present.Value<string>("directiveId"), incoming.Value<string>("directiveId"), StringComparison.OrdinalIgnoreCase)))
        .Select(incoming => new Newtonsoft.Json.Linq.JObject { ["directiveId"] = incoming["directiveId"], ["source"] = incoming["source"], ["methodCode"] = incoming["methodCode"], ["name"] = incoming["name"] }));
if (op == "import.inspect" || op == "import.preview" || op == "import.apply")
{
    string input = required("inputId"); byte[] packageBytes = null;
    withOwned(input, false, () =>
    {
        if (loadOwned(input, "input.json")["facts"].Value<string>("sha256") != required("inputSha256")) throw ferryError("CONFLICT", "Input digest changed.");
        packageBytes = verifiedInput(input);
    });
    var package = inspectPackage(packageBytes);
    if (op == "import.inspect")
    {
        package["inputId"] = input; package["sha256"] = required("inputSha256"); package["byteLength"] = packageBytes.LongLength;
        package["nativeValidationInvoked"] = false;
        if (a.Value<bool?>("nativeValidate") == true)
        {
            bool shallow = false;
            this.CallService<Ice.Contracts.BpMethodSvcContract>(svc => shallow = svc.ShallowValidate(packageBytes));
            package["nativeValidationInvoked"] = true; package["shallowValid"] = shallow;
            package["nativeValidationEffect"] = "assumed read-only; ShallowValidate side effects are unqualified";
        }
        respond(package); return;
    }
    string destinationGroup = a.Value<string>("destinationGroup");
    if (destinationGroup == null) throw ferryError("INVALID_REQUEST", "An explicit destinationGroup is required; use an empty string for no group.");
    bool deleteExistingGroup = a.Value<bool?>("deleteExistingGroup") ?? throw ferryError("INVALID_REQUEST", "deleteExistingGroup must be explicit.");
    bool protectedImport = a.Value<bool?>("protected") ?? false;
    if (bpmTarget121 && protectedImport) throw ferryError("UNQUALIFIED_OPERATION", "Protected BPM import has no qualified 12.1 cleanup route.");
    // ICE 5.1 Import fails on this shape. It is a native limit, not an arbitrary package restriction. Never rewrite sealed bytes.
    if (bpmTarget121 && op == "import.apply" && package["directives"].Any(row => row.Value<bool?>("hasWorkflowBody") != true))
        throw ferryError("NATIVE_PACKAGE_INCOMPATIBLE", "ICE 5.1 cannot import a directive without a workflow body. Save an explicit workflow (an empty workflow is valid), export again, and stage the new package.");
    string planId = required("planId"), planFile = "plan-" + ownedId(planId).ToString("N") + ".json";
    if (op == "import.preview")
    {
        var existing = existingDirectives(package);
        var plan = new Newtonsoft.Json.Linq.JObject { ["inputId"] = input, ["sha256"] = required("inputSha256"), ["destinationGroup"] = destinationGroup,
            ["deleteExistingGroup"] = deleteExistingGroup, ["protected"] = protectedImport, ["nativeMethod"] = protectedImport ? "ImportProtected" : "Import",
            ["package"] = package, ["existingDirectives"] = existing, ["duplicateDirectives"] = duplicateDirectives(package, existing),
            ["duplicateRisk"] = "Importing a directive whose ID already exists adds a second copy with a new ID, whether the directive is enabled or disabled. Delete or move the existing directive first, or allow duplicates explicitly.",
            ["conditionalReplacement"] = false };
        plan["planDigest"] = digest(plan);
        withOwned(input, false, () =>
        {
            if (exists(input, planFile) && loadOwned(input, planFile).Value<string>("planDigest") != plan.Value<string>("planDigest")) throw ferryError("CONFLICT", "Preview plan identity has changed facts.");
            if (!exists(input, planFile)) saveOwned(input, planFile, plan);
        });
        plan["planId"] = planId; respond(plan); return;
    }
    Newtonsoft.Json.Linq.JObject approved = null;
    withOwned(input, false, () => approved = loadOwned(input, planFile));
    if (required("planDigest") != approved.Value<string>("planDigest") || approved.Value<string>("sha256") != required("inputSha256") ||
        approved.Value<string>("destinationGroup") != destinationGroup || approved.Value<bool>("deleteExistingGroup") != deleteExistingGroup || approved.Value<bool>("protected") != protectedImport)
        throw ferryError("CONFLICT", "Import apply does not match its immutable preview.");
    bool allowDuplicates = a.Value<bool?>("allowDuplicateDirectiveIds") ?? false;
    var duplicatesNow = duplicateDirectives(package, existingDirectives(package));
    if (duplicatesNow.Count > 0 && !allowDuplicates)
    {
        var refusal = ferryError("DUPLICATE_DIRECTIVES", "The package contains directive IDs that already exist; native import would add copies with new IDs.");
        var refusalData = new System.Data.DataSet("BpmErrors"); var refusalTable = refusalData.Tables.Add("Duplicates");
        foreach (string column in new[] { "DirectiveId", "Source", "MethodCode", "Name" }) refusalTable.Columns.Add(column);
        foreach (var duplicate in duplicatesNow) refusalTable.Rows.Add(duplicate.Value<string>("directiveId"), duplicate.Value<string>("source"), duplicate.Value<string>("methodCode"), duplicate.Value<string>("name"));
        refusal.Data["Ferry.v1.ErrorData"] = refusalData; throw refusal;
    }
    var importScope = new Newtonsoft.Json.Linq.JObject { ["inputId"] = input, ["destinationGroup"] = destinationGroup };
    var importedDirectives = new Newtonsoft.Json.Linq.JArray(package["directives"].Where(row => row.Value<string>("directiveId") != null && row.Value<string>("source") != null && row.Value<string>("methodCode") != null)
        .Select(row => new Newtonsoft.Json.Linq.JObject { ["directiveId"] = row["directiveId"], ["source"] = row["source"], ["methodCode"] = row["methodCode"], ["name"] = row["name"] }));
    mutate(required("operationId"), importScope, () =>
    {
        Ice.BO.BpMethod.DirectiveExportImportResult imported = null;
        this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
        {
            bridgeNativeEffectInvoked = true;
            imported = protectedImport ? svc.ImportProtected(packageBytes, destinationGroup, deleteExistingGroup) : svc.Import(packageBytes, destinationGroup, deleteExistingGroup);
        });
        // Import reports per-method failures in its log and still returns normally (a PK_BpArgument
        // collision skipped a method). A package can be partly applied, so the outcome is uncertain, never "applied".
        if (imported != null && imported.HasErrors)
        {
            var importFailure = ferryError("OPERATION_UNCERTAIN", "Epicor reported import errors; some methods may have been skipped. Reconcile with the same operation ID.");
            importFailure.Data["Ferry.v1.EpicorMessage"] = imported.Log ?? "";
            throw importFailure;
        }
        return new Newtonsoft.Json.Linq.JObject { ["nativeLog"] = imported?.Log, ["nativeHasErrors"] = imported?.HasErrors, ["nativeMethod"] = protectedImport ? "ImportProtected" : "Import" };
    }, new Newtonsoft.Json.Linq.JObject { ["importedDirectives"] = importedDirectives, ["allowDuplicateDirectiveIds"] = allowDuplicates },
       () => new Newtonsoft.Json.Linq.JObject { ["observedDirectives"] = observeImportedDirectives(importedDirectives) },
       observed => importDifferences(importedDirectives, (Newtonsoft.Json.Linq.JArray)observed["observedDirectives"], allowDuplicates));
    return;
}
