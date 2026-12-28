// Reports: report styles, Report Data Definitions (RDD), SSRS layouts (RDL), custom report store history,
// structured output definitions and electronic interfaces. Composed by typed_contract.py with
// plugins/reports/{Reads,Package,Writes,Views}.cs.
// Every service runs as the authenticated caller; Epicor security decides. No SQL text, Db access or reflection.
// Layouts are read only with ExportSsrsRdl: ExportSsrsReports, PrepareZipWithSsrsReports and the Collect
// methods redeploy the stored report first.
oResult = ""; oBase64 = "";
Func<string, string, Exception> ferryError = (code, message) =>
{
    var failure = new Ice.BLException(message);
    failure.Data["Ferry.v1.Code"] = code;
    failure.Data["Ferry.v1.Retryable"] = false;
    failure.Data["Ferry.v1.Uncertain"] = false;
    return failure;
};
// A native write that may have taken effect: the caller reconciles before trying anything else.
Func<string, string, Exception> uncertainError = (code, message) =>
{
    var failure = ferryError(code, message);
    failure.Data["Ferry.v1.Uncertain"] = true;
    return failure;
};
Func<string, Newtonsoft.Json.Linq.JObject> parseObject = text => { using (var reader = new System.IO.StringReader(text)) using (var json = new Newtonsoft.Json.JsonTextReader(reader) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }) return Newtonsoft.Json.Linq.JObject.Load(json); };
var a = parseObject(iArguments ?? "{}");
var op = iOperation ?? "";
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
Action<object> respond = value =>
{
    var publicValue = Newtonsoft.Json.Linq.JToken.FromObject(value);
    Action<Newtonsoft.Json.Linq.JToken, bool> inspectShape = null;
    inspectShape = (token, insideRecord) => {
        if (token is Newtonsoft.Json.Linq.JArray) { if (insideRecord) throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "A nested native record collection needs an explicit Reports projection."); foreach (var item in (Newtonsoft.Json.Linq.JArray)token) inspectShape(item, true); }
        else if (token is Newtonsoft.Json.Linq.JObject) foreach (var member in ((Newtonsoft.Json.Linq.JObject)token).Properties()) inspectShape(member.Value, insideRecord);
    };
    inspectShape(publicValue, false); oResult = publicValue.ToString(Newtonsoft.Json.Formatting.None);
};
__REPORTS_CONTRACT__
if (op == "describe")
{
    respond(new { contractVersion = 1, name = "Reports", contentType = "epicor.reports",
        operations = new[] { __REPORTS_OPERATIONS__ }, operationEffects = reportsOperationEffects,
        locationFields = new[] {
            new { name = "kind", type = "string", required = false },
            new { name = "path", type = "string", required = false },
            new { name = "rptDefId", type = "string", required = false },
            new { name = "reportId", type = "string", required = false },
            new { name = "styleNum", type = "integer", required = false },
            new { name = "printProgram", type = "string", required = false },
            new { name = "version", type = "integer", required = false },
            new { name = "captureId", type = "string", required = false },
            new { name = "representation", type = "string", required = false } },
        metadataFields = new[] { new { name = "nativeSourceView", type = "string", editable = false, filterable = false } },
        capabilities = new { publication = "operation", replacement = new[] { "rdl.publish" },
            readSnapshot = true, snapshotRequired = true, rangeRead = true, wholeObjectBuffering = true,
            qualification = "see schema.describe", nativeSourceView = "ReportSvc, RptDataDefSvc, CustomReportStoreHistorySvc, StructuredOutputDefinitionSvc",
            layoutReads = "ExportSsrsRdl only; the redeploying exporters are never called" } });
    return;
}
if (op == "schema.describe") { respond(reportsSchema); return; }
if (!reportsOperationEffects.Any(row => row.Value<string>("operation") == op))
    throw ferryError("INVALID_REQUEST", "Unknown Reports operation.");
Func<string, string> required = name =>
{
    var value = a.Value<string>(name);
    if (String.IsNullOrEmpty(value)) throw ferryError("INVALID_REQUEST", "Required Reports value: " + name);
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
Func<string, int> requiredInt = name =>
{
    int? value = integralValue(a[name]);
    if (value == null) throw ferryError("INVALID_REQUEST", "Required integer Reports value (Int32): " + name);
    return value.Value;
};
Func<string, bool?> optionalBool = name =>
{
    var token = a[name];
    if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null) return null;
    if (token.Type != Newtonsoft.Json.Linq.JTokenType.Boolean) throw ferryError("INVALID_REQUEST", name + " must be true or false.");
    return (bool)token;
};
// Native where clauses are built only from equality and prefix facts; values are quoted with doubled single quotes.
Func<string, string> quoted = value => "'" + (value ?? "").Replace("'", "''") + "'";
Func<string, string> likePrefix = value => "'" + (value ?? "").Replace("'", "''").Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%'";

// ---- Owned state: one folder per caller-chosen UUID under the caller's own UserData sandbox. ----
Func<string, Guid> ownedId = value =>
{
    Guid id;
    if (!Guid.TryParse(value, out id) || id == Guid.Empty) throw ferryError("INVALID_REQUEST", "A nonempty UUID is required.");
    return id;
};
Func<string, string, Ice.Customization.Sandbox.FilePath> ownedPath = (id, leaf) =>
    new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryReports", Session.CompanyID, ownedId(id).ToString("N"), leaf));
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
    if (!Sandbox.IO.Directory.Exists(directory)) throw ferryError("NOT_FOUND", "Owned Reports state does not exist.");
    System.IO.Stream writer;
    try { writer = Sandbox.IO.File.Open(ownedPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
    catch (Exception openFailure) when (lockBusy(openFailure))
    {
        // Another call holds this ID. Nothing ran, so the same request can be sent again.
        var busy = ferryError("CONFLICT", "Another call is using this Reports ID; nothing was changed. Retry the same request.");
        busy.Data["Ferry.v1.Retryable"] = true; throw busy;
    }
    using (writer) action();
};
Func<string, string, Newtonsoft.Json.Linq.JObject> loadOwned = (id, leaf) =>
{
    if (!Sandbox.IO.File.Exists(ownedPath(id, leaf))) throw ferryError("NOT_FOUND", "Owned Reports state does not exist.");
    var saved = parseObject(Sandbox.IO.File.ReadAllText(ownedPath(id, leaf)));
    string checksum = saved.Value<string>("stateHash"); saved.Remove("stateHash");
    if (checksum != digest(saved) || saved.Value<string>("id") != ownedId(id).ToString("N") ||
        saved.Value<string>("company") != Session.CompanyID || saved.Value<string>("user") != Session.UserID)
        throw ferryError("INTEGRITY", "Reports state is corrupt or belongs to another caller.");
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
Action<string, string, byte[]> writeBytes = (id, leaf, content) =>
{
    using (var stream = createFile(id, leaf)) { stream.Write(content, 0, content.Length); stream.Flush(); }
};

// ---- Native shapes ----
// Native Guid cells become canonical strings once; Int64 revisions stay exact as decimal text.
Action<Newtonsoft.Json.Linq.JObject> nativeRows = tableset =>
{
    tableset.Remove("ExtensionTables");
    foreach (var nativeTable in tableset.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var nativeRow in ((Newtonsoft.Json.Linq.JArray)nativeTable.Value).OfType<Newtonsoft.Json.Linq.JObject>())
        {
            nativeRow.Remove("ColumnNames"); nativeRow.Remove("SpecifiedProperties"); if (nativeRow["UserDefinedColumns"] is Newtonsoft.Json.Linq.JObject userColumns && !userColumns.HasValues) nativeRow.Remove("UserDefinedColumns");
            foreach (var guidCell in nativeRow.Properties().Where(p => p.Value.Type == Newtonsoft.Json.Linq.JTokenType.Guid).ToArray())
                guidCell.Value = ((Guid)guidCell.Value).ToString("D");
            if (nativeRow["SysRevID"] != null && nativeRow["SysRevID"].Type == Newtonsoft.Json.Linq.JTokenType.Integer) nativeRow["SysRevID"] = nativeRow["SysRevID"].ToString();
        }
};
Func<object, Newtonsoft.Json.Linq.JObject> tablesetJson = tableset => { var value = Newtonsoft.Json.Linq.JObject.FromObject(tableset); nativeRows(value); return value; };
// An untyped native DataSet keeps its exact column types only as XML with the inline schema. JSON would
// turn byte[] columns (for example images) into strings that Epicor cannot import back.
Func<System.Data.DataSet, string> dataSetXml = data =>
{
    using (var writer = new System.IO.StringWriter(System.Globalization.CultureInfo.InvariantCulture)) { data.WriteXml(writer, System.Data.XmlWriteMode.WriteSchema); return writer.ToString(); }
};
// Streams the same XML (UTF-8, no BOM) without building it in memory. An electronic interface export can be
// too large to buffer as one string. Character checks are off on both sides: EI Sources text can hold NUL
// characters, which DataSet's own text writer emits unchecked.
Action<System.Data.DataSet, System.IO.Stream> writeDataSetXml = (data, target) =>
{
    using (var writer = System.Xml.XmlWriter.Create(target, new System.Xml.XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), CloseOutput = false, CheckCharacters = false }))
        data.WriteXml(writer, System.Data.XmlWriteMode.WriteSchema);
};
Func<System.IO.Stream, System.Data.DataSet> dataSetFromStream = source =>
{
    var data = new System.Data.DataSet();
    var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, CloseInput = false, CheckCharacters = false };
    using (var reader = System.Xml.XmlReader.Create(source, settings)) data.ReadXml(reader, System.Data.XmlReadMode.ReadSchema);
    return data;
};
Func<string, System.Data.DataSet> dataSetFromXml = text =>
{
    var data = new System.Data.DataSet();
    var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
    using (var reader = System.Xml.XmlReader.Create(new System.IO.StringReader(text), settings)) data.ReadXml(reader, System.Data.XmlReadMode.ReadSchema);
    return data;
};
// SHA-256 of streamed content without keeping it.
Func<Action<System.IO.Stream>, string> shaOfWriter = produce =>
{
    using (var hash = System.Security.Cryptography.SHA256.Create())
    {
        using (var sink = new System.Security.Cryptography.CryptoStream(System.IO.Stream.Null, hash, System.Security.Cryptography.CryptoStreamMode.Write))
        { produce(sink); sink.FlushFinalBlock(); }
        return String.Concat(hash.Hash.Select(b => b.ToString("x2")));
    }
};
Func<byte[], System.Xml.Linq.XDocument> parseXml = xmlBytes =>
{
    var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
    using (var memory = new System.IO.MemoryStream(xmlBytes)) using (var reader = System.Xml.XmlReader.Create(memory, settings)) return System.Xml.Linq.XDocument.Load(reader);
};

// ---- Report paths ----
// PrintProgram holds display paths relative to the report server root, separated by commas
// (reports/CustomReports/Folder/Name). Case variants are distinct paths; nothing is normalized.
Func<string, string[]> splitPrintProgram = text => (text ?? "").Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
Func<string, string> folderOf = path => { int slash = path.LastIndexOf('/'); return slash < 0 ? "" : path.Substring(0, slash); };
Func<string, string> nameOf = path => path.Substring(path.LastIndexOf('/') + 1);
Func<string, bool> customPath = path => path.StartsWith("reports/CustomReports/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/reports/CustomReports/", StringComparison.OrdinalIgnoreCase);
// Folder names on the report server may not contain these characters (the Epicor report copy rules).
Func<string, bool> validFolderName = name => !String.IsNullOrWhiteSpace(name) && name.IndexOfAny(";?:@&=+$,\\*<>|\"/".ToCharArray()) < 0;
// The Epicor report folder hash (GetReportHash): the RDL bytes concatenated in name order (".rdl" removed),
// SHA-256, lowercase hex. Epicor orders with the default string comparer; Ferry uses the invariant culture.
Func<System.Collections.Generic.IEnumerable<Tuple<string, byte[]>>, string> reportHash = files =>
{
    using (var all = new System.IO.MemoryStream())
    {
        foreach (var file in files.OrderBy(f => f.Item1.EndsWith(".rdl") ? f.Item1.Substring(0, f.Item1.Length - 4) : f.Item1, StringComparer.InvariantCulture))
            all.Write(file.Item2, 0, file.Item2.Length);
        all.Position = 0;
        return shaStream(all);
    }
};
// Relative subreport names in an RDL (<Subreport><ReportName>), resolved against the main report's folder.
Func<byte[], string, string[]> subreportPaths = (rdl, mainPath) =>
{
    var document = parseXml(rdl);
    return document.Descendants().Where(e => e.Name.LocalName == "Subreport")
        .SelectMany(e => e.Elements().Where(c => c.Name.LocalName == "ReportName"))
        .Select(e => (e.Value ?? "").Trim()).Where(n => n.Length > 0 && !n.StartsWith("/") && !n.Contains("://"))
        .Select(n => folderOf(mainPath) + "/" + n).Distinct(StringComparer.Ordinal).ToArray();
};

// ---- Native reads ----
Func<string, byte[]> exportRdl = path =>
{
    byte[] bytes = null;
    try { this.CallService<Ice.Contracts.ReportSvcContract>(svc => bytes = svc.ExportSsrsRdl(path)); }
    catch (Exception failure) { throw ferryError("LAYOUT_UNAVAILABLE", "The report server returned no layout for " + path + ": " + failure.Message); }
    if (bytes == null || bytes.Length == 0) throw ferryError("LAYOUT_UNAVAILABLE", "The report server returned an empty layout for " + path + ".");
    return bytes;
};
// Unsaved single-table query, the same native route the Ferry host uses for discovery. Fields and
// criteria are fixed by this provider; caller values reach the query only as quoted constants.
Func<string, string, string[][], System.Collections.Generic.List<string[]>, System.Data.DataTable> unsavedQuery = (schemaName, tableName, fields, criteria) =>
{
    const string queryId = "FerryReportsCatalog";
    string subQuery = Guid.NewGuid().ToString("D");
    Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> keyed = row => { row["Company"] = Session.CompanyID; row["QueryID"] = queryId; return row; };
    var query = new Newtonsoft.Json.Linq.JObject
    {
        ["DynamicQuery"] = new Newtonsoft.Json.Linq.JArray(keyed(new Newtonsoft.Json.Linq.JObject { ["IsShared"] = true, ["XCompany"] = false, ["Updatable"] = false, ["ExtQuery"] = false, ["ExtDatasourceName"] = "", ["SystemFlag"] = false, ["AllCompanies"] = false, ["UseLiveDB"] = false })),
        ["QuerySubQuery"] = new Newtonsoft.Json.Linq.JArray(keyed(new Newtonsoft.Json.Linq.JObject { ["SubQueryID"] = subQuery, ["Name"] = "Main", ["Type"] = "TopLevel", ["Seq"] = 1, ["IsUnion"] = false, ["LeftP"] = "", ["RightP"] = "", ["SelectListClause"] = "All", ["TopRowExpr"] = 0, ["TopInPercent"] = false, ["TopWithTies"] = false, ["OrderByOffSet"] = "", ["OrderByFetch"] = "" })),
        ["QueryTable"] = new Newtonsoft.Json.Linq.JArray(keyed(new Newtonsoft.Json.Linq.JObject { ["SubQueryID"] = subQuery, ["TableID"] = "t", ["Seq"] = 1, ["DBSchemaName"] = schemaName, ["DBTableName"] = tableName, ["TableType"] = "DB", ["IsSummaryTable"] = false, ["IsVisibleInDesigner"] = true, ["Modifiers"] = "", ["SystemFlag"] = false })),
        ["QueryField"] = new Newtonsoft.Json.Linq.JArray(fields.Select((f, i) => keyed(new Newtonsoft.Json.Linq.JObject { ["SubQueryID"] = subQuery, ["TableID"] = "t", ["FieldName"] = f[0], ["Seq"] = i + 1, ["DBSchemaName"] = schemaName, ["DBTableName"] = tableName, ["DBFieldName"] = f[0], ["DataType"] = f[1], ["External"] = false, ["IsCalculated"] = false, ["Formula"] = "", ["Aggregation"] = "", ["IsGroupBy"] = false, ["UseLike"] = false, ["Updatable"] = false, ["RaiseEvent"] = false, ["DropDown"] = false, ["Alias"] = "t_" + f[0] }))),
        ["QueryWhereItem"] = new Newtonsoft.Json.Linq.JArray(criteria.Select((c, i) => keyed(new Newtonsoft.Json.Linq.JObject { ["SubQueryID"] = subQuery, ["TableID"] = "t", ["CriteriaID"] = Guid.NewGuid().ToString("D"), ["Seq"] = i + 1, ["FieldName"] = c[0], ["DataType"] = c[1], ["CompOp"] = c[2], ["AndOr"] = i == 0 ? "" : "And", ["Neg"] = false, ["LeftP"] = "", ["RightP"] = "", ["IsConst"] = true, ["CriteriaType"] = 0, ["ToTableID"] = "", ["ToFieldName"] = "", ["ToDataType"] = c[1], ["RValue"] = c[3], ["ExtSecurity"] = false })))
    };
    foreach (string empty in new[] { "QueryRelation", "QueryRelationField", "QueryCtrl", "QueryCtrlValues", "QueryCustomAction", "QueryExecuteSetting", "QueryParameter", "QueryReference", "QueryParameterBinding", "QuerySortBy", "QueryGroupBy", "QueryFieldAttribute", "QueryFunctionCall", "QueryUpdateField", "QueryUpdateSettings", "QueryValueSetItems", "ExtensionTables" })
        query[empty] = new Newtonsoft.Json.Linq.JArray();
    var tableset = Newtonsoft.Json.JsonConvert.DeserializeObject<Ice.Tablesets.DynamicQueryTableset>(query.ToString(Newtonsoft.Json.Formatting.None));
    System.Data.DataSet result = null;
    this.CallService<Ice.Contracts.DynamicQuerySvcContract>(svc => result = svc.Execute(tableset, new Ice.Tablesets.QueryExecutionTableset()));
    if (result == null || !result.Tables.Contains("Results")) throw ferryError("INTEGRITY", "The catalog query returned no Results table.");
    if (result.Tables.Contains("Errors") && result.Tables["Errors"].Rows.Count > 0) throw ferryError("QUERY_FAILED", "The catalog query reported errors.");
    return result.Tables["Results"];
};
Func<string, int, Newtonsoft.Json.Linq.JObject> exportStyle = (reportId, styleNum) =>
{
    Ice.Tablesets.ReportTableset native = null;
    try { this.CallService<Ice.Contracts.ReportSvcContract>(svc => native = svc.ExportReportStyle(reportId, styleNum)); }
    catch (Ice.BLException failure) { throw ferryError("NOT_FOUND", "The exact report style is absent or not readable by this caller: " + failure.Message); }
    catch (Exception failure)
    {
        // Epicor 12.2 raises "ReportStyle not found." as a record-not-found server exception, not a BLException.
        // Confirm absence through the catalog query instead of classifying exception types.
        var present = unsavedQuery("Ice", "ReportStyle", new[] { new[] { "ReportID", "nvarchar" }, new[] { "StyleNum", "int" } },
            new System.Collections.Generic.List<string[]> { new[] { "ReportID", "nvarchar", "=", quoted(reportId) }, new[] { "StyleNum", "int", "=", styleNum.ToString(System.Globalization.CultureInfo.InvariantCulture) } });
        if (present.Rows.Count == 0) throw ferryError("NOT_FOUND", "The exact report style is absent or not readable by this caller: " + failure.Message);
        throw;
    }
    var style = tablesetJson(native);
    var rows = style["ReportStyle"] as Newtonsoft.Json.Linq.JArray;
    if (rows == null || !rows.OfType<Newtonsoft.Json.Linq.JObject>().Any(r => r.Value<string>("ReportID") == reportId && r.Value<int>("StyleNum") == styleNum))
        throw ferryError("NOT_FOUND", "The exact report style is absent or not readable by this caller.");
    return style;
};
Func<Newtonsoft.Json.Linq.JObject, string, int, Newtonsoft.Json.Linq.JObject> styleRow = (style, reportId, styleNum) =>
    ((Newtonsoft.Json.Linq.JArray)style["ReportStyle"]).OfType<Newtonsoft.Json.Linq.JObject>().First(r => r.Value<string>("ReportID") == reportId && r.Value<int>("StyleNum") == styleNum);
Func<string, string> exportRdd = rptDefId =>
{
    bool found = false;
    this.CallService<Ice.Contracts.RptDataDefSvcContract>(svc => found = svc.DoesRptExist(rptDefId));
    if (!found) throw ferryError("NOT_FOUND", "The Report Data Definition is absent or not readable by this caller.");
    string xml = null;
    this.CallService<Ice.Contracts.RptDataDefSvcContract>(svc => xml = svc.ExportReport(rptDefId));
    if (String.IsNullOrEmpty(xml)) throw ferryError("EXPORT_FAILED", "ExportReport returned no definition for " + rptDefId + ".");
    return xml;
};
// Row counts per RDD table and the rows still marked SystemFlag = true. A "mixed" custom RDD keeps them.
// Native ImportReport re-inserts them unchanged, so Ferry ships the XML as Epicor produced it.
Func<string, Newtonsoft.Json.Linq.JObject> rddFacts = xml =>
{
    var document = parseXml(System.Text.Encoding.UTF8.GetBytes(xml));
    var root = document.Root;
    if (root == null || root.Name.LocalName != "RptDataDefDataSet") throw ferryError("INVALID_REQUEST", "An RDD is an RptDataDefDataSet document.");
    var headers = root.Elements().Where(e => e.Name.LocalName == "RptDataDef").ToArray();
    if (headers.Length != 1) throw ferryError("INVALID_REQUEST", "An RDD document holds exactly one RptDataDef header.");
    Func<System.Xml.Linq.XElement, string, string> cell = (row, name) => row.Elements().Where(e => e.Name.LocalName == name).Select(e => e.Value).FirstOrDefault();
    var tables = new Newtonsoft.Json.Linq.JArray(); long systemRows = 0;
    foreach (var group in root.Elements().GroupBy(e => e.Name.LocalName).OrderBy(g => g.Key, StringComparer.Ordinal))
    {
        long marked = group.Key == "RptDataDef" ? 0 : group.LongCount(row => String.Equals(cell(row, "SystemFlag"), "true", StringComparison.OrdinalIgnoreCase));
        systemRows += marked;
        tables.Add(new Newtonsoft.Json.Linq.JObject { ["table"] = group.Key, ["rows"] = group.LongCount(), ["systemRows"] = marked });
    }
    return new Newtonsoft.Json.Linq.JObject { ["rptDefId"] = cell(headers[0], "RptDefID"),
        ["systemRdd"] = String.Equals(cell(headers[0], "SystemFlag"), "true", StringComparison.OrdinalIgnoreCase),
        ["containsSystemRows"] = systemRows > 0, ["systemRowCount"] = systemRows, ["tables"] = tables };
};
// Main and subreport layouts for a PrintProgram, each exported once. A missing layout is recorded
// per path (a style can point at an RDL that no longer exists on the report server).
Func<string[], Tuple<Newtonsoft.Json.Linq.JArray, System.Collections.Generic.Dictionary<string, byte[]>>> resolveLayouts = mains =>
{
    var outcomes = new Newtonsoft.Json.Linq.JArray();
    var bytesByPath = new System.Collections.Generic.Dictionary<string, byte[]>(StringComparer.Ordinal);
    var queue = new System.Collections.Generic.Queue<Tuple<string, string>>(mains.Select(m => Tuple.Create(m, (string)null)));
    while (queue.Count > 0)
    {
        var next = queue.Dequeue();
        if (bytesByPath.ContainsKey(next.Item1) || outcomes.OfType<Newtonsoft.Json.Linq.JObject>().Any(o => o.Value<string>("path") == next.Item1)) continue;
        var outcome = new Newtonsoft.Json.Linq.JObject { ["path"] = next.Item1, ["role"] = next.Item2 == null ? "main" : "subreport", ["parent"] = next.Item2 };
        try
        {
            var bytes = exportRdl(next.Item1); bytesByPath[next.Item1] = bytes;
            outcome["status"] = "exported"; outcome["byteLength"] = bytes.LongLength; outcome["sha256"] = sha(bytes);
            outcome["utf8Bom"] = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string[] children;
            try { children = subreportPaths(bytes, next.Item1); }
            catch (System.Xml.XmlException) { children = new string[0]; outcome["xml"] = "unparsed"; }
            foreach (string child in children) queue.Enqueue(Tuple.Create(child, next.Item1));
        }
        catch (Exception failure)
        {
            string code = failure.Data["Ferry.v1.Code"] as string;
            outcome["status"] = code == "LAYOUT_UNAVAILABLE" ? "missing-layout" : "failed"; outcome["message"] = failure.Message;
        }
        outcomes.Add(outcome);
    }
    return Tuple.Create(outcomes, bytesByPath);
};
Func<Newtonsoft.Json.Linq.JArray, System.Collections.Generic.Dictionary<string, byte[]>, Newtonsoft.Json.Linq.JArray> folderHashes = (outcomes, bytesByPath) =>
    new Newtonsoft.Json.Linq.JArray(bytesByPath.Keys.GroupBy(folderOf, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new Newtonsoft.Json.Linq.JObject {
        ["folder"] = g.Key, ["layouts"] = g.Count(), ["reportHash"] = reportHash(g.Select(p => Tuple.Create(nameOf(p), bytesByPath[p]))),
        ["scope"] = "resolved layouts only; Epicor hashes every report in the folder" }));
Func<System.Data.DataRow, string, string> cellText = (row, column) => row.Table.Columns.Contains(column) && !row.IsNull(column) ? Convert.ToString(row[column], System.Globalization.CultureInfo.InvariantCulture) : null;
// In-memory pages over one complete native result: cursor "o:<offset>:<selection digest>".
Func<string, int> pageStart = selectionDigest =>
{
    string cursorText = a.Value<string>("cursor"); int offset = 0;
    if (!String.IsNullOrEmpty(cursorText))
    {
        var parts = cursorText.Split(':');
        if (parts.Length != 3 || parts[0] != "o" || parts[2] != selectionDigest || !Int32.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out offset) || offset < 1)
            throw ferryError("INVALID_REQUEST", "The cursor belongs to another selection; start a new listing.");
    }
    return offset;
};
Func<string, int, int, int, string> nextCursor = (selectionDigest, pageSize, offset, total) =>
    pageSize > 0 && offset + pageSize < total ? "o:" + (offset + pageSize).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + selectionDigest : null;
Func<string, int> requiredPageSize = name =>
{
    var token = a[name];
    if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null) throw ferryError("INVALID_REQUEST", "An explicit pageSize is required; 0 returns the complete list.");
    int pageSize = integralValue(token) ?? throw ferryError("INVALID_REQUEST", name + " must be a whole number.");
    if (pageSize < 0) throw ferryError("INVALID_REQUEST", "pageSize cannot be negative.");
    return pageSize;
};
Func<string, Newtonsoft.Json.Linq.JArray> historyList = printProgram =>
{
    Ice.Tablesets.CustomReportStoreHistoryListTableset listed = null;
    this.CallService<Ice.Contracts.CustomReportStoreHistorySvcContract>(svc => listed = svc.GetCustomReportStoreHistoryByPrintProgram(printProgram));
    var value = tablesetJson(listed);
    return value["CustomReportStoreHistoryList"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
};
// Display paths that can list a stored path: the text from its "reports/" segment, and that text without "Tenants/<tenant>/".
Func<string, string[]> historyDisplayCandidates = fullPath =>
{
    string text = (fullPath ?? "").Replace('\\', '/');
    int at = text.StartsWith("reports/", StringComparison.OrdinalIgnoreCase) ? 0 : text.IndexOf("/reports/", StringComparison.OrdinalIgnoreCase);
    if (at < 0) return new string[0];
    string display = text.Substring(at == 0 ? 0 : at + 1);
    const string tenants = "reports/CustomReports/Tenants/";
    var candidates = new System.Collections.Generic.List<string> { display };
    if (display.StartsWith(tenants, StringComparison.OrdinalIgnoreCase))
    {
        int slash = display.IndexOf('/', tenants.Length);
        if (slash > tenants.Length) candidates.Add("reports/CustomReports/" + display.Substring(slash + 1));
    }
    return candidates.ToArray();
};
// GetByID needs the stored full path (the display path finds nothing). Content is the published bundle ZIP.
// GetByID raises for an absent version and for other failures alike. Only a listing that succeeds without the version confirms absence.
Func<string, int, Tuple<Newtonsoft.Json.Linq.JObject, byte[]>> historyVersion = (fullPath, version) =>
{
    Ice.Tablesets.CustomReportStoreHistoryTableset found = null;
    try { this.CallService<Ice.Contracts.CustomReportStoreHistorySvcContract>(svc => found = svc.GetByID(fullPath, version)); }
    catch (Exception failure)
    {
        var candidates = historyDisplayCandidates(fullPath);
        bool absent = candidates.Length > 0;
        foreach (string candidate in candidates)
        {
            try
            {
                if (historyList(candidate).OfType<Newtonsoft.Json.Linq.JObject>().Any(r => r.Value<string>("PrintProgram") == fullPath && integralValue(r["Version"]) == version)) absent = false;
            }
            catch (Exception) { absent = false; }
        }
        if (absent) throw ferryError("NOT_FOUND", "History version " + version + " of " + fullPath + " is absent: " + failure.Message);
        throw;
    }
    var row = found == null ? null : found.CustomReportStoreHistory.FirstOrDefault();
    if (row == null) throw ferryError("NOT_FOUND", "History version " + version + " of " + fullPath + " is absent.");
    byte[] content = row.Content ?? new byte[0];
    var facts = new Newtonsoft.Json.Linq.JObject { ["printProgram"] = row.PrintProgram, ["version"] = row.Version, ["contentHash"] = row.ContentHash,
        ["createdBy"] = row.CreatedBy, ["createdOn"] = row.CreatedOn.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
        ["byteLength"] = content.LongLength, ["sha256"] = sha(content) };
    // A bundle written by ExtractAndUploadReportsZip keeps a reports/ tree; ImportCustomSsrsReports stores flat entries.
    // The native restore cannot read flat entries: it fails with a NullReferenceException (HTTP 500 on cloud).
    try
    {
        using (var zip = new System.IO.Compression.ZipArchive(new System.IO.MemoryStream(content), System.IO.Compression.ZipArchiveMode.Read))
        {
            facts["entries"] = zip.Entries.Count;
            facts["layout"] = zip.Entries.Any(e => e.FullName.StartsWith("reports/", StringComparison.OrdinalIgnoreCase)) ? "tree" : "flat";
        }
    }
    catch (System.IO.InvalidDataException) { facts["layout"] = "invalid-zip"; }
    return Tuple.Create(facts, content);
};

__REPORTS_READS__
__REPORTS_PACKAGE__
__REPORTS_WRITES__
__REPORTS_VIEWS__
throw ferryError("UNQUALIFIED_OPERATION", "This Reports operation is declared but not implemented.");
