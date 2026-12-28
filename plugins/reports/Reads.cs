// Reports reads. Composed into plugins/Reports.cs by typed_contract.py.
if (op == "styles.list")
{
    int pageSize = requiredPageSize("pageSize");
    var criteria = new System.Collections.Generic.List<string[]>();
    string prefix = a.Value<string>("reportIdPrefix"), rptType = a.Value<string>("rptTypeId"); bool? customOnly = optionalBool("customOnly");
    if (!String.IsNullOrEmpty(prefix)) criteria.Add(new[] { "ReportID", "nvarchar", "LIKE", likePrefix(prefix) });
    if (!String.IsNullOrEmpty(rptType)) criteria.Add(new[] { "RptTypeID", "nvarchar", "=", quoted(rptType) });
    if (customOnly == true) criteria.Add(new[] { "SystemFlag", "bit", "=", "0" });
    var table = unsavedQuery("Ice", "ReportStyle", new[] {
        new[] { "Company", "nvarchar" }, new[] { "ReportID", "nvarchar" }, new[] { "StyleNum", "int" }, new[] { "StyleDescription", "nvarchar" },
        new[] { "RptTypeID", "nvarchar" }, new[] { "PrintProgram", "nvarchar" }, new[] { "RptDefID", "nvarchar" }, new[] { "SystemFlag", "bit" },
        new[] { "OutputLocation", "nvarchar" } }, criteria);
    var all = table.Rows.Cast<System.Data.DataRow>().Select(row => new
    {
        company = cellText(row, "t_Company"), reportId = cellText(row, "t_ReportID"), styleNum = Convert.ToInt32(row["t_StyleNum"], System.Globalization.CultureInfo.InvariantCulture),
        description = cellText(row, "t_StyleDescription"), rptTypeId = cellText(row, "t_RptTypeID"), printProgram = cellText(row, "t_PrintProgram"),
        rptDefId = cellText(row, "t_RptDefID"), systemFlag = !row.IsNull("t_SystemFlag") && Convert.ToBoolean(row["t_SystemFlag"], System.Globalization.CultureInfo.InvariantCulture),
        outputLocation = cellText(row, "t_OutputLocation")
    }).OrderBy(s => s.reportId, StringComparer.Ordinal).ThenBy(s => s.styleNum).ThenBy(s => s.company, StringComparer.Ordinal).ToList();
    string selection = digest(new Newtonsoft.Json.Linq.JObject { ["criteria"] = Newtonsoft.Json.Linq.JToken.FromObject(criteria), ["pageSize"] = pageSize, ["operation"] = op }).Substring(0, 16);
    int offset = pageStart(selection);
    var page = pageSize == 0 ? all : all.Skip(offset).Take(pageSize).ToList();
    var paths = page.SelectMany(s => splitPrintProgram(s.printProgram).Select((p, i) => new { s.reportId, s.styleNum, order = i + 1, path = p,
        externalTemplate = p.EndsWith(".btw", StringComparison.OrdinalIgnoreCase) })).ToList();
    respond(new { styles = page, paths, total = all.Count, nextCursor = nextCursor(selection, pageSize, offset, all.Count), selectionDigest = selection,
        consistency = "one native execution per call; styles can move between pages when they change" });
    return;
}
if (op == "style.get")
{
    string reportId = required("reportId"); int styleNum = requiredInt("styleNum");
    var style = exportStyle(reportId, styleNum);
    var row = styleRow(style, reportId, styleNum);
    style["Paths"] = new Newtonsoft.Json.Linq.JArray(splitPrintProgram(row.Value<string>("PrintProgram")).Select((p, i) => new Newtonsoft.Json.Linq.JObject {
        ["order"] = i + 1, ["path"] = p, ["custom"] = customPath(p), ["externalTemplate"] = p.EndsWith(".btw", StringComparison.OrdinalIgnoreCase) }));
    style["sourceDigest"] = digest(style); style["nativeSourceView"] = "ReportSvc.ExportReportStyle";
    respond(style); return;
}
// Native GetList absolutePage is 1-based; cursor "p:<n>:<digest>" holds the next native page.
// Returns 1 without a cursor; refuses a cursor issued for another selection.
Func<string, int> nativeCursorPage = expectedSelection =>
{
    int cursorPage = 1; string cursorText = a.Value<string>("cursor");
    if (!String.IsNullOrEmpty(cursorText))
    {
        var cursorParts = cursorText.Split(':');
        if (cursorParts.Length != 3 || cursorParts[0] != "p" || cursorParts[2] != expectedSelection || !Int32.TryParse(cursorParts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out cursorPage) || cursorPage < 2)
            throw ferryError("INVALID_REQUEST", "The cursor belongs to another selection; start a new listing.");
    }
    return cursorPage;
};
if (op == "rdds.list")
{
    int pageSize = requiredPageSize("pageSize");
    var clauses = new System.Collections.Generic.List<string>();
    if (a.Value<string>("prefix") != null) clauses.Add("RptDefID LIKE " + likePrefix(a.Value<string>("prefix")));
    if (optionalBool("customOnly") == true) clauses.Add("SystemFlag = 0");
    string where = String.Join(" AND ", clauses);
    string selection = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = pageSize, ["operation"] = op }).Substring(0, 16);
    int page = nativeCursorPage(selection);
    Ice.Tablesets.RptDataDefListTableset listed = null; bool morePages = false;
    this.CallService<Ice.Contracts.RptDataDefSvcContract>(svc => listed = svc.GetList(where, pageSize, page, out morePages));
    var value = tablesetJson(listed);
    string next = morePages && pageSize > 0 ? "p:" + (page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + selection : null;
    respond(new { items = value["RptDataDefList"] ?? new Newtonsoft.Json.Linq.JArray(), morePages, nextCursor = next, selectionDigest = selection,
        consistency = "native page; definitions can move between pages when they change" });
    return;
}
if (op == "rdd.get")
{
    string rptDefId = required("rptDefId");
    string xml = exportRdd(rptDefId);
    var facts = rddFacts(xml); var bytes = System.Text.Encoding.UTF8.GetBytes(xml);
    respond(new { rptDefId, xml, byteLength = bytes.LongLength, sha256 = sha(bytes), systemRdd = facts["systemRdd"], containsSystemRows = facts["containsSystemRows"],
        systemRowCount = facts["systemRowCount"], tables = facts["tables"], nativeSourceView = "RptDataDefSvc.ExportReport" });
    return;
}
if (op == "rdl.get")
{
    string path = required("path");
    var bytes = exportRdl(path);
    respond(new { path, byteLength = bytes.LongLength, sha256 = sha(bytes), utf8Bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
        custom = customPath(path), nativeSourceView = "ReportSvc.ExportSsrsRdl", content = "read with location {kind:'rdl', path}" });
    return;
}
if (op == "layouts.resolve")
{
    string[] mains; string reportId = a.Value<string>("reportId");
    if (!String.IsNullOrEmpty(reportId)) { int styleNum = requiredInt("styleNum"); mains = splitPrintProgram(styleRow(exportStyle(reportId, styleNum), reportId, styleNum).Value<string>("PrintProgram")); }
    else mains = splitPrintProgram(required("printProgram"));
    mains = mains.Where(p => !p.EndsWith(".btw", StringComparison.OrdinalIgnoreCase)).ToArray();
    var resolved = resolveLayouts(mains);
    respond(new { layouts = resolved.Item1, folders = folderHashes(resolved.Item1, resolved.Item2),
        complete = resolved.Item1.OfType<Newtonsoft.Json.Linq.JObject>().All(o => o.Value<string>("status") == "exported") });
    return;
}
if (op == "history.list")
{
    string printProgram = required("printProgram");
    var rows = historyList(printProgram);
    respond(new { versions = rows, nativeSourceView = "CustomReportStoreHistorySvc.GetCustomReportStoreHistoryByPrintProgram",
        note = "PrintProgram in each row is the stored full path; history.get and history.restore need it" });
    return;
}
if (op == "history.get")
{
    var found = historyVersion(required("printProgram"), requiredInt("version"));
    respond(found.Item1); return;
}
if (op == "structuredOutputs.list")
{
    int pageSize = requiredPageSize("pageSize");
    string where = a.Value<string>("prefix") != null ? "RptStructuredOutputDefID LIKE " + likePrefix(a.Value<string>("prefix")) : "";
    string selection = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = pageSize, ["operation"] = op }).Substring(0, 16);
    int page = nativeCursorPage(selection);
    Ice.Tablesets.RptStructuredOutputDefListTableset listed = null; bool morePages = false;
    this.CallService<Ice.Contracts.StructuredOutputDefinitionSvcContract>(svc => listed = svc.GetList(where, pageSize, page, out morePages));
    var value = tablesetJson(listed);
    string next = morePages && pageSize > 0 ? "p:" + (page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + selection : null;
    respond(new { items = value["RptStructuredOutputDefList"] ?? new Newtonsoft.Json.Linq.JArray(), morePages, nextCursor = next, selectionDigest = selection });
    return;
}
if (op == "structuredOutput.get")
{
    string id = required("structuredOutputDefId");
    Ice.Tablesets.RptStructuredOutputDefTableset found = null;
    try { this.CallService<Ice.Contracts.StructuredOutputDefinitionSvcContract>(svc => found = svc.GetByID(id)); }
    catch (Exception failure) { throw ferryError("NOT_FOUND", "Structured output definition " + id + " is absent: " + failure.Message); }
    var value = tablesetJson(found);
    value["sourceDigest"] = digest(value); value["nativeSourceView"] = "StructuredOutputDefinitionSvc.GetByID";
    respond(value); return;
}
if (op == "eis.list")
{
    int pageSize = requiredPageSize("pageSize");
    string where = a.Value<string>("namePrefix") != null ? "Name LIKE " + likePrefix(a.Value<string>("namePrefix")) : "";
    string selection = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = pageSize, ["operation"] = op }).Substring(0, 16);
    int page = nativeCursorPage(selection);
    Ice.Tablesets.ElectronicInterfacesListTableset listed = null; bool morePages = false;
    this.CallService<Ice.Contracts.RptDataDefSvcContract>(svc => listed = svc.GetElectronicInterfaceList(where, pageSize, page, out morePages));
    var value = tablesetJson(listed);
    string next = morePages && pageSize > 0 ? "p:" + (page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + selection : null;
    respond(new { items = value["ElectronicInterfaceList"] ?? new Newtonsoft.Json.Linq.JArray(), morePages, nextCursor = next, selectionDigest = selection,
        nativeSourceView = "RptDataDefSvc.GetElectronicInterfaceList" });
    return;
}
// Electronic interfaces export as an Epicor DataSet; XML with its inline schema keeps every column type for import.
// The XML is always streamed (writeDataSetXml): exports can exceed hundreds of megabytes.
Func<int, System.Data.DataSet> exportEi = uid =>
{
    System.Data.DataSet exported = null;
    this.CallService<Ice.Contracts.RptDataDefSvcContract>(svc => exported = svc.ExportElectronicInterface(Session.CompanyID, uid));
    if (exported == null || exported.Tables.Count == 0 || exported.Tables.Cast<System.Data.DataTable>().All(t => t.Rows.Count == 0)) throw ferryError("NOT_FOUND", "Electronic interface " + uid + " is absent or not readable by this caller.");
    return exported;
};
if (op == "ei.get")
{
    // A summary only; the XML is read through the file view {kind:'ei', eftHeadUid}.
    int uid = requiredInt("eftHeadUid");
    var exported = exportEi(uid);
    var tables = new Newtonsoft.Json.Linq.JArray(exported.Tables.Cast<System.Data.DataTable>().Select(t => new Newtonsoft.Json.Linq.JObject {
        ["table"] = t.TableName, ["rows"] = t.Rows.Count,
        ["binaryBytes"] = t.Columns.Cast<System.Data.DataColumn>().Where(c => c.DataType == typeof(byte[])).Sum(c => t.Rows.Cast<System.Data.DataRow>().Sum(r => r.IsNull(c) ? 0L : ((byte[])r[c]).LongLength)) }));
    string name = exported.Tables.Contains("EFTHead") && exported.Tables["EFTHead"].Rows.Count == 1 ? cellText(exported.Tables["EFTHead"].Rows[0], "Name") : null;
    respond(new { eftHeadUid = uid, name, tables, format = "DataSet XML with inline schema", content = "read with location {kind:'ei', eftHeadUid}",
        nativeSourceView = "RptDataDefSvc.ExportElectronicInterface" });
    return;
}
