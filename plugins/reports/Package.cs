// Reports export package and capture lifecycle. Composed into plugins/Reports.cs by typed_contract.py.
Func<Newtonsoft.Json.Linq.JObject, object> captureReceipt = captured => new
{
    captureId = ownedId(captured.Value<string>("id")).ToString("D"), facts = captured["facts"], representation = captured.Value<string>("representation"),
    byteLength = captured.Value<long?>("byteLength"), sha256 = captured.Value<string>("sha256"), consistency = captured.Value<string>("consistency"),
    exportedAt = captured.Value<string>("exportedAt"), items = captured["items"] ?? new Newtonsoft.Json.Linq.JArray(), closed = captured.Value<bool?>("closed") == true
};
// A repeated call with the same captureId and facts returns the retained receipt; it never re-runs the work.
Func<string, Newtonsoft.Json.Linq.JObject, bool> retainedCapture = (captureId, facts) =>
{
    if (exists(captureId, "capture.json"))
    {
        var prior = loadOwned(captureId, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(prior["facts"], facts)) throw ferryError("CONFLICT", "Capture identity has different facts.");
        if (prior.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "This capture identity is closed.");
        prior["id"] = captureId; respond(captureReceipt(prior)); return true;
    }
    if (exists(captureId, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted capture cannot regenerate under its original ID. Close it and use a new captureId.");
    return false;
};
// ZIP entry names keep the report path; characters a file system cannot hold become '_'. The manifest keeps exact identities.
Func<string, string> entrySegment = text => System.Text.RegularExpressions.Regex.Replace(text ?? "", "[\\\\:*?\"<>|\\x00-\\x1f]", "_");
Func<string, string> layoutEntry = path => String.Join("/", path.TrimStart('/').Split('/').Select(entrySegment)) + ".rdl";
Func<string, System.Collections.Generic.List<string>> stringSelection = name =>
{
    var values = new System.Collections.Generic.List<string>(); var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    foreach (var item in (a[name] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()))
    {
        var cell = item is Newtonsoft.Json.Linq.JObject ? ((Newtonsoft.Json.Linq.JObject)item)["value"] : item;
        string value = cell == null ? null : cell.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)cell : integralValue(cell) != null ? integralValue(cell).Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        if (String.IsNullOrEmpty(value) || !seen.Add(value)) throw ferryError("INVALID_REQUEST", "Select exact, unique, nonempty " + name + ".");
        values.Add(value);
    }
    return values;
};
if (op == "export.capture")
{
    string captureId = required("captureId");
    var styleKeys = new System.Collections.Generic.List<Tuple<string, int>>(); var styleSeen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    foreach (var item in (a["styles"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()))
    {
        var record = item as Newtonsoft.Json.Linq.JObject; string reportId = record?.Value<string>("reportId"); int? styleValue = integralValue(record?["styleNum"]);
        if (String.IsNullOrEmpty(reportId) || styleValue == null || !styleSeen.Add(reportId + "\u0000" + styleValue.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            throw ferryError("INVALID_REQUEST", "Styles are unique {reportId, styleNum} records.");
        styleKeys.Add(Tuple.Create(reportId, styleValue.Value));
    }
    var rddIds = stringSelection("rdds"); var layoutPaths = stringSelection("paths"); var outputIds = stringSelection("structuredOutputs"); var eiIds = stringSelection("eis");
    int parsedUid; if (eiIds.Any(e => !Int32.TryParse(e, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out parsedUid))) throw ferryError("INVALID_REQUEST", "eis are EFTHeadUID integers.");
    bool includeLayouts = optionalBool("includeLayouts") ?? true, includeRdd = optionalBool("includeRdd") ?? true, includeImages = optionalBool("includeImages") ?? false;
    if (styleKeys.Count + rddIds.Count + layoutPaths.Count + outputIds.Count + eiIds.Count == 0) throw ferryError("INVALID_REQUEST", "Select at least one style, rdd, path, structured output or electronic interface.");
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op,
        ["styles"] = new Newtonsoft.Json.Linq.JArray(styleKeys.Select(k => new Newtonsoft.Json.Linq.JObject { ["reportId"] = k.Item1, ["styleNum"] = k.Item2 })),
        ["rdds"] = new Newtonsoft.Json.Linq.JArray(rddIds), ["paths"] = new Newtonsoft.Json.Linq.JArray(layoutPaths),
        ["structuredOutputs"] = new Newtonsoft.Json.Linq.JArray(outputIds), ["eis"] = new Newtonsoft.Json.Linq.JArray(eiIds),
        ["includeLayouts"] = includeLayouts, ["includeRdd"] = includeRdd, ["includeImages"] = includeImages };
    withOwned(captureId, true, () =>
    {
        if (retainedCapture(captureId, facts)) return;
        createIntent(captureId, facts);
        var entries = new System.Collections.Generic.SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var items = new Newtonsoft.Json.Linq.JArray();
        Action<string, string, Func<Tuple<string, byte[]>>, Newtonsoft.Json.Linq.JObject> add = (kind, identity, produce, extra) =>
        {
            var item = new Newtonsoft.Json.Linq.JObject { ["kind"] = kind, ["identity"] = identity };
            if (extra != null) foreach (var p in extra.Properties()) item[p.Name] = p.Value;
            try
            {
                var produced = produce();
                if (entries.ContainsKey(produced.Item1)) { item["status"] = "duplicate"; item["entry"] = produced.Item1; }
                else { entries[produced.Item1] = produced.Item2; item["status"] = "exported"; item["entry"] = produced.Item1; item["byteLength"] = produced.Item2.LongLength; item["sha256"] = sha(produced.Item2); }
            }
            catch (Exception failure)
            {
                string code = failure.Data["Ferry.v1.Code"] as string;
                item["status"] = code == "LAYOUT_UNAVAILABLE" ? "missing-layout" : code == "NOT_FOUND" ? "not-found" : "failed";
                item["errorCode"] = code ?? "EXPORT_FAILED"; item["message"] = failure.Message;
            }
            items.Add(item);
        };
        var wantedRdds = new System.Collections.Generic.List<string>(rddIds); var wantedPaths = new System.Collections.Generic.List<string>(layoutPaths);
        foreach (var key in styleKeys)
        {
            Newtonsoft.Json.Linq.JObject style = null;
            add("style", key.Item1 + "/" + key.Item2, () => { style = exportStyle(key.Item1, key.Item2);
                return Tuple.Create("styles/" + entrySegment(key.Item1) + "/" + key.Item2.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".json", System.Text.Encoding.UTF8.GetBytes(style.ToString(Newtonsoft.Json.Formatting.Indented))); }, null);
            if (style == null) continue;
            var row = styleRow(style, key.Item1, key.Item2);
            if (includeRdd && !String.IsNullOrEmpty(row.Value<string>("RptDefID")) && !wantedRdds.Contains(row.Value<string>("RptDefID"))) wantedRdds.Add(row.Value<string>("RptDefID"));
            if (includeLayouts) foreach (string path in splitPrintProgram(row.Value<string>("PrintProgram")))
                if (path.EndsWith(".btw", StringComparison.OrdinalIgnoreCase)) items.Add(new Newtonsoft.Json.Linq.JObject { ["kind"] = "layout", ["identity"] = path, ["status"] = "external", ["message"] = "BarTender template; Epicor stores only its path." });
                else if (!wantedPaths.Contains(path)) wantedPaths.Add(path);
            if (includeImages)
                add("images", key.Item1 + "/" + key.Item2, () => { System.Data.DataSet images = null;
                    this.CallService<Ice.Contracts.ReportSvcContract>(svc => images = svc.ExportReportStyleImages(key.Item1, key.Item2));
                    return Tuple.Create("images/" + entrySegment(key.Item1) + "/" + key.Item2.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".xml", System.Text.Encoding.UTF8.GetBytes(images == null ? "" : dataSetXml(images))); }, null);
        }
        foreach (string rptDefId in wantedRdds)
        {
            // The facts are read inside the item: a malformed RDD fails its own item, not the whole capture.
            Newtonsoft.Json.Linq.JObject rdd = null;
            add("rdd", rptDefId, () => { string xml = exportRdd(rptDefId); rdd = rddFacts(xml); return Tuple.Create("rdd/" + entrySegment(rptDefId) + ".xml", System.Text.Encoding.UTF8.GetBytes(xml)); }, null);
            // add() appends exactly one item, so Last is this RDD's item.
            if (rdd != null) { var rddItem = (Newtonsoft.Json.Linq.JObject)items.Last; rddItem["systemRdd"] = rdd["systemRdd"]; rddItem["containsSystemRows"] = rdd["containsSystemRows"]; rddItem["systemRowCount"] = rdd["systemRowCount"]; }
        }
        if (wantedPaths.Count > 0)
        {
            var resolved = resolveLayouts(wantedPaths.ToArray());
            foreach (var layout in resolved.Item1.OfType<Newtonsoft.Json.Linq.JObject>())
            {
                string path = layout.Value<string>("path"); byte[] bytes;
                var extra = new Newtonsoft.Json.Linq.JObject { ["role"] = layout["role"], ["parent"] = layout["parent"] };
                if (resolved.Item2.TryGetValue(path, out bytes)) add("layout", path, () => Tuple.Create(layoutEntry(path), bytes), extra);
                else items.Add(new Newtonsoft.Json.Linq.JObject { ["kind"] = "layout", ["identity"] = path, ["status"] = layout["status"], ["role"] = layout["role"], ["parent"] = layout["parent"], ["message"] = layout["message"] });
            }
            foreach (var folder in folderHashes(resolved.Item1, resolved.Item2).OfType<Newtonsoft.Json.Linq.JObject>())
                items.Add(new Newtonsoft.Json.Linq.JObject { ["kind"] = "folder", ["identity"] = folder.Value<string>("folder"), ["status"] = "hashed", ["reportHash"] = folder["reportHash"], ["layouts"] = folder["layouts"] });
        }
        foreach (string id in outputIds)
            add("structuredOutput", id, () => { Ice.Tablesets.RptStructuredOutputDefTableset found = null;
                try { this.CallService<Ice.Contracts.StructuredOutputDefinitionSvcContract>(svc => found = svc.GetByID(id)); }
                catch (Exception failure) { throw ferryError("NOT_FOUND", "Structured output definition " + id + " is absent: " + failure.Message); }
                return Tuple.Create("structured-output/" + entrySegment(id) + ".json", System.Text.Encoding.UTF8.GetBytes(tablesetJson(found).ToString(Newtonsoft.Json.Formatting.Indented))); }, null);
        // Electronic interfaces stream to an owned file first (exports can exceed hundreds of megabytes) and are
        // copied into the package from there.
        var fileEntries = new System.Collections.Generic.SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string uid in eiIds)
        {
            var item = new Newtonsoft.Json.Linq.JObject { ["kind"] = "ei", ["identity"] = uid };
            string entryName = "ei/" + uid + ".xml", spool = "ei-" + uid + ".xml";
            try
            {
                var exported = exportEi(Int32.Parse(uid, System.Globalization.CultureInfo.InvariantCulture));
                using (var spooled = createFile(captureId, spool)) { writeDataSetXml(exported, spooled); spooled.Flush(); }
                using (var spooled = Sandbox.IO.File.OpenRead(ownedPath(captureId, spool))) { item["byteLength"] = spooled.Length; item["sha256"] = shaStream(spooled); }
                fileEntries[entryName] = spool; item["status"] = "exported"; item["entry"] = entryName;
            }
            catch (Exception failure)
            {
                if (exists(captureId, spool)) Sandbox.IO.File.Delete(ownedPath(captureId, spool));
                string code = failure.Data["Ferry.v1.Code"] as string;
                item["status"] = code == "NOT_FOUND" ? "not-found" : "failed"; item["errorCode"] = code ?? "EXPORT_FAILED"; item["message"] = failure.Message;
            }
            items.Add(item);
        }
        if (!entries.Any() && !fileEntries.Any()) throw ferryError("EXPORT_FAILED", "Nothing selected could be exported: " + String.Join("; ", items.OfType<Newtonsoft.Json.Linq.JObject>().Select(i => i.Value<string>("identity") + ": " + i.Value<string>("message"))));
        var manifest = new Newtonsoft.Json.Linq.JObject { ["schema"] = "reports-package/1", ["company"] = Session.CompanyID, ["items"] = items.DeepClone(),
            ["layoutReads"] = "ReportSvc.ExportSsrsRdl", ["rddFormat"] = "RptDataDefSvc.ExportReport XML, unchanged", ["imagesAndEiFormat"] = "DataSet XML with inline schema" };
        entries["manifest.json"] = System.Text.Encoding.UTF8.GetBytes(manifest.ToString(Newtonsoft.Json.Formatting.Indented));
        // Fixed timestamps and name order: the same exported content gives the same package bytes.
        var stamp = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using (var stream = createFile(captureId, "payload.bin"))
        {
            using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
                foreach (string name in entries.Keys.Concat(fileEntries.Keys).OrderBy(k => k, StringComparer.Ordinal))
                {
                    var entry = archive.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal); entry.LastWriteTime = stamp;
                    using (var entryStream = entry.Open())
                    {
                        byte[] bytes;
                        if (entries.TryGetValue(name, out bytes)) entryStream.Write(bytes, 0, bytes.Length);
                        else using (var spooled = Sandbox.IO.File.OpenRead(ownedPath(captureId, fileEntries[name]))) spooled.CopyTo(entryStream);
                    }
                }
            stream.Flush();
        }
        foreach (string spool in fileEntries.Values) Sandbox.IO.File.Delete(ownedPath(captureId, spool));
        var captured = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["representation"] = "package.zip", ["items"] = items,
            ["exportedAt"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            ["consistency"] = "one native read per item; items can change between reads" };
        using (var written = Sandbox.IO.File.OpenRead(ownedPath(captureId, "payload.bin"))) { captured["byteLength"] = written.Length; captured["sha256"] = shaStream(written); }
        saveOwned(captureId, "capture.json", captured);
        captured["id"] = captureId; respond(captureReceipt(captured));
    });
    return;
}
if (op == "capture.status")
{
    string statusId = required("captureId");
    withOwned(statusId, false, () =>
    {
        if (!exists(statusId, "capture.json")) { var intent = loadOwned(statusId, "intent.json"); respond(new { captureId = ownedId(statusId).ToString("D"), phase = "incomplete", facts = intent["facts"] }); return; }
        var state = loadOwned(statusId, "capture.json"); state["id"] = statusId; respond(captureReceipt(state));
    });
    return;
}
if (op == "capture.close")
{
    string closeId = required("captureId");
    if (!Sandbox.IO.Directory.Exists(ownedPath(closeId, ""))) { respond(new { captureId = ownedId(closeId).ToString("D"), closed = true }); return; }
    withOwned(closeId, false, () =>
    {
        if (!exists(closeId, "capture.json") && !exists(closeId, "intent.json")) { respond(new { captureId = ownedId(closeId).ToString("D"), closed = true }); return; }
        var state = exists(closeId, "capture.json") ? loadOwned(closeId, "capture.json") : loadOwned(closeId, "intent.json");
        if (exists(closeId, "payload.bin")) Sandbox.IO.File.Delete(ownedPath(closeId, "payload.bin"));
        state["closed"] = true; saveOwned(closeId, "capture.json", state);
        respond(new { captureId = ownedId(closeId).ToString("D"), closed = true });
    });
    return;
}
