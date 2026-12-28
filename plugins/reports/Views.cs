// Reports file views. Composed into plugins/Reports.cs by typed_contract.py.
// Live locations: {kind:'rdl', path} layout.rdl, {kind:'rdd', rptDefId} rdd.xml, {kind:'style', reportId, styleNum}
// style.json, {kind:'history', printProgram, version} bundle.zip, {kind:'ei', eftHeadUid} ei.xml. A capture location is {captureId}.
if (new[] { "list", "stat", "read.begin", "read.status", "read", "read.close", "read.acquire" }.Contains(op))
{
    var viewLocation = a["location"] as Newtonsoft.Json.Linq.JObject;
    var allowedFields = new[] { "kind", "path", "rptDefId", "reportId", "styleNum", "printProgram", "version", "eftHeadUid", "captureId", "representation" };
    if (viewLocation == null || viewLocation.Properties().Any(p => !allowedFields.Contains(p.Name)))
        throw ferryError("INVALID_REQUEST", "Use the complete structured Reports location.");
    string viewCapture = viewLocation.Value<string>("captureId"), viewKind = viewLocation.Value<string>("kind"), viewRepresentation = viewLocation.Value<string>("representation");
    if (String.IsNullOrEmpty(viewCapture) == String.IsNullOrEmpty(viewKind)) throw ferryError("INVALID_REQUEST", "A Reports location names exactly one of kind or captureId.");
    var defaultRepresentation = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal) { { "rdl", "layout.rdl" }, { "rdd", "rdd.xml" }, { "style", "style.json" }, { "history", "bundle.zip" }, { "ei", "ei.xml" } };
    if (viewKind != null && !defaultRepresentation.ContainsKey(viewKind)) throw ferryError("INVALID_REQUEST", "Reports location kind is rdl, rdd, style, history or ei.");
    var viewFacts = (Newtonsoft.Json.Linq.JObject)viewLocation.DeepClone();
    if (op == "read.close")
    {
        string closeSnapshot = required("snapshotId");
        if (!Sandbox.IO.Directory.Exists(ownedPath(closeSnapshot, ""))) { respond(new { closed = true }); return; }
        withOwned(closeSnapshot, false, () => {
            var closing = loadOwned(closeSnapshot, "capture.json");
            var expected = (Newtonsoft.Json.Linq.JObject)viewFacts.DeepClone();
            if (expected["representation"] == null) expected["representation"] = closing["facts"]["representation"];
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(closing["facts"], expected)) throw ferryError("CONFLICT", "Snapshot location changed.");
            if (exists(closeSnapshot, "view.bin")) Sandbox.IO.File.Delete(ownedPath(closeSnapshot, "view.bin"));
            closing["closed"] = true; saveOwned(closeSnapshot, "capture.json", closing); respond(new { closed = true });
        });
        return;
    }
    Newtonsoft.Json.Linq.JObject retained = null;
    if (viewCapture != null)
    {
        withOwned(viewCapture, false, () => retained = loadOwned(viewCapture, "capture.json"));
        if (retained.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "The source capture was closed.");
        if (viewRepresentation != null && viewRepresentation != retained.Value<string>("representation")) throw ferryError("REPRESENTATION_UNAVAILABLE", "This capture holds " + retained.Value<string>("representation") + ".");
        viewRepresentation = retained.Value<string>("representation");
    }
    else
    {
        if (viewRepresentation != null && viewRepresentation != defaultRepresentation[viewKind]) throw ferryError("REPRESENTATION_UNAVAILABLE", "A live " + viewKind + " location offers " + defaultRepresentation[viewKind] + ".");
        viewRepresentation = defaultRepresentation[viewKind];
    }
    // Live views read native content now; every live read rechecks native access.
    Func<string, string> locationText = name => { var value = viewLocation.Value<string>(name); if (String.IsNullOrEmpty(value)) throw ferryError("INVALID_REQUEST", "This location needs " + name + "."); return value; };
    Func<string, int> locationInt = name => { int? value = integralValue(viewLocation[name]); if (value == null) throw ferryError("INVALID_REQUEST", "This location needs integer " + name + "."); return value.Value; };
    Func<byte[]> liveBytes = () =>
    {
        switch (viewKind)
        {
            case "rdl": return exportRdl(locationText("path"));
            case "rdd": return System.Text.Encoding.UTF8.GetBytes(exportRdd(locationText("rptDefId")));
            case "style": return System.Text.Encoding.UTF8.GetBytes(exportStyle(locationText("reportId"), locationInt("styleNum")).ToString(Newtonsoft.Json.Formatting.Indented));
            default: return historyVersion(locationText("printProgram"), locationInt("version")).Item2;
        }
    };
    // Every live view writes through this; an electronic interface streams instead of building bytes.
    Action<System.IO.Stream> liveWrite = target =>
    {
        if (viewKind == "ei") { writeDataSetXml(exportEi(locationInt("eftHeadUid")), target); return; }
        var bytes = liveBytes(); target.Write(bytes, 0, bytes.Length);
    };
    // The file name depends on the location, not the representation.
    Func<string> viewFileName = () =>
    {
        if (viewCapture != null) return "reports-package-" + ownedId(viewCapture).ToString("N") + ".zip";
        switch (viewKind)
        {
            case "rdl": return nameOf(locationText("path")) + ".rdl";
            case "rdd": return locationText("rptDefId") + ".xml";
            case "style": return locationText("reportId") + "_" + locationInt("styleNum").ToString(System.Globalization.CultureInfo.InvariantCulture) + ".json";
            case "ei": return "ei_" + locationInt("eftHeadUid").ToString(System.Globalization.CultureInfo.InvariantCulture) + ".xml";
            default: return nameOf(locationText("printProgram")) + "_v" + locationInt("version").ToString(System.Globalization.CultureInfo.InvariantCulture) + ".zip";
        }
    };
    Func<string, string> contentTypeOf = view => view.EndsWith(".zip", StringComparison.Ordinal) ? "application/zip" : view.EndsWith(".json", StringComparison.Ordinal) ? "application/json" : "application/xml";
    Func<string, string> sourceOf = view => view == "layout.rdl" ? "ReportSvc.ExportSsrsRdl" : view == "rdd.xml" ? "RptDataDefSvc.ExportReport" : view == "style.json" ? "ReportSvc.ExportReportStyle" : view == "bundle.zip" ? "CustomReportStoreHistorySvc.GetByID" : view == "ei.xml" ? "RptDataDefSvc.ExportElectronicInterface" : "export.capture";
    Func<string, string, object> fileInfo = (view, revision) => new {
        location = viewLocation, kind = "file", fileName = viewFileName(), contentType = contentTypeOf(view),
        byteLength = retained != null ? retained.Value<long?>("byteLength") : (long?)null, revision,
        provider = new { nativeSourceView = sourceOf(view) } };
    if (op == "list" || op == "stat")
    {
        string listedRevision = retained != null ? retained.Value<string>("sha256") : shaOfWriter(liveWrite);
        if (op == "list") respond(new { files = new[] { fileInfo(viewRepresentation, listedRevision) }, nextCursor = (string)null });
        else respond(new { exists = true, file = fileInfo(viewRepresentation, listedRevision) });
        return;
    }
    string snapshot = required("snapshotId");
    if (viewCapture != null && ownedId(snapshot) == ownedId(viewCapture)) throw ferryError("CONFLICT", "Snapshot and source capture need distinct identities.");
    viewFacts["representation"] = viewRepresentation;
    withOwned(snapshot, op == "read.begin", () =>
    {
        if (op == "read.begin" && !exists(snapshot, "capture.json"))
        {
            if (exists(snapshot, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted snapshot cannot be recreated under the same ID.");
            createIntent(snapshot, viewFacts);
            // Streamed copy or native write into the snapshot file; nothing holds the whole content in memory.
            using (var target = createFile(snapshot, "view.bin"))
            {
                if (retained != null) using (var source = Sandbox.IO.File.OpenRead(ownedPath(viewCapture, "payload.bin"))) source.CopyTo(target);
                else liveWrite(target);
                target.Flush();
            }
            long snapshotLength; string snapshotSha;
            using (var written = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin"))) { snapshotLength = written.Length; snapshotSha = shaStream(written); }
            if (retained != null && (snapshotLength != retained.Value<long>("byteLength") || snapshotSha != retained.Value<string>("sha256"))) throw ferryError("INTEGRITY", "Captured bytes changed.");
            saveOwned(snapshot, "capture.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = viewFacts, ["byteLength"] = snapshotLength,
                ["sha256"] = snapshotSha, ["revision"] = retained != null ? retained.Value<string>("sha256") : snapshotSha,
                ["consistency"] = retained != null ? "retained-capture" : "one-native-read" });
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
