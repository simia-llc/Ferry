// Value types describe native JSON/CLR cells as returned. Unknown declared column
// types/nullability remain unknown; this is not an invented database dictionary.
Newtonsoft.Json.Linq.JObject evidenceDataset(object input, string fallbackTable)
{
    var token = input == null ? new Newtonsoft.Json.Linq.JArray() : Newtonsoft.Json.Linq.JToken.FromObject(input);
    var sourceTables = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, Newtonsoft.Json.Linq.JArray>>();
    if (token is Newtonsoft.Json.Linq.JArray) sourceTables.Add(new System.Collections.Generic.KeyValuePair<string, Newtonsoft.Json.Linq.JArray>(fallbackTable, (Newtonsoft.Json.Linq.JArray)token));
    else if (token is Newtonsoft.Json.Linq.JObject)
    {
        foreach (var property in ((Newtonsoft.Json.Linq.JObject)token).Properties())
        {
            if (property.Value is Newtonsoft.Json.Linq.JArray) sourceTables.Add(new System.Collections.Generic.KeyValuePair<string, Newtonsoft.Json.Linq.JArray>(property.Name, (Newtonsoft.Json.Linq.JArray)property.Value));
            else if (property.Value.Type != Newtonsoft.Json.Linq.JTokenType.Null)
                sourceTables.Add(new System.Collections.Generic.KeyValuePair<string, Newtonsoft.Json.Linq.JArray>("Metadata." + property.Name, new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["Value"] = property.Value.DeepClone() })));
        }
    }
    else throw fault("UNQUALIFIED_NATIVE_SHAPE", "Native export needs a tableset or record collection.");
    var tables = new Newtonsoft.Json.Linq.JArray(); var columns = new Newtonsoft.Json.Linq.JArray(); var cells = new Newtonsoft.Json.Linq.JArray();
    foreach (var sourceTable in sourceTables)
    {
        tables.Add(new Newtonsoft.Json.Linq.JObject { ["name"] = sourceTable.Key, ["rowCount"] = sourceTable.Value.Count, ["order"] = tables.Count });
        var columnNames = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal); int rowIndex = 0;
        foreach (var rowToken in sourceTable.Value)
        {
            var row = rowToken as Newtonsoft.Json.Linq.JObject;
            if (row == null) throw fault("UNQUALIFIED_NATIVE_SHAPE", "Native record collection contains a non-record.");
            if (row["Company"] != null && row["Company"].Type != Newtonsoft.Json.Linq.JTokenType.Null && (string)row["Company"] != Session.CompanyID)
                throw fault("ACCESS_DENIED", "Native evidence returned a record outside the current company.");
            foreach (var property in row.Properties())
            {
                if (columnNames.Add(property.Name)) columns.Add(new Newtonsoft.Json.Linq.JObject { ["table"] = sourceTable.Key, ["name"] = property.Name, ["declaredType"] = Newtonsoft.Json.Linq.JValue.CreateNull(), ["declaredNullable"] = Newtonsoft.Json.Linq.JValue.CreateNull() });
                var value = property.Value; string valueType = value.Type.ToString(), valueText = null;
                if (value.Type != Newtonsoft.Json.Linq.JTokenType.Null)
                {
                    var scalar = value as Newtonsoft.Json.Linq.JValue;
                    if (scalar != null)
                    {
                        valueType = scalar.Value?.GetType().FullName ?? "unknown";
                        if (scalar.Value is DateTime) valueText = ((DateTime)scalar.Value).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
                        else if (scalar.Value is DateTimeOffset) valueText = ((DateTimeOffset)scalar.Value).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
                        else if (scalar.Value is byte[]) valueText = Convert.ToBase64String((byte[])scalar.Value);
                        else valueText = Convert.ToString(scalar.Value, System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else valueText = value.ToString(Newtonsoft.Json.Formatting.None);
                }
                cells.Add(new Newtonsoft.Json.Linq.JObject { ["table"] = sourceTable.Key, ["row"] = rowIndex, ["column"] = property.Name,
                    ["valueType"] = valueType, ["valueText"] = valueText == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : new Newtonsoft.Json.Linq.JValue(valueText), ["isNull"] = value.Type == Newtonsoft.Json.Linq.JTokenType.Null });
            }
            rowIndex++;
        }
    }
    return new Newtonsoft.Json.Linq.JObject { ["schema"] = "ferry.evidence.dataset/1", ["tables"] = tables, ["columns"] = columns, ["cells"] = cells,
        ["typeAuthority"] = "observed-native-JSON-CLR-cells; declared-column-schema-unknown", ["timeSemantics"] = "native-recorded; no-invented-UTC" };
}
void evidenceCheckParent(object input, string tableName, string field, string expected)
{
    var data = Newtonsoft.Json.Linq.JToken.FromObject(input);
    var parent = data[tableName] as Newtonsoft.Json.Linq.JArray;
    if (parent == null || parent.Count != 1 || parent[0][field]?.ToString() != expected || parent[0]["Company"]?.ToString() != Session.CompanyID)
        throw fault("ACCESS_DENIED", "Native parent identity is unavailable in the current company.");
    foreach (var property in ((Newtonsoft.Json.Linq.JObject)data).Properties().Where(item => item.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var childRow in ((Newtonsoft.Json.Linq.JArray)property.Value).OfType<Newtonsoft.Json.Linq.JObject>())
            if (childRow[field] != null && childRow[field].Type != Newtonsoft.Json.Linq.JTokenType.Null && childRow[field].ToString() != expected)
                throw fault("ACCESS_DENIED", "Returned native child has a different parent.");
}
// True only when a separate list probe positively returns no record.
// A failed probe proves nothing, so callers then keep their original failure.
bool evidenceAbsent(Func<bool> present)
{
    try { return !present(); } catch (Exception) { return false; }
}
// A purged native parent is not an access denial. Captures over it become unreadable; close still works.
Exception evidenceSourceGone(string what) => fault("SOURCE_UNAVAILABLE", what + " no longer exists or is no longer listed for this caller; close the capture.");
// Counts rows in every table of a native list response.
bool evidenceListHasRows(object result) => result != null && Newtonsoft.Json.Linq.JToken.FromObject(result) is Newtonsoft.Json.Linq.JObject listed && listed.Properties().Any(property => property.Value is Newtonsoft.Json.Linq.JArray && ((Newtonsoft.Json.Linq.JArray)property.Value).Count > 0);
int evidenceInt(Newtonsoft.Json.Linq.JObject input, string name, int minimum)
{
    int result;
    if (!Int32.TryParse(input[name]?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out result) || result < minimum)
        throw fault("INVALID_REQUEST", name + " must fit its native Int32 range.");
    return result;
}
void evidenceFields(Newtonsoft.Json.Linq.JObject input, params string[] allowed)
{
    if (input == null || input.Properties().Any(property => !allowed.Contains(property.Name, StringComparer.Ordinal))) throw fault("INVALID_REQUEST", "Selection contains an unsupported field; an unrecognized predicate must not widen an export.");
}
bool evidenceFlag(Newtonsoft.Json.Linq.JObject input, string name)
{
    if (input[name] == null || input[name].Type == Newtonsoft.Json.Linq.JTokenType.Null) return false;
    if (input[name].Type != Newtonsoft.Json.Linq.JTokenType.Boolean) throw fault("INVALID_REQUEST", name + " requires a Boolean."); return (bool)input[name];
}
string evidenceString(Newtonsoft.Json.Linq.JObject input, string name, bool emptyAllowed = false)
{
    if (input == null || input[name]?.Type != Newtonsoft.Json.Linq.JTokenType.String || (!emptyAllowed && String.IsNullOrEmpty((string)input[name])))
        throw fault("INVALID_REQUEST", "Required exact string: " + name);
    return (string)input[name];
}
// True when timestamp text ends in Z or a +hh:mm/-hh:mm offset. Instant predicates require one;
// recorded-calendar predicates refuse one rather than invent a zone.
bool evidenceExplicitOffset(string text) => System.Text.RegularExpressions.Regex.IsMatch(text ?? "", "(?:Z|[+-][0-9]{2}:[0-9]{2})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
string evidenceLiteral(string text) => "'" + text.Replace("'", "''") + "'";
Newtonsoft.Json.Linq.JObject evidenceCapturePages(string id, Newtonsoft.Json.Linq.JObject selection, Func<Newtonsoft.Json.Linq.JObject, Action<Newtonsoft.Json.Linq.JObject>, Newtonsoft.Json.Linq.JObject> readSource)
{
    return evidenceCapture(id, selection, () =>
    {
        Newtonsoft.Json.Linq.JObject coverage = null;
        owned(() => native.File.Open(evidencePath("capture", id, "data.jsonl"), System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None), stream =>
        {
            // One native page at a time. UTF-8 JSON lines retain exact scalar text and per-page scope.
            using (var writer = new System.IO.StreamWriter((System.IO.Stream)stream, new System.Text.UTF8Encoding(false, true), 1024, true))
            {
                coverage = readSource(selection, page => writer.WriteLine(page.ToString(Newtonsoft.Json.Formatting.None)));
                writer.Flush(); ((System.IO.Stream)stream).Flush();
            }
        });
        return new Newtonsoft.Json.Linq.JObject { ["artifacts"] = new Newtonsoft.Json.Linq.JArray(evidenceArtifact(id, "data.jsonl", "dataset-jsonl", "evidence.jsonl")),
            ["coverage"] = new Newtonsoft.Json.Linq.JArray(coverage), ["consistency"] = "native-live-reads; stable-after-capture" };
    });
}
