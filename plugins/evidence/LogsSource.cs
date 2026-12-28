void evidenceSources()
{
    respond(
        new
        {
            sourceKind = "selected-file-provider",
            sourceRoutes = new[]
            {
                new
                {
                    profile = "xml-records",
                    formats = "xml-records,server-log-xml,windows-event-xml",
                    selection = "exact source.plugin/source.location; retained upstream snapshotId; explicit format",
                },
            },
            pathResolution = "caller selection or qualified caller configuration resolver; no universal logger destination inferred",
            admission = "content format, not filename",
            hostScope = "selected provider",
        }
    );
}
void evidenceAuthorizeSelection(Newtonsoft.Json.Linq.JObject selection)
{
    var source =
        selection["source"] as Newtonsoft.Json.Linq.JObject
        ?? throw fault("INVALID_REQUEST", "An exact existing Ferry file source is required.");
    // Recheck current source access; accepted bytes do not silently refresh when source metadata changes.
    sourceCall(source, "stat", new Newtonsoft.Json.Linq.JObject());
    // Missing/rotated originals do not revoke owned capture bytes. Native route denial still propagates.
}
void evidenceReleaseSource(string id, Newtonsoft.Json.Linq.JObject selection)
{
    if (evidenceExists("capture", id, "source-closed.json"))
    {
        evidenceLoad("capture", id, "source-closed.json");
        return;
    }
    string snapshot = guid(evidenceString(selection, "snapshotId"));
    // Owned close must not depend on current source access or upstream reader state.
    // An unconfirmed upstream close is recorded and returned; the caller still holds that snapshot ID.
    string upstreamCode = null,
        upstreamMessage = null;
    try
    {
        var closed = sourceCall(
            (Newtonsoft.Json.Linq.JObject)selection["source"],
            "read.close",
            new Newtonsoft.Json.Linq.JObject { ["snapshotId"] = snapshot }
        ).Value;
        if (closed.Value<bool?>("closed") != true)
        {
            upstreamCode = "CLEANUP_PENDING";
            upstreamMessage = "Upstream reader closure was not confirmed.";
        }
    }
    catch (Exception upstreamFailure)
    {
        upstreamCode = upstreamFailure.Data["Ferry.v1.Code"] as string ?? "CLEANUP_PENDING";
        upstreamMessage = upstreamFailure.Message;
    }
    var upstreamRelease = new Newtonsoft.Json.Linq.JObject
    {
        ["snapshotId"] = snapshot,
        ["closed"] = upstreamCode == null,
    };
    if (upstreamCode != null)
    {
        upstreamRelease["upstreamClose"] = "pending";
        upstreamRelease["errorCode"] = upstreamCode;
        upstreamRelease["errorMessage"] = upstreamMessage;
        upstreamRelease["source"] = selection["source"].DeepClone();
    }
    evidenceRecord("capture", id, "source-closed.json", upstreamRelease);
}
Newtonsoft.Json.Linq.JObject evidenceLogCapture(string id, Newtonsoft.Json.Linq.JObject selection)
{
    evidenceAuthorizeSelection(selection);
    string format = evidenceString(selection, "format");
    if (!new[] { "xml-records", "server-log-xml", "windows-event-xml" }.Contains(format))
        throw fault("INVALID_REQUEST", "Choose an advertised XML record format.");
    string sourceSnapshot = guid(evidenceString(selection, "snapshotId"));
    return evidenceCapture(id, selection, () =>
    {
        var captured = capture(
            (Newtonsoft.Json.Linq.JObject)selection["source"],
            sourceSnapshot,
            evidencePath("capture", id, "source.bin"),
            Int64.MaxValue,
            evidenceCopyProgress
        );
        evidenceRecord(
            "capture",
            id,
            "source-closed.json",
            new Newtonsoft.Json.Linq.JObject { ["snapshotId"] = sourceSnapshot, ["closed"] = true }
        );
        Newtonsoft.Json.Linq.JObject coverage = null;
        owned(
            () => native.File.OpenRead(evidencePath("capture", id, "source.bin")),
            input =>
                owned(
                    () =>
                        native.File.Open(
                            evidencePath("capture", id, "data.jsonl"),
                            System.IO.FileMode.CreateNew,
                            System.IO.FileAccess.Write,
                            System.IO.FileShare.None
                        ),
                    output =>
                        owned(
                            () =>
                                native.File.Open(
                                    evidencePath("capture", id, "index.bin"),
                                    System.IO.FileMode.CreateNew,
                                    System.IO.FileAccess.Write,
                                    System.IO.FileShare.None
                                ),
                            indexOutput =>
                            {
                                using (
                                    var text = new System.IO.StreamReader(
                                        (System.IO.Stream)input,
                                        new System.Text.UTF8Encoding(false, true),
                                        true,
                                        1024,
                                        true
                                    )
                                )
                                using (
                                    var index = new System.IO.BinaryWriter(
                                        (System.IO.Stream)indexOutput,
                                        System.Text.Encoding.UTF8,
                                        true
                                    )
                                )
                                {
                                    coverage = evidenceScanXml(
                                        text,
                                        record =>
                                        {
                                            record["captureId"] = Guid.Parse(id).ToString("D");
                                            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(
                                                record.ToString(Newtonsoft.Json.Formatting.None) + "\n"
                                            );
                                            var stream = (System.IO.Stream)output;
                                            index.Write(stream.Position);
                                            index.Write((long)bytes.Length);
                                            stream.Write(bytes, 0, bytes.Length);
                                            return true;
                                        },
                                        format
                                    );
                                    index.Flush();
                                    ((System.IO.Stream)output).Flush();
                                    ((System.IO.Stream)indexOutput).Flush();
                                }
                            }
                        )
                )
        );
        coverage["sourceSha256"] = captured["sha256"]?.DeepClone();
        return new Newtonsoft.Json.Linq.JObject
        {
            ["artifacts"] = new Newtonsoft.Json.Linq.JArray(
                evidenceArtifact(id, "source.bin", "original", "source.bin"),
                evidenceArtifact(id, "data.jsonl", "records-jsonl", "records.jsonl")
            ),
            ["coverage"] = new Newtonsoft.Json.Linq.JArray(coverage),
            ["parserVersion"] = "ferry.xml-records/1",
            ["recordCount"] = coverage["records"].DeepClone(),
            ["consistency"] =
                "verified source snapshot; original bytes retained; reconstructed record XML is a derivative",
        };
    });
}
Newtonsoft.Json.Linq.JObject evidenceLogRecord(
    string id,
    long ordinal,
    Newtonsoft.Json.Linq.JObject admittedReady = null
)
{
    var ready = admittedReady ?? evidenceReady("capture", id);
    long count;
    if (!Int64.TryParse(ready["recordCount"]?.ToString(), out count) || ordinal < 1 || ordinal > count)
        throw fault("NOT_FOUND", "Selected record ordinal is outside this capture's parsed coverage.");
    if (admittedReady == null)
        evidencePart(id, "records-jsonl");
    byte[] bytes = null;
    owned(
        () => native.File.OpenRead(evidencePath("capture", id, "index.bin")),
        input =>
        {
            var stream = (System.IO.Stream)input;
            if (count > Int64.MaxValue / 16 || stream.Length != count * 16)
                throw fault("INTEGRITY", "Captured record index length changed.");
            stream.Seek(checked((ordinal - 1) * 16), System.IO.SeekOrigin.Begin);
            using (var index = new System.IO.BinaryReader(stream, System.Text.Encoding.UTF8, true))
            {
                long offset = index.ReadInt64(),
                    length = index.ReadInt64();
                // A native byte[]/JSON string uses Int32 length. The source capture remains downloadable for larger records.
                if (offset < 0 || length < 1 || length > Int32.MaxValue)
                    throw fault(
                        "REPRESENTATION_UNAVAILABLE",
                        "Record detail exceeds the native byte array representation; download the original or JSONL stream."
                    );
                bytes = range(evidencePath("capture", id, "data.jsonl"), offset, (int)length);
                if (bytes.LongLength != length)
                    throw fault("INTEGRITY", "Captured record index points beyond its data.");
            }
        }
    );
    var record = evidenceReadRecord(new System.Text.UTF8Encoding(false, true).GetString(bytes));
    if (
        record.Value<string>("ordinal") != ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture)
        || record.Value<string>("captureId") != Guid.Parse(id).ToString("D")
    )
        throw fault("INTEGRITY", "Captured record identity changed.");
    string xml = record.Value<string>("xml");
    if (sha(System.Text.Encoding.UTF8.GetBytes(xml)) != record.Value<string>("recordHash"))
        throw fault("INTEGRITY", "Captured record content changed.");
    return record;
}
void evidenceLogFilter(Newtonsoft.Json.Linq.JObject selection)
{
    foreach (string name in new[] { "user", "action", "correlation", "text" })
        if (selection[name] != null && selection[name].Type != Newtonsoft.Json.Linq.JTokenType.Null)
            evidenceString(selection, name, true);
    evidenceFlag(selection, "exceptionsOnly");
    decimal? minimum = null,
        maximum = null;
    DateTimeOffset? from = null,
        to = null;
    foreach (string name in new[] { "minDurationMs", "maxDurationMs" })
        if (selection[name] != null && selection[name].Type != Newtonsoft.Json.Linq.JTokenType.Null)
        {
            decimal value;
            if (
                !Decimal.TryParse(
                    evidenceString(selection, name),
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out value
                )
                || value < 0
            )
                throw fault(
                    "INVALID_REQUEST",
                    "Duration predicates require nonnegative native Decimal text in milliseconds."
                );
            if (name == "minDurationMs")
                minimum = value;
            else
                maximum = value;
        }
    if (minimum.HasValue && maximum.HasValue && minimum > maximum)
        throw fault("INVALID_REQUEST", "Duration interval is inverted.");
    foreach (string name in new[] { "from", "to" })
        if (selection[name] != null && selection[name].Type != Newtonsoft.Json.Linq.JTokenType.Null)
        {
            string text = evidenceString(selection, name);
            DateTimeOffset value;
            if (
                !evidenceExplicitOffset(text)
                || !DateTimeOffset.TryParse(
                    text,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out value
                )
            )
                throw fault("INVALID_REQUEST", "Log time predicates require explicit-offset times.");
            if (name == "from")
                from = value;
            else
                to = value;
        }
    if (from.HasValue && to.HasValue && from > to)
        throw fault("INVALID_REQUEST", "Log time interval is inverted.");
}
bool evidenceLogMatches(Newtonsoft.Json.Linq.JObject record, Newtonsoft.Json.Linq.JObject selection)
{
    foreach (string field in new[] { "user", "action", "correlation" })
        if (
            selection[field] != null
            && selection[field].Type != Newtonsoft.Json.Linq.JTokenType.Null
            && record.Value<string>(field) != evidenceString(selection, field, true)
        )
            return false;
    if (selection.Value<bool?>("exceptionsOnly") == true && record.Value<bool?>("hasException") != true)
        return false;
    string text = selection.Value<string>("text");
    if (
        !String.IsNullOrEmpty(text)
        && record.Value<string>("xml").IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0
    )
        return false;
    foreach (string field in new[] { "minDurationMs", "maxDurationMs" })
        if (selection[field] != null && selection[field].Type != Newtonsoft.Json.Linq.JTokenType.Null)
        {
            decimal boundary,
                observed;
            if (
                !Decimal.TryParse(
                    evidenceString(selection, field),
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out boundary
                )
                || boundary < 0
            )
                throw fault(
                    "INVALID_REQUEST",
                    "Duration predicates require nonnegative native Decimal text in milliseconds."
                );
            if (
                record.Value<string>("durationUnits") != "ms"
                || !Decimal.TryParse(
                    record.Value<string>("durationMsText"),
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out observed
                )
            )
                return false;
            if (field == "minDurationMs" ? observed < boundary : observed > boundary)
                return false;
        }
    foreach (string field in new[] { "from", "to" })
        if (selection[field] != null && selection[field].Type != Newtonsoft.Json.Linq.JTokenType.Null)
        {
            DateTimeOffset boundary,
                observed;
            string value = evidenceString(selection, field);
            if (
                !evidenceExplicitOffset(value)
                || !DateTimeOffset.TryParse(
                    value,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out boundary
                )
            )
                throw fault("INVALID_REQUEST", "Log time predicates require explicit-offset times.");
            string recorded = record.Value<string>("timeText");
            if (
                !evidenceExplicitOffset(recorded)
                || !DateTimeOffset.TryParse(
                    recorded,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out observed
                )
            )
                return false;
            if (field == "from" ? observed < boundary : observed > boundary)
                return false;
        }
    return true;
}
