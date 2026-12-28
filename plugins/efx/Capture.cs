Func<string, string, string, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> captureOne = (id, target, operation, exportOptions) =>
{
    Newtonsoft.Json.Linq.JObject response = null;
    withOwned(id, true, () =>
    {
        // Validate now. export.capture records the options in their full native form, so a repeated request compares equal.
        var qualifiedOptions = makeExportOptions(exportOptions);
        exportOptions = operation == "export.capture" ? Newtonsoft.Json.Linq.JObject.FromObject(qualifiedOptions) : exportOptions;
        var before = getLibrary(target);
        var facts = new Newtonsoft.Json.Linq.JObject { ["libraryId"] = target, ["operation"] = operation, ["options"] = exportOptions.DeepClone() };
        if (exists(id, "capture.json"))
        {
            var prior = loadOwned(id, "capture.json");
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(prior["facts"], facts)) throw ferryError("CONFLICT", "Capture identity has different facts.");
            if (prior.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "This capture identity is closed.");
            response = Newtonsoft.Json.Linq.JObject.FromObject(captureReceipt(id, prior)); return;
        }
        if (exists(id, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted capture cannot regenerate under its original ID.");
        createIntent(id, facts);
        var captured = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["definition"] = before,
            ["nativeSourceView"] = "designer.GetLibrary", ["definitionDigest"] = digest(before), ["consistency"] = "one-native-definition" };
        if (operation == "export.capture")
        {
            byte[] bytes = null;
            this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => bytes = svc.ExportLibrary(target, makeExportOptions(exportOptions)));
            var after = getLibrary(target); writeBytes(id, "payload.bin", bytes);
            captured["byteLength"] = bytes.LongLength; captured["sha256"] = sha(bytes);
            captured["consistency"] = digest(before) == digest(after) ? "separate-reads-equal-observations" : "separate-reads-changed";
        }
        saveOwned(id, "capture.json", captured); response = Newtonsoft.Json.Linq.JObject.FromObject(captureReceipt(id, captured));
    });
    return response;
};
if (op == "capture.open" || op == "export.capture")
{
    respond(captureOne(required("captureId"), required("libraryId"), op, options)); return;
}
