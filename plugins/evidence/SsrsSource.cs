// No SQL: this source reads native Epicor report parents and task records.
// It does not read SSRS execution logs (ExecutionLog3).
const string ssrsSourceId = "epicor-own-report-history";
const string ssrsContract = "ferry.epicor.report-history/1";
long ssrsLong(Newtonsoft.Json.Linq.JObject input, string name, long minimum)
{
    var value = input[name]; long result;
    if (value == null || (value.Type != Newtonsoft.Json.Linq.JTokenType.String && value.Type != Newtonsoft.Json.Linq.JTokenType.Integer) ||
        !Int64.TryParse(value.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out result) || result < minimum ||
        (value.Type == Newtonsoft.Json.Linq.JTokenType.Integer && result > 9007199254740991L))
        throw fault("INVALID_REQUEST", name + " requires exact decimal Int64 text or a safe integral number.");
    return result;
}
string ssrsRevision() => digest(new Newtonsoft.Json.Linq.JObject { ["contract"] = ssrsContract, ["policy"] = "native-service-and-exact-current-company-user/1", ["tenant"] = Convert.ToString(Session.TenantID), ["company"] = Session.CompanyID, ["user"] = Session.UserID });
string ssrsWhere(Newtonsoft.Json.Linq.JObject selection)
{
    evidenceFields(selection, "profile", "sourceId", "sourceRevision", "from", "to", "taskNum", "format", "status", "pageSize");
    if (evidenceString(selection, "profile") != "reportHistory" || evidenceString(selection, "sourceId") != ssrsSourceId) throw fault("UNSUPPORTED_OPERATION", "This source exposes Epicor report history, not SSRS execution phase measurements.");
    if (evidenceString(selection, "sourceRevision") != ssrsRevision()) throw fault("CONFLICT", "Source policy or authenticated scope changed; discover the source again.");
    evidenceInt(selection, "pageSize", 1);
    string where = "Company = " + evidenceLiteral(Session.CompanyID) + " AND UserID = " + evidenceLiteral(Session.UserID) + " AND PrintDriver = 'SSRS'";
    foreach (string name in new[] { "format", "status" }) if (selection[name] != null)
        where += " AND " + (name == "format" ? "SSRSRenderFormat" : "RptStatus") + " = " + evidenceLiteral(evidenceString(selection, name, true));
    if (selection["taskNum"] != null) where += " AND SysTaskNum = " + ssrsLong(selection, "taskNum", 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    DateTime? from = null, to = null;
    foreach (string name in new[] { "from", "to" }) if (selection[name] != null)
    {
        string text = evidenceString(selection, name); DateTime date;
        if (!DateTime.TryParseExact(text, new[] { "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF" }, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date))
            throw fault("INVALID_REQUEST", "Report bounds use recorded calendar yyyy-MM-ddTHH:mm:ss[.fraction], without an invented zone.");
        if (name == "from") from = date; else to = date;
        // Where-clause date literals become SQL datetime; GetList refused seven fraction digits (observed on Epicor 12.2).
        // Rounding up to the next millisecond keeps both from-inclusive and to-exclusive meaning at millisecond precision.
        long remainder = date.Ticks % TimeSpan.TicksPerMillisecond;
        if (remainder != 0 && DateTime.MaxValue.Ticks - date.Ticks < TimeSpan.TicksPerMillisecond - remainder) throw fault("INVALID_REQUEST", "Report bound has no native millisecond representation.");
        var bound = remainder == 0 ? date : date.AddTicks(TimeSpan.TicksPerMillisecond - remainder);
        where += " AND CreatedOn " + (name == "from" ? ">=" : "<") + " " + evidenceLiteral(bound.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture));
    }
    if (from.HasValue && to.HasValue && from.Value >= to.Value) throw fault("INVALID_REQUEST", "The from-inclusive bound must precede the to-exclusive bound.");
    return where;
}
Newtonsoft.Json.Linq.JArray ssrsReportPage(string where, int page, int pageSize, out bool more)
{
    object result = null; bool next = false;
    CallService<Ice.Contracts.ReportMonitorSvcContract>(service => result = service.GetRows(where, pageSize, page, out next));
    more = next;
    var rows = Newtonsoft.Json.Linq.JToken.FromObject(result)["SysRptLst"] as Newtonsoft.Json.Linq.JArray;
    if (rows == null) throw fault("UNQUALIFIED_NATIVE_SHAPE", "Native ReportMonitor response omitted SysRptLst.");
    foreach (var row in rows.OfType<Newtonsoft.Json.Linq.JObject>())
    {
        if (row.Value<string>("Company") != Session.CompanyID || row.Value<string>("UserID") != Session.UserID) throw fault("ACCESS_DENIED", "Native report returned a different caller scope.");
        Guid rowId;
        if (!Guid.TryParse(row["SysRowID"]?.ToString(), out rowId) || rowId == Guid.Empty)
            throw fault("UNQUALIFIED_NATIVE_SHAPE", "Native report omitted its exact nonempty row identity.");
    }
    if (rows.Any(row => !(row is Newtonsoft.Json.Linq.JObject))) throw fault("UNQUALIFIED_NATIVE_SHAPE", "Native report rows must be records.");
    return rows;
}
Newtonsoft.Json.Linq.JObject ssrsProject(Newtonsoft.Json.Linq.JObject row, string[] names)
{
    var projected = new Newtonsoft.Json.Linq.JObject();
    foreach (string name in names) if (row[name] != null) projected[name] = row[name].DeepClone();
    return projected;
}
// "Delete Completed Tasks" purges SysTask rows while SysRptLst rows remain.
// A company-scoped task list probe that returns nothing confirms the purge.
bool ssrsTaskListed(long number)
{
    object listed = null; bool ignored;
    CallService<Ice.Contracts.SysTaskSvcContract>(service => listed = service.GetList("Company = " + evidenceLiteral(Session.CompanyID) + " AND SysTaskNum = " + number.ToString(System.Globalization.CultureInfo.InvariantCulture), 1, 1, out ignored));
    return evidenceListHasRows(listed);
}
// Null with taskUnavailable means the report names a task whose record was purged.
Newtonsoft.Json.Linq.JObject ssrsTask(Newtonsoft.Json.Linq.JObject report, out bool taskUnavailable)
{
    long number; taskUnavailable = false;
    if (!Int64.TryParse(report["SysTaskNum"]?.ToString(), out number) || number < 1) return null;
    object result = null;
    try { CallService<Ice.Contracts.SysTaskSvcContract>(service => result = service.GetByID(number)); }
    catch (Exception) { if (!evidenceAbsent(() => ssrsTaskListed(number))) throw; taskUnavailable = true; return null; }
    var rows = Newtonsoft.Json.Linq.JToken.FromObject(result)["SysTask"] as Newtonsoft.Json.Linq.JArray;
    if (rows != null && rows.Count == 0 && evidenceAbsent(() => ssrsTaskListed(number))) { taskUnavailable = true; return null; }
    if (rows == null || rows.Count != 1) throw fault("ACCESS_DENIED", "The exact native report task is unavailable.");
    var task = rows[0] as Newtonsoft.Json.Linq.JObject;
    if (task == null || task.Value<string>("Company") != Session.CompanyID || task.Value<string>("SubmitUser") != Session.UserID || task["SysTaskNum"]?.ToString() != number.ToString(System.Globalization.CultureInfo.InvariantCulture))
        throw fault("ACCESS_DENIED", "The report task is outside the authenticated caller scope.");
    return ssrsProject(task, new[] { "Company", "SysTaskNum", "SysRowID", "TaskType", "TaskStatus", "StartedOn", "EndedOn", "SubmitUser", "RunProcedure" });
}
void evidenceSources()
{
    bool more; ssrsReportPage("Company = " + evidenceLiteral(Session.CompanyID) + " AND UserID = " + evidenceLiteral(Session.UserID) + " AND SysRowID = '00000000-0000-0000-0000-000000000000'", 1, 1, out more);
    respond(new { sources = new[] { new { sourceId = ssrsSourceId, sourceRevision = ssrsRevision(), label = "My Epicor report history", sourceContract = ssrsContract,
        available = true, profile = "reportHistory", authority = "native ReportMonitor/SysTask rights AND exact authenticated company/user", timeSemantics = "recorded calendar; timezone unknown", retention = "native report/task retention; duration unknown",
        executionPhaseTimings = false, outputByteCount = false, correlation = "exact report parent to task; qualified filename GUID is provenance only", consistency = "live native pages and task lookups; immutable after capture" } } });
}
void evidenceAuthorizeSelection(Newtonsoft.Json.Linq.JObject selection)
{
    string where = ssrsWhere(selection); bool more; ssrsReportPage(where, 1, 1, out more);
}
// Report history holds no upstream reader, so close has nothing to release.
void evidenceReleaseSource(string id, Newtonsoft.Json.Linq.JObject selection) { }

// Revalidate every retained parent before any metadata or byte access. Readers
// carry their own JSONL copy, so this check survives closure of the parent capture.
void evidenceAuthorizeResource(string kind, string id, Newtonsoft.Json.Linq.JObject ready)
{
    string leaf = kind == "reader" ? "snapshot.bin" : "data.jsonl";
    var path = evidencePath(kind, id, leaf);
    var part = kind == "reader" ? ready : ((Newtonsoft.Json.Linq.JArray)ready["artifacts"]).OfType<Newtonsoft.Json.Linq.JObject>().Single();
    string expectedHash = part.Value<string>(kind == "reader" ? "contentSha256" : "sha256");
    if (!native.File.Exists(path) || size(path) != part.Value<long>("byteLength") || hashFile(path) != expectedHash) throw fault("INTEGRITY", "Retained report content is missing or changed.");
    owned(() => native.File.OpenRead(path), stream =>
    {
        using (var reader = new System.IO.StreamReader((System.IO.Stream)stream, new System.Text.UTF8Encoding(false, true), false, 1024, true))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var record = evidenceReadRecord(line);
                var cells = ((Newtonsoft.Json.Linq.JArray)record["cells"]).OfType<Newtonsoft.Json.Linq.JObject>().Where(cell => cell.Value<string>("table") == "Reports").ToArray();
                string rowText = cells.Single(cell => cell.Value<string>("column") == "SysRowID").Value<string>("valueText");
                var taskCell = cells.SingleOrDefault(cell => cell.Value<string>("column") == "SysTaskNum");
                Guid rowId;
                if (!Guid.TryParse(rowText, out rowId) || rowId == Guid.Empty) throw fault("INTEGRITY", "Retained report identity is invalid.");
                object response = null;
                // GetBySysRowID raises "Record not found." for an absent row (observed on Epicor 12.2).
                // An own-scope GetRows probe tells a purged report from a denied one.
                Func<bool> listed = () => { bool ignored; return ssrsReportPage("Company = " + evidenceLiteral(Session.CompanyID) + " AND UserID = " + evidenceLiteral(Session.UserID) + " AND SysRowID = " + evidenceLiteral(rowId.ToString("D")), 1, 1, out ignored).Count > 0; };
                try { CallService<Ice.Contracts.ReportMonitorSvcContract>(service => response = service.GetBySysRowID(rowId)); }
                catch (Exception) { if (evidenceAbsent(listed)) throw evidenceSourceGone("The retained report row"); throw; }
                var parents = Newtonsoft.Json.Linq.JToken.FromObject(response)["SysRptLst"] as Newtonsoft.Json.Linq.JArray;
                if (parents != null && parents.Count == 0 && evidenceAbsent(listed)) throw evidenceSourceGone("The retained report row");
                var parent = parents != null && parents.Count == 1 ? parents[0] as Newtonsoft.Json.Linq.JObject : null;
                var currentTask = parent?["SysTaskNum"];
                // Missing, explicit null and zero are distinct native states.
                // A null JValue.ToString() is empty text, not the dataset null;
                // compare presence/null before comparing exact nonnull text.
                bool sameTask = taskCell == null ? currentTask == null :
                    taskCell.Value<bool>("isNull") ? currentTask != null && currentTask.Type == Newtonsoft.Json.Linq.JTokenType.Null :
                    currentTask != null && currentTask.Type != Newtonsoft.Json.Linq.JTokenType.Null && currentTask.ToString() == taskCell.Value<string>("valueText");
                Guid currentRow;
                if (parent == null || parent.Value<string>("Company") != Session.CompanyID || parent.Value<string>("UserID") != Session.UserID ||
                    !Guid.TryParse(parent["SysRowID"]?.ToString(), out currentRow) || currentRow != rowId || !sameTask)
                    throw fault("ACCESS_DENIED", "Retained report parent or task identity is no longer authorized.");
                // A purged task leaves nothing to recheck; the report row above still carries the caller scope.
                bool taskUnavailable; ssrsTask(parent, out taskUnavailable);
            }
        }
    });
}

bool ssrsRecordedTime(Newtonsoft.Json.Linq.JToken value, out DateTime time)
{
    var scalar = value as Newtonsoft.Json.Linq.JValue;
    if (scalar != null && scalar.Value is DateTime) { time = (DateTime)scalar.Value; return true; }
    return DateTime.TryParse(value?.ToString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out time);
}
