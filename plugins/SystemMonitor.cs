// SystemMonitor: Epicor tasks, task logs, scheduled tasks, report outputs and BAQ report submission.
// Composed by typed_contract.py with contracts/system-monitor/operations.json.
// Every service runs as the authenticated caller. Rows default to the caller's own in the current company;
// a security manager (the caller's UserFile.SecurityMgr) may select another user or every user. Every native
// row is checked against that scope before it is returned or changed. No SQL, Db access, reflection,
// dynamic binding or elevated identity.
// SysMonitor, SysMonitorTasks, SysTaskLog and ReportMonitor declare row types with the same full names.
// So native rows are never named: each is projected to a JObject inside the service call that read it.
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
Func<byte[], string> sha = bytes =>
{
    using (var hash = System.Security.Cryptography.SHA256.Create())
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
};
Func<Newtonsoft.Json.Linq.JToken, string> digest = value => sha(System.Text.Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None)));
Action<object> respond = value =>
{
    var publicValue = Newtonsoft.Json.Linq.JToken.FromObject(value);
    Action<Newtonsoft.Json.Linq.JToken, bool> inspectShape = null;
    inspectShape = (token, insideRecord) => {
        if (token is Newtonsoft.Json.Linq.JArray) { if (insideRecord) throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "A nested record collection needs an explicit SystemMonitor projection."); foreach (var item in (Newtonsoft.Json.Linq.JArray)token) inspectShape(item, true); }
        else if (token is Newtonsoft.Json.Linq.JObject) foreach (var member in ((Newtonsoft.Json.Linq.JObject)token).Properties()) inspectShape(member.Value, insideRecord);
    };
    inspectShape(publicValue, false); oResult = publicValue.ToString(Newtonsoft.Json.Formatting.None);
};
__SYSMON_CONTRACT__
if (op == "describe")
{
    respond(new { contractVersion = 1, name = "SystemMonitor", contentType = "epicor.system-monitor",
        operations = new[] { __SYSMON_OPERATIONS__ }, operationEffects = sysmonOperationEffects,
        locationFields = new[] {
            new { name = "reportId", type = "string", required = false },
            new { name = "sysTaskNum", type = "string", required = false },
            new { name = "userId", type = "string", required = false },
            new { name = "allUsers", type = "boolean", required = false } },
        metadataFields = new[] {
            new { name = "sysTaskNum", type = "string", editable = false, filterable = true },
            new { name = "renderFormat", type = "string", editable = false, filterable = false },
            new { name = "available", type = "boolean", editable = false, filterable = false } },
        capabilities = new { publication = "unavailable", replacement = new string[0],
            // Epicor stamps tasks, schedules and reports in UTC whatever the server's own time zone.
            recordedClockOffsetMinutes = 0,
            readSnapshot = true, snapshotRequired = true, rangeRead = true, wholeObjectBuffering = true,
            recursiveListing = false, deletion = "exact report output with optional revision guard",
            scope = "the caller's own rows in the current company; a security manager may select userId or allUsers",
            listingConsistency = "native pages newest first; rows can move when outputs are added or purged",
            qualification = "see schema.describe",
            // A browse section is in schema.describe as JSON text; consumers that don't know it ignore this.
            browse = 1 } });
    return;
}
if (op == "schema.describe") { respond(sysmonSchema); return; }
if (!sysmonOperationEffects.Any(row => row.Value<string>("operation") == op))
    throw ferryError("INVALID_REQUEST", "Unknown SystemMonitor operation.");

string company = Session.CompanyID, user = Session.UserID;
var invariant = System.Globalization.CultureInfo.InvariantCulture;
// Native where clauses are built only from fixed column names and quoted literals (doubled single quotes).
Func<string, string> quoted = value => "'" + (value ?? "").Replace("'", "''") + "'";
Func<string, string> likeContains = value => "'%" + (value ?? "").Replace("'", "''").Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%'";
Func<long, string> text64 = value => value.ToString(invariant);
Func<string, string> emptyAsNull = value => String.IsNullOrEmpty(value) ? null : value;
Func<Newtonsoft.Json.Linq.JToken, bool> absent = token => token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null;
// A number cell is safe when it holds an integral value of at most 2^53. The Epicor REST layer can deliver a
// request integer as a double or decimal cell (12.2), so such a value counts too.
Func<Newtonsoft.Json.Linq.JToken, long?> safeIntegral = value =>
{
    if (value == null) return null;
    if (value.Type == Newtonsoft.Json.Linq.JTokenType.Integer)
    {
        decimal whole;
        return Decimal.TryParse(value.ToString(), System.Globalization.NumberStyles.AllowLeadingSign, invariant, out whole) && Math.Abs(whole) <= 9007199254740991m ? (long?)(long)whole : null;
    }
    if (value.Type != Newtonsoft.Json.Linq.JTokenType.Float) return null;
    var number = ((Newtonsoft.Json.Linq.JValue)value).Value;
    decimal exact = number is decimal ? (decimal)number : number is double && !Double.IsNaN((double)number) && !Double.IsInfinity((double)number) && Math.Abs((double)number) <= 9007199254740991d ? (decimal)(double)number : Decimal.MaxValue;
    return exact != Decimal.Truncate(exact) || Math.Abs(exact) > 9007199254740991m ? null : (long?)(long)exact;
};
// Exact Int64 identities travel as decimal text; a safe integral number is also accepted.
Func<Newtonsoft.Json.Linq.JToken, string, long, long> exactLongOf = (value, name, minimum) =>
{
    long parsed; long? number = safeIntegral(value);
    long result = number ?? (value != null && value.Type == Newtonsoft.Json.Linq.JTokenType.String &&
        Int64.TryParse((string)value, System.Globalization.NumberStyles.None, invariant, out parsed) ? parsed : Int64.MinValue);
    if (result == Int64.MinValue || result < minimum) throw ferryError("INVALID_REQUEST", name + " requires exact decimal Int64 text or a safe integral number.");
    return result;
};
Func<string, long, long> exactLong = (name, minimum) => exactLongOf(a[name], name, minimum);
// Caller-chosen recovery identities are nonempty UUIDs, written in N form wherever they are stored.
Func<string, string> ownedIdText = value =>
{
    Guid parsed;
    if (!Guid.TryParse(value, out parsed) || parsed == Guid.Empty) throw ferryError("INVALID_REQUEST", "A nonempty UUID is required.");
    return parsed.ToString("N");
};
Func<string, int, int> exactInt = (name, minimum) =>
{
    long? number = safeIntegral(a[name]);
    if (!number.HasValue) throw ferryError("INVALID_REQUEST", "An explicit integer " + name + " is required.");
    long result = number.Value;
    if (result < minimum || result > Int32.MaxValue) throw ferryError("INVALID_REQUEST", name + " must be from " + minimum.ToString(invariant) + " to " + Int32.MaxValue.ToString(invariant) + ".");
    return (int)result;
};
Func<string, string> optionalText = name =>
{
    var value = a[name];
    if (absent(value)) return null;
    if (value.Type != Newtonsoft.Json.Linq.JTokenType.String) throw ferryError("INVALID_REQUEST", name + " must be text.");
    return (string)value;
};
// Recorded calendar text, never an invented zone. Epicor stores these timestamps without an offset.
Func<DateTime?, string> recorded = value => value.HasValue ? value.Value.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", invariant) : null;
Func<Newtonsoft.Json.Linq.JToken, DateTime?> dateOf = token => absent(token) ? (DateTime?)null : (DateTime)token;
Func<string, DateTime?> recordedBound = name =>
{
    string value = optionalText(name); DateTime parsed;
    if (value == null) return null;
    if (!DateTime.TryParseExact(value, new[] { "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF" }, invariant, System.Globalization.DateTimeStyles.None, out parsed))
        throw ferryError("INVALID_REQUEST", name + " uses recorded calendar yyyy-MM-ddTHH:mm:ss[.fraction] without a zone.");
    return parsed;
};
// GetRows absolutePage is 1-based. The cursor "p:<n>:<digest>" holds the next native page for one selection.
Func<string, int> cursorPage = selectionDigest =>
{
    string cursorText = optionalText("cursor"); int page;
    if (String.IsNullOrEmpty(cursorText)) return 1;
    var parts = cursorText.Split(':');
    if (parts.Length != 3 || parts[0] != "p" || parts[2] != selectionDigest || !Int32.TryParse(parts[1], System.Globalization.NumberStyles.None, invariant, out page) || page < 2)
        throw ferryError("INVALID_REQUEST", "The cursor belongs to another selection; start a new listing.");
    return page;
};
Func<bool, int, string, string> nextCursor = (more, page, selectionDigest) =>
{
    if (!more) return null;
    if (page == Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "Native paging exceeds its Int32 page representation.");
    return "p:" + (page + 1).ToString(invariant) + ":" + selectionDigest;
};

// ---- Scope: the caller's own rows by default. A security manager may name another user or ask for every
// user in the current company. The flag is the caller's own UserFile.SecurityMgr, read through
// UserFileSvc.GetUserFile (the record Epicor returns for the signed-in user). It is read once per request
// and only when a wider scope or another user's row is actually requested.
bool? managerKnown = null;
Func<bool> securityManager = () =>
{
    if (!managerKnown.HasValue)
    {
        bool manager = false;
        this.CallService<Ice.Contracts.UserFileSvcContract>(svc => { var ds = svc.GetUserFile(); foreach (var row in ds.UserFile) if (row.UserID == user && row.SecurityMgr) manager = true; });
        managerKnown = manager;
    }
    return managerKnown.Value;
};
// Returns the selected user, or null for every user in the company.
Func<Newtonsoft.Json.Linq.JObject, bool, string> scopeOf = (source, allowAll) =>
{
    var all = source == null ? null : source["allUsers"]; var named = source == null ? null : source["userId"];
    if (!absent(all) && all.Type != Newtonsoft.Json.Linq.JTokenType.Boolean) throw ferryError("INVALID_REQUEST", "allUsers must be true or false.");
    if (!absent(named) && (named.Type != Newtonsoft.Json.Linq.JTokenType.String || String.IsNullOrEmpty((string)named))) throw ferryError("INVALID_REQUEST", "userId must be an exact user ID.");
    bool allUsers = !absent(all) && (bool)all;
    if (allUsers && !absent(named)) throw ferryError("INVALID_REQUEST", "Choose userId or allUsers, not both.");
    if (allUsers && !allowAll) throw ferryError("INVALID_REQUEST", "This operation needs one exact user.");
    string target = absent(named) ? user : (string)named;
    if ((allUsers || target != user) && !securityManager()) throw ferryError("ACCESS_DENIED", "Only a security manager can see or change other users' work.");
    return allUsers ? null : target;
};
Func<string, string, string> ownerClause = (column, target) => "Company = " + quoted(company) + (target == null ? "" : " AND " + column + " = " + quoted(target));
// A row found by its exact number is the caller's, or any row in the company for a security manager.
Func<string, bool> mayAccess = rowUser => rowUser == user || securityManager();

// ---- Native reads, projected to JObjects that keep exact CLR values (long, DateTime, Guid). ----
Func<string, int, int, string, Tuple<System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>, bool>> taskRows = (where, pageSize, page, target) =>
{
    var rows = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>(); bool more = false;
    this.CallService<Ice.Contracts.SysMonitorTasksSvcContract>(svc =>
    {
        var ds = svc.GetRows(where, "1 = 0", pageSize, page, out more);
        foreach (var row in ds.SysTask) rows.Add(new Newtonsoft.Json.Linq.JObject {
            ["SysTaskNum"] = row.SysTaskNum, ["TaskDescription"] = row.TaskDescription, ["TaskType"] = row.TaskType, ["TaskStatus"] = row.TaskStatus,
            ["StartedOn"] = row.StartedOn, ["EndedOn"] = row.EndedOn, ["LastActivityOn"] = row.LastActivityOn, ["SubmitUser"] = row.SubmitUser, ["Company"] = row.Company,
            ["AgentID"] = row.AgentID, ["AgentSchedNum"] = row.AgentSchedNum, ["AgentTaskNum"] = row.AgentTaskNum, ["RunProcedure"] = row.RunProcedure,
            ["InitiatorSource"] = row.InitiatorSource, ["ActivityMsg"] = row.ActivityMsg, ["History"] = row.History, ["TaskNote"] = row.TaskNote,
            ["ProcessID"] = row.ProcessID, ["IsSystemTask"] = row.IsSystemTask, ["SysRevID"] = row.SysRevID, ["SysRowID"] = row.SysRowID,
            ["ProgressPercent"] = row.ProgressPercent, ["HostServerID"] = row.HostServerID, ["ErrorMsg"] = row.ErrorMsg });
    });
    foreach (var row in rows)
        if (row.Value<string>("Company") != company || (target != null && row.Value<string>("SubmitUser") != target)) throw ferryError("ACCESS_DENIED", "A native task row is outside the selected scope.");
    return Tuple.Create(rows, more);
};
Func<string, int, Tuple<System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>, bool>> logRows = (where, pageSize) =>
{
    var rows = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>(); bool more = false;
    this.CallService<Ice.Contracts.SysTaskLogSvcContract>(svc =>
    {
        var ds = svc.GetRows(where, pageSize, 1, out more);
        foreach (var row in ds.SysTaskLog) rows.Add(new Newtonsoft.Json.Linq.JObject {
            ["SysTaskNum"] = row.SysTaskNum, ["EntryNum"] = row.EntryNum, ["EnteredOn"] = row.EnteredOn, ["IsError"] = row.IsError,
            ["MsgType"] = row.MsgType, ["MsgText"] = row.MsgText, ["SysRevID"] = row.SysRevID });
    });
    return Tuple.Create(rows, more);
};
Func<string, int, int, string, Tuple<System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>, bool>> reportRows = (where, pageSize, page, target) =>
{
    var rows = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>(); bool more = false;
    this.CallService<Ice.Contracts.ReportMonitorSvcContract>(svc =>
    {
        var ds = svc.GetRows(where, pageSize, page, out more);
        foreach (var row in ds.SysRptLst) rows.Add(new Newtonsoft.Json.Linq.JObject {
            ["Company"] = row.Company, ["UserID"] = row.UserID, ["CreatedOn"] = row.CreatedOn, ["RecSeq"] = row.RecSeq, ["WorkStationID"] = row.WorkStationID,
            ["RptDescription"] = row.RptDescription, ["SysTaskNum"] = row.SysTaskNum, ["FileName"] = row.FileName, ["RptStatus"] = row.RptStatus,
            ["LastAction"] = row.LastAction, ["LastActionOn"] = row.LastActionOn, ["PrintDriver"] = row.PrintDriver, ["SSRSRenderFormat"] = row.SSRSRenderFormat,
            ["PurgeDate"] = row.PurgeDate, ["SysRevID"] = row.SysRevID, ["SysRowID"] = row.SysRowID });
    });
    foreach (var row in rows)
        if (row.Value<string>("Company") != company || (target != null && row.Value<string>("UserID") != target)) throw ferryError("ACCESS_DENIED", "A native report row is outside the selected scope.");
    return Tuple.Create(rows, more);
};
// The exact row, or null when it is absent or not accessible. Another user's row is reported the same way
// as an absent one unless the caller is a security manager. GetBySysRowID raises "Record not found." for an
// absent row (12.2). So the lookup is a GetRows by exact SysRowID, which returns no row instead.
Func<Guid, Newtonsoft.Json.Linq.JObject> reportById = id =>
{
    var rows = reportRows(ownerClause("UserID", null) + " AND SysRowID = " + quoted(id.ToString("D")), 2, 1, null).Item1;
    if (rows.Count != 1 || (Guid)rows[0]["SysRowID"] != id || !mayAccess(rows[0].Value<string>("UserID"))) return null;
    return rows[0];
};
Func<string, System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>> scheduled = target =>
{
    var rows = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
    // To the native service a blank argument means every user; only a checked all-users scope sends it.
    this.CallService<Ice.Contracts.SysMonitorSvcContract>(svc =>
    {
        var ds = svc.GetScheduledTasks(target ?? "");
        foreach (var row in ds.SysAgentTask) rows.Add(new Newtonsoft.Json.Linq.JObject {
            ["Company"] = row.Company, ["SubmitUser"] = row.SubmitUser, ["AgentID"] = row.AgentID, ["AgentSchedNum"] = row.AgentSchedNum, ["AgentTaskNum"] = row.AgentTaskNum,
            ["TaskDesc"] = row.TaskDesc, ["TaskType"] = row.TaskType, ["RunProcedure"] = row.RunProcedure, ["SchedDesc"] = row.SchedDesc, ["NextRunOn"] = row.NextRunOn,
            ["SubmittedOn"] = row.SubmittedOn, ["ParamMaintProgram"] = row.ParamMaintProgram, ["TaskNote"] = row.TaskNote, ["ProcessID"] = row.ProcessID,
            ["IsSystemTask"] = row.IsSystemTask, ["SysRevID"] = row.SysRevID, ["SysRowID"] = row.SysRowID });
    });
    return rows.Where(row => row.Value<string>("Company") == company && (target == null || row.Value<string>("SubmitUser") == target)).ToList();
};

// ---- Tasks ----
// Native TaskStatus is free text (x20). The raw value is always returned; outcome is a case-insensitive reading.
Func<string, string> outcomeOf = status =>
{
    switch ((status ?? "").Trim().ToUpperInvariant())
    {
        case "ACTIVE": return "running";
        case "PENDING": return "pending";
        case "COMPLETE": return "completed";
        case "COMPLETE W/ERRORS": return "completedWithErrors";
        case "ERROR": return "failed";
        case "CANCELLED": case "CANCELED": return "cancelled";
    }
    return "unknown";
};
// ErrorMsg separates lines with \u0001 and \u0002; an empty value is no message.
Func<string, string> errorText = value =>
{
    if (String.IsNullOrEmpty(value)) return null;
    string lines = value.Replace("\u0001", "\n").Replace("\u0002", "\n").Trim();
    return lines.Length == 0 ? null : lines;
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> taskView = row =>
{
    DateTime? started = dateOf(row["StartedOn"]), ended = dateOf(row["EndedOn"]);
    var view = new Newtonsoft.Json.Linq.JObject {
        ["sysTaskNum"] = text64((long)row["SysTaskNum"]), ["submitUser"] = row.Value<string>("SubmitUser"), ["description"] = row.Value<string>("TaskDescription"), ["taskType"] = row.Value<string>("TaskType"),
        ["status"] = row.Value<string>("TaskStatus"), ["outcome"] = outcomeOf(row.Value<string>("TaskStatus")),
        ["history"] = (bool)row["History"], ["progressPercent"] = (int)row["ProgressPercent"], ["activity"] = emptyAsNull(row.Value<string>("ActivityMsg")),
        ["startedOn"] = recorded(started), ["endedOn"] = recorded(ended), ["lastActivityOn"] = recorded(dateOf(row["LastActivityOn"])),
        ["note"] = emptyAsNull(row.Value<string>("TaskNote")), ["runProcedure"] = row.Value<string>("RunProcedure"),
        ["initiatorSource"] = row.Value<string>("InitiatorSource"), ["agentId"] = row.Value<string>("AgentID"), ["agentSchedNum"] = text64((long)row["AgentSchedNum"]),
        ["agentTaskNum"] = (int)row["AgentTaskNum"], ["processId"] = emptyAsNull(row.Value<string>("ProcessID")),
        ["hostServerId"] = emptyAsNull(row.Value<string>("HostServerID")), ["isSystemTask"] = (bool)row["IsSystemTask"],
        ["errorMessage"] = errorText(row.Value<string>("ErrorMsg")), ["revision"] = text64((long)row["SysRevID"]), ["sysRowId"] = ((Guid)row["SysRowID"]).ToString("D") };
    // Both timestamps come from the same native row and clock; their zone is unknown, their difference is not.
    view["recordedDurationMs"] = started.HasValue && ended.HasValue && ended.Value >= started.Value ? (long?)((ended.Value - started.Value).Ticks / TimeSpan.TicksPerMillisecond) : null;
    return view;
};
// The exact task, or NOT_FOUND. Another user's task is reported the same way as an absent one unless the
// caller is a security manager.
Func<long, Newtonsoft.Json.Linq.JObject> ownedTask = number =>
{
    var found = taskRows(ownerClause("SubmitUser", null) + " AND SysTaskNum = " + text64(number), 1, 1, null).Item1;
    if (found.Count != 1 || (long)found[0]["SysTaskNum"] != number || !mayAccess(found[0].Value<string>("SubmitUser"))) throw ferryError("NOT_FOUND", "The task is absent or belongs to another user.");
    return found[0];
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> logView = row => new Newtonsoft.Json.Linq.JObject {
    ["entryNum"] = (int)row["EntryNum"], ["enteredOn"] = recorded(dateOf(row["EnteredOn"])), ["isError"] = (bool)row["IsError"],
    ["messageType"] = row.Value<string>("MsgType"), ["message"] = row.Value<string>("MsgText"), ["revision"] = text64((long)row["SysRevID"]) };

if (op == "changes.check")
{
    // One-row exact probes instead of the Kinetic whole-window poll. They detect added and changed rows in the
    // selected scope. A purge deletes rows without leaving a newer revision, so deletions are not reported.
    string target = scopeOf(a, true);
    var result = new Newtonsoft.Json.Linq.JObject();
    foreach (string kind in new[] { "task", "report" })
    {
        bool baseline = absent(a[kind + "Revision"]);
        long since = baseline ? 0 : exactLongOf(a[kind + "Revision"], kind + "Revision", 0);
        string where = ownerClause(kind == "task" ? "SubmitUser" : "UserID", target) + " AND SysRevID > " + text64(since) + " BY SysRevID DESC";
        var found = kind == "task" ? taskRows(where, 1, 1, target).Item1 : reportRows(where, 1, 1, target).Item1;
        long newest = found.Aggregate(since, (max, row) => Math.Max(max, (long)row["SysRevID"]));
        result[kind + "Revision"] = text64(newest);
        result[kind + "sChanged"] = !baseline && found.Count > 0;
    }
    result["scope"] = target == null ? "allUsers" : target;
    result["detects"] = "added and changed rows in the selected scope; not deletions";
    respond(result); return;
}
if (op == "tasks.list")
{
    string state = optionalText("state");
    if (state != "active" && state != "history" && state != "all") throw ferryError("INVALID_REQUEST", "state must be active, history or all.");
    int pageSize = exactInt("pageSize", 1);
    string target = scopeOf(a, true);
    var clauses = new System.Collections.Generic.List<string> { ownerClause("SubmitUser", target) };
    if (state != "all") clauses.Add("History = " + (state == "history" ? "1" : "0"));
    DateTime? from = recordedBound("from"), to = recordedBound("to");
    if (from.HasValue && to.HasValue && from.Value >= to.Value) throw ferryError("INVALID_REQUEST", "from must precede to.");
    if (from.HasValue) clauses.Add("StartedOn >= " + quoted(recorded(from)));
    if (to.HasValue) clauses.Add("StartedOn < " + quoted(recorded(to)));
    if (optionalText("status") != null) clauses.Add("TaskStatus = " + quoted(optionalText("status")));
    if (optionalText("taskType") != null) clauses.Add("TaskType = " + quoted(optionalText("taskType")));
    string where = String.Join(" AND ", clauses) + " BY SysTaskNum DESC";
    string selectionDigest = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = pageSize }).Substring(0, 16);
    int page = cursorPage(selectionDigest);
    var listed = taskRows(where, pageSize, page, target);
    respond(new { tasks = new Newtonsoft.Json.Linq.JArray(listed.Item1.Select(taskView)), morePages = listed.Item2,
        nextCursor = nextCursor(listed.Item2, page, selectionDigest), selectionDigest, scope = target == null ? "allUsers" : target,
        consistency = "native page newest first; tasks can move between pages while new tasks are added" });
    return;
}
if (op == "task.get")
{
    var task = ownedTask(exactLong("sysTaskNum", 1));
    var view = taskView(task);
    // Kinetic leaves ErrorMsg empty for many failures; the reason is then only in the task log.
    Newtonsoft.Json.Linq.JObject failure = null;
    if (view.Value<string>("errorMessage") != null) failure = new Newtonsoft.Json.Linq.JObject { ["source"] = "errorMessage", ["message"] = view.Value<string>("errorMessage"), ["entryNum"] = null };
    else
    {
        var errors = logRows("SysTaskNum = " + text64((long)task["SysTaskNum"]) + " AND IsError = 1 BY EntryNum DESC", 1).Item1;
        if (errors.Count > 0) failure = new Newtonsoft.Json.Linq.JObject { ["source"] = "taskLog", ["message"] = errors[0].Value<string>("MsgText"), ["entryNum"] = (int)errors[0]["EntryNum"] };
    }
    respond(new { task = view, failure }); return;
}
if (op == "task.log")
{
    long number = (long)ownedTask(exactLong("sysTaskNum", 1))["SysTaskNum"];
    int pageSize = exactInt("pageSize", 1);
    int after = absent(a["afterEntry"]) ? 0 : exactInt("afterEntry", 0);
    var errorsOnly = a["errorsOnly"];
    if (!absent(errorsOnly) && errorsOnly.Type != Newtonsoft.Json.Linq.JTokenType.Boolean) throw ferryError("INVALID_REQUEST", "errorsOnly must be true or false.");
    // Keyset paging by EntryNum: entries appended by a running task never shift an earlier page.
    string where = "SysTaskNum = " + text64(number) + " AND EntryNum > " + after.ToString(invariant) +
        (!absent(errorsOnly) && (bool)errorsOnly ? " AND IsError = 1" : "") + " BY EntryNum";
    var page = logRows(where, pageSize);
    if (page.Item1.Any(row => (long)row["SysTaskNum"] != number)) throw ferryError("INTEGRITY", "A native log row belongs to another task.");
    int last = page.Item1.Aggregate(after, (max, row) => Math.Max(max, (int)row["EntryNum"]));
    respond(new { sysTaskNum = text64(number), entries = new Newtonsoft.Json.Linq.JArray(page.Item1.Select(logView)), morePages = page.Item2,
        nextAfterEntry = page.Item2 ? (int?)last : null, consistency = "keyset by EntryNum; a running task can append later entries" });
    return;
}
if (op == "task.cancel")
{
    long number = exactLong("sysTaskNum", 1); string expected = optionalText("expectedRevision");
    if (String.IsNullOrEmpty(expected)) throw ferryError("INVALID_REQUEST", "expectedRevision from task.get or tasks.list is required.");
    var task = ownedTask(number);
    if ((bool)task["History"]) throw ferryError("CONFLICT", "The task has already ended.");
    if (text64((long)task["SysRevID"]) != expected) throw ferryError("CONFLICT", "The task changed since it was read.");
    // Cancellation is a request that the running task observes; it can still finish first. Read back with task.get.
    bridgeNativeEffectInvoked = true;
    this.CallService<Ice.Contracts.SysMonitorSvcContract>(svc => svc.CancelTask(number));
    respond(new { requested = true, task = taskView(ownedTask(number)), meaning = "cancel requested; the task ends when it observes the request" });
    return;
}

// ---- Scheduled tasks ----
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> scheduleView = row => new Newtonsoft.Json.Linq.JObject {
    ["agentId"] = row.Value<string>("AgentID"), ["agentSchedNum"] = text64((long)row["AgentSchedNum"]), ["agentTaskNum"] = (int)row["AgentTaskNum"],
    ["submitUser"] = row.Value<string>("SubmitUser"), ["description"] = row.Value<string>("TaskDesc"), ["taskType"] = row.Value<string>("TaskType"), ["runProcedure"] = row.Value<string>("RunProcedure"),
    ["scheduleDescription"] = row.Value<string>("SchedDesc"), ["nextRunOn"] = recorded(dateOf(row["NextRunOn"])), ["submittedOn"] = recorded(dateOf(row["SubmittedOn"])),
    ["parameterProgram"] = emptyAsNull(row.Value<string>("ParamMaintProgram")), ["note"] = emptyAsNull(row.Value<string>("TaskNote")),
    ["processId"] = emptyAsNull(row.Value<string>("ProcessID")), ["isSystemTask"] = (bool)row["IsSystemTask"],
    ["revision"] = text64((long)row["SysRevID"]), ["sysRowId"] = ((Guid)row["SysRowID"]).ToString("D") };
if (op == "schedules.list")
{
    string target = scopeOf(a, true);
    var rows = scheduled(target).OrderBy(row => dateOf(row["NextRunOn"]) ?? DateTime.MaxValue).ThenBy(row => (long)row["AgentSchedNum"]).ThenBy(row => (int)row["AgentTaskNum"]);
    respond(new { schedules = new Newtonsoft.Json.Linq.JArray(rows.Select(scheduleView)), scope = target == null ? "allUsers" : target,
        nextRunBasis = "native NextRunOn as recorded; the schedule's own time zone applies" });
    return;
}
if (op == "schedule.remove")
{
    string agentId = optionalText("agentId"), expected = optionalText("expectedRevision");
    if (String.IsNullOrEmpty(agentId) || String.IsNullOrEmpty(expected)) throw ferryError("INVALID_REQUEST", "agentId and expectedRevision are required.");
    long schedNum = exactLong("agentSchedNum", 1); int taskNum = exactInt("agentTaskNum", 1);
    // userId names the schedule's owner (default: the caller); another owner needs a security manager.
    string owner = scopeOf(a, false);
    this.CallService<Ice.Contracts.SysMonitorSvcContract>(svc =>
    {
        var ds = svc.GetScheduledTasks(owner);
        var target = ds.SysAgentTask.SingleOrDefault(row => row.Company == company && row.SubmitUser == owner && row.AgentID == agentId && row.AgentSchedNum == schedNum && row.AgentTaskNum == taskNum);
        if (target == null) throw ferryError("NOT_FOUND", "The scheduled task is absent or belongs to another user.");
        if (text64(target.SysRevID) != expected) throw ferryError("CONFLICT", "The scheduled task changed since it was read.");
        // Send only the selected row, marked for deletion; every other row is left out of the request.
        foreach (var other in ds.SysAgentTask.Where(row => !Object.ReferenceEquals(row, target)).ToList()) ds.SysAgentTask.Remove(other);
        target.RowMod = "D";
        bridgeNativeEffectInvoked = true;
        svc.UpdateSysMonitorSched(ref ds);
    });
    if (scheduled(owner).Any(row => row.Value<string>("AgentID") == agentId && (long)row["AgentSchedNum"] == schedNum && (int)row["AgentTaskNum"] == taskNum))
        throw ferryError("OPERATION_UNCERTAIN", "The native service accepted the removal, but the scheduled task is still listed.");
    respond(new { removed = true, agentId, agentSchedNum = text64(schedNum), agentTaskNum = taskNum, userId = owner }); return;
}

// ---- Report outputs as files ----
const string databasePrefix = "REPORT DATABASE: ";
Func<string, string[]> formatOf = renderFormat =>
{
    switch ((renderFormat ?? "").Trim().ToUpperInvariant())
    {
        case "PDF": return new[] { ".pdf", "application/pdf" };
        case "EXCEL": case "EXCELOPENXML": case "EXCEL-DO": return new[] { ".xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" };
        case "WORD": case "WORDOPENXML": return new[] { ".docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document" };
        case "CSV": return new[] { ".csv", "text/csv" };
        case "XML": return new[] { ".xml", "application/xml" };
        case "EMF": case "IMAGE": return new[] { ".emf", "image/emf" };
    }
    return new[] { ".bin", null };
};
Func<Newtonsoft.Json.Linq.JObject, bool> databaseBacked = row => (row.Value<string>("FileName") ?? "").StartsWith(databasePrefix, StringComparison.Ordinal);
// A readable name: the description with path and control characters replaced, the task number and the format's extension.
Func<Newtonsoft.Json.Linq.JObject, string> outputName = row =>
{
    string stem = System.Text.RegularExpressions.Regex.Replace((row.Value<string>("RptDescription") ?? "").Trim(), "[\\x00-\\x1F\\\\/:*?\"<>|]+", "_");
    return (stem.Length == 0 ? "report" : stem) + "-" + text64((long)row["SysTaskNum"]) + formatOf(row.Value<string>("SSRSRenderFormat"))[0];
};
Func<Newtonsoft.Json.Linq.JObject, object> reportInfo = row =>
{
    bool available = databaseBacked(row);
    return new {
        location = new { reportId = ((Guid)row["SysRowID"]).ToString("D") }, kind = "file", fileName = outputName(row),
        contentType = formatOf(row.Value<string>("SSRSRenderFormat"))[1], byteLength = (long?)null, revision = text64((long)row["SysRevID"]),
        createdAt = recorded(dateOf(row["CreatedOn"])), modifiedAt = recorded(dateOf(row["LastActionOn"])), createdBy = row.Value<string>("UserID"), modifiedBy = (string)null,
        provider = new { sysTaskNum = text64((long)row["SysTaskNum"]), description = row.Value<string>("RptDescription"),
            renderFormat = emptyAsNull(row.Value<string>("SSRSRenderFormat")), printDriver = row.Value<string>("PrintDriver"),
            status = emptyAsNull(row.Value<string>("RptStatus")), lastAction = emptyAsNull(row.Value<string>("LastAction")),
            workstationId = row.Value<string>("WorkStationID"), purgeOn = recorded(dateOf(row["PurgeDate"])), available,
            availability = available ? "stored in the Epicor database" : "not stored in the database; Ferry cannot read it",
            contentTypeBasis = "native render format" } };
};
// ---- BAQ report submission ----
// Ice.RPT.BAQReportSvc is the one generic report service that runs any report by ID with compile-time
// types. RDD-based Erp/Ice report services each need their own reference, so they are not offered.
// Parameters follow the native BAQ report submission route (Kinetic 12.2). BAQID and ReportTitle come from the DynamicReport header.
// Option values are set on the definition's BAQRptOptionFld rows, and the whole definition goes as XML in Filter1.
// True when DynamicReport GetList shows this exact report to the caller.
Func<string, bool> reportListed = reportId =>
{
    bool reportFound = false;
    this.CallService<Ice.Contracts.DynamicReportSvcContract>(svc => { bool listMore; foreach (var listRow in svc.GetList("BAQRptID = " + quoted(reportId), 2, 1, out listMore).BAQReportList) if (listRow.BAQRptID == reportId) reportFound = true; });
    return reportFound;
};
// GetByID raises "Record not found." for an absent report.
// A failed read is NOT_FOUND only when GetList confirms the report is absent; any other failure is kept.
Func<string, Tuple<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray>> reportDefinition = reportId =>
{
    Newtonsoft.Json.Linq.JObject header = null; var options = new Newtonsoft.Json.Linq.JArray();
    try
    {
        this.CallService<Ice.Contracts.DynamicReportSvcContract>(svc =>
        {
            var definition = svc.GetByID(reportId);
            foreach (var row in definition.BAQReport) header = new Newtonsoft.Json.Linq.JObject {
                ["reportId"] = row.BAQRptID, ["description"] = row.Description, ["reportTitle"] = emptyAsNull(row.ReportTitle), ["formTitle"] = emptyAsNull(row.FormTitle),
                ["queryId"] = row.ExportID, ["ssrsReportName"] = emptyAsNull(row.SSRSReportName), ["crystal"] = row.IsCrystalReport, ["systemFlag"] = row.SystemFlag };
            foreach (var row in definition.BAQRptOptionFld.OrderBy(row => row.DispOrder).ThenBy(row => row.Seq)) options.Add(new Newtonsoft.Json.Linq.JObject {
                ["seq"] = row.Seq, ["label"] = row.FieldLabel, ["table"] = row.DataTableID, ["field"] = row.FieldName, ["compareOp"] = row.CompOp,
                ["dataType"] = row.DataType, ["format"] = row.FieldFormat, ["defaultValue"] = emptyAsNull(row.DefaultValue), ["value"] = emptyAsNull(row.FieldValue),
                ["displayOrder"] = row.DispOrder, ["visible"] = row.IsVisible });
        });
    }
    catch (Exception)
    {
        // The check runs after the failed service call has closed.
        if (!reportListed(reportId)) throw ferryError("NOT_FOUND", "The BAQ report is absent or not readable by this caller.");
        throw;
    }
    if (header == null || header.Value<string>("reportId") != reportId) throw ferryError("NOT_FOUND", "The BAQ report is absent or not readable by this caller.");
    return Tuple.Create(header, options);
};
string submissionPrefix = "Ferry:";
Func<string, string> submissionNote = id => submissionPrefix + ownedIdText(id);
if (op == "reports.parameters")
{
    string reportId = optionalText("reportId");
    if (String.IsNullOrEmpty(reportId)) throw ferryError("INVALID_REQUEST", "The exact BAQ reportId is required.");
    var definition = reportDefinition(reportId);
    var styles = new Newtonsoft.Json.Linq.JArray(); var defaults = new Newtonsoft.Json.Linq.JObject();
    this.CallService<Ice.Contracts.BAQReportSvcContract>(svc =>
    {
        var parameters = svc.GetNewBAQReportParam(reportId);
        foreach (var row in parameters.ReportStyle) styles.Add(new Newtonsoft.Json.Linq.JObject { ["styleNum"] = row.StyleNum, ["description"] = row.StyleDescription,
            ["reportTypeId"] = row.RptTypeID, ["outputLocation"] = emptyAsNull(row.OutputLocation), ["requireSubmissionId"] = row.RequireSubmissionID });
        foreach (var row in parameters.BAQReportParam) defaults = new Newtonsoft.Json.Linq.JObject { ["styleNum"] = row.ReportStyleNum,
            ["format"] = emptyAsNull(row.SSRSRenderFormat), ["archiveCode"] = row.ArchiveCode, ["reportTitle"] = emptyAsNull(row.ReportTitle) };
    });
    respond(new { report = definition.Item1, options = definition.Item2, styles, defaults,
        actions = new[] { "generate", "print" }, formats = new[] { "PDF", "Excel", "Word", "CSV", "XML" } });
    return;
}
// The caller's task that carries this submission's note: none, or exactly one.
Func<string, Newtonsoft.Json.Linq.JObject> submittedTask = note =>
{
    var found = taskRows(ownerClause("SubmitUser", user) + " AND TaskNote = " + quoted(note), 2, 1, user).Item1;
    if (found.Count > 1) throw ferryError("INTEGRITY", "More than one task carries this submission's note.");
    return found.Count == 0 ? null : found[0];
};
// A submission record is written before Epicor is asked, in the caller's own UserData sandbox. The task
// agent creates the task asynchronously (12.2: not visible to a read in the submitting request).
// So the record, not task visibility, is what stops a repeated submissionId from submitting again.
Func<string, Ice.Customization.Sandbox.FilePath> submissionPath = id =>
    new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData, String.Join("/", "FerrySystemMonitor", company, "submissions", ownedIdText(id) + ".json"));
Func<string, Newtonsoft.Json.Linq.JObject> loadSubmission = id =>
{
    var path = submissionPath(id);
    if (!Sandbox.IO.File.Exists(path)) return null;
    var saved = parseObject(Sandbox.IO.File.ReadAllText(path));
    string checksum = saved.Value<string>("stateHash"); saved.Remove("stateHash");
    if (checksum != digest(saved) || saved.Value<string>("id") != ownedIdText(id) || saved.Value<string>("company") != company || saved.Value<string>("user") != user)
        throw ferryError("INTEGRITY", "The submission record is corrupt or belongs to another caller.");
    return saved;
};
Action<string, Newtonsoft.Json.Linq.JObject, System.IO.FileMode> saveSubmission = (id, value, mode) =>
{
    var saved = (Newtonsoft.Json.Linq.JObject)value.DeepClone();
    saved["id"] = ownedIdText(id); saved["company"] = company; saved["user"] = user; saved["stateHash"] = digest(saved);
    var bytes = System.Text.Encoding.UTF8.GetBytes(saved.ToString(Newtonsoft.Json.Formatting.None));
    using (var stream = Sandbox.IO.File.Open(submissionPath(id), mode, System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(bytes, 0, bytes.Length); stream.Flush(); }
};
// The receipt for one submission: its facts, its phase and its task once the agent has created it.
Func<string, Newtonsoft.Json.Linq.JObject, bool, object> submissionReceipt = (id, record, replayed) =>
{
    var task = submittedTask(submissionNote(id));
    string phase = record == null ? "submitted" : record.Value<string>("phase");
    return new { submissionId = Guid.Parse(id).ToString("D"), replayed, note = submissionNote(id), phase,
        state = task != null ? "visible" : phase == "submitting" ? "uncertain" : "queued", facts = record == null ? null : record["facts"], task = task == null ? null : taskView(task),
        meaning = task != null ? "the agent created the task" : phase == "submitting" ? "Epicor was asked, but its answer was not recorded; the task may still appear" : "Epicor accepted the submission; the agent has not created the task yet" };
};
if (op == "reports.status" || op == "reports.close")
{
    string id = optionalText("submissionId"); var record = loadSubmission(id);
    if (op == "reports.close") { if (record != null) Sandbox.IO.File.Delete(submissionPath(id)); respond(new { submissionId = Guid.Parse(id).ToString("D"), closed = true }); return; }
    // A submission without a record is still found by its note.
    if (record == null && submittedTask(submissionNote(id)) == null) throw ferryError("NOT_FOUND", "No submission with this ID exists for the caller.");
    respond(submissionReceipt(id, record, true)); return;
}
if (op == "reports.submit")
{
    string submissionId = optionalText("submissionId"), reportId = optionalText("reportId"), action = optionalText("action") ?? "generate";
    if (String.IsNullOrEmpty(reportId)) throw ferryError("INVALID_REQUEST", "The exact BAQ reportId is required.");
    string note = submissionNote(submissionId);
    if (action != "generate" && action != "print") throw ferryError("INVALID_REQUEST", "action must be generate or print.");
    string format = optionalText("format") ?? "PDF";
    if (!new[] { "PDF", "Excel", "Word", "CSV", "XML" }.Contains(format)) throw ferryError("INVALID_REQUEST", "format must be PDF, Excel, Word, CSV or XML.");
    var values = new System.Collections.Generic.Dictionary<int, string>();
    foreach (var option in (a["options"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()))
    {
        var record = option as Newtonsoft.Json.Linq.JObject; long? seq = record == null ? null : safeIntegral(record["seq"]);
        if (record == null || !seq.HasValue || seq.Value < Int32.MinValue || seq.Value > Int32.MaxValue || record.Properties().Any(p => p.Name != "seq" && p.Name != "value") || values.ContainsKey((int)seq.Value))
            throw ferryError("INVALID_REQUEST", "Options are unique {seq, value} records from reports.parameters.");
        var value = record["value"];
        values[(int)seq.Value] = absent(value) ? "" : value.Type == Newtonsoft.Json.Linq.JTokenType.Boolean ? ((bool)value ? "true" : "false") : Convert.ToString(((Newtonsoft.Json.Linq.JValue)value).Value, invariant);
    }
    // Server printing: an SSRS printer by exact PrinterID. Its NetworkPath is the native printer name.
    string printerName = null; int copies = 1;
    if (action == "print")
    {
        var printer = a["printer"] as Newtonsoft.Json.Linq.JObject;
        string printerId = printer == null ? null : printer.Value<string>("printerId");
        if (String.IsNullOrEmpty(printerId) || printer.Properties().Any(p => p.Name != "printerId" && p.Name != "copies")) throw ferryError("INVALID_REQUEST", "Printing needs printer {printerId, copies?}.");
        if (!absent(printer["copies"])) { long? requested = safeIntegral(printer["copies"]); if (!requested.HasValue || requested.Value < 1 || requested.Value > Int32.MaxValue) throw ferryError("INVALID_REQUEST", "copies is a positive integer."); copies = (int)requested.Value; }
        this.CallService<Ice.Contracts.SysPrinterSvcContract>(svc => { bool more; var listed = svc.GetList("PrinterID = " + quoted(printerId) + " AND SRSPrinter = 1", 2, 1, out more); foreach (var row in listed.SysPrinterList) if (row.PrinterID == printerId) printerName = row.NetworkPath; });
        if (String.IsNullOrEmpty(printerName)) throw ferryError("NOT_FOUND", "The printer is absent, not an SSRS server printer, or not visible to this caller.");
    }
    else if (a["printer"] != null) throw ferryError("INVALID_REQUEST", "A printer applies only to the print action.");
    // Facts are normalized (integral numbers as Int64, the printer by ID and copies) so a replay compares equal.
    Func<string, long?> optionalWhole = name => { if (absent(a[name])) return null; long? number = safeIntegral(a[name]); if (!number.HasValue) throw ferryError("INVALID_REQUEST", name + " must be an integer."); return number; };
    var facts = new Newtonsoft.Json.Linq.JObject { ["reportId"] = reportId, ["action"] = action, ["format"] = format,
        ["styleNum"] = optionalWhole("styleNum"), ["title"] = optionalText("title"), ["archiveCode"] = optionalWhole("archiveCode"),
        ["printer"] = action == "print" ? new Newtonsoft.Json.Linq.JObject { ["printerId"] = ((Newtonsoft.Json.Linq.JObject)a["printer"]).Value<string>("printerId"), ["copies"] = copies } : null,
        ["options"] = new Newtonsoft.Json.Linq.JArray(values.OrderBy(v => v.Key).Select(v => new Newtonsoft.Json.Linq.JObject { ["seq"] = v.Key, ["value"] = v.Value })) };
    // A repeated submissionId never submits again. Same facts: the retained receipt. Other facts: CONFLICT.
    var prior = loadSubmission(submissionId);
    if (prior != null)
    {
        // Compare serialized text: a null string is a String token in memory but a Null token after reload.
        if (prior["facts"].ToString(Newtonsoft.Json.Formatting.None) != facts.ToString(Newtonsoft.Json.Formatting.None)) throw ferryError("CONFLICT", "This submissionId was used for a different submission.");
        respond(submissionReceipt(submissionId, prior, true)); return;
    }
    if (submittedTask(note) != null) { respond(submissionReceipt(submissionId, null, true)); return; }
    var header = reportDefinition(reportId).Item1;
    if (header.Value<bool>("crystal")) throw ferryError("UNSUPPORTED_OPERATION", "Crystal BAQ reports render on the client; only SSRS BAQ reports can be submitted.");
    string filter = null; var unknown = new System.Collections.Generic.List<int>(values.Keys);
    this.CallService<Ice.Contracts.DynamicReportSvcContract>(svc =>
    {
        var definition = svc.GetByID(reportId);
        foreach (var row in definition.BAQRptOptionFld) { string value; if (values.TryGetValue(row.Seq, out value)) { row.FieldValue = value; unknown.Remove(row.Seq); } }
        if (unknown.Count > 0) return;
        var data = new Ice.BO.DynamicReportDataSet();
        Ice.DatasetAdapter.Copy(definition, data);
        filter = data.GetXml();
    });
    if (unknown.Count > 0) throw ferryError("INVALID_REQUEST", "The report has no option with seq " + String.Join(", ", unknown.Select(n => n.ToString(invariant))) + ".");
    this.CallService<Ice.Contracts.BAQReportSvcContract>(svc =>
    {
        var parameters = svc.GetNewBAQReportParam(reportId);
        var row = parameters.BAQReportParam.Single();
        row.BAQID = header.Value<string>("queryId");
        row.ReportTitle = optionalText("title") ?? header.Value<string>("reportTitle") ?? row.ReportTitle;
        row.Filter1 = filter; row.SSRSRenderFormat = format; row.TaskNote = note; row.DesignMode = false; row.SSRSEnableRouting = false;
        row.AgentSchedNum = 0; row.AgentTaskNum = 0; row.RecurringTask = false;
        if (!absent(a["styleNum"])) { long? style = safeIntegral(a["styleNum"]); if (!style.HasValue || !parameters.ReportStyle.Any(s => s.StyleNum == style.Value)) throw ferryError("INVALID_REQUEST", "styleNum is not a style of this report."); row.ReportStyleNum = (int)style.Value; }
        else if (row.ReportStyleNum == 0 && parameters.ReportStyle.Count > 0) row.ReportStyleNum = parameters.ReportStyle.Min(s => s.StyleNum);
        if (!absent(a["archiveCode"])) { long? archive = safeIntegral(a["archiveCode"]); if (!archive.HasValue || archive.Value < 0 || archive.Value > Int32.MaxValue) throw ferryError("INVALID_REQUEST", "archiveCode is a nonnegative integer from the Epicor archive list."); row.ArchiveCode = (int)archive.Value; }
        if (action == "print")
        {
            // Native printer-settings grammar (the printer-settings text the Epicor report submission reads); page settings stay the printer's defaults.
            row.AutoAction = "SSRSPrint"; row.PrinterName = printerName;
            row.RptPrinterSettings = "PrinterName=\"" + printerName.Replace("\"", "") + "\",Copies=" + copies.ToString(invariant) + ",Collate=True,Duplex=Default,FromPage=0,ToPage=0";
        }
        else row.AutoAction = "SSRSGenerate";
        // CreateNew is admission: two concurrent first calls cannot both submit. From here an interruption is
        // uncertain; the same submissionId reconciles and never submits again.
        Sandbox.IO.Directory.CreateDirectory(new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData, String.Join("/", "FerrySystemMonitor", company, "submissions")));
        saveSubmission(submissionId, new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["phase"] = "submitting" }, System.IO.FileMode.CreateNew);
        bridgeNativeEffectInvoked = true;
        svc.SubmitToAgent(parameters, "", 0, 0, "Ice.UIRpt." + reportId);
    });
    var accepted = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["phase"] = "submitted" };
    saveSubmission(submissionId, accepted, System.IO.FileMode.Create);
    respond(submissionReceipt(submissionId, accepted, false)); return;
}
if (op == "printers.list")
{
    int pageSize = exactInt("pageSize", 1);
    string where = "SRSPrinter = 1 BY PrinterID";
    string selectionDigest = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = pageSize }).Substring(0, 16);
    int page = cursorPage(selectionDigest);
    var printers = new Newtonsoft.Json.Linq.JArray(); bool more = false;
    this.CallService<Ice.Contracts.SysPrinterSvcContract>(svc =>
    {
        var listed = svc.GetList(where, pageSize, page, out more);
        foreach (var row in listed.SysPrinterList) printers.Add(new Newtonsoft.Json.Linq.JObject { ["printerId"] = row.PrinterID, ["description"] = row.Description,
            ["networkPath"] = row.NetworkPath, ["landscape"] = row.PageLandscape, ["paperSize"] = row.PagePaperSizeKind });
    });
    respond(new { printers, nextCursor = nextCursor(more, page, selectionDigest), selectionDigest, basis = "SysPrinter rows with SRSPrinter = 1 visible to the caller" });
    return;
}

var reportLocation = a["location"] as Newtonsoft.Json.Linq.JObject;
if (reportLocation != null && reportLocation.Properties().Any(p => !new[] { "reportId", "sysTaskNum", "userId", "allUsers" }.Contains(p.Name)))
    throw ferryError("INVALID_REQUEST", "A SystemMonitor location holds reportId, or sysTaskNum/userId/allUsers when listing.");
Func<Guid> reportIdOf = () =>
{
    Guid id;
    if (reportLocation == null || reportLocation.Properties().Any(p => p.Name != "reportId") || !Guid.TryParse(reportLocation.Value<string>("reportId"), out id) || id == Guid.Empty)
        throw ferryError("INVALID_REQUEST", "The exact reportId from list or stat is required.");
    return id;
};
if (op == "list")
{
    int pageSize = a.Value<int?>("pageSize") ?? 0;
    if (pageSize < 1) throw ferryError("INVALID_REQUEST", "A positive pageSize is required.");
    if (a.Value<bool?>("recursive") == true) throw ferryError("INVALID_REQUEST", "Report outputs are a flat listing.");
    string kind = a.Value<string>("kind") ?? "both";
    if (kind != "file" && kind != "directory" && kind != "both") throw ferryError("INVALID_REQUEST", "Invalid file kind filter.");
    if (reportLocation != null && reportLocation["reportId"] != null) throw ferryError("INVALID_REQUEST", "List outputs, optionally for one sysTaskNum; reportId names one file for stat.");
    string target = scopeOf(reportLocation, true);
    string where = ownerClause("UserID", target);
    if (reportLocation != null && reportLocation["sysTaskNum"] != null) where += " AND SysTaskNum = " + text64(exactLongOf(reportLocation["sysTaskNum"], "sysTaskNum", 1));
    string nameContains = a.Value<string>("nameContains") ?? "";
    if (nameContains.Length > 0) where += " AND RptDescription LIKE " + likeContains(nameContains);
    where += " BY CreatedOn DESC";
    string selectionDigest = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = pageSize, ["kind"] = kind }).Substring(0, 16);
    int page = cursorPage(selectionDigest);
    // Report outputs are files; a directory-only listing is empty.
    var listed = kind == "directory" ? Tuple.Create(new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>(), false) : reportRows(where, pageSize, page, target);
    respond(new { files = listed.Item1.Select(reportInfo).ToArray(), nextCursor = nextCursor(listed.Item2, page, selectionDigest),
        consistency = "native page newest first; outputs can move between pages when others are added or purged" });
    return;
}
if (op == "stat")
{
    if (a.Value<bool?>("validateOnly") == true) throw ferryError("INVALID_REQUEST", "Report output publication is unavailable.");
    var row = reportById(reportIdOf());
    respond(row == null ? (object)new { exists = false } : new { exists = true, file = reportInfo(row) }); return;
}
if (op == "delete")
{
    var id = reportIdOf();
    var row = reportById(id);
    if (row == null) { respond(new { deleted = false }); return; }
    string expected = a.Value<string>("expectedRevision");
    if (expected != null && expected != text64((long)row["SysRevID"])) throw ferryError("CONFLICT", "The report output changed since it was read.");
    // DeleteByID takes the exact native key of the row just read, including CreatedOn's full precision.
    string workstation = row.Value<string>("WorkStationID"), rowCompany = row.Value<string>("Company"); DateTime createdOn = (DateTime)row["CreatedOn"]; long recSeq = (long)row["RecSeq"];
    bridgeNativeEffectInvoked = true;
    this.CallService<Ice.Contracts.ReportMonitorSvcContract>(svc => svc.DeleteByID(workstation, rowCompany, createdOn, recSeq));
    if (reportById(id) != null) throw ferryError("OPERATION_UNCERTAIN", "The native service accepted the delete, but the report output still exists.");
    respond(new { deleted = true, reportId = id.ToString("D"), verification = "row absent on read-back" }); return;
}

// ---- Snapshots: one folder per caller-chosen UUID under the caller's own UserData sandbox. ----
Func<string, string, Ice.Customization.Sandbox.FilePath> ownedPath = (id, leaf) =>
    new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerrySystemMonitor", company, ownedIdText(id), leaf));
Func<string, string, bool> exists = (id, leaf) => Sandbox.IO.File.Exists(ownedPath(id, leaf));
Action<string, bool, Action> withOwned = (id, create, action) =>
{
    var directory = ownedPath(id, "");
    if (create) Sandbox.IO.Directory.CreateDirectory(directory);
    if (!Sandbox.IO.Directory.Exists(directory)) throw ferryError("NOT_FOUND", "The report snapshot does not exist.");
    using (var writer = Sandbox.IO.File.Open(ownedPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate,
        System.IO.FileAccess.ReadWrite, System.IO.FileShare.None)) action();
};
Func<string, string, Newtonsoft.Json.Linq.JObject> loadOwned = (id, leaf) =>
{
    var saved = parseObject(Sandbox.IO.File.ReadAllText(ownedPath(id, leaf)));
    string checksum = saved.Value<string>("stateHash"); saved.Remove("stateHash");
    if (checksum != digest(saved) || saved.Value<string>("id") != ownedIdText(id) ||
        saved.Value<string>("company") != company || saved.Value<string>("user") != user)
        throw ferryError("INTEGRITY", "Snapshot state is corrupt or belongs to another caller.");
    return saved;
};
Action<string, string, Newtonsoft.Json.Linq.JObject, System.IO.FileMode> saveOwned = (id, leaf, value, mode) =>
{
    var saved = (Newtonsoft.Json.Linq.JObject)value.DeepClone();
    saved["id"] = ownedIdText(id); saved["company"] = company; saved["user"] = user;
    saved["stateHash"] = digest(saved);
    var bytes = System.Text.Encoding.UTF8.GetBytes(saved.ToString(Newtonsoft.Json.Formatting.None));
    using (var stream = Sandbox.IO.File.Open(ownedPath(id, leaf), mode, System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(bytes, 0, bytes.Length); stream.Flush(); }
};
// The content type comes from the bytes when they carry a recognizable signature, else from the render format.
Func<byte[], string, string> sniff = (bytes, fallback) =>
{
    Func<byte[], bool> starts = signature => bytes.Length >= signature.Length && signature.Select((b, i) => bytes[i] == b).All(same => same);
    if (starts(new byte[] { 0x25, 0x50, 0x44, 0x46 })) return "application/pdf";
    if (starts(new byte[] { 0x50, 0x4B, 0x03, 0x04 })) return fallback != null && fallback.StartsWith("application/vnd.openxmlformats", StringComparison.Ordinal) ? fallback : "application/zip";
    if (starts(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 })) return "application/x-ole-storage";
    return fallback;
};
if (new[] { "read.begin", "read.status", "read", "read.acquire", "read.close" }.Contains(op))
{
    var id = reportIdOf();
    var facts = new Newtonsoft.Json.Linq.JObject { ["reportId"] = id.ToString("D") };
    string snapshot = a.Value<string>("snapshotId");
    if (op == "read.close")
    {
        if (!Sandbox.IO.Directory.Exists(ownedPath(snapshot, ""))) { respond(new { closed = true }); return; }
        withOwned(snapshot, false, () =>
        {
            if (!exists(snapshot, "capture.json") && !exists(snapshot, "intent.json")) { respond(new { closed = true }); return; }
            var closing = loadOwned(snapshot, exists(snapshot, "capture.json") ? "capture.json" : "intent.json");
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(closing["facts"], facts)) throw ferryError("CONFLICT", "The snapshot belongs to another report output.");
            if (exists(snapshot, "view.bin")) Sandbox.IO.File.Delete(ownedPath(snapshot, "view.bin"));
            closing["closed"] = true; saveOwned(snapshot, "capture.json", closing, System.IO.FileMode.Create);
            respond(new { closed = true });
        });
        return;
    }
    withOwned(snapshot, op == "read.begin", () =>
    {
        if (op == "read.begin" && !exists(snapshot, "capture.json"))
        {
            if (exists(snapshot, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted snapshot cannot be recreated under the same ID. Close it and use a new snapshotId.");
            var row = reportById(id);
            if (row == null) throw ferryError("NOT_FOUND", "The report output is absent or belongs to another user.");
            if (!databaseBacked(row)) throw ferryError("REPRESENTATION_UNAVAILABLE", "This report output is not stored in the Epicor database, so Ferry cannot read it.");
            // CreateNew is admission: from here an interruption leaves an incomplete snapshot under this ID.
            saveOwned(snapshot, "intent.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["phase"] = "prepared" }, System.IO.FileMode.CreateNew);
            byte[] bytes = null;
            // GetReportBytes returns the whole document as one array; there is no native range read.
            this.CallService<Ice.Contracts.ReportMonitorSvcContract>(svc => bytes = svc.GetReportBytes(id));
            if (bytes == null || bytes.Length == 0) throw ferryError("REPORT_UNAVAILABLE", "Epicor returned no stored bytes for this output. It may still be rendering, may have failed, or may have been purged.");
            using (var stream = Sandbox.IO.File.Open(ownedPath(snapshot, "view.bin"), System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(bytes, 0, bytes.Length); stream.Flush(); }
            saveOwned(snapshot, "capture.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["byteLength"] = bytes.LongLength, ["sha256"] = sha(bytes),
                ["revision"] = text64((long)row["SysRevID"]), ["contentType"] = sniff(bytes, formatOf(row.Value<string>("SSRSRenderFormat"))[1]), ["fileName"] = outputName(row) }, System.IO.FileMode.CreateNew);
        }
        var saved = loadOwned(snapshot, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(saved["facts"], facts)) throw ferryError("CONFLICT", "The snapshot belongs to another report output.");
        if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot content has been released.");
        // Retained bytes stay readable only while the caller still owns the output row.
        if (reportById(id) == null) throw ferryError("ACCESS_DENIED", "The report output was purged, deleted or is no longer the caller's.");
        if (op == "read.begin" || op == "read.status")
        {
            using (var retained = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
                if (retained.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot length changed.");
            respond(new { snapshotId = snapshot, location = new { reportId = id.ToString("D") }, byteLength = saved.Value<long>("byteLength"),
                contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), contentType = saved.Value<string>("contentType"),
                fileName = saved.Value<string>("fileName"), consistency = "one native GetReportBytes read" }); return;
        }
        if (op == "read.acquire")
        {
            nativeCapabilities = snapshotCopy(() => Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")), saved.Value<long>("byteLength"), saved.Value<string>("sha256")); return;
        }
        long offset = a.Value<long?>("offset") ?? -1; int length = a.Value<int?>("length") ?? -1;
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
            contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), location = new { reportId = id.ToString("D") } });
    });
    return;
}
throw ferryError("UNQUALIFIED_OPERATION", "This SystemMonitor operation is declared but not implemented.");
