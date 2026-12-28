if (op == "codec.acquire")
{
    // In-process capability only. It borrows TextReader; consumer failures propagate;
    // the scanner returns parse coverage and never accumulates a complete file model.
    nativeCapabilities = new System.Data.DataSet("FerryXmlCodec");
    var table = nativeCapabilities.Tables.Add("XmlCodec");
    table.Columns.Add("ContractVersion", typeof(int));
    table.Columns.Add("CodecVersion", typeof(string));
    table.Columns.Add("Scan", typeof(object));
    Func<System.IO.TextReader, Func<System.Data.DataSet, bool>, string, System.Data.DataSet> scan = (
        reader,
        consumer,
        format
    ) =>
        evidenceXmlCoverageSet(
            evidenceScanXml(reader, record => consumer(evidenceXmlRecordSet(record)), format)
        );
    table.Rows.Add(1, "ferry.xml-records/1", scan);
    return;
}
// Selection-dependent evidence operations.
var logSelection =
    a["selection"] as Newtonsoft.Json.Linq.JObject
    ?? throw fault("INVALID_REQUEST", "An explicit selection is required.");
if (op == "capture.open")
{
    evidenceFields(logSelection, "source", "snapshotId", "format");
    respond(evidenceLogCapture(a.Value<string>("captureId"), logSelection));
    return;
}
string logCapture = evidenceString(logSelection, "captureId");
if (op == "details")
{
    evidenceFields(logSelection, "captureId", "ordinal", "recordHash");
    long ordinal;
    if (
        !Int64.TryParse(
            logSelection["ordinal"]?.ToString(),
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out ordinal
        )
    )
        throw fault("INVALID_REQUEST", "Record ordinal requires exact positive Int64 decimal text.");
    var record = evidenceLogRecord(logCapture, ordinal);
    if (record.Value<string>("recordHash") != evidenceString(logSelection, "recordHash"))
        throw fault("CONFLICT", "The selected record hash differs from this capture.");
    var values = record["values"];
    record.Remove("values");
    respond(
        new
        {
            captureId = Guid.Parse(logCapture).ToString("D"),
            record,
            values,
        }
    );
    return;
}
if (op == "query")
{
    evidenceFields(
        logSelection,
        "captureId",
        "pageSize",
        "skip",
        "text",
        "user",
        "action",
        "correlation",
        "exceptionsOnly",
        "from",
        "to",
        "minDurationMs",
        "maxDurationMs"
    );
    evidenceLogFilter(logSelection);
    int pageSize = evidenceInt(logSelection, "pageSize", 1);
    long skip;
    if (!Int64.TryParse(logSelection["skip"]?.ToString() ?? "0", out skip) || skip < 0)
        throw fault("INVALID_REQUEST", "Skip requires a nonnegative native Int64 value.");
    var ready = evidenceReady("capture", logCapture);
    evidencePart(logCapture, "records-jsonl");
    var rows = new Newtonsoft.Json.Linq.JArray();
    long matches = 0,
        scanned = 0;
    owned(
        () => native.File.OpenRead(evidencePath("capture", logCapture, "data.jsonl")),
        stream =>
        {
            using (
                var reader = new System.IO.StreamReader(
                    (System.IO.Stream)stream,
                    new System.Text.UTF8Encoding(false, true),
                    true,
                    1024,
                    true
                )
            )
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var record = evidenceReadRecord(line);
                    scanned = checked(scanned + 1);
                    if (!evidenceLogMatches(record, logSelection))
                        continue;
                    if (matches >= skip && rows.Count < pageSize)
                    {
                        var summary = (Newtonsoft.Json.Linq.JObject)record.DeepClone();
                        summary.Remove("values");
                        summary.Remove("xml");
                        rows.Add(summary);
                    }
                    matches = checked(matches + 1);
                }
            }
        }
    );
    if (
        scanned.ToString(System.Globalization.CultureInfo.InvariantCulture)
        != ready.Value<string>("recordCount")
    )
        throw fault("INTEGRITY", "Captured record count differs from completion receipt.");
    respond(
        new
        {
            captureId = Guid.Parse(logCapture).ToString("D"),
            records = rows,
            scanned = scanned.ToString(System.Globalization.CultureInfo.InvariantCulture),
            matched = matches.ToString(System.Globalization.CultureInfo.InvariantCulture),
            hasMore = matches - Math.Min(matches, skip) > rows.Count,
            scope = "all successfully parsed records in this explicit capture",
            coverage = ready["coverage"].DeepClone(),
        }
    );
    return;
}
if (op == "nearby")
{
    evidenceFields(logSelection, "captureId", "ordinal", "recordHash", "before", "after", "pageSize", "skip");
    long ordinal,
        before,
        after,
        skip;
    bool exactLong(string name, string fallback, out long value) =>
        Int64.TryParse(
            logSelection[name]?.ToString() ?? fallback,
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out value
        )
        && value >= 0;
    if (
        !exactLong("ordinal", null, out ordinal)
        || ordinal < 1
        || !exactLong("before", "0", out before)
        || !exactLong("after", "0", out after)
        || !exactLong("skip", "0", out skip)
    )
        throw fault(
            "INVALID_REQUEST",
            "Nearby positions require native nonnegative Int64 decimal text and a positive center ordinal."
        );
    int pageSize = evidenceInt(logSelection, "pageSize", 1);
    var ready = evidenceReady("capture", logCapture);
    evidencePart(logCapture, "records-jsonl");
    var center = evidenceLogRecord(logCapture, ordinal, ready);
    if (center.Value<string>("recordHash") != evidenceString(logSelection, "recordHash"))
        throw fault("CONFLICT", "Nearby center differs from this captured record.");
    long count = Int64.Parse(
            ready.Value<string>("recordCount"),
            System.Globalization.CultureInfo.InvariantCulture
        ),
        first = ordinal - Math.Min(ordinal - 1, before),
        last = ordinal + Math.Min(count - ordinal, after),
        available = last - first + 1;
    var rows = new Newtonsoft.Json.Linq.JArray();
    long omitted = Math.Min(skip, available);
    if (omitted < available)
    {
        long position = first + omitted;
        while (true)
        {
            var row = evidenceLogRecord(logCapture, position, ready);
            row.Remove("xml");
            row.Remove("values");
            rows.Add(row);
            if (position == last || rows.Count == pageSize)
                break;
            position++;
        }
    }
    respond(
        new
        {
            captureId = Guid.Parse(logCapture).ToString("D"),
            records = rows,
            firstOrdinal = first.ToString(System.Globalization.CultureInfo.InvariantCulture),
            lastOrdinal = last.ToString(System.Globalization.CultureInfo.InvariantCulture),
            hasMore = available - omitted > rows.Count,
            scope = "source order around the exact captured center; adjacency does not prove correlation",
            coverage = ready["coverage"].DeepClone(),
        }
    );
    return;
}
if (op == "statistics")
{
    evidenceFields(
        logSelection,
        "captureId",
        "text",
        "user",
        "action",
        "correlation",
        "exceptionsOnly",
        "from",
        "to",
        "minDurationMs",
        "maxDurationMs",
        "groupBy"
    );
    evidenceLogFilter(logSelection);
    string groupBy =
        logSelection["groupBy"] == null || logSelection["groupBy"].Type == Newtonsoft.Json.Linq.JTokenType.Null
            ? null
            : evidenceString(logSelection, "groupBy");
    if (
        groupBy != null
        && !new[] { "user", "action", "correlation", "rootName", "hasException" }.Contains(groupBy)
    )
        throw fault("INVALID_REQUEST", "Statistics groupBy must be a declared recorded field.");
    var ready = evidenceReady("capture", logCapture);
    evidencePart(logCapture, "records-jsonl");
    long scanned = 0,
        matched = 0,
        exceptions = 0,
        durationCount = 0;
    decimal total = 0;
    decimal? minimum = null,
        maximum = null;
    bool totalOverflow = false;
    var groups = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(
        StringComparer.Ordinal
    );
    owned(
        () => native.File.OpenRead(evidencePath("capture", logCapture, "data.jsonl")),
        stream =>
        {
            using (
                var reader = new System.IO.StreamReader(
                    (System.IO.Stream)stream,
                    new System.Text.UTF8Encoding(false, true),
                    true,
                    1024,
                    true
                )
            )
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var record = evidenceReadRecord(line);
                    scanned = checked(scanned + 1);
                    if (!evidenceLogMatches(record, logSelection))
                        continue;
                    matched = checked(matched + 1);
                    if (record.Value<bool?>("hasException") == true)
                        exceptions = checked(exceptions + 1);
                    decimal duration;
                    if (
                        record.Value<string>("durationUnits") == "ms"
                        && Decimal.TryParse(
                            record.Value<string>("durationMsText"),
                            System.Globalization.NumberStyles.Number,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out duration
                        )
                    )
                    {
                        durationCount = checked(durationCount + 1);
                        minimum = minimum.HasValue ? Math.Min(minimum.Value, duration) : duration;
                        maximum = maximum.HasValue ? Math.Max(maximum.Value, duration) : duration;
                        if (!totalOverflow)
                            try
                            {
                                total = checked(total + duration);
                            }
                            catch (OverflowException)
                            {
                                totalOverflow = true;
                            }
                    }
                    if (groupBy != null)
                    {
                        var value = record[groupBy] ?? Newtonsoft.Json.Linq.JValue.CreateNull();
                        string key = value.ToString(Newtonsoft.Json.Formatting.None);
                        Newtonsoft.Json.Linq.JObject group;
                        if (!groups.TryGetValue(key, out group))
                        {
                            group = new Newtonsoft.Json.Linq.JObject
                            {
                                ["field"] = groupBy,
                                ["value"] = value.DeepClone(),
                                ["count"] = "0",
                            };
                            groups.Add(key, group);
                        }
                        group["count"] = checked(
                            Int64.Parse(
                                group.Value<string>("count"),
                                System.Globalization.CultureInfo.InvariantCulture
                            ) + 1
                        ).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                }
            }
        }
    );
    if (
        scanned.ToString(System.Globalization.CultureInfo.InvariantCulture)
        != ready.Value<string>("recordCount")
    )
        throw fault("INTEGRITY", "Captured record count differs from completion receipt.");
    respond(
        new
        {
            captureId = Guid.Parse(logCapture).ToString("D"),
            scanned = scanned.ToString(System.Globalization.CultureInfo.InvariantCulture),
            matched = matched.ToString(System.Globalization.CultureInfo.InvariantCulture),
            exceptionRecords = exceptions.ToString(System.Globalization.CultureInfo.InvariantCulture),
            durationRecords = durationCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            unresolvedDurationRecords = (matched - durationCount).ToString(
                System.Globalization.CultureInfo.InvariantCulture
            ),
            durationUnits = "ms for declared server-log Op and Trace dur only",
            minimumMsText = minimum?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            maximumMsText = maximum?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            totalMsText = totalOverflow
                ? null
                : total.ToString(System.Globalization.CultureInfo.InvariantCulture),
            meanMsText = totalOverflow || durationCount == 0
                ? null
                : (total / durationCount).ToString(System.Globalization.CultureInfo.InvariantCulture),
            totalStatus = totalOverflow ? "native-decimal-overflow" : "native-decimal",
            groups = groups
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Value)
                .ToArray(),
            scope = "all matched parsed records; occurrence counts and native Decimal aggregates, not incidents or a run distribution",
            coverage = ready["coverage"].DeepClone(),
        }
    );
    return;
}
if (op == "observe")
{
    evidenceFields(logSelection, "captureId", "currentCaptureId");
    string current = evidenceString(logSelection, "currentCaptureId");
    var oldPart = evidencePart(logCapture, "original");
    var newPart = evidencePart(current, "original");
    var baselineSource = evidenceOwner("capture", logCapture)["selection"]["source"];
    var currentSource = evidenceOwner("capture", current)["selection"]["source"];
    if (
        baselineSource.Value<string>("plugin") != currentSource.Value<string>("plugin")
        || digest(baselineSource["location"]) != digest(currentSource["location"])
    )
        throw fault("CONFLICT", "Change observations require captures of the same exact provider/location.");
    string change = "rewrite",
        verification = "whole-content length/hash";
    if (oldPart.Value<string>("sha256") == newPart.Value<string>("sha256"))
        change = "unchanged";
    else if (newPart.Value<long>("byteLength") < oldPart.Value<long>("byteLength"))
        change = "truncate-or-rewrite";
    else if (newPart.Value<long>("byteLength") > oldPart.Value<long>("byteLength"))
    {
        string prefix = null;
        owned(
            () => native.File.OpenRead(evidencePath("capture", current, "source.bin")),
            stream =>
            {
                using (var hash = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] buffer = new byte[65536];
                    long remaining = oldPart.Value<long>("byteLength");
                    while (remaining > 0)
                    {
                        int count = ((System.IO.Stream)stream).Read(
                            buffer,
                            0,
                            (int)Math.Min(buffer.Length, remaining)
                        );
                        if (count == 0)
                            throw fault("INTEGRITY", "Captured prefix ended early.");
                        hash.TransformBlock(buffer, 0, count, null, 0);
                        remaining -= count;
                    }
                    hash.TransformFinalBlock(new byte[0], 0, 0);
                    prefix = BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
                }
            }
        );
        change = prefix == oldPart.Value<string>("sha256") ? "append" : "rewrite";
        verification = "old-length prefix hash plus both full content facts";
    }
    respond(
        new
        {
            baselineCaptureId = Guid.Parse(logCapture).ToString("D"),
            currentCaptureId = Guid.Parse(current).ToString("D"),
            change,
            verification,
            oldHash = oldPart.Value<string>("sha256"),
            newHash = newPart.Value<string>("sha256"),
            oldBytes = oldPart.Value<long>("byteLength"),
            newBytes = newPart.Value<long>("byteLength"),
            scope = "accepted immutable captures; no hidden refresh or watch cadence",
        }
    );
    return;
}
