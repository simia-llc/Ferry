// Pure XML-record scanner. It borrows the reader, emits one complete record at a
// time, retains no Session/Db/service, and imposes no round-number workload cap.
Newtonsoft.Json.Linq.JObject evidenceXmlRecord(string xml, long ordinal)
{
    var settings = new System.Xml.XmlReaderSettings
    {
        DtdProcessing = System.Xml.DtdProcessing.Prohibit,
        XmlResolver = null,
        CloseInput = false,
    };
    System.Xml.Linq.XElement element;
    using (var text = new System.IO.StringReader(xml))
    using (var reader = System.Xml.XmlReader.Create(text, settings))
        element = System.Xml.Linq.XElement.Load(reader, System.Xml.Linq.LoadOptions.PreserveWhitespace);
    var values = new Newtonsoft.Json.Linq.JArray();
    var pending = new System.Collections.Generic.Stack<System.Collections.Generic.KeyValuePair<
        System.Xml.Linq.XElement,
        string
    >>();
    pending.Push(
        new System.Collections.Generic.KeyValuePair<System.Xml.Linq.XElement, string>(
            element,
            "/" + element.Name
        )
    );
    while (pending.Count > 0)
    {
        var item = pending.Pop();
        foreach (var attribute in item.Key.Attributes())
            values.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["path"] = item.Value + "/@" + attribute.Name,
                    ["name"] = attribute.Name.LocalName,
                    ["value"] = attribute.Value,
                    ["kind"] = "attribute",
                }
            );
        var children = item.Key.Elements().ToArray();
        int textPosition = 0;
        foreach (var textNode in item.Key.Nodes().OfType<System.Xml.Linq.XText>())
            values.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["path"] = item.Value + "/text()[" + (++textPosition) + "]",
                    ["name"] = item.Key.Name.LocalName,
                    ["value"] = textNode.Value,
                    ["kind"] = textNode is System.Xml.Linq.XCData ? "cdata" : "text",
                }
            );
        var positions = new System.Collections.Generic.Dictionary<System.Xml.Linq.XName, int>();
        var paths = new string[children.Length];
        for (int index = 0; index < children.Length; index++)
        {
            int position;
            positions.TryGetValue(children[index].Name, out position);
            positions[children[index].Name] = ++position;
            paths[index] = item.Value + "/" + children[index].Name + "[" + position + "]";
        }
        for (int index = children.Length - 1; index >= 0; index--)
            pending.Push(
                new System.Collections.Generic.KeyValuePair<System.Xml.Linq.XElement, string>(
                    children[index],
                    paths[index]
                )
            );
    }
    string attr(params string[] names)
    {
        foreach (var name in names)
        {
            var selected = element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name);
            if (selected != null)
                return selected.Value;
        }
        return null;
    }
    string time = attr("Utc", "utc", "time", "timestamp"),
        duration = attr("duration", "Duration", "dur"),
        action = attr("act", "action", "Action"),
        user = attr("usr", "user", "User"),
        correlation = attr("correlationId", "Correlation", "correlation");
    // Windows SystemTime and event identity remain their own content facts.
    var system = element.Elements().FirstOrDefault(childElement => childElement.Name.LocalName == "System");
    if (element.Name.LocalName == "Event" && system != null)
        time = system
            .Elements()
            .FirstOrDefault(childElement => childElement.Name.LocalName == "TimeCreated")
            ?.Attribute("SystemTime")
            ?.Value;
    string recordHash;
    using (var hash = System.Security.Cryptography.SHA256.Create())
        recordHash = BitConverter
            .ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(xml)))
            .Replace("-", "")
            .ToLowerInvariant();
    return new Newtonsoft.Json.Linq.JObject
    {
        ["ordinal"] = ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["recordHash"] = recordHash,
        ["rootName"] = element.Name.ToString(),
        ["timeText"] = time,
        ["durationText"] = duration,
        ["durationUnits"] = duration == null ? null : "source-recorded; format-adapter-required",
        ["action"] = action,
        ["user"] = user,
        ["correlation"] = correlation,
        ["hasException"] = element
            .DescendantsAndSelf()
            .Any(node => String.Equals(node.Name.LocalName, "Exception", StringComparison.OrdinalIgnoreCase)),
        ["xml"] = xml,
        ["xmlRepresentation"] = "XmlReader-reconstructed-record",
        ["values"] = values,
    };
}
Newtonsoft.Json.Linq.JObject evidenceScanXml(
    System.IO.TextReader borrowed,
    Func<Newtonsoft.Json.Linq.JObject, bool> consume,
    string format
)
{
    if (
        borrowed == null
        || consume == null
        || !new[] { "xml-records", "windows-event-xml", "server-log-xml" }.Contains(format)
    )
        throw new ArgumentException("A borrowed reader, record consumer and supported format are required.");
    var settings = new System.Xml.XmlReaderSettings
    {
        ConformanceLevel = System.Xml.ConformanceLevel.Fragment,
        DtdProcessing = System.Xml.DtdProcessing.Prohibit,
        XmlResolver = null,
        CloseInput = false,
        IgnoreWhitespace = false,
    };
    long records = 0;
    bool complete = true;
    string reason = null;
    bool dispatching = false;
    using (var reader = System.Xml.XmlReader.Create(borrowed, settings))
    {
        try
        {
            while (reader.Read())
            {
                if (reader.NodeType != System.Xml.XmlNodeType.Element)
                {
                    if (
                        reader.NodeType == System.Xml.XmlNodeType.Text
                        && !String.IsNullOrWhiteSpace(reader.Value)
                    )
                        throw new System.Xml.XmlException("Expected top-level XML records.");
                    continue;
                }
                if (format == "windows-event-xml" && reader.LocalName == "Events")
                    continue;
                if (format == "windows-event-xml" && reader.LocalName != "Event")
                    throw new System.Xml.XmlException("Expected Event elements in Windows event XML.");
                // ReadOuterXml advances into the following record before returning.
                // A malformed following token can hide an already complete record.
                // ReadSubtree keeps that advance outside this record's emission.
                string recordXml,
                    recordName = reader.LocalName;
                using (var subtree = reader.ReadSubtree())
                    recordXml = System
                        .Xml.Linq.XElement.Load(subtree, System.Xml.Linq.LoadOptions.PreserveWhitespace)
                        .ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
                var parsed = evidenceXmlRecord(recordXml, checked(records + 1));
                parsed["format"] = format;
                // Epicor app-server logs write one Op element per request, with dur in milliseconds.
                // Epicor 12.x server logs use Op; the older Trace shape is still accepted.
                // Other XML formats and other server-log elements keep unresolved units.
                if (format == "server-log-xml" && (recordName == "Op" || recordName == "Trace"))
                {
                    decimal milliseconds;
                    parsed["durationUnits"] =
                        parsed["durationText"].Type == Newtonsoft.Json.Linq.JTokenType.Null ? null : "ms";
                    parsed["durationMsText"] =
                        Decimal.TryParse(
                            parsed.Value<string>("durationText"),
                            System.Globalization.NumberStyles.Number,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out milliseconds
                        )
                        && milliseconds >= 0
                            ? new Newtonsoft.Json.Linq.JValue(
                                milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            : Newtonsoft.Json.Linq.JValue.CreateNull();
                }
                // Consumer failures are not parse failures and must propagate unchanged.
                records = checked(records + 1);
                dispatching = true;
                bool more = consume(parsed);
                dispatching = false;
                if (!more)
                {
                    complete = false;
                    reason = "consumer-stopped";
                    break;
                }
            }
        }
        catch (System.Xml.XmlException error) when (!dispatching)
        {
            complete = false;
            reason = "parse-failure: " + error.Message;
        }
        catch (System.Text.DecoderFallbackException error) when (!dispatching)
        {
            complete = false;
            reason = "text-decoding-failure: " + error.Message;
        }
    }
    return new Newtonsoft.Json.Linq.JObject
    {
        ["part"] = "XML-record-scan",
        ["complete"] = complete,
        ["records"] = records.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["reason"] = reason,
        ["representation"] = "reconstructed-XML-records; original-bytes-separate",
    };
}
System.Data.DataSet evidenceXmlRecordSet(Newtonsoft.Json.Linq.JObject record)
{
    var result = new System.Data.DataSet("FerryXmlRecord");
    var table = result.Tables.Add("Record");
    foreach (var property in record.Properties().Where(item => item.Name != "values"))
        table.Columns.Add(
            property.Name,
            property.Value.Type == Newtonsoft.Json.Linq.JTokenType.Boolean ? typeof(bool) : typeof(string)
        );
    var row = table.NewRow();
    foreach (System.Data.DataColumn column in table.Columns)
        row[column] =
            record[column.ColumnName].Type == Newtonsoft.Json.Linq.JTokenType.Null ? (object)DBNull.Value
            : column.DataType == typeof(bool) ? (object)(bool)record[column.ColumnName]
            : (object)record[column.ColumnName].ToString();
    table.Rows.Add(row);
    var values = result.Tables.Add("Values");
    foreach (string name in new[] { "path", "name", "value", "kind" })
        values.Columns.Add(name, typeof(string));
    foreach (
        var value in ((Newtonsoft.Json.Linq.JArray)record["values"]).OfType<Newtonsoft.Json.Linq.JObject>()
    )
        values.Rows.Add(
            (string)value["path"],
            (string)value["name"],
            (string)value["value"],
            (string)value["kind"]
        );
    return result;
}
System.Data.DataSet evidenceXmlCoverageSet(Newtonsoft.Json.Linq.JObject coverage)
{
    var result = new System.Data.DataSet("FerryXmlCoverage");
    var table = result.Tables.Add("Coverage");
    table.Columns.Add("Complete", typeof(bool));
    foreach (string name in new[] { "Records", "Reason", "Representation" })
        table.Columns.Add(name, typeof(string));
    table.Rows.Add(
        (bool)coverage["complete"],
        (string)coverage["records"],
        (object)(string)coverage["reason"] ?? DBNull.Value,
        (string)coverage["representation"]
    );
    return result;
}
