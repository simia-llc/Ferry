var evidenceBOFilters = new System.Collections.Generic.Dictionary<
    string,
    System.Collections.Generic.Dictionary<string, string>
>(StringComparer.Ordinal)
{
    {
        "audit",
        new System.Collections.Generic.Dictionary<string, string>
        {
            { "UserID", "String" },
            { "ActivityType", "String" },
            { "TableName", "String" },
            { "Key1", "String" },
            { "LastActivityOn", "DateTime" },
        }
    },
    {
        "tasks",
        new System.Collections.Generic.Dictionary<string, string>
        {
            { "SysTaskNum", "Int32" },
            { "TaskStatus", "String" },
            { "SubmitUser", "String" },
            { "StartedOn", "DateTime" },
            { "EdgeCorrelationID", "String" },
        }
    },
    {
        "task-messages",
        new System.Collections.Generic.Dictionary<string, string>
        {
            { "IsError", "Boolean" },
            { "MsgType", "String" },
            { "EnteredOn", "DateTime" },
        }
    },
    {
        "email",
        new System.Collections.Generic.Dictionary<string, string>
        {
            { "Success", "Boolean" },
            { "Origin", "String" },
            { "CorrelationInfo", "String" },
            { "UserID", "String" },
            { "SentOn", "DateTime" },
        }
    },
    {
        "calls",
        new System.Collections.Generic.Dictionary<string, string>
        {
            { "OrigDcdUserID", "String" },
            { "RelatedToFile", "String" },
            { "Key1", "String" },
            { "OrigDate", "DateTime" },
        }
    },
    {
        "tracking",
        new System.Collections.Generic.Dictionary<string, string>
        {
            { "ActivityType", "Int32" },
            { "Enabled", "Boolean" },
            { "LogDetail", "Boolean" },
        }
    },
    {
        "alerts",
        new System.Collections.Generic.Dictionary<string, string>
        {
            { "Alertnum", "Int32" },
            { "Active", "Boolean" },
        }
    },
    {
        "alert-errors",
        new System.Collections.Generic.Dictionary<string, string>
        {
            { "Alertnum", "Int32" },
            { "ErrLogNum", "Int32" },
        }
    },
};
// Newest-first order per list profile: the field Epicor sorts by when a
// selection asks for order "newest" (where clause "... BY <field> DESC",
// accepted by GetList; observed on Epicor 12.2). Profiles without a time or
// sequence field (tracking, alerts) keep the Epicor order.
var evidenceBONewest = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal)
{
    { "audit", "LastActivityOn" },
    { "tasks", "StartedOn" },
    { "task-messages", "EnteredOn" },
    { "email", "SentOn" },
    { "calls", "OrigDate" },
    { "alert-errors", "ErrLogNum" },
};
void evidenceSources()
{
    var routes = new Newtonsoft.Json.Linq.JArray();
    var filters = new Newtonsoft.Json.Linq.JArray();
    foreach (var profile in evidenceBOFilters)
    {
        routes.Add(
            new Newtonsoft.Json.Linq.JObject
            {
                ["profile"] = profile.Key,
                ["query"] = true,
                ["details"] = new[] { "audit", "tasks", "email", "calls", "alerts" }.Contains(profile.Key),
                ["authority"] = "native BO rights plus current-company selection",
                ["parent"] = profile.Key == "task-messages" ? "authorized exact SysTaskNum" : null,
                ["orders"] = evidenceBONewest.ContainsKey(profile.Key) ? "newest" : null,
            }
        );
        foreach (var field in profile.Value)
            filters.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["profile"] = profile.Key,
                    ["field"] = field.Key,
                    ["valueType"] = field.Value,
                    ["operators"] = field.Value == "DateTime" ? "from,to" : "eq",
                }
            );
    }
    routes.Add(
        new Newtonsoft.Json.Linq.JObject
        {
            ["profile"] = "taskEvidence",
            ["query"] = false,
            ["details"] = true,
            ["authority"] = "authorized exact task and native child service",
            ["parent"] = "SysTaskNum; original SysTaskParam slots preserved; messages optional",
        }
    );
    routes.Add(
        new Newtonsoft.Json.Linq.JObject
        {
            ["profile"] = "recordHistory",
            ["query"] = false,
            ["details"] = true,
            ["authority"] = "ChgLogSvc.GetChgLog exact ICE/ERP table and record GUID",
        }
    );
    respond(
        new
        {
            sourceRoutes = routes,
            filters,
            tableSchema = "observed returned cells; unknown declared columns remain unknown",
            admission = "named profiles only; no writes, query text, arbitrary methods or Db fallback",
        }
    );
}
object evidenceBOList(string profile, string where, int pageSize, int page, out bool more)
{
    object result = null;
    bool next = false;
    switch (profile)
    {
        case "audit":
            CallService<Ice.Contracts.SysActivityLogSvcContract>(service =>
                result = service.GetList(where, pageSize, page, out next)
            );
            break;
        case "tasks":
            CallService<Ice.Contracts.SysTaskSvcContract>(service =>
                result = service.GetList(where, pageSize, page, out next)
            );
            break;
        case "task-messages":
            CallService<Ice.Contracts.SysTaskLogSvcContract>(service =>
                result = service.GetList(where, pageSize, page, out next)
            );
            break;
        case "email":
            CallService<Ice.Contracts.MailLogSvcContract>(service =>
                result = service.GetList(where, pageSize, page, out next)
            );
            break;
        case "calls":
            CallService<Erp.Contracts.CRMCallSvcContract>(service =>
                result = service.GetList(where, pageSize, page, out next)
            );
            break;
        case "tracking":
            CallService<Ice.Contracts.SysActivityTrackerSvcContract>(service =>
                result = service.GetList(where, pageSize, page, out next)
            );
            break;
        case "alerts":
            CallService<Erp.Contracts.GlbAlertSvcContract>(service =>
                result = service.GetList(where, pageSize, page, out next)
            );
            break;
        case "alert-errors":
            CallService<Erp.Contracts.AlertLogSvcContract>(service =>
                result = service.GetList(where, pageSize, page, out next)
            );
            break;
    }
    more = next;
    return result;
}
// GetByID raises for a purged record. A current-company list probe on the same key confirms the purge.
// The read failure stays authoritative when the probe finds the record or fails itself.
object evidenceBOGet(string profile, string keyClause, string what, Func<object> read)
{
    try
    {
        return read();
    }
    catch (Exception)
    {
        if (
            evidenceAbsent(() =>
            {
                bool ignored;
                return evidenceListHasRows(
                    evidenceBOList(
                        profile,
                        "Company = " + evidenceLiteral(Session.CompanyID) + " AND " + keyClause,
                        1,
                        1,
                        out ignored
                    )
                );
            })
        )
            throw evidenceSourceGone(what);
        throw;
    }
}
object evidenceTask(int taskNumber)
{
    object result = evidenceBOGet(
        "tasks",
        "SysTaskNum = " + taskNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "The native task",
        () =>
        {
            object taskRead = null;
            CallService<Ice.Contracts.SysTaskSvcContract>(service => taskRead = service.GetByID(taskNumber));
            return taskRead;
        }
    );
    if (result == null)
        throw fault("ACCESS_DENIED", "Authorized native task parent is unavailable.");
    evidenceCheckParent(
        result,
        "SysTask",
        "SysTaskNum",
        taskNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)
    );
    var task = Newtonsoft.Json.Linq.JToken.FromObject(result);
    var parameters = task["SysTaskParam"] as Newtonsoft.Json.Linq.JArray;
    if (parameters == null)
        throw fault("UNQUALIFIED_NATIVE_SHAPE", "Native task parameter table is unavailable.");
    foreach (var item in parameters)
    {
        var parameter =
            item as Newtonsoft.Json.Linq.JObject
            ?? throw fault("UNQUALIFIED_NATIVE_SHAPE", "Task parameter collection contains a non-record.");
        if (
            parameter["SysTaskNum"]?.ToString()
            != taskNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)
        )
            throw fault("ACCESS_DENIED", "Task parameter parent identity differs.");
    }
    return result;
}
string evidenceBOWhere(Newtonsoft.Json.Linq.JObject selection, string profile)
{
    if (profile == "task-messages")
        evidenceFields(
            selection,
            "profile",
            "page",
            "pageSize",
            "allPages",
            "mode",
            "filters",
            "order",
            "taskNum"
        );
    else
        evidenceFields(selection, "profile", "page", "pageSize", "allPages", "mode", "filters", "order");
    string order = selection["order"] == null ? null : evidenceString(selection, "order");
    if (order != null && (order != "newest" || !evidenceBONewest.ContainsKey(profile)))
        throw fault(
            "INVALID_REQUEST",
            "This profile admits no such order; its catalog route lists the orders it supports."
        );
    if (selection["mode"] != null && selection.Value<string>("mode") != "list")
        throw fault("INVALID_REQUEST", "A native list selection requires list mode.");
    if (!evidenceBOFilters.ContainsKey(profile))
        throw fault("INVALID_REQUEST", "Choose an admitted native list profile.");
    var clauses = new System.Collections.Generic.List<string>();
    if (profile != "task-messages")
        clauses.Add("Company = " + evidenceLiteral(Session.CompanyID));
    else
    {
        int taskNumber = evidenceInt(selection, "taskNum", 1);
        evidenceTask(taskNumber);
        clauses.Add("SysTaskNum = " + taskNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    if (selection["filters"] != null && !(selection["filters"] is Newtonsoft.Json.Linq.JArray))
        throw fault("INVALID_REQUEST", "Filters must be a flat typed collection.");
    foreach (
        var filterToken in (
            selection["filters"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()
        )
    )
    {
        var filter =
            filterToken as Newtonsoft.Json.Linq.JObject
            ?? throw fault("INVALID_REQUEST", "A profile filter must be a typed record.");
        string field = evidenceString(filter, "field"),
            type = evidenceString(filter, "valueType"),
            comparison = evidenceString(filter, "operator"),
            value = evidenceString(filter, "valueText", true),
            literal;
        if (!evidenceBOFilters[profile].ContainsKey(field) || evidenceBOFilters[profile][field] != type)
            throw fault("INVALID_REQUEST", "Unadmitted profile filter field/type.");
        if (type == "DateTime")
        {
            DateTime timestamp;
            if (
                !new[] { "from", "to" }.Contains(comparison)
                || evidenceExplicitOffset(value)
                || !DateTime.TryParse(
                    value,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out timestamp
                )
            )
                throw fault(
                    "INVALID_REQUEST",
                    "Native BO dates require recorded calendar time and from/to operators."
                );
            // Three fraction digits: the Epicor GetList where clause converts the literal to SQL datetime.
            // SQL datetime refuses seven digits with "Conversion failed when converting date and/or time" (observed on Epicor 12.2).
            literal = evidenceLiteral(
                timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)
            );
            comparison = comparison == "from" ? ">=" : "<=";
        }
        else
        {
            if (comparison != "eq")
                throw fault("INVALID_REQUEST", "Scalar profile filters require equality.");
            comparison = "=";
            if (type == "String")
                literal = evidenceLiteral(value);
            else if (type == "Int32")
                literal = evidenceInt(new Newtonsoft.Json.Linq.JObject { ["value"] = value }, "value", 0)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
            else
            {
                bool boolean;
                if (!Boolean.TryParse(value, out boolean))
                    throw fault("INVALID_REQUEST", "Boolean filter requires true or false.");
                literal = boolean ? "true" : "false";
            }
        }
        clauses.Add(field + " " + comparison + " " + literal);
    }
    return String.Join(" AND ", clauses) + (order == null ? "" : " BY " + evidenceBONewest[profile] + " DESC");
}
Newtonsoft.Json.Linq.JObject evidenceBOPage(Newtonsoft.Json.Linq.JObject selection, int page, int pageSize)
{
    string profile = evidenceString(selection, "profile");
    string where = evidenceBOWhere(selection, profile);
    bool more;
    DateTime started = DateTime.UtcNow;
    object result = evidenceBOList(profile, where, pageSize, page, out more);
    if (result == null)
        throw fault("UNQUALIFIED_NATIVE_SHAPE", "Native list tableset is unavailable.");
    if (profile == "task-messages")
    {
        // Compare the parsed task number; caller text such as "007" names task 7.
        string parentTask = evidenceInt(selection, "taskNum", 1)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var messages =
            Newtonsoft.Json.Linq.JToken.FromObject(result)["SysTaskLogList"] as Newtonsoft.Json.Linq.JArray
            ?? throw fault("UNQUALIFIED_NATIVE_SHAPE", "Task message list table is unavailable.");
        foreach (var row in messages.OfType<Newtonsoft.Json.Linq.JObject>())
            if (row["SysTaskNum"]?.ToString() != parentTask)
                throw fault("ACCESS_DENIED", "Task message parent differs.");
    }
    var output = evidenceDataset(result, profile);
    output["profile"] = profile;
    output["page"] = page;
    output["pageSize"] = pageSize;
    output["hasMore"] = more;
    output["readStartedUtc"] = started.ToString("o");
    output["readFinishedUtc"] = DateTime.UtcNow.ToString("o");
    output["selectionComplete"] = !more;
    output["consistency"] = "native live page; not a transaction snapshot";
    return output;
}
Newtonsoft.Json.Linq.JObject evidenceBODetails(Newtonsoft.Json.Linq.JObject selection)
{
    string profile = evidenceString(selection, "profile");
    object result = null;
    string parentTable = null,
        key = null,
        expected = null;
    if (selection["mode"] != null && selection.Value<string>("mode") != "details")
        throw fault("INVALID_REQUEST", "A native detail selection requires details mode.");
    switch (profile)
    {
        case "audit":
            evidenceFields(selection, "profile", "mode", "sequence");
            break;
        case "tasks":
            evidenceFields(selection, "profile", "mode", "taskNum");
            break;
        case "taskEvidence":
            evidenceFields(selection, "profile", "mode", "taskNum", "includeMessages", "pageSize", "allPages");
            evidenceFlag(selection, "includeMessages");
            evidenceFlag(selection, "allPages");
            break;
        case "email":
            evidenceFields(selection, "profile", "mode", "logNum");
            break;
        case "alerts":
            evidenceFields(selection, "profile", "mode", "alertNum");
            break;
        case "calls":
            evidenceFields(selection, "profile", "mode", "relatedTo", "key1", "key2", "key3", "callNum");
            break;
        case "recordHistory":
            evidenceFields(selection, "profile", "mode", "system", "table", "recordId");
            break;
    }
    switch (profile)
    {
        case "audit":
        {
            int id = evidenceInt(selection, "sequence", 1);
            result = evidenceBOGet(
                "audit",
                "Sequence = " + id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "The native audit record",
                () =>
                {
                    object read = null;
                    CallService<Ice.Contracts.SysActivityLogSvcContract>(service => read = service.GetByID(id));
                    return read;
                }
            );
            parentTable = "SysActivityLog";
            key = "Sequence";
            expected = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            break;
        }
        case "tasks":
        case "taskEvidence":
            result = evidenceTask(evidenceInt(selection, "taskNum", 1));
            break;
        case "email":
        {
            int id = evidenceInt(selection, "logNum", 1);
            result = evidenceBOGet(
                "email",
                "LogNum = " + id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "The native mail log record",
                () =>
                {
                    object read = null;
                    CallService<Ice.Contracts.MailLogSvcContract>(service => read = service.GetByID(id));
                    return read;
                }
            );
            parentTable = "MailLog";
            key = "LogNum";
            expected = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            break;
        }
        case "alerts":
        {
            int id = evidenceInt(selection, "alertNum", 1);
            result = evidenceBOGet(
                "alerts",
                "Alertnum = " + id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "The native alert",
                () =>
                {
                    object read = null;
                    CallService<Erp.Contracts.GlbAlertSvcContract>(service => read = service.GetByID(id));
                    return read;
                }
            );
            parentTable = "GlbAlert";
            key = "Alertnum";
            expected = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            break;
        }
        case "calls":
        {
            string related = evidenceString(selection, "relatedTo"),
                key1 = evidenceString(selection, "key1", true),
                key2 = evidenceString(selection, "key2", true),
                key3 = evidenceString(selection, "key3", true);
            int number = evidenceInt(selection, "callNum", 0);
            string callKey =
                "RelatedToFile = "
                + evidenceLiteral(related)
                + " AND Key1 = "
                + evidenceLiteral(key1)
                + " AND Key2 = "
                + evidenceLiteral(key2)
                + " AND Key3 = "
                + evidenceLiteral(key3)
                + " AND CallNum = "
                + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            result = evidenceBOGet("calls", callKey, "The native CRM call", () =>
            {
                object read = null;
                CallService<Erp.Contracts.CRMCallSvcContract>(service =>
                    read = service.GetByID(related, key1, key2, key3, number)
                );
                return read;
            });
            parentTable = "CRMCall";
            key = "CallNum";
            expected = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var records =
                Newtonsoft.Json.Linq.JToken.FromObject(result)["CRMCall"] as Newtonsoft.Json.Linq.JArray;
            if (
                records == null
                || records.Count != 1
                || records[0]["RelatedToFile"]?.ToString() != related
                || records[0]["Key1"]?.ToString() != key1
                || records[0]["Key2"]?.ToString() != key2
                || records[0]["Key3"]?.ToString() != key3
            )
                throw fault("ACCESS_DENIED", "CRM call compound parent key differs.");
            break;
        }
        case "recordHistory":
        {
            string system = evidenceString(selection, "system"),
                table = evidenceString(selection, "table");
            Guid row;
            if (
                !new[] { "ICE", "ERP" }.Contains(system)
                || !System.Text.RegularExpressions.Regex.IsMatch(table, "^[A-Za-z][A-Za-z0-9_]*$")
                || !Guid.TryParse(evidenceString(selection, "recordId"), out row)
                || row == Guid.Empty
            )
                throw fault("INVALID_REQUEST", "Choose an exact ICE/ERP native table and record GUID.");
            CallService<Ice.Contracts.ChgLogSvcContract>(service =>
                result = service.GetChgLog(system, table, row)
            );
            break;
        }
        default:
            throw fault("INVALID_REQUEST", "This named profile has no admitted detail route.");
    }
    if (parentTable != null)
        evidenceCheckParent(result, parentTable, key, expected);
    var output = evidenceDataset(result, profile == "recordHistory" ? "ChgLog" : profile);
    output["profile"] = profile;
    output["hasMore"] = false;
    output["selectionComplete"] = true;
    output["consistency"] =
        "native detail response; related tables preserved; no report-output retrieval or recipient-delivery claim";
    return output;
}
void evidenceAuthorizeSelection(Newtonsoft.Json.Linq.JObject selection)
{
    string profile = evidenceString(selection, "profile");
    if (profile == "taskEvidence" || profile == "recordHistory" || selection.Value<string>("mode") == "details")
        evidenceBODetails(selection);
    else
        evidenceBOPage(selection, 1, 1);
    if (profile == "taskEvidence" && selection.Value<bool?>("includeMessages") == true)
        evidenceBOPage(
            new Newtonsoft.Json.Linq.JObject
            {
                ["profile"] = "task-messages",
                ["taskNum"] = selection["taskNum"].DeepClone(),
            },
            1,
            1
        );
}
Newtonsoft.Json.Linq.JObject evidenceBORead(
    Newtonsoft.Json.Linq.JObject selection,
    Action<Newtonsoft.Json.Linq.JObject> emit
)
{
    string profile = evidenceString(selection, "profile");
    bool details =
        profile == "taskEvidence" || profile == "recordHistory" || selection.Value<string>("mode") == "details";
    if (details)
    {
        emit(evidenceBODetails(selection));
        if (profile != "taskEvidence" || selection.Value<bool?>("includeMessages") != true)
            return new Newtonsoft.Json.Linq.JObject
            {
                ["part"] = profile,
                ["complete"] = true,
                ["scope"] = "selected native detail response; returned related tables",
            };
        var messages = new Newtonsoft.Json.Linq.JObject
        {
            ["profile"] = "task-messages",
            ["taskNum"] = selection["taskNum"].DeepClone(),
            ["page"] = 1,
            ["pageSize"] = evidenceInt(selection, "pageSize", 1),
            ["allPages"] = selection.Value<bool?>("allPages") == true,
        };
        var coverage = evidenceBORead(messages, emit);
        coverage["part"] = "taskEvidence-state-parameters-messages";
        return coverage;
    }
    int page = evidenceInt(selection, "page", 1),
        pageSize = evidenceInt(selection, "pageSize", 1),
        startPage = page;
    bool all = evidenceFlag(selection, "allPages"),
        more;
    do
    {
        var output = evidenceBOPage(selection, page, pageSize);
        more = output.Value<bool>("hasMore");
        emit(output);
        if (!all || !more)
            break;
        if (page == Int32.MaxValue)
            throw fault("NATIVE_RANGE", "Native GetList continuation exceeded its Int32 page representation.");
        page++;
    } while (true);
    return new Newtonsoft.Json.Linq.JObject
    {
        ["part"] = profile,
        ["complete"] = !more,
        ["startPage"] = startPage,
        ["lastPage"] = page,
        ["pageSize"] = pageSize,
        ["hasMore"] = more,
        ["scope"] = "explicit selection and starting page; live pagination is not snapshot consistency",
    };
}
