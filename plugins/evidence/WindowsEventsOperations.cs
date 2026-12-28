var eventSelection =
    a["selection"] as Newtonsoft.Json.Linq.JObject
    ?? throw fault("INVALID_REQUEST", "An explicit Windows event selection is required.");
if (op == "capture.open")
{
    evidenceAuthorizeSelection(eventSelection);
    respond(evidenceWindowsCapture(a.Value<string>("captureId"), eventSelection));
    return;
}
if (op == "query")
{
    var events = new Newtonsoft.Json.Linq.JArray();
    var coverage = evidenceWindowsRead(eventSelection, record => events.Add(record), false);
    respond(new { events, coverage = new Newtonsoft.Json.Linq.JArray(coverage) });
    return;
}
if (op == "details")
{
    evidenceFields(eventSelection, "captureId", "ordinal", "recordId", "recordHash");
    string id = evidenceString(eventSelection, "captureId"),
        hash = evidenceString(eventSelection, "recordHash");
    string ordinal =
        eventSelection["ordinal"] == null
        || eventSelection["ordinal"].Type == Newtonsoft.Json.Linq.JTokenType.Null
            ? null
            : evidenceString(eventSelection, "ordinal");
    string recordId =
        eventSelection["recordId"] == null
        || eventSelection["recordId"].Type == Newtonsoft.Json.Linq.JTokenType.Null
            ? null
            : evidenceString(eventSelection, "recordId");
    if (ordinal == null && recordId == null)
        throw fault("INVALID_REQUEST", "Captured event details require its ordinal or a native record ID.");
    long position;
    if (
        ordinal != null
        && (
            !Int64.TryParse(
                ordinal,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out position
            )
            || position < 1
            || position.ToString(System.Globalization.CultureInfo.InvariantCulture) != ordinal
        )
    )
        throw fault("INVALID_REQUEST", "Event ordinal requires canonical positive Int64 decimal text.");
    evidencePart(id, "events-jsonl");
    Newtonsoft.Json.Linq.JObject found = null;
    owned(
        () => native.File.OpenRead(evidencePath("capture", id, "data.jsonl")),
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
                    if (
                        (ordinal == null || record.Value<string>("ordinal") == ordinal)
                        && (recordId == null || record.Value<string>("recordId") == recordId)
                        && record.Value<string>("recordHash") == hash
                    )
                    {
                        if (found != null)
                            throw fault("AMBIGUOUS_IDENTITY", "This captured event locator is ambiguous.");
                        found = record;
                    }
                }
            }
        }
    );
    if (found == null)
        throw fault("NOT_FOUND", "The exact captured event is unavailable.");
    respond(found);
    return;
}
