// capture.open retains one method read; export.capture retains one native export. Neither regenerates
// under its original identity after interruption, and neither installs anything.
Func<Newtonsoft.Json.Linq.JObject, object> captureReceipt = captured => new
{
    captureId = ownedId(captured.Value<string>("id")).ToString("D"), facts = captured["facts"],
    sourceDigest = captured.Value<string>("definitionDigest"), consistency = captured.Value<string>("consistency"),
    byteLength = captured.Value<long?>("byteLength"), sha256 = captured.Value<string>("sha256"),
    nativeLog = captured.Value<string>("nativeLog"), nativeHasErrors = captured.Value<bool?>("nativeHasErrors")
};
if (op == "capture.open" || op == "export.capture")
{
    string captureId = required("captureId");
    Newtonsoft.Json.Linq.JObject captureFacts;
    if (op == "capture.open")
        captureFacts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["source"] = checkedSource(required("source")), ["methodCode"] = required("methodCode") };
    else
    {
        string scope = required("scope");
        captureFacts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["scope"] = scope };
        if (scope == "group") captureFacts["groupName"] = required("groupName");
        else if (scope == "service") { captureFacts["systemCode"] = required("systemCode"); captureFacts["serviceKind"] = required("serviceKind"); captureFacts["serviceName"] = required("serviceName"); }
        else if (scope == "table") { captureFacts["systemCode"] = required("systemCode"); captureFacts["tableName"] = required("tableName"); }
        else throw ferryError("INVALID_REQUEST", "Export scope must be group, service or table.");
    }
    withOwned(captureId, true, () =>
    {
        if (exists(captureId, "capture.json"))
        {
            var prior = loadOwned(captureId, "capture.json");
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(prior["facts"], captureFacts)) throw ferryError("CONFLICT", "Capture identity has different facts.");
            if (prior.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "This capture identity is closed.");
            prior["id"] = captureId; respond(captureReceipt(prior)); return;
        }
        if (exists(captureId, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted capture cannot regenerate under its original ID.");
        createIntent(captureId, captureFacts);
        var captured = new Newtonsoft.Json.Linq.JObject { ["facts"] = captureFacts };
        if (op == "capture.open")
        {
            var method = getMethod(captureFacts.Value<string>("source"), captureFacts.Value<string>("methodCode"));
            captured["definition"] = method; captured["definitionDigest"] = methodDigest(method); captured["consistency"] = "one-native-method-read";
        }
        else
        {
            Ice.BO.BpMethod.DirectiveExportResult exported = null;
            this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
            {
                string scope = captureFacts.Value<string>("scope");
                if (scope == "group") exported = svc.ExportByDirectiveGroup(captureFacts.Value<string>("groupName"));
                else if (scope == "service") exported = svc.ExportByService(captureFacts.Value<string>("systemCode"), captureFacts.Value<string>("serviceKind"), captureFacts.Value<string>("serviceName"));
                else exported = svc.ExportByTable(captureFacts.Value<string>("systemCode"), captureFacts.Value<string>("tableName"));
            });
            if (exported == null || exported.Data == null) throw ferryError("EXPORT_FAILED", "The native export returned no package. " + (exported?.Log ?? ""));
            writeBytes(captureId, "payload.bin", exported.Data);
            captured["byteLength"] = exported.Data.LongLength; captured["sha256"] = sha(exported.Data);
            captured["nativeLog"] = exported.Log; captured["nativeHasErrors"] = exported.HasErrors; captured["consistency"] = "one-native-export";
        }
        saveOwned(captureId, "capture.json", captured);
        captured["id"] = captureId; respond(captureReceipt(captured));
    });
    return;
}
