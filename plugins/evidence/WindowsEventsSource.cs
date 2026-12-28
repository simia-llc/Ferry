void evidenceWindowsPlatform()
{
    if (Environment.OSVersion.Platform != PlatformID.Win32NT)
        throw fault(
            "UNSUPPORTED_PLATFORM",
            "Live local Windows Event Logs are unavailable on this Epicor host."
        );
}
void evidenceSources()
{
    evidenceWindowsPlatform();
    var channels = new Newtonsoft.Json.Linq.JArray();
    using (var session = new System.Diagnostics.Eventing.Reader.EventLogSession())
        foreach (var name in session.GetLogNames().OrderBy(value => value, StringComparer.Ordinal))
            channels.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["channel"] = name,
                    ["sourceHost"] = Environment.MachineName,
                    ["readAuthority"] = "not tested by channel enumeration",
                }
            );
    respond(
        new
        {
            channels,
            platform = Environment.OSVersion.Platform.ToString(),
            sourceHost = Environment.MachineName,
            authority = "Epicor Function access plus Windows process identity channel permissions; enumeration does not grant read",
            representation = "native EventRecord.ToXml and separate rendered message; not original EVTX bytes",
            continuation = "query-bound native bookmarks; native seek supports Admin/Operational channels; unsupported channel seeks fail explicitly",
        }
    );
}
Newtonsoft.Json.Linq.JObject evidenceWindowsCriteria(Newtonsoft.Json.Linq.JObject selection)
{
    var criteria = (Newtonsoft.Json.Linq.JObject)selection.DeepClone();
    foreach (string key in new[] { "pageSize", "bookmark", "binding", "allEvents" })
        criteria.Remove(key);
    return criteria;
}
System.Diagnostics.Eventing.Reader.EventLogQuery evidenceWindowsQuery(Newtonsoft.Json.Linq.JObject selection)
{
    evidenceFields(
        selection,
        "channel",
        "from",
        "to",
        "eventId",
        "level",
        "reverse",
        "provider",
        "text",
        "pageSize",
        "bookmark",
        "binding",
        "allEvents"
    );
    evidenceFlag(selection, "reverse");
    evidenceFlag(selection, "allEvents");
    evidenceWindowsPlatform();
    string channel = evidenceString(selection, "channel");
    if (channel.Any(Char.IsControl))
        throw fault("INVALID_REQUEST", "Windows channel names cannot contain control characters.");
    var predicates = new System.Collections.Generic.List<string>();
    DateTimeOffset? from = null,
        to = null;
    foreach (string field in new[] { "from", "to" })
        if (selection[field] != null && selection[field].Type != Newtonsoft.Json.Linq.JTokenType.Null)
        {
            string value = evidenceString(selection, field);
            DateTimeOffset time;
            if (
                !evidenceExplicitOffset(value)
                || !DateTimeOffset.TryParse(
                    value,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out time
                )
            )
                throw fault("INVALID_REQUEST", "Windows time predicates require explicit-offset timestamps.");
            if (field == "from")
                from = time;
            else
                to = time;
            predicates.Add(
                "TimeCreated[@SystemTime "
                    + (field == "from" ? ">=" : "<=")
                    + " '"
                    + time.UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture)
                    + "']"
            );
        }
    if (from.HasValue && to.HasValue && to < from)
        throw fault("INVALID_REQUEST", "The selected Windows time interval is inverted.");
    if (selection["eventId"] != null && selection["eventId"].Type != Newtonsoft.Json.Linq.JTokenType.Null)
        predicates.Add(
            "EventID="
                + evidenceInt(selection, "eventId", 0)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture)
        );
    if (selection["level"] != null && selection["level"].Type != Newtonsoft.Json.Linq.JTokenType.Null)
    {
        int level = evidenceInt(selection, "level", 0);
        if (level > Byte.MaxValue)
            throw fault("INVALID_REQUEST", "Windows event Level uses an unsigned byte representation.");
        predicates.Add("Level=" + level.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    string xpath = predicates.Count == 0 ? "*" : "*[System[" + String.Join(" and ", predicates) + "]]";
    return new System.Diagnostics.Eventing.Reader.EventLogQuery(
        channel,
        System.Diagnostics.Eventing.Reader.PathType.LogName,
        xpath
    )
    {
        ReverseDirection = selection.Value<bool?>("reverse") == true,
    };
}
void evidenceAuthorizeSelection(Newtonsoft.Json.Linq.JObject selection)
{
    // Reading one event proves the caller can open the channel with this query; the event itself is discarded.
    using (var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(evidenceWindowsQuery(selection)))
    using (var record = reader.ReadEvent()) { }
}
Newtonsoft.Json.Linq.JObject evidenceWindowsRecord(
    System.Diagnostics.Eventing.Reader.EventRecord record,
    string channel
)
{
    string xml = record.ToXml(),
        message = null,
        messageStatus = "available",
        messageError = null;
    try
    {
        message = record.FormatDescription();
        if (String.IsNullOrEmpty(message))
            messageStatus = "not-recorded";
    }
    catch (System.Diagnostics.Eventing.Reader.EventLogException error)
    {
        messageStatus = "formatting-unavailable";
        messageError = error.Message;
    }
    return new Newtonsoft.Json.Linq.JObject
    {
        ["channel"] = channel,
        ["sourceHost"] = Environment.MachineName,
        ["recordedComputer"] = record.MachineName,
        ["recordId"] = record.RecordId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["eventId"] = record.Id,
        ["provider"] = record.ProviderName,
        ["timeCreatedText"] = record.TimeCreated?.ToString(
            "o",
            System.Globalization.CultureInfo.InvariantCulture
        ),
        ["timeSemantics"] = "native ToXml SystemTime is retained; TimeCreated preserves native DateTime kind",
        ["xml"] = xml,
        ["recordHash"] = sha(System.Text.Encoding.UTF8.GetBytes(xml)),
        ["message"] = message,
        ["messageStatus"] = messageStatus,
        ["messageError"] = messageError,
        ["representation"] = "native EventRecord.ToXml; not EVTX bytes",
    };
}
Newtonsoft.Json.Linq.JObject evidenceWindowsRead(
    Newtonsoft.Json.Linq.JObject selection,
    Action<Newtonsoft.Json.Linq.JObject> emit,
    bool all
)
{
    int pageSize = all ? 1 : evidenceInt(selection, "pageSize", 1);
    string channel = evidenceString(selection, "channel"),
        binding = digest(evidenceWindowsCriteria(selection));
    string bookmark = selection.Value<string>("bookmark"),
        lastBookmark = null;
    long scanned = 0,
        emitted = 0;
    bool more = false;
    if (bookmark != null && selection.Value<string>("binding") != binding)
        throw fault("CONFLICT", "Windows continuation is bound to a different source/query.");
    using (var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(evidenceWindowsQuery(selection)))
    {
        if (bookmark != null)
            reader.Seek(new System.Diagnostics.Eventing.Reader.EventBookmark(bookmark), 1); // Continue after the last emitted event.
        while (true)
        {
            using (var record = reader.ReadEvent())
            {
                if (record == null)
                    break;
                scanned = checked(scanned + 1);
                if (
                    selection["provider"] != null
                    && selection["provider"].Type != Newtonsoft.Json.Linq.JTokenType.Null
                    && record.ProviderName != evidenceString(selection, "provider", true)
                )
                    continue;
                var item = evidenceWindowsRecord(record, channel);
                string text = selection.Value<string>("text");
                if (
                    text != null
                    && item.Value<string>("xml").IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0
                    && (item.Value<string>("message") ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase)
                        < 0
                )
                    continue;
                if (!all && emitted == pageSize)
                {
                    more = true;
                    break;
                }
                item["ordinal"] = checked(emitted + 1).ToString(
                    System.Globalization.CultureInfo.InvariantCulture
                );
                emit(item);
                emitted = checked(emitted + 1);
                // A full streaming capture does not need native seek/bookmark support.
                if (!all)
                    lastBookmark = record.Bookmark.BookmarkXml;
            }
        }
    }
    return new Newtonsoft.Json.Linq.JObject
    {
        ["part"] = "selected-local-channel-query",
        ["complete"] = !more,
        ["hasMore"] = more,
        ["scanned"] = scanned.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["emitted"] = emitted.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["nextBookmark"] = more ? lastBookmark : null,
        ["binding"] = binding,
        ["sourceHost"] = Environment.MachineName,
        ["consistency"] =
            "live native event stream; channel clearing/rotation can invalidate a bookmark; text match covers recorded XML and available formatted message",
    };
}
Newtonsoft.Json.Linq.JObject evidenceWindowsCapture(string id, Newtonsoft.Json.Linq.JObject selection)
{
    return evidenceCapture(id, selection, () =>
    {
        Newtonsoft.Json.Linq.JObject coverage = null;
        owned(
            () =>
                native.File.Open(
                    evidencePath("capture", id, "source.bin"),
                    System.IO.FileMode.CreateNew,
                    System.IO.FileAccess.Write,
                    System.IO.FileShare.None
                ),
            xmlStream =>
                owned(
                    () =>
                        native.File.Open(
                            evidencePath("capture", id, "data.jsonl"),
                            System.IO.FileMode.CreateNew,
                            System.IO.FileAccess.Write,
                            System.IO.FileShare.None
                        ),
                    dataStream =>
                    {
                        using (
                            var xml = new System.IO.StreamWriter(
                                (System.IO.Stream)xmlStream,
                                new System.Text.UTF8Encoding(false, true),
                                1024,
                                true
                            )
                        )
                        using (
                            var data = new System.IO.StreamWriter(
                                (System.IO.Stream)dataStream,
                                new System.Text.UTF8Encoding(false, true),
                                1024,
                                true
                            )
                        )
                        {
                            xml.Write("<Events>");
                            coverage = evidenceWindowsRead(
                                selection,
                                record =>
                                {
                                    record["captureId"] = Guid.Parse(id).ToString("D");
                                    xml.Write(record.Value<string>("xml"));
                                    data.WriteLine(record.ToString(Newtonsoft.Json.Formatting.None));
                                },
                                selection.Value<bool?>("allEvents") == true
                            );
                            xml.Write("</Events>");
                            xml.Flush();
                            data.Flush();
                            ((System.IO.Stream)xmlStream).Flush();
                            ((System.IO.Stream)dataStream).Flush();
                        }
                    }
                )
        );
        return new Newtonsoft.Json.Linq.JObject
        {
            ["artifacts"] = new Newtonsoft.Json.Linq.JArray(
                evidenceArtifact(id, "source.bin", "native-event-xml", "events.xml"),
                evidenceArtifact(id, "data.jsonl", "events-jsonl", "events.jsonl")
            ),
            ["coverage"] = new Newtonsoft.Json.Linq.JArray(coverage),
            ["consistency"] =
                "captured local native event query; native per-event XML wrapped in Events; rendered messages separate; not original EVTX",
        };
    });
}
