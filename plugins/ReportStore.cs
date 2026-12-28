// ReportStore: the current custom report store (Ice.CustomReportStore), read-only.
// The table is not in the BAQ catalog, so a typed Db query in a Function is the only no-SQL route (12.2).
// Reads are scoped to this tenant's custom report path. No SQL text, writes or reflection.
// The stored row is the current published bundle; earlier versions are in the Reports provider's history.
oResult = ""; oBase64 = "";
Func<string, string, Exception> ferryError = (code, message) =>
{
    var failure = new Ice.BLException(message);
    failure.Data["Ferry.v1.Code"] = code;
    failure.Data["Ferry.v1.Retryable"] = false;
    failure.Data["Ferry.v1.Uncertain"] = false;
    return failure;
};
Func<string, Newtonsoft.Json.Linq.JObject> parseObject = text => { using (var reader = new System.IO.StringReader(text)) using (var json = new Newtonsoft.Json.JsonTextReader(reader) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }) return Newtonsoft.Json.Linq.JObject.Load(json); };
var a = parseObject(iArguments ?? "{}");
var op = iOperation ?? "";
Action<object> respond = value => { oResult = Newtonsoft.Json.Linq.JToken.FromObject(value).ToString(Newtonsoft.Json.Formatting.None); };
var operations = new[] { "describe", "store.list", "store.get", "drift.check" };
if (op == "describe")
{
    respond(new { contractVersion = 1, name = "ReportStore", contentType = "epicor.report-store",
        operations, operationEffects = operations.Select(name => new { operation = name, effect = "read" }),
        capabilities = new { readOnly = true, nativeSourceView = "Ice.CustomReportStore (typed read-only Db query)",
            scope = "this tenant's reports/CustomReports paths", content = "metadata only; bundle bytes are read through Reports history.get" } });
    return;
}
if (!operations.Contains(op)) throw ferryError("INVALID_REQUEST", "Unknown ReportStore operation.");
Func<string, string> required = name =>
{
    var value = a.Value<string>(name);
    if (String.IsNullOrEmpty(value)) throw ferryError("INVALID_REQUEST", "Required ReportStore value: " + name);
    return value;
};
// Stored paths are "/<report root>/reports/CustomReports/Tenants/<tenant>/<folder>/<name>" in cloud and
// "/<report root>/reports/CustomReports/<folder>/<name>" without a tenant. Rows of other tenants (for example
// a database copied from another environment) share the table and are never returned.
// Without a tenant, rows under /reports/CustomReports/Tenants/ belong to tenants and are excluded too.
string tenant = Session.TenantID ?? "";
string marker = "/reports/CustomReports/" + (tenant.Length > 0 ? "Tenants/" + tenant + "/" : "");
const string tenantRoot = "/reports/CustomReports/Tenants/";
Func<string, string> displayPath = stored =>
{
    int at = stored.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
    if (at < 0 || (tenant.Length == 0 && stored.IndexOf(tenantRoot, StringComparison.OrdinalIgnoreCase) >= 0)) return null;
    return "reports/CustomReports/" + stored.Substring(at + marker.Length);
};
Func<string, string> tailOf = path =>
{
    string trimmed = (path ?? "").TrimStart('/');
    const string root = "reports/CustomReports/";
    if (!trimmed.StartsWith(root, StringComparison.OrdinalIgnoreCase) || trimmed.Length == root.Length) throw ferryError("INVALID_REQUEST", "A store path is a display path under reports/CustomReports/.");
    return trimmed.Substring(root.Length);
};
Func<DateTime?, string> isoTime = value => value == null ? null : value.Value.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
// The Epicor GetReportHash is lowercase hex SHA-256. Rows imported through the Classic ImportCustomSsrsReports carry a
// Base64 hash instead (12.2), which never equals the report server's hash.
Func<string, string> hashFormat = value => value == null ? "none" : System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9a-fA-F]{64}$") ? "hex-sha256" :
    System.Text.RegularExpressions.Regex.IsMatch(value, "^[A-Za-z0-9+/]{43}=$") ? "base64-sha256" : "other";
// One native query per call; Content stays in the database (only its length is read).
Func<System.Linq.IQueryable<Ice.Tables.CustomReportStore>, System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>> project = rows =>
    rows.Select(r => new { r.PrintProgram, r.ContentHash, ContentLength = r.Content == null ? 0 : r.Content.Length, r.CreatedBy, r.CreatedOn, r.ModifiedBy, r.ModifiedOn }).ToList()
        .Where(r => displayPath(r.PrintProgram) != null)
        .Select(r => new Newtonsoft.Json.Linq.JObject { ["printProgram"] = displayPath(r.PrintProgram), ["storedPrintProgram"] = r.PrintProgram,
            ["contentHash"] = r.ContentHash, ["hashFormat"] = hashFormat(r.ContentHash), ["contentLength"] = r.ContentLength, ["createdBy"] = r.CreatedBy, ["createdOn"] = isoTime(r.CreatedOn),
            ["modifiedBy"] = r.ModifiedBy, ["modifiedOn"] = isoTime(r.ModifiedOn) }).ToList();
// One row by display path, or by its exact stored path. A tenant can have rows under more than one report root,
// so a display path alone can be ambiguous.
Func<Newtonsoft.Json.Linq.JObject> storedRow = () =>
{
    string exact = a.Value<string>("storedPrintProgram");
    System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject> found;
    string asked;
    if (!String.IsNullOrEmpty(exact)) { asked = exact; found = project(Db.CustomReportStore.Where(r => r.PrintProgram == exact)); }
    else { asked = required("printProgram"); string wanted = marker + tailOf(asked); found = project(Db.CustomReportStore.Where(r => r.PrintProgram.EndsWith(wanted))); }
    if (found.Count == 0) throw ferryError("NOT_FOUND", "No custom report store row for " + asked + " in this tenant.");
    if (found.Count > 1) throw ferryError("AMBIGUOUS", "More than one report root stores " + asked + "; name one with storedPrintProgram: " + String.Join(", ", found.Select(f => f.Value<string>("storedPrintProgram"))) + ".");
    return found[0];
};
if (op == "store.list")
{
    // Keyset paging in the database's own order of PrintProgram; the cursor carries the last stored path.
    // REST DataSets can carry whole numbers as Double cells, so any integral number is accepted.
    var sizeToken = a["pageSize"]; int pageSize = 0;
    if (sizeToken != null && sizeToken.Type != Newtonsoft.Json.Linq.JTokenType.Null)
    {
        double size = sizeToken.Type == Newtonsoft.Json.Linq.JTokenType.Integer || sizeToken.Type == Newtonsoft.Json.Linq.JTokenType.Float ? (double)sizeToken : -1;
        // One extra row is read to detect more pages, so pageSize + 1 must still fit in Int32.
        if (size < 0 || size != Math.Floor(size) || size > Int32.MaxValue - 1) throw ferryError("INVALID_REQUEST", "pageSize is zero (everything) or a positive Int32 count.");
        pageSize = (int)size;
    }
    string prefix = a.Value<string>("prefix");
    string within = marker + (String.IsNullOrEmpty(prefix) ? "" : tailOf(prefix));
    string after = null;
    string cursorText = a.Value<string>("cursor");
    if (!String.IsNullOrEmpty(cursorText))
    {
        try { after = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursorText)); }
        catch (FormatException) { throw ferryError("INVALID_REQUEST", "The cursor is not one this listing returned; start a new listing."); }
    }
    var query = Db.CustomReportStore.Where(r => r.PrintProgram.Contains(within));
    // Filtered in the query as well, so excluded tenant rows never shorten a page.
    if (tenant.Length == 0) query = query.Where(r => !r.PrintProgram.Contains(tenantRoot));
    if (after != null) query = query.Where(r => r.PrintProgram.CompareTo(after) > 0);
    query = query.OrderBy(r => r.PrintProgram);
    if (pageSize > 0) query = query.Take(pageSize + 1);
    var page = project(query);
    bool more = pageSize > 0 && page.Count > pageSize;
    if (more) page.RemoveAt(page.Count - 1);
    string next = more ? Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(page[page.Count - 1].Value<string>("storedPrintProgram"))) : null;
    respond(new { items = page, nextCursor = next, tenant, consistency = "one native query per page; rows can change between pages", nativeSourceView = "Ice.CustomReportStore" });
    return;
}
if (op == "store.get")
{
    var row = storedRow();
    row["content"] = "the stored bundle is the newest history version: Reports history.get with storedPrintProgram";
    row["nativeSourceView"] = "Ice.CustomReportStore";
    respond(row);
    return;
}
if (op == "drift.check")
{
    // reportHash is Reports layouts.resolve's folder hash (the Epicor GetReportHash over the report server copies).
    // A difference means Epicor will redeploy the stored bundle over the report server on the next collect.
    var row = storedRow();
    string reportHash = required("reportHash").ToLowerInvariant();
    string stored = row.Value<string>("contentHash") ?? "", format = row.Value<string>("hashFormat");
    bool inSync = format == "hex-sha256" && stored.ToLowerInvariant() == reportHash;
    respond(new { printProgram = row["printProgram"], storedPrintProgram = row["storedPrintProgram"], storedContentHash = stored, hashFormat = format, reportHash, inSync,
        meaning = inSync ? "The report server holds what the store would deploy." :
            format != "hex-sha256" ? "The stored hash is not the Epicor hex GetReportHash (a Classic import stores Base64), so it never matches; collect redeploys the stored bundle every time." :
            "The report server differs from the store; rendering or copying collects and redeploys the stored bundle over it. A layout published through the Kinetic route also differs, because the report server keeps the Epicor re-serialized copy." });
    return;
}
