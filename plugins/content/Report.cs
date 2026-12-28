if (op.StartsWith("content.", StringComparison.Ordinal))
{
    string reportId = required("reportId");
    ownedId(reportId);
    bool reportBegin = op == "content.search" || op == "content.relationships";
    if (reportBegin && a["fields"] is Newtonsoft.Json.Linq.JArray fieldRows)
    {
        // ferry/2 transports scalar collections as Value rows, including one row.
        var normalized = new Newtonsoft.Json.Linq.JArray();
        foreach (var field in fieldRows)
        {
            var value =
                field.Type == Newtonsoft.Json.Linq.JTokenType.String ? field
                : field is Newtonsoft.Json.Linq.JObject
                && ((Newtonsoft.Json.Linq.JObject)field).Properties().Count() == 1
                    ? field["value"]
                : null;
            if (value?.Type != Newtonsoft.Json.Linq.JTokenType.String)
                throw ferryError("INVALID_REQUEST", "Field selections must be scalar string Value rows.");
            normalized.Add(value.DeepClone());
        }
        a["fields"] = normalized;
    }
    var reportFacts = (Newtonsoft.Json.Linq.JObject)a.DeepClone();
    reportFacts.Remove("pageSize");
    reportFacts.Remove("cursor");
    reportFacts["operation"] = op;
    if (reportBegin)
    {
        if (
            a.Value<string>("selectionMode") != "explicit"
            && a.Value<string>("selectionMode") != "all-readable"
        )
            throw ferryError(
                "INVALID_REQUEST",
                "Native reports require explicit or all-readable selectionMode."
            );
        if ((a.Value<int?>("pageSize") ?? 0) < 1)
            throw ferryError("INVALID_REQUEST", "A positive result pageSize is required.");
        if (op == "content.search")
        {
            var fields = a["fields"] as Newtonsoft.Json.Linq.JArray;
            if (
                a["query"]?.Type != Newtonsoft.Json.Linq.JTokenType.String
                || String.IsNullOrEmpty(a.Value<string>("query"))
                || a["caseSensitive"]?.Type != Newtonsoft.Json.Linq.JTokenType.Boolean
                || fields == null
                || fields.Any(field =>
                    field.Type != Newtonsoft.Json.Linq.JTokenType.String
                    || !contentAllowedFields.Contains((string)field)
                )
                || fields.Values<string>().Distinct(StringComparer.Ordinal).Count() != fields.Count
            )
                throw ferryError(
                    "INVALID_REQUEST",
                    "Search requires a nonempty literal query, Boolean caseSensitive and unique allowed fields."
                );
        }
        else if (a.Value<string>("mode") != "lexical")
            throw ferryError("INVALID_REQUEST", "The supported relationship mode is lexical.");
    }
    int reportWork = a.Value<int?>("maxCharacters") ?? 0,
        reportMaxResults = a.Value<int?>("maxResults") ?? 0;
    string reportAdvanceId = a.Value<string>("advanceId");
    if (
        op == "content.advance"
        && (reportWork < 1 || reportMaxResults < 1 || String.IsNullOrEmpty(reportAdvanceId))
    )
        throw ferryError(
            "INVALID_REQUEST",
            "Advance requires advanceId and positive maxCharacters/maxResults work controls."
        );
    if (op == "content.advance")
        ownedId(reportAdvanceId);
    // Admission validation and native selection must finish before creating owned state.
    var admittedSelection = reportBegin && !exists(reportId, "intent.json") ? contentSelect(a) : null;
    withOwned(reportId, reportBegin, () =>
    {
        if (reportBegin && exists(reportId, "intent.json"))
        {
            if (
                !Newtonsoft.Json.Linq.JToken.DeepEquals(
                    loadOwned(reportId, "intent.json")["facts"],
                    reportFacts
                )
            )
                throw ferryError("CONFLICT", "Report ID is bound to different immutable facts.");
            if (!exists(reportId, "report.json"))
                throw ferryError(
                    "REPORT_INCOMPLETE",
                    "Report admission was interrupted. Preserve the report ID."
                );
        }
        else if (reportBegin)
        {
            var selection = admittedSelection;
            createIntent(reportId, reportFacts);
            saveOwned(
                reportId,
                "report.json",
                new Newtonsoft.Json.Linq.JObject
                {
                    ["facts"] = reportFacts,
                    ["selection"] = selection,
                    ["phase"] = selection.Count == 0 ? "ready" : "scanning",
                    ["allComplete"] = true,
                    ["sourceIndex"] = 0,
                    ["documentIndex"] = 0,
                    ["offset"] = 0,
                    ["segmentCount"] = 0,
                    ["eventCount"] = "0",
                    ["version"] = 0,
                    ["startedAt"] = DateTime.UtcNow.ToString("o"),
                    ["advances"] = new Newtonsoft.Json.Linq.JArray(),
                    ["segmentEventCounts"] = new Newtonsoft.Json.Linq.JArray(),
                }
            );
        }
        if (!exists(reportId, "report.json"))
            throw ferryError("NOT_FOUND", "Owned native report does not exist.");
        Newtonsoft.Json.Linq.JObject state;
        try
        {
            state = loadOwned(reportId, "report.json");
        }
        catch
        {
            // The journal contains the complete next checkpoint. A torn checkpoint
            // write can be repaired without reacquiring or appending source results.
            if (!exists(reportId, "report-pending.json"))
                throw;
            var prepared = loadOwned(reportId, "report-pending.json");
            var recovered = prepared["nextState"] as Newtonsoft.Json.Linq.JObject;
            if (
                recovered == null
                || !Newtonsoft.Json.Linq.JToken.DeepEquals(
                    recovered["facts"],
                    loadOwned(reportId, "intent.json")["facts"]
                )
                || prepared.Value<long>("baseVersion") < 0
                || recovered.Value<long>("version") != checked(prepared.Value<long>("baseVersion") + 1)
                || prepared.Value<int>("segmentIndex") < 0
                || recovered.Value<int>("segmentCount") != checked(prepared.Value<int>("segmentIndex") + 1)
            )
                throw ferryError("INTEGRITY", "Retained report transition cannot repair this checkpoint.");
            state = recovered;
        }
        Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> publicStatus =
            current => new Newtonsoft.Json.Linq.JObject
            {
                ["reportId"] = ownedId(reportId).ToString("D"),
                ["phase"] = current["phase"],
                ["scanComplete"] = current.Value<string>("phase") == "ready",
                ["complete"] = current.Value<string>("phase") == "ready" && current.Value<bool>("allComplete"),
                ["selectedCount"] = current["selection"]
                    .Count()
                    .ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["scannedCount"] = current
                    .Value<int>("sourceIndex")
                    .ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["eventCount"] = current["eventCount"],
                ["version"] = current
                    .Value<long>("version")
                    .ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["startedAt"] = current["startedAt"],
                ["consistency"] = "independent native source captures; no transaction-wide snapshot",
                ["allocation"] =
                    "one native definition and its documents/tokens can allocate a whole source; result segments are bounded by caller advance controls",
            };
        // A prepared segment owns both its deterministic output leaf and next checkpoint.
        // Reconcile those same identities after a torn write; never append a second copy.
        Action settle = () =>
        {
            if (!exists(reportId, "report-pending.json"))
                return;
            var pending = loadOwned(reportId, "report-pending.json");
            long version = state.Value<long>("version"),
                baseVersion = pending.Value<long>("baseVersion");
            var next = (Newtonsoft.Json.Linq.JObject)pending["nextState"];
            if (version != baseVersion && version != next.Value<long>("version"))
                throw ferryError("INTEGRITY", "Report checkpoint is outside its retained pending transition.");
            string leaf =
                "report-segment-"
                + pending.Value<int>("segmentIndex").ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ".json";
            saveOwned(reportId, leaf, (Newtonsoft.Json.Linq.JObject)pending["segment"]);
            saveOwned(reportId, "report.json", next);
            state = next;
            saveOwned(
                reportId,
                "report-advance-" + ownedId(pending.Value<string>("advanceId")).ToString("N") + ".json",
                new Newtonsoft.Json.Linq.JObject
                {
                    ["facts"] = pending["advanceFacts"].DeepClone(),
                    ["version"] = next["version"],
                }
            );
            Sandbox.IO.File.Delete(ownedPath(reportId, "report-pending.json"));
        };
        if (op != "content.close")
            settle();
        if (op == "content.close")
        {
            state["phase"] = "closing";
            saveOwned(reportId, "report.json", state);
            var errors = new Newtonsoft.Json.Linq.JArray();
            var leaves = new System.Collections.Generic.List<string>
            {
                "report-source.json",
                "report-pending.json",
            };
            for (int index = 0; index < state.Value<int>("segmentCount"); index++)
                leaves.Add(
                    "report-segment-"
                        + index.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + ".json"
                );
            foreach (string advance in state["advances"].Values<string>())
                leaves.Add("report-advance-" + ownedId(advance).ToString("N") + ".json");
            if (exists(reportId, "report-pending.json"))
                try
                {
                    var pending = loadOwned(reportId, "report-pending.json");
                    leaves.Add(
                        "report-segment-"
                            + pending
                                .Value<int>("segmentIndex")
                                .ToString(System.Globalization.CultureInfo.InvariantCulture)
                            + ".json"
                    );
                    leaves.Add(
                        "report-advance-" + ownedId(pending.Value<string>("advanceId")).ToString("N") + ".json"
                    );
                }
                catch
                { /* Known pending leaf can be removed; unrecognized remaining leaves are preserved below. */
                }
            foreach (string leaf in leaves)
                try
                {
                    if (exists(reportId, leaf))
                        Sandbox.IO.File.Delete(ownedPath(reportId, leaf));
                    if (exists(reportId, leaf))
                        throw ferryError("CLEANUP_PENDING", "Owned report leaf remains.");
                }
                catch (Exception failure)
                {
                    errors.Add(
                        new Newtonsoft.Json.Linq.JObject { ["leaf"] = leaf, ["message"] = failure.Message }
                    );
                }
            try
            {
                foreach (var file in Sandbox.IO.Directory.GetFiles(ownedPath(reportId, "")))
                {
                    string leaf = file.Subpath.Replace('\\', '/').Split('/').Last();
                    if (leaf != "intent.json" && leaf != "writer.lock" && leaf != "report.json")
                        errors.Add(
                            new Newtonsoft.Json.Linq.JObject
                            {
                                ["leaf"] = leaf,
                                ["message"] = "Unrecognized or remaining leaf preserved",
                            }
                        );
                }
                if (Sandbox.IO.Directory.GetDirectories(ownedPath(reportId, "")).Length != 0)
                    errors.Add(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["message"] = "Unrecognized child directory preserved",
                        }
                    );
            }
            catch (Exception failure)
            {
                errors.Add(new Newtonsoft.Json.Linq.JObject { ["message"] = failure.Message });
            }
            state["phase"] = errors.Count == 0 ? "closed" : "closing";
            saveOwned(reportId, "report.json", state);
            respond(
                new
                {
                    reportId,
                    closed = errors.Count == 0,
                    cleanupPending = errors.Count != 0,
                    cleanupErrors = errors,
                }
            );
            return;
        }
        if (state.Value<string>("phase") == "closed" || state.Value<string>("phase") == "closing")
            throw ferryError("REPORT_CLOSED", "Report is closed or closing; retain its identity for cleanup.");
        if (op == "content.advance")
        {
            var advanceFacts = new Newtonsoft.Json.Linq.JObject
            {
                ["maxCharacters"] = reportWork,
                ["maxResults"] = reportMaxResults,
            };
            string receiptLeaf = "report-advance-" + ownedId(reportAdvanceId).ToString("N") + ".json";
            if (exists(reportId, receiptLeaf))
            {
                if (
                    !Newtonsoft.Json.Linq.JToken.DeepEquals(
                        loadOwned(reportId, receiptLeaf)["facts"],
                        advanceFacts
                    )
                )
                    throw ferryError("CONFLICT", "Advance ID has different work controls.");
                respond(publicStatus(state));
                return;
            }
            if (state.Value<string>("phase") == "ready")
            {
                respond(publicStatus(state));
                return;
            }
            var selection = (Newtonsoft.Json.Linq.JArray)state["selection"];
            var events = new Newtonsoft.Json.Linq.JArray();
            var next = (Newtonsoft.Json.Linq.JObject)state.DeepClone();
            int work = 0;
            int sourceIndex = next.Value<int>("sourceIndex");
            Action<string, Newtonsoft.Json.Linq.JObject> emit = (table, row) =>
                events.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["table"] = table,
                        ["sourceIndex"] = sourceIndex,
                        ["row"] = row,
                    }
                );
            bool relationships = state["facts"].Value<string>("operation") == "content.relationships";
            // One advance continues into the next source while the caller's work and result budgets remain.
            // The caller's controls bound each advance; there is no separate source count.
            while (true)
            {
                sourceIndex = next.Value<int>("sourceIndex");
                var selected = (Newtonsoft.Json.Linq.JObject)selection[sourceIndex];
                Newtonsoft.Json.Linq.JObject sourceData = null;
                if (exists(reportId, "report-source.json"))
                {
                    var retained = loadOwned(reportId, "report-source.json");
                    if (retained.Value<int>("sourceIndex") == sourceIndex)
                        sourceData = retained;
                }
                if (sourceData == null)
                {
                    try
                    {
                        // A provider may read the sources still to acquire in one batch; it sees the selection and this index.
                        contentSelection = selection;
                        contentSelectionIndex = sourceIndex;
                        sourceData = contentAcquire(selected, (Newtonsoft.Json.Linq.JObject)state["facts"]);
                        sourceData["sourceIndex"] = sourceIndex;
                        foreach (
                            var document in sourceData["documents"]
                                .OfType<Newtonsoft.Json.Linq.JObject>()
                                .Where(doc => doc["text"] != null)
                        )
                        {
                            if (relationships)
                            {
                                try
                                {
                                    document["tokens"] = contentTokens(document.Value<string>("text"));
                                    if (document.Value<string>("representation") == "code")
                                        document["path"] = document["field"];
                                }
                                catch (Exception failure)
                                {
                                    document["scanError"] = failure.Message;
                                    document["scanStatus"] =
                                        (failure.Data["Ferry.v1.Code"] as string)
                                        == "UNSUPPORTED_REPRESENTATION"
                                            ? "unsupported"
                                            : "failed";
                                }
                            }
                            else if (state["facts"].Value<bool>("caseSensitive") == false)
                                document["foldedText"] = contentFold(document.Value<string>("text"));
                        }
                        saveOwned(reportId, "report-source.json", sourceData);
                    }
                    catch (Exception failure)
                    {
                        // The failed outcome names its selected source, so a consumer can show which one failed.
                        // Only its scalar identity fields are kept. An outcome is a scalar record, so nested selection lists are dropped.
                        var failed = (Newtonsoft.Json.Linq.JObject)selected.DeepClone();
                        foreach (
                            var nestedSelection in failed
                                .Properties()
                                .Where(property => property.Value is Newtonsoft.Json.Linq.JContainer)
                                .ToArray()
                        )
                            nestedSelection.Remove();
                        failed["status"] = "failed";
                        failed["errorCode"] = failure.Data["Ferry.v1.Code"] as string ?? "CONTENT_ERROR";
                        failed["message"] = failure.Message;
                        sourceData = new Newtonsoft.Json.Linq.JObject
                        {
                            ["sourceIndex"] = sourceIndex,
                            ["documents"] = new Newtonsoft.Json.Linq.JArray(),
                            ["outcomes"] = new Newtonsoft.Json.Linq.JArray(failed),
                        };
                        saveOwned(reportId, "report-source.json", sourceData);
                    }
                }
                if (next.Value<int?>("outcomesSource") != sourceIndex)
                {
                    next["outcomesSource"] = sourceIndex;
                    next["outcomeIndex"] = 0;
                }
                var docs = (Newtonsoft.Json.Linq.JArray)sourceData["documents"];
                var acquisitionOutcomes = (Newtonsoft.Json.Linq.JArray)sourceData["outcomes"];
                while (
                    next.Value<int>("outcomeIndex") < acquisitionOutcomes.Count
                    && events.Count < reportMaxResults
                    && work < reportWork
                )
                {
                    var outcome = (Newtonsoft.Json.Linq.JObject)
                        acquisitionOutcomes[next.Value<int>("outcomeIndex")];
                    emit("outcomes", (Newtonsoft.Json.Linq.JObject)outcome.DeepClone());
                    if (outcome.Value<string>("status") != "completed")
                        next["allComplete"] = false;
                    next["outcomeIndex"] = next.Value<int>("outcomeIndex") + 1;
                    work++;
                }
                while (
                    next.Value<int>("outcomeIndex") == acquisitionOutcomes.Count
                    && next.Value<int>("documentIndex") < docs.Count
                    && work < reportWork
                    && events.Count < reportMaxResults
                )
                {
                    int docIndex = next.Value<int>("documentIndex"),
                        offset = next.Value<int>("offset");
                    var document = (Newtonsoft.Json.Linq.JObject)docs[docIndex];
                    bool done = next.Value<bool?>("coveragePending") == true;
                    if (done)
                    {
                        // Emit deferred coverage without repeating the completed document.
                    }
                    else if (document["edge"] is Newtonsoft.Json.Linq.JObject declared)
                    {
                        emit("edges", (Newtonsoft.Json.Linq.JObject)declared.DeepClone());
                        done = true;
                        work++;
                    }
                    else if (document["scanError"] != null)
                    {
                        var outcome = (Newtonsoft.Json.Linq.JObject)document["identity"].DeepClone();
                        outcome["representation"] = document["representation"];
                        outcome["status"] = document["scanStatus"];
                        outcome["message"] = document["scanError"];
                        emit("outcomes", outcome);
                        next["allComplete"] = false;
                        done = true;
                        work++;
                    }
                    else if (relationships)
                    {
                        var tokens = (Newtonsoft.Json.Linq.JArray)document["tokens"];
                        string text = document.Value<string>("text");
                        int position = next.Value<int?>("characterOffset") ?? 0;
                        int windowEnd = (int)Math.Min((long)text.Length, (long)position + reportWork - work);
                        while (
                            offset < tokens.Count
                            && tokens[offset].Value<int>("offset") < windowEnd
                            && events.Count < reportMaxResults
                        )
                        {
                            int end = tokens[offset].Value<int>("offset") + 1;
                            var edge = contentEdge(document, offset);
                            if (edge != null)
                                emit("edges", edge);
                            offset++;
                            work += end - position;
                            position = end;
                        }
                        if (events.Count < reportMaxResults || offset == tokens.Count)
                        {
                            work += windowEnd - position;
                            position = windowEnd;
                        }
                        next["characterOffset"] = position;
                        next["offset"] = offset;
                        done = position == text.Length && offset == tokens.Count;
                    }
                    else
                    {
                        string text = document.Value<string>("text"),
                            query = state["facts"].Value<string>("query");
                        bool sensitive = state["facts"].Value<bool>("caseSensitive");
                        string haystack = sensitive ? text : document.Value<string>("foldedText"),
                            needle = sensitive ? query : contentFold(query);
                        while (offset < text.Length && work < reportWork && events.Count < reportMaxResults)
                        {
                            int allowed = reportWork - work,
                                window =
                                    (int)
                                        Math.Min((long)text.Length - offset, (long)allowed + needle.Length - 1);
                            int found = haystack.IndexOf(needle, offset, window, StringComparison.Ordinal);
                            if (found < 0)
                            {
                                int consumed = Math.Min(allowed, text.Length - offset);
                                offset += consumed;
                                work += consumed;
                                break;
                            }
                            if (found - offset >= allowed)
                            {
                                offset += allowed;
                                work += allowed;
                                break;
                            }
                            int end = found + needle.Length;
                            bool split =
                                found > 0
                                    && Char.IsLowSurrogate(text[found])
                                    && Char.IsHighSurrogate(text[found - 1])
                                || end < text.Length
                                    && end > 0
                                    && Char.IsLowSurrogate(text[end])
                                    && Char.IsHighSurrogate(text[end - 1]);
                            if (split)
                            {
                                work += found - offset + 1;
                                offset = found + 1;
                                continue;
                            }
                            var hit = (Newtonsoft.Json.Linq.JObject)document["identity"].DeepClone();
                            hit["representation"] = document["representation"];
                            hit["field"] = document["field"];
                            hit["length"] = needle.Length;
                            hit["provenance"] = document["provenance"]?.DeepClone();
                            contentPosition(hit, text, found);
                            int lineStart = found;
                            while (lineStart > 0 && text[lineStart - 1] != '\r' && text[lineStart - 1] != '\n')
                                lineStart--;
                            int lineEnd = end;
                            while (lineEnd < text.Length && text[lineEnd] != '\r' && text[lineEnd] != '\n')
                                lineEnd++;
                            hit["excerpt"] = text.Substring(lineStart, lineEnd - lineStart);
                            emit("hits", hit);
                            work += end - offset;
                            offset = end;
                        }
                        next["offset"] = offset;
                        done = offset >= text.Length;
                    }
                    if (done)
                    {
                        if (events.Count == reportMaxResults)
                        {
                            next["coveragePending"] = true;
                            break;
                        }
                        var coverage = (Newtonsoft.Json.Linq.JObject)document["identity"].DeepClone();
                        coverage["representation"] = document["representation"];
                        if (document["field"] != null)
                            coverage["field"] = document["field"];
                        coverage["status"] = document["scanStatus"]
                            ?? new Newtonsoft.Json.Linq.JValue("completed");
                        coverage["provenance"] = document["provenance"]?.DeepClone();
                        emit("coverage", coverage);
                        next["documentIndex"] = docIndex + 1;
                        next["offset"] = 0;
                        next.Remove("characterOffset");
                        next.Remove("coveragePending");
                    }
                }
                bool sourceDone =
                    next.Value<int>("outcomeIndex") == acquisitionOutcomes.Count
                    && next.Value<int>("documentIndex") == docs.Count;
                if (sourceDone)
                {
                    next["sourceIndex"] = sourceIndex + 1;
                    next["documentIndex"] = 0;
                    next["offset"] = 0;
                    if (sourceIndex + 1 == selection.Count)
                        next["phase"] = "ready";
                }
                if (
                    !sourceDone
                    || next.Value<string>("phase") == "ready"
                    || work >= reportWork
                    || events.Count >= reportMaxResults
                )
                    break;
            }
            if (next["segmentEventCounts"] is Newtonsoft.Json.Linq.JArray segmentCounts)
                segmentCounts.Add(events.Count);
            int segmentIndex = state.Value<int>("segmentCount");
            next["segmentCount"] = checked(segmentIndex + 1);
            next["version"] = checked(state.Value<long>("version") + 1);
            next["eventCount"] = checked(
                Int64.Parse(
                    state.Value<string>("eventCount"),
                    System.Globalization.CultureInfo.InvariantCulture
                ) + events.Count
            ).ToString(System.Globalization.CultureInfo.InvariantCulture);
            ((Newtonsoft.Json.Linq.JArray)next["advances"]).Add(reportAdvanceId);
            saveOwned(
                reportId,
                "report-pending.json",
                new Newtonsoft.Json.Linq.JObject
                {
                    ["baseVersion"] = state["version"],
                    ["segmentIndex"] = segmentIndex,
                    ["segment"] = new Newtonsoft.Json.Linq.JObject { ["events"] = events },
                    ["nextState"] = next,
                    ["advanceId"] = reportAdvanceId,
                    ["advanceFacts"] = advanceFacts,
                }
            );
            settle();
        }
        if (op == "content.page")
        {
            int pageSize = a.Value<int?>("pageSize") ?? 0;
            long skip = 0;
            if (pageSize < 1)
                throw ferryError("INVALID_REQUEST", "A positive report pageSize is required.");
            string cursor = a.Value<string>("cursor"),
                basis = digest(state["facts"]);
            if (cursor != null)
            {
                var parts = cursor.Split(':');
                if (
                    parts.Length != 3
                    || parts[0] != "r1"
                    || parts[2] != basis
                    || !Int64.TryParse(
                        parts[1],
                        System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out skip
                    )
                    || skip < 0
                )
                    throw ferryError("INVALID_REQUEST", "Report cursor belongs to another report.");
            }
            var allowed = new System.Collections.Generic.Dictionary<int, bool>();
            bool accessChanged = false;
            Func<int, bool> accessible = index =>
            {
                bool result;
                if (allowed.TryGetValue(index, out result))
                    return result;
                try
                {
                    contentCheck((Newtonsoft.Json.Linq.JObject)state["selection"][index]);
                    result = true;
                }
                catch
                {
                    result = false;
                    accessChanged = true;
                }
                allowed[index] = result;
                return result;
            };
            var output = publicStatus(state);
            foreach (string table in new[] { "hits", "edges", "coverage", "outcomes" })
                output[table] = new Newtonsoft.Json.Linq.JArray();
            long seen = 0,
                nextOffset = skip;
            int delivered = 0;
            // Recorded segment sizes let a page skip earlier segments without reading them.
            var knownCounts = state["segmentEventCounts"] as Newtonsoft.Json.Linq.JArray;
            for (int segment = 0; segment < state.Value<int>("segmentCount") && delivered < pageSize; segment++)
            {
                if (
                    knownCounts != null
                    && segment < knownCounts.Count
                    && seen + (long)knownCounts[segment] <= skip
                )
                {
                    seen += (long)knownCounts[segment];
                    continue;
                }
                foreach (
                    var item in loadOwned(
                        reportId,
                        "report-segment-"
                            + segment.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            + ".json"
                    )["events"]
                )
                {
                    if (seen++ < skip)
                        continue;
                    nextOffset = seen;
                    if (accessible(item.Value<int>("sourceIndex")))
                    {
                        ((Newtonsoft.Json.Linq.JArray)output[item.Value<string>("table")]).Add(
                            item["row"].DeepClone()
                        );
                        delivered++;
                    }
                    if (delivered == pageSize)
                        break;
                }
            }
            long total = Int64.Parse(
                state.Value<string>("eventCount"),
                System.Globalization.CultureInfo.InvariantCulture
            );
            if (skip > total)
                throw ferryError("INVALID_REQUEST", "Report cursor is beyond the retained result.");
            output["pageComplete"] = nextOffset == total;
            output["nextCursor"] =
                nextOffset < total
                    ? "r1:"
                        + nextOffset.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + ":"
                        + basis
                    : null;
            if (accessChanged)
            {
                output["complete"] = false;
                output["accessChanged"] = true;
                ((Newtonsoft.Json.Linq.JArray)output["outcomes"]).Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["status"] = "incomplete",
                        ["reason"] = "Current native access changed; affected retained records omitted",
                    }
                );
            }
            // DataTables pad heterogeneous rows with DBNull and cannot distinguish
            // an absent field from an explicit null. Preserve exact field presence
            // in joined scalar records; null object branches are omitted in transit.
            var recordFields = new Newtonsoft.Json.Linq.JArray();
            foreach (string table in new[] { "hits", "edges", "coverage", "outcomes" })
            {
                var records = (Newtonsoft.Json.Linq.JArray)output[table];
                for (int rowIndex = 0; rowIndex < records.Count; rowIndex++)
                {
                    Action<Newtonsoft.Json.Linq.JObject, string> describe = null;
                    describe = (record, path) =>
                    {
                        foreach (var property in record.Properties().ToArray())
                        {
                            string name =
                                property.Name.Length == 0
                                    ? ""
                                    : Char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);
                            string fieldPath = path + "/" + name.Replace("~", "~0").Replace("/", "~1");
                            string kind =
                                property.Value.Type == Newtonsoft.Json.Linq.JTokenType.Null ? "null"
                                : property.Value is Newtonsoft.Json.Linq.JObject ? "object"
                                : "scalar";
                            recordFields.Add(
                                new Newtonsoft.Json.Linq.JObject
                                {
                                    ["table"] = table,
                                    ["rowIndex"] = rowIndex,
                                    ["path"] = fieldPath,
                                    ["kind"] = kind,
                                }
                            );
                            if (kind == "object")
                                describe((Newtonsoft.Json.Linq.JObject)property.Value, fieldPath);
                            else if (kind == "null")
                                property.Remove();
                        }
                    };
                    describe((Newtonsoft.Json.Linq.JObject)records[rowIndex], "");
                }
            }
            output["recordFields"] = recordFields;
            respond(output);
            return;
        }
        respond(publicStatus(state));
    });
    return;
}
