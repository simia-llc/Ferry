var ssrsSelection =
    a["selection"] as Newtonsoft.Json.Linq.JObject
    ?? throw fault("INVALID_REQUEST", "An explicit report-history or captured selection is required.");
if (op == "capture.open")
{
    string where = ssrsWhere(ssrsSelection),
        captureId = guid(a.Value<string>("captureId"));
    int batchSize = evidenceInt(ssrsSelection, "pageSize", 1);
    evidenceAuthorizeSelection(ssrsSelection);
    respond(evidenceCapture(captureId, ssrsSelection, () =>
        {
            long ordinal = 0;
            int page = 1;
            bool more = false;
            string observedStart = DateTime.UtcNow.ToString("o");
            owned(
                () =>
                    native.File.Open(
                        evidencePath("capture", captureId, "data.jsonl"),
                        System.IO.FileMode.CreateNew,
                        System.IO.FileAccess.Write,
                        System.IO.FileShare.None
                    ),
                destination =>
                    owned(
                        () =>
                            native.File.Open(
                                evidencePath("capture", captureId, "index.bin"),
                                System.IO.FileMode.CreateNew,
                                System.IO.FileAccess.Write,
                                System.IO.FileShare.None
                            ),
                        indexStream =>
                        {
                            using (
                                var index = new System.IO.BinaryWriter(
                                    (System.IO.Stream)indexStream,
                                    System.Text.Encoding.UTF8,
                                    true
                                )
                            )
                            {
                                do
                                {
                                    var reports = ssrsReportPage(where, page, batchSize, out more);
                                    foreach (var report in reports.OfType<Newtonsoft.Json.Linq.JObject>())
                                    {
                                        var projected = ssrsProject(
                                            report,
                                            new[]
                                            {
                                                "Company",
                                                "UserID",
                                                "SysTaskNum",
                                                "SysRowID",
                                                "CreatedOn",
                                                "RecSeq",
                                                "WorkStationID",
                                                "FileName",
                                                "RptStatus",
                                                "PrintDriver",
                                                "SSRSRenderFormat",
                                                "ReportID",
                                                "StyleNum",
                                                "PurgeDate",
                                            }
                                        );
                                        bool taskUnavailable;
                                        var task = ssrsTask(report, out taskUnavailable);
                                        var data = new Newtonsoft.Json.Linq.JObject
                                        {
                                            ["Reports"] = new Newtonsoft.Json.Linq.JArray(projected),
                                            ["Tasks"] =
                                                task == null
                                                    ? new Newtonsoft.Json.Linq.JArray()
                                                    : new Newtonsoft.Json.Linq.JArray(task),
                                        };
                                        var record = evidenceDataset(data, "Reports");
                                        ordinal = checked(ordinal + 1);
                                        record["ordinal"] = ordinal.ToString(
                                            System.Globalization.CultureInfo.InvariantCulture
                                        );
                                        record["sourceContract"] = ssrsContract;
                                        record["reportDataGuid"] = ssrsFilenameGuid(
                                            report.Value<string>("FileName")
                                        );
                                        record["projection"] =
                                            "explicit report/task fields; recipients, business parameters and report bytes omitted";
                                        record["association"] =
                                            taskUnavailable ? "task-record-unavailable"
                                            : task == null ? "task-identity-missing"
                                            : "exact native report task and current user/company";
                                        DateTime started,
                                            ended;
                                        if (
                                            task != null
                                            && ssrsRecordedTime(task["StartedOn"], out started)
                                            && ssrsRecordedTime(task["EndedOn"], out ended)
                                            && ended >= started
                                        )
                                        {
                                            record["recordedJobIntervalMsText"] = (
                                                (ended.Ticks - started.Ticks) / 10000m
                                            ).ToString(System.Globalization.CultureInfo.InvariantCulture);
                                            record["intervalBasis"] =
                                                "derived difference of recorded task calendar timestamps; zone/DST unqualified; not SSRS render time";
                                        }
                                        index.Write(((System.IO.Stream)destination).Position);
                                        byte[] encoded = new System.Text.UTF8Encoding(false, true).GetBytes(
                                            record.ToString(Newtonsoft.Json.Formatting.None) + "\n"
                                        );
                                        ((System.IO.Stream)destination).Write(encoded, 0, encoded.Length);
                                    }
                                    if (more)
                                    {
                                        if (page == Int32.MaxValue)
                                            throw fault(
                                                "NATIVE_RANGE",
                                                "Native GetRows continuation exceeds its Int32 page representation."
                                            );
                                        page++;
                                    }
                                } while (more);
                                index.Flush();
                                ((System.IO.Stream)destination).Flush();
                            }
                        }
                    )
            );
            return new Newtonsoft.Json.Linq.JObject
            {
                ["artifacts"] = new Newtonsoft.Json.Linq.JArray(
                    evidenceArtifact(captureId, "data.jsonl", "dataset-jsonl", "report-history.jsonl")
                ),
                ["indexSha256"] = hashFile(evidencePath("capture", captureId, "index.bin")),
                ["indexByteLength"] = size(evidencePath("capture", captureId, "index.bin")),
                ["rowCount"] = ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["sourceId"] = ssrsSourceId,
                ["sourceRevision"] = ssrsRevision(),
                ["sourceContract"] = ssrsContract,
                ["readStartedUtc"] = observedStart,
                ["coverage"] = new Newtonsoft.Json.Linq.JArray(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["complete"] = true,
                        ["scope"] =
                            "all visited live pages for selected current-user report rows; no historical-retention completeness or transaction snapshot",
                        ["pages"] = page,
                    }
                ),
                ["consistency"] =
                    "native live pagination and separate task observations; multiplicity retained; stable-after-capture",
            };
        }));
    return;
}
if (op == "query" || op == "details")
{
    bool detail = op == "details";
    evidenceFields(
        ssrsSelection,
        detail
            ? new[] { "profile", "captureId", "ordinal" }
            : new[] { "profile", "captureId", "startOrdinal", "pageSize" }
    );
    if (evidenceString(ssrsSelection, "profile") != (detail ? "capturedReport" : "capturedReports"))
        throw fault("INVALID_REQUEST", "Report queries/details require an immutable captured selection.");
    string captureId = guid(evidenceString(ssrsSelection, "captureId"));
    long start = ssrsLong(ssrsSelection, detail ? "ordinal" : "startOrdinal", 1);
    int pageSize = detail ? 1 : evidenceInt(ssrsSelection, "pageSize", 1);
    evidenceLock("capture", captureId, false, () =>
    {
        var ready = evidenceReady("capture", captureId);
        long count = Int64.Parse(
            ready.Value<string>("rowCount"),
            System.Globalization.CultureInfo.InvariantCulture
        );
        evidencePart(captureId, "dataset-jsonl", ready);
        var indexPath = evidencePath("capture", captureId, "index.bin");
        if (
            size(indexPath) != ready.Value<long>("indexByteLength")
            || hashFile(indexPath) != ready.Value<string>("indexSha256")
        )
            throw fault("INTEGRITY", "Captured index is missing or changed.");
        if (detail && start > count)
            throw fault("NOT_FOUND", "The exact capture ordinal does not exist.");
        var records = new Newtonsoft.Json.Linq.JArray();
        if (start <= count)
            owned(
                () => native.File.OpenRead(evidencePath("capture", captureId, "index.bin")),
                indexStream =>
                    owned(
                        () => native.File.OpenRead(evidencePath("capture", captureId, "data.jsonl")),
                        dataStream =>
                        {
                            using (
                                var index = new System.IO.BinaryReader(
                                    (System.IO.Stream)indexStream,
                                    System.Text.Encoding.UTF8,
                                    true
                                )
                            )
                            {
                                ((System.IO.Stream)indexStream).Position = checked((start - 1) * 8);
                                ((System.IO.Stream)dataStream).Position = index.ReadInt64();
                                using (
                                    var reader = new System.IO.StreamReader(
                                        (System.IO.Stream)dataStream,
                                        new System.Text.UTF8Encoding(false, true),
                                        false,
                                        1024,
                                        true
                                    )
                                )
                                    for (
                                        int returned = 0;
                                        returned < pageSize && start + returned <= count;
                                        returned++
                                    )
                                    {
                                        string line = reader.ReadLine();
                                        if (line == null)
                                            throw fault(
                                                "INTEGRITY",
                                                "Captured report index exceeds retained content."
                                            );
                                        var record = evidenceReadRecord(line);
                                        if (
                                            record.Value<string>("ordinal")
                                            != (start + returned).ToString(
                                                System.Globalization.CultureInfo.InvariantCulture
                                            )
                                        )
                                            throw fault(
                                                "INTEGRITY",
                                                "Captured report ordinal differs from its index."
                                            );
                                        records.Add(record);
                                    }
                            }
                        }
                    )
            );
        var tables = new Newtonsoft.Json.Linq.JArray();
        var columns = new Newtonsoft.Json.Linq.JArray();
        var cells = new Newtonsoft.Json.Linq.JArray();
        foreach (var record in records.OfType<Newtonsoft.Json.Linq.JObject>())
        foreach (string name in new[] { "tables", "columns", "cells" })
        {
            var target =
                name == "tables" ? tables
                : name == "columns" ? columns
                : cells;
            foreach (
                var child in ((Newtonsoft.Json.Linq.JArray)record[name]).OfType<Newtonsoft.Json.Linq.JObject>()
            )
            {
                child["ordinal"] = record["ordinal"].DeepClone();
                target.Add(child.DeepClone());
            }
            record.Remove(name);
        }
        long next = records.Count == 0 ? start : checked(start + records.Count);
        respond(
            new
            {
                captureId,
                sourceContract = ssrsContract,
                records,
                tables,
                columns,
                cells,
                nextOrdinal = next <= count
                    ? next.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : null,
                hasMore = next <= count,
                pageComplete = next > count,
                selectionComplete = true,
                coverage = ready["coverage"].DeepClone(),
            }
        );
    });
    return;
}
