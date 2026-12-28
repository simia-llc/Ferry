// Table: generic read-only rows from any BAQ-queryable table. Composed by typed_contract.py.
// Every request becomes one unsaved one-table query run with DynamicQuerySvc.Execute as the caller, so
// the Epicor BAQ engine applies company scope and table/field security. No SQL text, Db access or reflection.
// Identifiers come only from the BAQ field list; caller values reach the query only as typed constants.
// The native rules below hold on 12.2.
oResult = ""; oBase64 = "";
Func<string, string, Exception> ferryError = (code, message) =>
{
    var failure = new Ice.BLException(message);
    failure.Data["Ferry.v1.Code"] = code;
    failure.Data["Ferry.v1.Retryable"] = false;
    failure.Data["Ferry.v1.Uncertain"] = false;
    return failure;
};
// Arguments keep their declared scalar types, including ISO-looking text.
Func<string, Newtonsoft.Json.Linq.JObject> parseObject = text => { using (var reader = new System.IO.StringReader(text)) using (var json = new Newtonsoft.Json.JsonTextReader(reader) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }) return Newtonsoft.Json.Linq.JObject.Load(json); };
var a = parseObject(iArguments ?? "{}");
var op = iOperation ?? "";
var invariant = System.Globalization.CultureInfo.InvariantCulture;
Func<byte[], string> sha = bytes =>
{
    using (var hash = System.Security.Cryptography.SHA256.Create())
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
};
Func<System.IO.Stream, string> shaStream = stream =>
{
    using (var hash = System.Security.Cryptography.SHA256.Create())
        return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
};
Func<Newtonsoft.Json.Linq.JToken, string> digest = value => sha(System.Text.Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None)));
// ---- Extension hooks. The composed extension (after fieldList below) may replace these; Ferry's own build keeps them. ----
// resolveExtension: a table the catalog does not list (null = NOT_FOUND). listTables: the rows tables.list offers.
// listTables shapes the listing only. It is not an access control: resolveTable searches the full catalog.
// Access is decided by resolveTable, resolveExtension and the Epicor BAQ security.
// listScope: whatever else decides those rows; it joins the tables.list cursor digest when not null.
// finishResponse: the reply, just before it is written. releaseTables: always runs once the operation ends.
Func<string, Newtonsoft.Json.Linq.JObject> resolveExtension = name => null;
Func<Newtonsoft.Json.Linq.JArray, Newtonsoft.Json.Linq.JArray> listTables = catalog => catalog;
Func<Newtonsoft.Json.Linq.JToken> listScope = () => null;
Func<Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JToken> finishResponse = value => value;
Action releaseTables = () => { };
Action<object> respond = value =>
{
    var publicValue = finishResponse(Newtonsoft.Json.Linq.JToken.FromObject(value));
    Action<Newtonsoft.Json.Linq.JToken, bool> inspectShape = null;
    inspectShape = (token, insideRecord) => {
        if (token is Newtonsoft.Json.Linq.JArray) { if (insideRecord) throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "A nested native record collection needs an explicit Table projection."); foreach (var item in (Newtonsoft.Json.Linq.JArray)token) inspectShape(item, true); }
        else if (token is Newtonsoft.Json.Linq.JObject) foreach (var member in ((Newtonsoft.Json.Linq.JObject)token).Properties()) inspectShape(member.Value, insideRecord);
    };
    inspectShape(publicValue, false); oResult = publicValue.ToString(Newtonsoft.Json.Formatting.None);
};
__TABLE_CONTRACT__
if (op == "describe")
{
    respond(new { contractVersion = 1, name = "Table", contentType = "epicor.table",
        operations = new[] { __TABLE_OPERATIONS__ }, operationEffects = tableOperationEffects,
        locationFields = new[] {
            new { name = "captureId", type = "string", required = true },
            new { name = "representation", type = "string", required = false } },
        metadataFields = new[] { new { name = "nativeSourceView", type = "string", editable = false, filterable = false } },
        capabilities = new { publication = "unavailable", replacement = new string[0],
            readSnapshot = true, snapshotRequired = true, rangeRead = true, wholeObjectBuffering = false,
            qualification = "see schema.describe", nativeSourceView = "BAQDesignerSvc and DynamicQuerySvc.Execute (unsaved one-table query)",
            security = "The Epicor BAQ engine runs as the caller: company scope and table/field security are native" } });
    return;
}
if (op == "schema.describe") { respond(tableSchema); return; }
if (!tableOperationEffects.Any(effect => effect.Value<string>("operation") == op))
    throw ferryError("INVALID_REQUEST", "Unknown Table operation.");
try
{
Func<string, string> required = name =>
{
    var value = a.Value<string>(name);
    if (String.IsNullOrEmpty(value)) throw ferryError("INVALID_REQUEST", "Required Table value: " + name);
    return value;
};
// An Int32 from the request. REST callers' DataSets can carry whole numbers as Double or Decimal cells
// (12.2). So any integral number is accepted; text and fractions are not.
Func<Newtonsoft.Json.Linq.JToken, int?> integralValue = token =>
{
    if (token == null) return null;
    decimal number;
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Integer) number = (decimal)(long)token;
    else if (token.Type == Newtonsoft.Json.Linq.JTokenType.Float) { double d = (double)token; if (Double.IsNaN(d) || Double.IsInfinity(d) || Math.Abs(d) > 2147483648.0) return null; number = (decimal)d; }
    else return null;
    if (number != Math.Truncate(number) || number < Int32.MinValue || number > Int32.MaxValue) return null;
    return (int)number;
};
Func<string, bool> optionalBool = name =>
{
    var token = a[name];
    if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null) return false;
    if (token.Type != Newtonsoft.Json.Linq.JTokenType.Boolean) throw ferryError("INVALID_REQUEST", name + " must be true or false.");
    return (bool)token;
};
// A request collection item: a plain scalar, or the {value} record the typed boundary produces for scalar arrays.
Func<Newtonsoft.Json.Linq.JToken, string> itemText = item =>
    item == null ? null : item.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)item : item is Newtonsoft.Json.Linq.JObject ? ((Newtonsoft.Json.Linq.JObject)item).Value<string>("value") : null;
// A caller value as text. The SDK sends text; other scalars are accepted in their invariant form.
Func<Newtonsoft.Json.Linq.JToken, string> scalarText = token =>
{
    if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null) return null;
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.String) return (string)token;
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Boolean) return (bool)token ? "true" : "false";
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Integer) return ((long)token).ToString(invariant);
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Float) return ((double)token).ToString("R", invariant);
    throw ferryError("INVALID_REQUEST", "Where values are scalars.");
};

// ---- Owned state: one folder per caller-chosen UUID under the caller's own UserData sandbox. ----
Func<string, Guid> ownedId = value =>
{
    Guid id;
    if (!Guid.TryParse(value, out id) || id == Guid.Empty) throw ferryError("INVALID_REQUEST", "A nonempty UUID is required.");
    return id;
};
Func<string, string, Ice.Customization.Sandbox.FilePath> ownedPath = (id, leaf) =>
    new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryTable", Session.CompanyID, ownedId(id).ToString("N"), leaf));
Func<string, string, bool> exists = (id, leaf) => Sandbox.IO.File.Exists(ownedPath(id, leaf));
// A sharing or lock violation on writer.lock, as the host's I/O journal lock detects it.
Func<Exception, bool> lockBusy = lockFailure =>
{
    for (var lockCause = lockFailure; lockCause != null; lockCause = lockCause.InnerException)
    {
        if (!(lockCause is System.IO.IOException) || lockCause is System.IO.FileNotFoundException || lockCause is System.IO.DirectoryNotFoundException) continue;
        int lockCode = lockCause.HResult;
        if (System.Environment.OSVersion.Platform == PlatformID.Win32NT && (lockCode == -2147024864 || lockCode == -2147024863)) return true;
        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux) && lockCode == 11) return true;
    }
    return false;
};
Action<string, bool, Action> withOwned = (id, create, action) =>
{
    var directory = ownedPath(id, "");
    if (create) Sandbox.IO.Directory.CreateDirectory(directory);
    if (!Sandbox.IO.Directory.Exists(directory)) throw ferryError("NOT_FOUND", "Owned Table state does not exist.");
    System.IO.Stream writer;
    try { writer = Sandbox.IO.File.Open(ownedPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
    catch (Exception openFailure) when (lockBusy(openFailure))
    {
        // Another call holds this ID. Nothing ran, so the same request can be sent again.
        var busy = ferryError("CONFLICT", "Another call is using this Table capture or snapshot ID; nothing was changed. Retry the same request.");
        busy.Data["Ferry.v1.Retryable"] = true; throw busy;
    }
    using (writer) action();
};
// A missing state file. An intent alone is an interrupted capture or snapshot; nothing at all is NOT_FOUND.
Func<string, string, Newtonsoft.Json.Linq.JObject> loadOwned = (id, leaf) =>
{
    if (!Sandbox.IO.File.Exists(ownedPath(id, leaf)))
        throw exists(id, "intent.json") ? ferryError("CAPTURE_INCOMPLETE", "This Table capture or snapshot was interrupted and holds no content. Close it and use a new ID.")
            : ferryError("NOT_FOUND", "Owned Table state does not exist.");
    var saved = parseObject(Sandbox.IO.File.ReadAllText(ownedPath(id, leaf)));
    string checksum = saved.Value<string>("stateHash"); saved.Remove("stateHash");
    if (checksum != digest(saved) || saved.Value<string>("id") != ownedId(id).ToString("N") ||
        saved.Value<string>("company") != Session.CompanyID || saved.Value<string>("user") != Session.UserID)
        throw ferryError("INTEGRITY", "Table state is corrupt or belongs to another caller.");
    return saved;
};
Action<string, string, Newtonsoft.Json.Linq.JObject> saveOwned = (id, leaf, value) =>
{
    var saved = (Newtonsoft.Json.Linq.JObject)value.DeepClone();
    saved["id"] = ownedId(id).ToString("N"); saved["company"] = Session.CompanyID; saved["user"] = Session.UserID;
    saved["stateHash"] = digest(saved);
    Sandbox.IO.File.WriteAllText(ownedPath(id, leaf), saved.ToString(Newtonsoft.Json.Formatting.None));
};
// CreateNew is admission. Even an incomplete marker prevents automatic regeneration under the same ID.
Action<string, Newtonsoft.Json.Linq.JObject> createIntent = (id, facts) =>
{
    var intent = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts.DeepClone(), ["phase"] = "prepared",
        ["id"] = ownedId(id).ToString("N"), ["company"] = Session.CompanyID, ["user"] = Session.UserID };
    intent["stateHash"] = digest(intent);
    var intentBytes = System.Text.Encoding.UTF8.GetBytes(intent.ToString(Newtonsoft.Json.Formatting.None));
    using (var stream = Sandbox.IO.File.Open(ownedPath(id, "intent.json"), System.IO.FileMode.CreateNew,
        System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(intentBytes, 0, intentBytes.Length); stream.Flush(); }
};
Func<string, string, System.IO.Stream> createFile = (id, leaf) => Sandbox.IO.File.Open(ownedPath(id, leaf), System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None);

// ---- Types ----
// A field's family from its SQL type (GetFieldList DataType). It decides how a caller value becomes a BAQ
// constant and whether the field can be filtered or sorted. Unknown types are selectable only.
Func<string, string> typeFamily = sqlType =>
{
    switch ((sqlType ?? "").ToLowerInvariant())
    {
        case "nvarchar": case "varchar": case "nchar": case "char": case "ntext": case "text": case "sysname": return "string";
        case "int": case "bigint": case "smallint": case "tinyint": return "integer";
        case "decimal": case "numeric": case "money": case "smallmoney": return "decimal";
        case "float": case "real": return "float";
        case "bit": return "boolean";
        case "date": return "date";
        case "datetime": case "datetime2": case "smalldatetime": return "datetime";
        case "uniqueidentifier": return "guid";
        case "varbinary": case "binary": case "image": return "binary";
        // SysRevID: timestamp columns selected through designer fields come back as Int64 (12.2), so they sort and
        // select like numbers. Execution-only field lists see Byte[] (sqlTypeOf below).
        case "timestamp": case "rowversion": return "rowversion";
        default: return "other";
    }
};
Func<string, string> quote = text => "'" + text.Replace("'", "''") + "'";
// LIKE patterns built by Ferry: the caller's text matches literally.
Func<string, string> likeLiteral = text => text.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
// A caller value as a typed BAQ constant. On 12.2, dates, datetimes and GUIDs must be quoted ISO text. A bare
// ISO date fails with "Bad SQL statement." Strings are quoted with doubled single quotes, so they always stay
// literals. Numbers and booleans are written in invariant form.
Func<Newtonsoft.Json.Linq.JObject, string, string> constant = (field, text) =>
{
    string family = field.Value<string>("family"), name = field.Value<string>("name"), sqlType = field.Value<string>("dataType");
    if (text == null) throw ferryError("INVALID_REQUEST", "A value is required for " + name + ".");
    Func<string, Exception> bad = expected => ferryError("INVALID_REQUEST", name + " (" + sqlType + ") needs " + expected + ".");
    switch (family)
    {
        case "string": return quote(text);
        case "integer": { long number; if (!Int64.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, invariant, out number)) throw bad("an integer"); return number.ToString(invariant); }
        case "decimal": { decimal number; if (!Decimal.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint, invariant, out number)) throw bad("a decimal number"); return number.ToString(invariant); }
        case "float": { double number; if (!Double.TryParse(text, System.Globalization.NumberStyles.Float, invariant, out number) || Double.IsNaN(number) || Double.IsInfinity(number)) throw bad("a finite number"); return number.ToString("R", invariant); }
        case "boolean": { if (text == "true" || text == "1") return "1"; if (text == "false" || text == "0") return "0"; throw bad("true or false"); }
        case "date": { DateTime day; if (!DateTime.TryParseExact(text, "yyyy-MM-dd", invariant, System.Globalization.DateTimeStyles.None, out day)) throw bad("an ISO date yyyy-MM-dd"); return quote(day.ToString("yyyy-MM-dd", invariant)); }
        case "datetime":
        {
            // No time zone is invented: Epicor stores unspecified local times. datetime/smalldatetime hold whole milliseconds at most.
            DateTime moment;
            if (!DateTime.TryParseExact(text, new[] { "yyyy-MM-dd", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF" }, invariant, System.Globalization.DateTimeStyles.None, out moment)) throw bad("an ISO date-time without a time zone");
            bool wide = sqlType.Equals("datetime2", StringComparison.OrdinalIgnoreCase);
            if (!wide && moment.Ticks % TimeSpan.TicksPerMillisecond != 0) throw bad("at most millisecond precision");
            return quote(moment.ToString(wide ? "yyyy-MM-ddTHH:mm:ss.FFFFFFF" : "yyyy-MM-ddTHH:mm:ss.FFF", invariant));
        }
        case "guid": { Guid id; if (!Guid.TryParse(text, out id)) throw bad("a GUID"); return quote(id.ToString("D")); }
        default: throw ferryError("INVALID_REQUEST", name + " (" + sqlType + ") cannot be filtered.");
    }
};
// One result cell for the typed boundary. Decimal and Int64 stay exact as invariant text (the boundary would
// otherwise widen them to Double). Bytes are Base64, GUIDs canonical text and date-times ISO text without an
// invented time zone (Epicor values are unspecified). The Columns table names each encoding.
Func<object, Newtonsoft.Json.Linq.JToken> cellValue = value =>
{
    if (value == null || value is DBNull) return Newtonsoft.Json.Linq.JValue.CreateNull();
    if (value is decimal) return new Newtonsoft.Json.Linq.JValue(((decimal)value).ToString(invariant));
    if (value is long) return new Newtonsoft.Json.Linq.JValue(((long)value).ToString(invariant));
    if (value is ulong) return new Newtonsoft.Json.Linq.JValue(((ulong)value).ToString(invariant));
    if (value is byte[]) return new Newtonsoft.Json.Linq.JValue(Convert.ToBase64String((byte[])value));
    if (value is Guid) return new Newtonsoft.Json.Linq.JValue(((Guid)value).ToString("D"));
    if (value is DateTime) return new Newtonsoft.Json.Linq.JValue(((DateTime)value).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFK", invariant));
    if (value is DateTimeOffset) return new Newtonsoft.Json.Linq.JValue(((DateTimeOffset)value).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", invariant));
    if (value is TimeSpan) return new Newtonsoft.Json.Linq.JValue(((TimeSpan)value).ToString("c", invariant));
    if (value is double || value is float) { double number = Convert.ToDouble(value, invariant); return Double.IsNaN(number) || Double.IsInfinity(number) ? new Newtonsoft.Json.Linq.JValue(number.ToString("R", invariant)) : new Newtonsoft.Json.Linq.JValue(number); }
    if (value is int || value is short || value is byte || value is sbyte || value is ushort || value is uint || value is bool || value is string) return new Newtonsoft.Json.Linq.JValue(value);
    return new Newtonsoft.Json.Linq.JValue(Convert.ToString(value, invariant));
};
Func<Type, string> cellEncoding = type =>
    type == typeof(decimal) ? "decimal-string" : type == typeof(long) || type == typeof(ulong) ? "int64-string" : type == typeof(byte[]) ? "base64" :
    type == typeof(Guid) ? "guid-string" : type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan) ? "iso-string" : "native";

// ---- Native catalog ----
Newtonsoft.Json.Linq.JArray catalogCache = null;
// GetTableList: the BAQ-queryable tables, one row per DataTableID with its physical name.
Func<Newtonsoft.Json.Linq.JArray> tableCatalog = () =>
{
    if (catalogCache != null) return catalogCache;
    Ice.Tablesets.FullTableListTableset listed = null;
    this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => listed = svc.GetTableList());
    catalogCache = new Newtonsoft.Json.Linq.JArray(listed.FullTableList.Cast<Ice.Tablesets.FullTableListRow>()
        .Select(entry => new Newtonsoft.Json.Linq.JObject { ["table"] = entry.FullTableName, ["tableId"] = entry.TableID, ["schema"] = entry.DBSchemaName,
            ["description"] = entry.Description, ["tableType"] = entry.TableType })
        .OrderBy(entry => entry.Value<string>("table"), StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Value<string>("tableId"), StringComparer.Ordinal));
    return catalogCache;
};
// "Schema.Table" matched case-insensitively, as SQL names are. When several DataTableIDs share one physical
// table, the one named like the table is used for the field list.
Func<string, Newtonsoft.Json.Linq.JObject> resolveTable = name =>
{
    var matches = tableCatalog().OfType<Newtonsoft.Json.Linq.JObject>().Where(entry => String.Equals(entry.Value<string>("table"), name, StringComparison.OrdinalIgnoreCase)).ToArray();
    if (matches.Length == 0) { var extended = resolveExtension(name); if (extended != null) return extended; }
    if (matches.Length == 0) throw ferryError("NOT_FOUND", "The table is not BAQ-queryable or not visible to this caller: " + name + ". Use Schema.Table, for example Erp.Part.");
    string bare = name.Substring(name.IndexOf('.') + 1);
    return matches.FirstOrDefault(entry => String.Equals(entry.Value<string>("tableId"), bare, StringComparison.OrdinalIgnoreCase)) ?? matches[0];
};
// GetFieldList: field identity and dictionary facts. Only these names ever reach the query.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject[]> designerFields = entry =>
{
    Ice.Tablesets.TableFieldListTableset listed = null;
    this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => listed = svc.GetFieldList(entry.Value<string>("tableId"), entry.Value<string>("schema")));
    return listed.TableFieldList.Cast<Ice.Tablesets.TableFieldListRow>().Select(field => new Newtonsoft.Json.Linq.JObject {
        ["name"] = field.FieldName, ["dbFieldName"] = field.DBFieldName, ["dataType"] = field.DataType, ["family"] = typeFamily(field.DataType),
        ["label"] = field.FieldLabel, ["description"] = field.Description, ["format"] = field.FieldFormat, ["nullable"] = field.IsNullable,
        ["required"] = field.Required, ["readOnly"] = field.ReadOnly, ["external"] = field.External, ["formula"] = field.Formula,
        ["likeTable"] = field.LikeDataFieldTableID, ["likeField"] = field.LikeDataFieldName, ["seq"] = field.Seq, ["source"] = "designer" }).ToArray();
};
// GetTableIndexes: all indexes, and the order key that makes pages deterministic: the clustered unique
// index, else the primary key, else the first unique index. Erp.PartTran's primary key is SysRowID while its
// clustered unique index is (Company, SysDate, SysTime, TranNum) (12.2).
Func<Newtonsoft.Json.Linq.JObject, Tuple<Newtonsoft.Json.Linq.JArray, Newtonsoft.Json.Linq.JArray, Newtonsoft.Json.Linq.JObject>> tableIndexes = entry =>
{
    string physical = entry.Value<string>("table"); string tableName = physical.Substring(physical.IndexOf('.') + 1);
    Ice.Tablesets.TableIndexListTableset listed = null;
    this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => listed = svc.GetTableIndexes(entry.Value<string>("schema"), tableName));
    var indexes = new Newtonsoft.Json.Linq.JArray(); var columns = new Newtonsoft.Json.Linq.JArray();
    var indexRows = listed.TableIndexList.Cast<Ice.Tablesets.TableIndexListRow>().ToArray();
    var columnRows = listed.TableIndexColumnList.Cast<Ice.Tablesets.TableIndexColumnListRow>().ToArray();
    foreach (var index in indexRows.OrderBy(candidate => candidate.IndexName, StringComparer.Ordinal))
    {
        indexes.Add(new Newtonsoft.Json.Linq.JObject { ["index"] = index.IndexName, ["primaryKey"] = index.IsPrimaryKey, ["unique"] = index.IsUnique, ["clustered"] = index.Type == 1 });
        foreach (var column in columnRows.Where(candidate => candidate.IndexID == index.IndexID).OrderBy(candidate => candidate.KeyOrdinal))
            columns.Add(new Newtonsoft.Json.Linq.JObject { ["index"] = index.IndexName, ["ordinal"] = column.KeyOrdinal, ["field"] = column.ColumnName });
    }
    var chosen = indexRows.FirstOrDefault(candidate => candidate.Type == 1 && candidate.IsUnique) ?? indexRows.FirstOrDefault(candidate => candidate.IsPrimaryKey) ?? indexRows.Where(candidate => candidate.IsUnique).OrderBy(candidate => candidate.IndexID).FirstOrDefault();
    Newtonsoft.Json.Linq.JObject key = null;
    if (chosen != null)
        key = new Newtonsoft.Json.Linq.JObject { ["index"] = chosen.IndexName, ["source"] = chosen.Type == 1 && chosen.IsUnique ? "clustered-unique-index" : chosen.IsPrimaryKey ? "primary-key" : "unique-index",
            ["fields"] = new Newtonsoft.Json.Linq.JArray(columnRows.Where(candidate => candidate.IndexID == chosen.IndexID).OrderBy(candidate => candidate.KeyOrdinal).Select(candidate => candidate.ColumnName)) };
    return Tuple.Create(indexes, columns, key);
};

// ---- Unsaved one-table query ----
// criteria rows: [field, sqlType, compOp, rValue, andOr, neg, leftP, rightP]; sorts: [field, "asc"|"desc"].
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject[], System.Collections.Generic.List<object[]>, System.Collections.Generic.List<string[]>, Ice.Tablesets.DynamicQueryTableset> buildQuery = (entry, selected, criteria, sorts) =>
{
    const string queryId = "FerryTable";
    string subQuery = Guid.NewGuid().ToString("D"), schemaName = entry.Value<string>("schema"), physical = entry.Value<string>("table");
    string tableName = physical.Substring(physical.IndexOf('.') + 1);
    Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> keyed = record => { record["Company"] = Session.CompanyID; record["QueryID"] = queryId; return record; };
    var query = new Newtonsoft.Json.Linq.JObject
    {
        ["DynamicQuery"] = new Newtonsoft.Json.Linq.JArray(keyed(new Newtonsoft.Json.Linq.JObject { ["IsShared"] = true, ["XCompany"] = false, ["Updatable"] = false, ["ExtQuery"] = false, ["ExtDatasourceName"] = "", ["SystemFlag"] = false, ["AllCompanies"] = false, ["UseLiveDB"] = false })),
        ["QuerySubQuery"] = new Newtonsoft.Json.Linq.JArray(keyed(new Newtonsoft.Json.Linq.JObject { ["SubQueryID"] = subQuery, ["Name"] = "Main", ["Type"] = "TopLevel", ["Seq"] = 1, ["IsUnion"] = false, ["LeftP"] = "", ["RightP"] = "", ["SelectListClause"] = "All", ["TopRowExpr"] = 0, ["TopInPercent"] = false, ["TopWithTies"] = false, ["OrderByOffSet"] = "", ["OrderByFetch"] = "" })),
        ["QueryTable"] = new Newtonsoft.Json.Linq.JArray(keyed(new Newtonsoft.Json.Linq.JObject { ["SubQueryID"] = subQuery, ["TableID"] = "t", ["Seq"] = 1, ["DBSchemaName"] = schemaName, ["DBTableName"] = tableName, ["TableType"] = "DB", ["IsSummaryTable"] = false, ["IsVisibleInDesigner"] = true, ["Modifiers"] = "", ["SystemFlag"] = false })),
        ["QueryField"] = new Newtonsoft.Json.Linq.JArray(selected.Select((field, i) => keyed(new Newtonsoft.Json.Linq.JObject { ["SubQueryID"] = subQuery, ["TableID"] = "t", ["FieldName"] = field.Value<string>("name"), ["Seq"] = i + 1, ["DBSchemaName"] = schemaName, ["DBTableName"] = tableName, ["DBFieldName"] = field.Value<string>("dbFieldName"), ["DataType"] = field.Value<string>("dataType"), ["External"] = field.Value<bool>("external"), ["IsCalculated"] = false, ["Formula"] = "", ["Aggregation"] = "", ["IsGroupBy"] = false, ["UseLike"] = false, ["Updatable"] = false, ["RaiseEvent"] = false, ["DropDown"] = false, ["Alias"] = "c" + (i + 1).ToString(invariant) }))),
        ["QueryWhereItem"] = new Newtonsoft.Json.Linq.JArray(criteria.Select((c, i) => keyed(new Newtonsoft.Json.Linq.JObject { ["SubQueryID"] = subQuery, ["TableID"] = "t", ["CriteriaID"] = Guid.NewGuid().ToString("D"), ["Seq"] = i + 1, ["FieldName"] = (string)c[0], ["DataType"] = (string)c[1], ["CompOp"] = (string)c[2], ["AndOr"] = (string)c[4], ["Neg"] = (bool)c[5], ["LeftP"] = (string)c[6], ["RightP"] = (string)c[7], ["IsConst"] = true, ["CriteriaType"] = 0, ["ToTableID"] = "", ["ToFieldName"] = "", ["ToDataType"] = (string)c[1], ["RValue"] = (string)c[3], ["ExtSecurity"] = false }))),
        ["QuerySortBy"] = new Newtonsoft.Json.Linq.JArray(sorts.Select((s, i) => keyed(new Newtonsoft.Json.Linq.JObject { ["SubQueryID"] = subQuery, ["TableID"] = "t", ["FieldName"] = s[0], ["Seq"] = i + 1, ["IsAsc"] = s[1] == "asc" })))
    };
    foreach (string empty in new[] { "QueryRelation", "QueryRelationField", "QueryCtrl", "QueryCtrlValues", "QueryCustomAction", "QueryExecuteSetting", "QueryParameter", "QueryReference", "QueryParameterBinding", "QueryGroupBy", "QueryFieldAttribute", "QueryFunctionCall", "QueryUpdateField", "QueryUpdateSettings", "QueryValueSetItems", "ExtensionTables" })
        query[empty] = new Newtonsoft.Json.Linq.JArray();
    return Newtonsoft.Json.JsonConvert.DeserializeObject<Ice.Tablesets.DynamicQueryTableset>(query.ToString(Newtonsoft.Json.Formatting.None));
};
// One execution. pageSize 0 sends no paging settings: Epicor returns the whole result once (12.2).
Func<Ice.Tablesets.DynamicQueryTableset, int, int, bool, Tuple<System.Data.DataTable, long?, double?>> execute = (tableset, pageSize, page, withTotal) =>
{
    var execution = new Ice.Tablesets.QueryExecutionTableset();
    if (pageSize > 0)
        foreach (var setting in new[] { Tuple.Create("PageSize", pageSize.ToString(invariant)), Tuple.Create("PageNum", page.ToString(invariant)), Tuple.Create("NeedTotal", withTotal ? "true" : "false") })
            execution.ExecutionSetting.Add(new Ice.Tablesets.ExecutionSettingRow { Name = setting.Item1, Value = setting.Item2, RowMod = "A" });
    System.Data.DataSet result = null;
    this.CallService<Ice.Contracts.DynamicQuerySvcContract>(svc => result = svc.Execute(tableset, execution));
    if (result == null || !result.Tables.Contains("Results")) throw ferryError("INTEGRITY", "Execute returned no Results table.");
    if (result.Tables.Contains("Errors") && result.Tables["Errors"].Rows.Count > 0)
    {
        var messages = result.Tables["Errors"].Rows.Cast<System.Data.DataRow>().Select(error => String.Join(" ", error.ItemArray.Where(cell => cell != null && !(cell is DBNull)).Select(cell => Convert.ToString(cell, invariant))));
        throw ferryError("QUERY_FAILED", "The query reported errors: " + String.Join("; ", messages));
    }
    long? total = null; double? elapsed = null;
    if (result.Tables.Contains("ExecutionInfo"))
        foreach (System.Data.DataRow info in result.Tables["ExecutionInfo"].Rows)
        {
            string infoName = Convert.ToString(info["Name"], invariant), infoValue = Convert.ToString(info["Value"], invariant);
            long count; double ms;
            if (infoName == "TotalRows" && Int64.TryParse(infoValue, System.Globalization.NumberStyles.Integer, invariant, out count)) total = count;
            if (infoName == "ExecutionTime" && Double.TryParse(infoValue, System.Globalization.NumberStyles.Float, invariant, out ms)) elapsed = ms;
        }
    return Tuple.Create(result.Tables["Results"], total, elapsed);
};
// SQL type for a result column's CLR type. On Kinetic 2026.100, a query with no QueryField rows returns every
// column under its database name and CLR type, with no extended properties. A timestamp arrives as Byte[].
Func<System.Data.DataColumn, string> sqlTypeOf = column =>
{
    Type type = column.DataType;
    if (type == typeof(byte[])) return String.Equals(column.ColumnName, "SysRevID", StringComparison.OrdinalIgnoreCase) ? "timestamp" : "varbinary";
    if (type == typeof(string)) return "nvarchar";
    if (type == typeof(int)) return "int"; if (type == typeof(long)) return "bigint"; if (type == typeof(short)) return "smallint"; if (type == typeof(byte)) return "tinyint";
    if (type == typeof(decimal)) return "decimal"; if (type == typeof(double)) return "float"; if (type == typeof(float)) return "real";
    if (type == typeof(bool)) return "bit"; if (type == typeof(DateTime)) return "datetime"; if (type == typeof(Guid)) return "uniqueidentifier";
    return type.Name;
};
// The designer's field cache knows only tables registered before the app server started.
// Its table map loads once per process (Kinetic 2026.100).
// A table registered later lists and executes but has no designer fields.
// Its fields therefore come from one Execute with no QueryField rows and one row.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject[]> executedFields = entry =>
{
    var columns = execute(buildQuery(entry, new Newtonsoft.Json.Linq.JObject[0], new System.Collections.Generic.List<object[]>(), new System.Collections.Generic.List<string[]>()), 1, 1, false).Item1.Columns;
    return columns.Cast<System.Data.DataColumn>().Select((column, i) => new Newtonsoft.Json.Linq.JObject {
        ["name"] = column.ColumnName, ["dbFieldName"] = column.ColumnName, ["dataType"] = sqlTypeOf(column), ["family"] = typeFamily(sqlTypeOf(column)),
        ["label"] = column.ColumnName, ["description"] = "", ["format"] = column.DataType == typeof(string) && column.MaxLength > 0 && column.MaxLength < Int32.MaxValue ? "x(" + column.MaxLength.ToString(invariant) + ")" : "",
        ["nullable"] = column.AllowDBNull, ["required"] = false, ["readOnly"] = false, ["external"] = false, ["formula"] = "",
        ["likeTable"] = "", ["likeField"] = "", ["seq"] = i + 1, ["source"] = "execution" }).ToArray();
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject[]> fieldList = entry =>
{
    var fields = designerFields(entry);
    if (fields.Length == 0) fields = executedFields(entry);
    if (fields.Length == 0) throw ferryError("NOT_FOUND", "No fields are known for " + entry.Value<string>("table") + ": the designer lists none and the table returned no columns.");
    return fields;
};
__TABLE_EXTENSION__

// ---- Discovery ----
if (op == "tables.list")
{
    int pageSize = 0;
    if (a["pageSize"] != null && a["pageSize"].Type != Newtonsoft.Json.Linq.JTokenType.Null)
    {
        int? requested = integralValue(a["pageSize"]);
        if (requested == null || requested < 0) throw ferryError("INVALID_REQUEST", "pageSize is 0 (everything) or a positive integer.");
        pageSize = requested.Value;
    }
    string prefix = a.Value<string>("prefix") ?? "", schemaFilter = a.Value<string>("schema");
    var selection = listTables(tableCatalog()).OfType<Newtonsoft.Json.Linq.JObject>().Where(entry =>
        (schemaFilter == null || String.Equals(entry.Value<string>("schema"), schemaFilter, StringComparison.OrdinalIgnoreCase)) &&
        (entry.Value<string>("table").StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || entry.Value<string>("table").Substring(entry.Value<string>("table").IndexOf('.') + 1).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ToArray();
    var listIdentity = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["prefix"] = prefix, ["schema"] = schemaFilter, ["pageSize"] = pageSize };
    var scope = listScope();
    if (scope != null) listIdentity["scope"] = scope;
    string selectionDigest = digest(listIdentity).Substring(0, 16);
    int offset = 0; string cursorText = a.Value<string>("cursor");
    if (!String.IsNullOrEmpty(cursorText))
    {
        var parts = cursorText.Split(':');
        if (parts.Length != 3 || parts[0] != "o" || parts[2] != selectionDigest || !Int32.TryParse(parts[1], System.Globalization.NumberStyles.None, invariant, out offset) || offset < 1)
            throw ferryError("INVALID_REQUEST", "The cursor belongs to another selection; start a new listing.");
    }
    var page = pageSize == 0 ? selection.Skip(offset).ToArray() : selection.Skip(offset).Take(pageSize).ToArray();
    bool more = pageSize > 0 && offset + page.Length < selection.Length;
    respond(new { tables = new Newtonsoft.Json.Linq.JArray(page), totalTables = selection.Length, selectionDigest,
        nextCursor = more ? "o:" + (offset + page.Length).ToString(invariant) + ":" + selectionDigest : null,
        consistency = "one native catalog read per call; the catalog changes only when tables or extensions change" });
    return;
}
if (op == "table.describe")
{
    var entry = resolveTable(required("table"));
    var fields = fieldList(entry);
    var indexInfo = tableIndexes(entry);
    // Code lists and site/territory flags come from the data dictionary, read through the same BAQ route.
    // A caller without BAQ access to Ice.ZDataTable/ZDataField still gets the rest of the description.
    var codes = new Newtonsoft.Json.Linq.JArray(); var dictionaryNotes = new System.Collections.Generic.List<string>();
    bool? restrictedByPlant = null, restrictedByTer = null; string dictionaryDescription = null;
    Func<string[][], Newtonsoft.Json.Linq.JObject[]> dictionaryFields = names =>
        names.Select(n => new Newtonsoft.Json.Linq.JObject { ["name"] = n[0], ["dbFieldName"] = n[0], ["dataType"] = n[1], ["family"] = typeFamily(n[1]), ["external"] = false }).ToArray();
    try
    {
        var zTable = new Newtonsoft.Json.Linq.JObject { ["table"] = "Ice.ZDataTable", ["schema"] = "Ice" };
        var tableFlags = execute(buildQuery(zTable, dictionaryFields(new[] { new[] { "RestrictedByPlant", "bit" }, new[] { "RestrictedByTer", "bit" }, new[] { "Description", "nvarchar" } }),
            new System.Collections.Generic.List<object[]> { new object[] { "DataTableID", "nvarchar", "=", quote(entry.Value<string>("tableId")), "", false, "", "" } }, new System.Collections.Generic.List<string[]>()), 0, 1, false).Item1;
        if (tableFlags.Rows.Count > 0)
        {
            restrictedByPlant = tableFlags.Rows[0][0] is bool ? (bool?)(bool)tableFlags.Rows[0][0] : null;
            restrictedByTer = tableFlags.Rows[0][1] is bool ? (bool?)(bool)tableFlags.Rows[0][1] : null;
            dictionaryDescription = tableFlags.Rows[0][2] as string;
        }
        var zField = new Newtonsoft.Json.Linq.JObject { ["table"] = "Ice.ZDataField", ["schema"] = "Ice" };
        var codeRows = execute(buildQuery(zField, dictionaryFields(new[] { new[] { "FieldName", "nvarchar" }, new[] { "CodeDescriptionList", "nvarchar" } }),
            new System.Collections.Generic.List<object[]> { new object[] { "DataTableID", "nvarchar", "=", quote(entry.Value<string>("tableId")), "", false, "", "" },
                new object[] { "CodeDescriptionList", "nvarchar", "<>", "''", "And", false, "", "" } }, new System.Collections.Generic.List<string[]>()), 0, 1, false).Item1;
        // CodeDescriptionList is "code`description~code`description" (for example Part.TypeCode "M`Manufactured~P`Purchased~...").
        foreach (System.Data.DataRow codeRow in codeRows.Rows)
            foreach (string pair in (Convert.ToString(codeRow[1], invariant) ?? "").Split('~').Where(p => p.Length > 0))
            {
                int tick = pair.IndexOf('`');
                codes.Add(new Newtonsoft.Json.Linq.JObject { ["field"] = Convert.ToString(codeRow[0], invariant), ["code"] = tick < 0 ? pair : pair.Substring(0, tick), ["description"] = tick < 0 ? "" : pair.Substring(tick + 1) });
            }
    }
    catch (Exception failure) { dictionaryNotes.Add("Data dictionary (Ice.ZDataTable/ZDataField) unavailable to this caller: " + failure.Message); }
    var key = indexInfo.Item3;
    var keyFields = key == null ? new Newtonsoft.Json.Linq.JArray() : new Newtonsoft.Json.Linq.JArray(((Newtonsoft.Json.Linq.JArray)key["fields"]).Select((f, i) => new Newtonsoft.Json.Linq.JObject { ["field"] = f, ["ordinal"] = i + 1 }));
    respond(new
    {
        table = entry.Value<string>("table"), tableId = entry.Value<string>("tableId"), schema = entry.Value<string>("schema"),
        description = dictionaryDescription ?? entry.Value<string>("description"), tableType = entry.Value<string>("tableType"),
        restrictedByPlant, restrictedByTer, orderKeyIndex = key?.Value<string>("index"), orderKeySource = key?.Value<string>("source"),
        dictionaryNote = dictionaryNotes.Count == 0 ? null : String.Join(" ", dictionaryNotes),
        fieldSource = fields[0].Value<string>("source"),
        fields = new Newtonsoft.Json.Linq.JArray(fields.Select(field => {
            var copy = (Newtonsoft.Json.Linq.JObject)field.DeepClone();
            string family = field.Value<string>("family");
            copy["filterable"] = family != "binary" && family != "other" && family != "rowversion"; copy["sortable"] = family != "binary"; copy["selectedByDefault"] = family != "binary";
            return copy; })),
        keyFields, indexes = indexInfo.Item1, indexFields = indexInfo.Item2, codes
    });
    return;
}

// ---- Structured selection ----
// The normalized request is the identity of a page cursor and a capture. Names are canonical (field-list case).
Func<Newtonsoft.Json.Linq.JObject> selectionOf = () =>
{
    var entry = resolveTable(required("table"));
    var fields = fieldList(entry);
    var byName = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(StringComparer.OrdinalIgnoreCase);
    foreach (var field in fields) if (!byName.ContainsKey(field.Value<string>("name"))) byName[field.Value<string>("name")] = field;
    Func<string, Newtonsoft.Json.Linq.JObject> fieldNamed = text =>
    {
        Newtonsoft.Json.Linq.JObject found;
        if (String.IsNullOrEmpty(text) || !byName.TryGetValue(text, out found)) throw ferryError("INVALID_REQUEST", "Unknown field for " + entry.Value<string>("table") + ": " + text + ". table.describe lists the fields.");
        return found;
    };
    // Fields: explicit names, or every non-binary field. Binary columns are returned only when named.
    var selected = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
    var requestedFields = a["fields"] as Newtonsoft.Json.Linq.JArray;
    if (requestedFields == null || requestedFields.Count == 0) selected.AddRange(fields.Where(field => field.Value<string>("family") != "binary"));
    else foreach (var item in requestedFields)
    {
        var field = fieldNamed(itemText(item));
        if (selected.Any(s => s.Value<string>("name") == field.Value<string>("name"))) throw ferryError("INVALID_REQUEST", "Each field is selected once: " + field.Value<string>("name"));
        selected.Add(field);
    }
    // A query with no QueryField rows returns every column (Kinetic 2026.100), so an empty selection is refused here.
    if (selected.Count == 0) throw ferryError("INVALID_REQUEST", entry.Value<string>("table") + " has only binary fields; name the fields to return.");
    // Where items are ANDed. in/notIn/between collect their values from every item with the same field, op and set.
    var where = new Newtonsoft.Json.Linq.JArray(); var groups = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(StringComparer.Ordinal);
    var single = new[] { "eq", "ne", "lt", "le", "gt", "ge", "startsWith", "contains", "endsWith", "like" };
    var multiple = new[] { "in", "notIn", "between" };
    foreach (var item in (a["where"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()))
    {
        var record = item as Newtonsoft.Json.Linq.JObject;
        if (record == null || record.Properties().Any(p => p.Name != "field" && p.Name != "op" && p.Name != "value" && p.Name != "set")) throw ferryError("INVALID_REQUEST", "Where items are {field, op, value, set} records.");
        var field = fieldNamed(record.Value<string>("field")); string opName = record.Value<string>("op") ?? "";
        string family = field.Value<string>("family"), text = scalarText(record["value"]);
        if (!single.Contains(opName) && !multiple.Contains(opName) && opName != "isNull" && opName != "notNull") throw ferryError("INVALID_REQUEST", "Unknown where operator: " + opName + ".");
        if (opName != "isNull" && opName != "notNull" && (family == "binary" || family == "other" || family == "rowversion")) throw ferryError("INVALID_REQUEST", field.Value<string>("name") + " (" + field.Value<string>("dataType") + ") cannot be filtered.");
        if ((opName == "startsWith" || opName == "contains" || opName == "endsWith" || opName == "like") && family != "string") throw ferryError("INVALID_REQUEST", opName + " applies to text fields only.");
        if ((opName == "lt" || opName == "le" || opName == "gt" || opName == "ge" || opName == "between") && family == "boolean") throw ferryError("INVALID_REQUEST", opName + " does not apply to true/false fields.");
        if (opName == "isNull" || opName == "notNull")
        {
            if (text != null) throw ferryError("INVALID_REQUEST", opName + " takes no value.");
            where.Add(new Newtonsoft.Json.Linq.JObject { ["field"] = field.Value<string>("name"), ["op"] = opName });
            continue;
        }
        constant(field, text); // refuse an unconvertible value before anything runs
        if (single.Contains(opName)) { where.Add(new Newtonsoft.Json.Linq.JObject { ["field"] = field.Value<string>("name"), ["op"] = opName, ["value"] = text }); continue; }
        string groupKey = field.Value<string>("name") + "\u0001" + opName + "\u0001" + (scalarText(record["set"]) ?? "");
        Newtonsoft.Json.Linq.JObject group;
        if (!groups.TryGetValue(groupKey, out group))
        {
            group = new Newtonsoft.Json.Linq.JObject { ["field"] = field.Value<string>("name"), ["op"] = opName, ["set"] = scalarText(record["set"]) ?? "", ["values"] = new Newtonsoft.Json.Linq.JArray() };
            groups[groupKey] = group; where.Add(group);
        }
        ((Newtonsoft.Json.Linq.JArray)group["values"]).Add(text);
    }
    foreach (var group in groups.Values)
        if (group.Value<string>("op") == "between" && ((Newtonsoft.Json.Linq.JArray)group["values"]).Count != 2) throw ferryError("INVALID_REQUEST", "between needs exactly two values (low, high) for " + group.Value<string>("field") + ".");
    // Order: the caller's fields, then the order key's remaining fields ascending, so equal rows cannot swap between pages.
    var order = new Newtonsoft.Json.Linq.JArray();
    foreach (var item in (a["orderBy"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()))
    {
        var record = item as Newtonsoft.Json.Linq.JObject; string direction = record?.Value<string>("direction") ?? "asc";
        if (record == null || record.Properties().Any(p => p.Name != "field" && p.Name != "direction") || (direction != "asc" && direction != "desc")) throw ferryError("INVALID_REQUEST", "orderBy items are {field, direction: asc|desc} records.");
        var field = fieldNamed(record.Value<string>("field"));
        if (field.Value<string>("family") == "binary") throw ferryError("INVALID_REQUEST", field.Value<string>("name") + " is binary and cannot be sorted.");
        if (order.Any(o => o.Value<string>("field") == field.Value<string>("name"))) throw ferryError("INVALID_REQUEST", "Each orderBy field appears once.");
        order.Add(new Newtonsoft.Json.Linq.JObject { ["field"] = field.Value<string>("name"), ["direction"] = direction, ["source"] = "request" });
    }
    var key = tableIndexes(entry).Item3;
    if (key != null)
        foreach (var keyField in ((Newtonsoft.Json.Linq.JArray)key["fields"]).Select(f => (string)f))
            if (!order.Any(o => String.Equals(o.Value<string>("field"), keyField, StringComparison.OrdinalIgnoreCase)))
            {
                Newtonsoft.Json.Linq.JObject known;
                order.Add(new Newtonsoft.Json.Linq.JObject { ["field"] = byName.TryGetValue(keyField, out known) ? known.Value<string>("name") : keyField, ["direction"] = "asc", ["source"] = key.Value<string>("index") });
            }
    return new Newtonsoft.Json.Linq.JObject { ["table"] = entry.Value<string>("table"), ["tableId"] = entry.Value<string>("tableId"), ["schema"] = entry.Value<string>("schema"),
        ["fields"] = new Newtonsoft.Json.Linq.JArray(selected.Select(s => s.Value<string>("name"))), ["where"] = where, ["order"] = order,
        ["orderKey"] = key == null ? null : key.Value<string>("index"),
        ["fieldFacts"] = new Newtonsoft.Json.Linq.JArray(fields.Select(f => f.DeepClone())) };
};
// Criteria rows for the normalized where. Groups are parenthesised: in = OR of "=", notIn = AND of "<>",
// between = ">=" AND "<=". On 12.2 a constant IN list fails with "Bad SQL statement.", so in is written as an
// OR group of "=" criteria.
Func<Newtonsoft.Json.Linq.JObject, System.Collections.Generic.List<object[]>> criteriaOf = selection =>
{
    var facts = ((Newtonsoft.Json.Linq.JArray)selection["fieldFacts"]).OfType<Newtonsoft.Json.Linq.JObject>().ToDictionary(f => f.Value<string>("name"), StringComparer.Ordinal);
    var rows = new System.Collections.Generic.List<object[]>();
    foreach (var item in ((Newtonsoft.Json.Linq.JArray)selection["where"]).OfType<Newtonsoft.Json.Linq.JObject>())
    {
        var field = facts[item.Value<string>("field")]; string name = field.Value<string>("name"), sqlType = field.Value<string>("dataType"), opName = item.Value<string>("op");
        string joiner = rows.Count == 0 ? "" : "And";
        switch (opName)
        {
            case "isNull": rows.Add(new object[] { name, sqlType, "ISNULL", "", joiner, false, "", "" }); break;
            case "notNull": rows.Add(new object[] { name, sqlType, "ISNULL", "", joiner, true, "", "" }); break;
            // BEGINS escapes % but not _ or [ (12.2), so startsWith uses an escaped LIKE prefix, as contains does.
            case "startsWith": rows.Add(new object[] { name, sqlType, "LIKE", quote(likeLiteral(item.Value<string>("value")) + "%"), joiner, false, "", "" }); break;
            case "contains": rows.Add(new object[] { name, sqlType, "LIKE", quote("%" + likeLiteral(item.Value<string>("value")) + "%"), joiner, false, "", "" }); break;
            case "endsWith": rows.Add(new object[] { name, sqlType, "LIKE", quote("%" + likeLiteral(item.Value<string>("value"))), joiner, false, "", "" }); break;
            case "like": rows.Add(new object[] { name, sqlType, "LIKE", quote(item.Value<string>("value")), joiner, false, "", "" }); break;
            case "in": case "notIn": case "between":
            {
                var values = ((Newtonsoft.Json.Linq.JArray)item["values"]).Select(v => (string)v).ToArray();
                for (int i = 0; i < values.Length; i++)
                {
                    string compOp = opName == "in" ? "=" : opName == "notIn" ? "<>" : i == 0 ? ">=" : "<=";
                    string inner = opName == "in" ? "Or" : "And";
                    rows.Add(new object[] { name, sqlType, compOp, constant(field, values[i]), i == 0 ? joiner : inner, false, i == 0 ? "(" : "", i == values.Length - 1 ? ")" : "" });
                }
                break;
            }
            default:
            {
                string compOp = opName == "eq" ? "=" : opName == "ne" ? "<>" : opName == "lt" ? "<" : opName == "le" ? "<=" : opName == "gt" ? ">" : ">=";
                rows.Add(new object[] { name, sqlType, compOp, constant(field, item.Value<string>("value")), joiner, false, "", "" });
                break;
            }
        }
    }
    return rows;
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject[]> selectedFacts = selection =>
{
    var facts = ((Newtonsoft.Json.Linq.JArray)selection["fieldFacts"]).OfType<Newtonsoft.Json.Linq.JObject>().ToDictionary(f => f.Value<string>("name"), StringComparer.Ordinal);
    return ((Newtonsoft.Json.Linq.JArray)selection["fields"]).Select(f => facts[(string)f]).ToArray();
};
Func<Newtonsoft.Json.Linq.JObject, Ice.Tablesets.DynamicQueryTableset> tablesetOf = selection =>
    buildQuery(selection, selectedFacts(selection), criteriaOf(selection),
        ((Newtonsoft.Json.Linq.JArray)selection["order"]).OfType<Newtonsoft.Json.Linq.JObject>().Select(o => new[] { o.Value<string>("field"), o.Value<string>("direction") }).ToList());
// The public identity of a selection: everything except the dictionary facts it was validated against.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> publicSelection = selection =>
{
    var copy = (Newtonsoft.Json.Linq.JObject)selection.DeepClone(); copy.Remove("fieldFacts"); return copy;
};
// Result columns arrive in selection order under aliases c1..cn; each maps back to its field.
Func<Newtonsoft.Json.Linq.JObject, System.Data.DataTable, Newtonsoft.Json.Linq.JArray> columnsOf = (selection, table) =>
{
    var facts = selectedFacts(selection);
    if (table.Columns.Count != facts.Length) throw ferryError("INTEGRITY", "Execute returned " + table.Columns.Count + " columns for " + facts.Length + " selected fields.");
    return new Newtonsoft.Json.Linq.JArray(facts.Select((field, i) => new Newtonsoft.Json.Linq.JObject { ["name"] = field.Value<string>("name"), ["ordinal"] = i + 1,
        ["dataType"] = field.Value<string>("dataType"), ["nativeType"] = table.Columns[i].DataType.FullName, ["encoding"] = cellEncoding(table.Columns[i].DataType) }));
};
Func<string, int> pageSizeOf = name =>
{
    int? size = integralValue(a[name]);
    if (size == null || size < 0) throw ferryError("INVALID_REQUEST", "An explicit pageSize is required: 0 runs one execution, a positive value pages natively.");
    return size.Value;
};

if (op == "rows.query")
{
    int pageSize = pageSizeOf("pageSize"); bool withTotal = optionalBool("withTotal");
    var selection = selectionOf();
    var identity = publicSelection(selection); identity["pageSize"] = pageSize;
    string selectionDigest = digest(identity).Substring(0, 16);
    int page = 1; string cursorText = a.Value<string>("cursor");
    if (!String.IsNullOrEmpty(cursorText))
    {
        var parts = cursorText.Split(':');
        if (parts.Length != 3 || parts[0] != "p" || parts[2] != selectionDigest || !Int32.TryParse(parts[1], System.Globalization.NumberStyles.None, invariant, out page) || page < 2)
            throw ferryError("INVALID_REQUEST", "The cursor belongs to another selection; start a new query.");
    }
    var executed = execute(tablesetOf(selection), pageSize, page, withTotal && pageSize > 0);
    var table = executed.Item1;
    var columns = columnsOf(selection, table);
    var rows = new Newtonsoft.Json.Linq.JArray();
    foreach (System.Data.DataRow dataRow in table.Rows)
    {
        var record = new Newtonsoft.Json.Linq.JObject();
        for (int i = 0; i < columns.Count; i++) record[columns[i].Value<string>("name")] = cellValue(dataRow[i]);
        rows.Add(record);
    }
    bool pagingIgnored = pageSize > 0 && table.Rows.Count > pageSize;
    bool more = pageSize > 0 && !pagingIgnored && table.Rows.Count == pageSize && (executed.Item2 == null || (long)page * pageSize < executed.Item2.Value);
    if (more && page == Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "Native paging exceeds its Int32 page representation.");
    respond(new
    {
        table = selection.Value<string>("table"), page = pageSize == 0 ? 1 : page, pageSize, rowCount = table.Rows.Count,
        totalRows = executed.Item2, executionMs = executed.Item3, selectionDigest,
        nextCursor = more ? "p:" + (page + 1).ToString(invariant) + ":" + selectionDigest : null,
        orderKey = selection.Value<string>("orderKey"),
        consistency = pageSize == 0 || pagingIgnored ? "one-execution" : "one native page; every page is a fresh execution, so rows can move between pages when data changes" +
            (selection.Value<string>("orderKey") == null ? "; this table has no unique index, so equal rows can repeat or be skipped across pages" : ""),
        columns, order = selection["order"], rows
    });
    return;
}

// ---- Captures ----
// The normalized where as flat {field, op, set, value} records, the request's own shape (a group repeats per value).
Func<Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JArray> whereRows = normalized => new Newtonsoft.Json.Linq.JArray(
    (normalized as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>().SelectMany(w =>
        w["values"] is Newtonsoft.Json.Linq.JArray
            ? ((Newtonsoft.Json.Linq.JArray)w["values"]).Select(v => new Newtonsoft.Json.Linq.JObject { ["field"] = w["field"], ["op"] = w["op"], ["set"] = w["set"], ["value"] = v })
            : new[] { new Newtonsoft.Json.Linq.JObject { ["field"] = w["field"], ["op"] = w["op"], ["set"] = null, ["value"] = w["value"] } }));
Func<Newtonsoft.Json.Linq.JObject, object> captureReceipt = captured => new
{
    captureId = ownedId(captured.Value<string>("id")).ToString("D"), representation = captured.Value<string>("representation"),
    table = captured["facts"]?.Value<string>("table"), format = captured["facts"]?.Value<string>("format"), pageSize = captured["facts"]?.Value<int?>("pageSize"),
    byteLength = captured.Value<long?>("byteLength"), sha256 = captured.Value<string>("sha256"), consistency = captured.Value<string>("consistency"),
    rowCount = captured.Value<long?>("rowCount"), executions = captured.Value<int?>("executions"), orderKey = captured["facts"]?.Value<string>("orderKey"),
    elapsedMs = captured.Value<long?>("elapsedMs"), capturedAt = captured.Value<string>("capturedAt"),
    fields = captured["facts"]?["fields"] ?? new Newtonsoft.Json.Linq.JArray(), where = whereRows(captured["facts"]?["where"]),
    order = captured["facts"]?["order"] ?? new Newtonsoft.Json.Linq.JArray(), columns = captured["columns"] ?? new Newtonsoft.Json.Linq.JArray(),
    closed = captured.Value<bool?>("closed") == true
};
// A repeated call with the same captureId and facts returns the retained receipt; it never re-runs the work.
Func<string, Newtonsoft.Json.Linq.JObject, bool> retainedCapture = (captureId, facts) =>
{
    if (exists(captureId, "capture.json"))
    {
        var prior = loadOwned(captureId, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(prior["facts"], facts)) throw ferryError("CONFLICT", "Capture identity has different facts.");
        if (prior.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "This capture identity is closed.");
        prior["id"] = captureId; respond(captureReceipt(prior)); return true;
    }
    if (exists(captureId, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted capture cannot regenerate under its original ID. Close it and use a new captureId.");
    return false;
};
// One result cell as CSV text: invariant culture, ISO dates, Base64 bytes, empty for null; quoted when needed (as Baq).
Func<object, string> csvCell = value =>
{
    string text;
    if (value == null || value is DBNull) return "";
    if (value is DateTime) text = ((DateTime)value).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFK", invariant);
    else if (value is DateTimeOffset) text = ((DateTimeOffset)value).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", invariant);
    else if (value is bool) text = (bool)value ? "true" : "false";
    else if (value is byte[]) text = Convert.ToBase64String((byte[])value);
    else if (value is IFormattable) text = ((IFormattable)value).ToString(null, invariant);
    else text = value.ToString();
    if (text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 || (text.Length > 0 && (Char.IsWhiteSpace(text[0]) || Char.IsWhiteSpace(text[text.Length - 1])))) text = "\"" + text.Replace("\"", "\"\"") + "\"";
    return text;
};
if (op == "rows.capture")
{
    string captureId = required("captureId"), format = required("format");
    if (format != "csv" && format != "jsonl") throw ferryError("INVALID_REQUEST", "format must be csv or jsonl.");
    int pageSize = pageSizeOf("pageSize");
    ownedId(captureId); // Refuse a malformed captureId before any catalog or query work.
    var selection = selectionOf();
    var facts = publicSelection(selection); facts["operation"] = op; facts["format"] = format; facts["pageSize"] = pageSize;
    withOwned(captureId, true, () =>
    {
        if (retainedCapture(captureId, facts)) return;
        var tableset = tablesetOf(selection);
        // Admission: from here an interruption leaves an incomplete capture that is never re-run under this ID.
        createIntent(captureId, facts);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Newtonsoft.Json.Linq.JArray columns = null; string[] columnNames = null;
        long rowCount = 0; int executions = 0; bool pagingIgnored = false; string previousPage = null;
        using (var stream = createFile(captureId, "payload.bin"))
        using (var output = new System.IO.StreamWriter(stream, new System.Text.UTF8Encoding(false)))
        {
            output.NewLine = "\n";
            for (int page = 1; ; page++)
            {
                var executed = execute(tableset, pageSize, page, false);
                executions++;
                var table = executed.Item1;
                if (columns == null)
                {
                    columns = columnsOf(selection, table); columnNames = columns.Select(c => c.Value<string>("name")).ToArray();
                    if (format == "csv") output.WriteLine(String.Join(",", columnNames.Select(name => csvCell(name))));
                }
                else if (table.Columns.Count != columnNames.Length) throw ferryError("INTEGRITY", "Result columns changed between pages.");
                string pageDigest;
                using (var pageHash = System.Security.Cryptography.SHA256.Create())
                {
                    foreach (System.Data.DataRow dataRow in table.Rows)
                    {
                        string line;
                        if (format == "csv") line = String.Join(",", Enumerable.Range(0, columnNames.Length).Select(i => csvCell(dataRow[i])));
                        else
                        {
                            // JSON Lines keep native JSON types, as Baq results captures do.
                            var record = new Newtonsoft.Json.Linq.JObject();
                            for (int i = 0; i < columnNames.Length; i++) record[columnNames[i]] = dataRow.IsNull(i) ? Newtonsoft.Json.Linq.JValue.CreateNull() : Newtonsoft.Json.Linq.JToken.FromObject(dataRow[i]);
                            line = record.ToString(Newtonsoft.Json.Formatting.None);
                        }
                        output.WriteLine(line);
                        var lineBytes = System.Text.Encoding.UTF8.GetBytes(line + "\n"); pageHash.TransformBlock(lineBytes, 0, lineBytes.Length, null, 0);
                        rowCount++;
                    }
                    pageHash.TransformFinalBlock(new byte[0], 0, 0); pageDigest = BitConverter.ToString(pageHash.Hash);
                }
                // A full page equal to the one before means the server ignored PageNum; continuing would never end.
                // A result whose consecutive pages hold identical rows is refused too; pageSize 0 runs it once.
                if (pageSize > 0 && table.Rows.Count == pageSize && pageDigest == previousPage)
                    throw ferryError("INTEGRITY", "Native page " + page.ToString(invariant) + " repeated the page before it, so paging cannot advance; the capture is incomplete. Use pageSize 0 to run the query once.");
                previousPage = pageDigest;
                if (pageSize == 0) break;
                if (table.Rows.Count > pageSize) { pagingIgnored = true; break; }
                if (table.Rows.Count < pageSize) break;
                if (page == Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "Native paging exceeds its Int32 page representation.");
            }
            output.Flush();
        }
        var captured = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["representation"] = "results." + format, ["columns"] = columns, ["rowCount"] = rowCount, ["executions"] = executions,
            ["elapsedMs"] = watch.ElapsedMilliseconds, ["capturedAt"] = DateTime.UtcNow.ToString("o", invariant) };
        captured["consistency"] = pageSize == 0 || pagingIgnored ? "one-execution" : executions == 1 ? "one-page" :
            "paged-executions; rows can move between pages when data changes" + (selection.Value<string>("orderKey") == null ? "; no unique index orders this table" : "");
        using (var written = Sandbox.IO.File.OpenRead(ownedPath(captureId, "payload.bin"))) { captured["byteLength"] = written.Length; captured["sha256"] = shaStream(written); }
        saveOwned(captureId, "capture.json", captured);
        captured["id"] = captureId; respond(captureReceipt(captured));
    });
    return;
}
if (op == "capture.status")
{
    string statusId = required("captureId");
    withOwned(statusId, false, () =>
    {
        if (!exists(statusId, "capture.json")) { var intent = loadOwned(statusId, "intent.json"); respond(new { captureId = ownedId(statusId).ToString("D"), phase = "incomplete", facts = intent["facts"] }); return; }
        var state = loadOwned(statusId, "capture.json"); state["id"] = statusId; respond(captureReceipt(state));
    });
    return;
}
if (op == "capture.close")
{
    string closeId = required("captureId");
    if (!Sandbox.IO.Directory.Exists(ownedPath(closeId, ""))) { respond(new { captureId = ownedId(closeId).ToString("D"), closed = true }); return; }
    withOwned(closeId, false, () =>
    {
        // A refused request takes the lock but admits nothing; there is no capture to close.
        if (!exists(closeId, "capture.json") && !exists(closeId, "intent.json")) { respond(new { captureId = ownedId(closeId).ToString("D"), closed = true }); return; }
        var state = exists(closeId, "capture.json") ? loadOwned(closeId, "capture.json") : loadOwned(closeId, "intent.json");
        // A snapshot ID shares this folder layout, so its view.bin is released here too.
        if (exists(closeId, "payload.bin")) Sandbox.IO.File.Delete(ownedPath(closeId, "payload.bin"));
        if (exists(closeId, "view.bin")) Sandbox.IO.File.Delete(ownedPath(closeId, "view.bin"));
        state["closed"] = true; saveOwned(closeId, "capture.json", state);
        respond(new { captureId = ownedId(closeId).ToString("D"), closed = true });
    });
    return;
}

// ---- File views over a retained capture. Snapshots are streamed copies; nothing is buffered whole. ----
if (new[] { "list", "stat", "read.begin", "read.status", "read", "read.close", "read.acquire" }.Contains(op))
{
    var viewLocation = a["location"] as Newtonsoft.Json.Linq.JObject;
    if (viewLocation == null || viewLocation.Properties().Any(p => p.Name != "captureId" && p.Name != "representation"))
        throw ferryError("INVALID_REQUEST", "Use the complete structured Table location {captureId, representation?}.");
    string viewCapture = viewLocation.Value<string>("captureId"), viewRepresentation = viewLocation.Value<string>("representation");
    if (String.IsNullOrEmpty(viewCapture)) throw ferryError("INVALID_REQUEST", "A Table location names a captureId.");
    if (op == "read.close")
    {
        string closeSnapshot = required("snapshotId");
        if (!Sandbox.IO.Directory.Exists(ownedPath(closeSnapshot, ""))) { respond(new { closed = true }); return; }
        withOwned(closeSnapshot, false, () => {
            // An interrupted snapshot holds only its intent. It closes the same way, so a partial view.bin is released.
            var closing = exists(closeSnapshot, "capture.json") ? loadOwned(closeSnapshot, "capture.json") : loadOwned(closeSnapshot, "intent.json");
            if (closing["facts"].Value<string>("captureId") != ownedId(viewCapture).ToString("D") || (viewRepresentation != null && closing["facts"].Value<string>("representation") != viewRepresentation))
                throw ferryError("CONFLICT", "Snapshot location changed.");
            if (exists(closeSnapshot, "view.bin")) Sandbox.IO.File.Delete(ownedPath(closeSnapshot, "view.bin"));
            closing["closed"] = true; saveOwned(closeSnapshot, "capture.json", closing); respond(new { closed = true });
        });
        return;
    }
    Newtonsoft.Json.Linq.JObject retained = null;
    withOwned(viewCapture, false, () => retained = loadOwned(viewCapture, "capture.json"));
    if (retained.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "The source capture was closed.");
    if (viewRepresentation != null && viewRepresentation != retained.Value<string>("representation")) throw ferryError("REPRESENTATION_UNAVAILABLE", "This capture holds " + retained.Value<string>("representation") + ".");
    viewRepresentation = retained.Value<string>("representation");
    var viewFacts = new Newtonsoft.Json.Linq.JObject { ["captureId"] = ownedId(viewCapture).ToString("D"), ["representation"] = viewRepresentation };
    Func<object> fileInfo = () => new {
        location = new { captureId = ownedId(viewCapture).ToString("D"), representation = viewRepresentation },
        kind = "file", fileName = viewRepresentation, contentType = viewRepresentation.EndsWith(".csv") ? "text/csv; charset=utf-8" : "application/x-ndjson",
        byteLength = retained.Value<long?>("byteLength"), revision = retained.Value<string>("sha256"),
        provider = new { nativeSourceView = "DynamicQuerySvc.Execute", table = retained["facts"].Value<string>("table") } };
    if (op == "list") { respond(new { files = new[] { fileInfo() }, nextCursor = (string)null }); return; }
    if (op == "stat") { respond(new { exists = true, file = fileInfo() }); return; }
    string snapshot = required("snapshotId");
    if (ownedId(snapshot) == ownedId(viewCapture)) throw ferryError("CONFLICT", "Snapshot and source capture need distinct identities.");
    withOwned(snapshot, op == "read.begin", () =>
    {
        if (op == "read.begin" && !exists(snapshot, "capture.json"))
        {
            if (exists(snapshot, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted snapshot cannot be recreated under the same ID.");
            createIntent(snapshot, viewFacts);
            // Stream the retained payload into the snapshot and verify its hash on the way through.
            string copied;
            using (var source = Sandbox.IO.File.OpenRead(ownedPath(viewCapture, "payload.bin")))
            using (var target = createFile(snapshot, "view.bin"))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                var buffer = new byte[81920]; int n;
                while ((n = source.Read(buffer, 0, buffer.Length)) > 0) { hash.TransformBlock(buffer, 0, n, null, 0); target.Write(buffer, 0, n); }
                hash.TransformFinalBlock(buffer, 0, 0); target.Flush();
                copied = BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
            }
            if (copied != retained.Value<string>("sha256")) { Sandbox.IO.File.Delete(ownedPath(snapshot, "view.bin")); throw ferryError("INTEGRITY", "Captured bytes changed."); }
            saveOwned(snapshot, "capture.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = viewFacts, ["byteLength"] = retained.Value<long>("byteLength"),
                ["sha256"] = copied, ["revision"] = copied, ["consistency"] = "retained-capture" });
        }
        var saved = loadOwned(snapshot, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(saved["facts"], viewFacts)) throw ferryError("CONFLICT", "The snapshot belongs to another location.");
        if (op == "read.begin" || op == "read.status")
        {
            if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot identity is closed; it cannot be regenerated.");
            using (var retainedView = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
                if (retainedView.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot length changed.");
            respond(new { snapshotId = snapshot, location = viewLocation, byteLength = saved.Value<long>("byteLength"),
                contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), consistency = saved.Value<string>("consistency") }); return;
        }
        if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot content has been released.");
        if (op == "read.acquire")
        {
            nativeCapabilities = snapshotCopy(() => Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")), saved.Value<long>("byteLength"), saved.Value<string>("sha256")); return;
        }
        long offset = a.Value<long?>("offset") ?? -1; int length = integralValue(a["length"]) ?? -1;
        if (offset < 0 || length < 1) throw ferryError("INVALID_REQUEST", "Read needs a nonnegative offset and positive length.");
        byte[] part;
        using (var stream = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
        {
            if (stream.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot content length changed.");
            int count = (int)Math.Min((long)length, stream.Length - Math.Min(offset, stream.Length)); part = new byte[count]; stream.Position = Math.Min(offset, stream.Length);
            for (int received = 0; received < count;)
            { int n = stream.Read(part, received, count - received); if (n == 0) throw ferryError("INTEGRITY", "Short snapshot read."); received += n; }
        }
        oBase64 = Convert.ToBase64String(part); respond(new { offset, bytesRead = part.Length, byteLength = saved.Value<long>("byteLength"), sha256 = sha(part),
            contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), location = viewLocation });
    });
    return;
}
throw ferryError("UNQUALIFIED_OPERATION", "This Table operation is declared but not implemented.");
}
finally { releaseTables(); }
