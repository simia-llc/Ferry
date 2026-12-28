void evidenceSources()
{
    respond(
        new
        {
            sourceRoutes = new[]
            {
                new
                {
                    profile = "changeTables",
                    query = true,
                    details = false,
                    selection = "current company; sorted distinct table names",
                },
                new
                {
                    profile = "changeHistory",
                    query = true,
                    details = false,
                    selection = "current company; optional exact table/key1/key2/key3/user; recorded calendar from/to; text in recorded LogText",
                },
                new
                {
                    profile = "activity",
                    query = true,
                    details = false,
                    selection = "current company/type; text in ActivityID/Description; recent/count/runtime order",
                },
                new
                {
                    profile = "activityDetails",
                    query = false,
                    details = true,
                    selection = "exact company/type/sequence/ActivityID parent; rendering parent uniqueness checked globally",
                },
            },
            authority = "Epicor service and method security of BO.ChgLog.GetRows (change sources) or BO.SysActivityLog.GetRows (activity sources), plus explicit company/parent predicates; not BO row-security equivalence",
            projection = "named columns, actual keys and raw SysRevID; observed types retained",
            consistency = "live pages; no transaction-wide snapshot",
            renderingSupported = __EVIDENCE_DB_RENDERING_SUPPORTED__,
            renderingUnits = "native rendering time ms and report size KB only where supported; aggregates are not individual executions",
        }
    );
}
int evidenceDbSkip(int page, int pageSize)
{
    long offset = ((long)page - 1) * pageSize;
    if (offset > Int32.MaxValue)
        throw fault(
            "NATIVE_RANGE",
            "LINQ Skip uses an Int32 offset; choose a smaller page or a narrower source selection."
        );
    return (int)offset;
}
DateTime? evidenceDbCalendar(Newtonsoft.Json.Linq.JObject selection, string name)
{
    if (selection[name] == null || selection[name].Type == Newtonsoft.Json.Linq.JTokenType.Null)
        return null;
    string text = evidenceString(selection, name);
    DateTime value;
    if (
        evidenceExplicitOffset(text)
        || !DateTime.TryParse(
            text,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out value
        )
    )
        throw fault(
            "INVALID_REQUEST",
            "Native Db dates require recorded calendar time without an invented offset."
        );
    return value;
}
// A source is readable when native service and method security lets this caller read the same rows natively.
// ChgLog serves change history and SysActivityLog serves activity.
// Ice.Manager.Security.CheckSecurityAccess is the check the native REST dispatch makes.
// A site with no restriction stays open, and a restricted site is respected.
void evidenceDbServiceAccess(string profile)
{
    string service =
        profile == "changeTables" || profile == "changeHistory" ? "BO.ChgLog"
        : profile == "activity" || profile == "activityDetails" ? "BO.SysActivityLog"
        : null;
    if (service == null)
        return;
    if (
        !Ice.Manager.Security.CheckSecurityAccess(service)
        || !Ice.Manager.Security.CheckSecurityAccess(service + ".GetRows")
    )
        throw fault("ACCESS_DENIED", "Native security for " + service + " does not allow this caller to read it.");
}
Newtonsoft.Json.Linq.JObject evidenceDbPage(Newtonsoft.Json.Linq.JObject selection, int page, int pageSize)
{
    string profile = evidenceString(selection, "profile");
    evidenceDbServiceAccess(profile);
    int skip = evidenceDbSkip(page, pageSize);
    object rows;
    bool more;
    if (profile == "changeTables")
        evidenceFields(selection, "profile", "page", "pageSize", "allPages");
    else if (profile == "changeHistory")
        evidenceFields(
            selection,
            "profile",
            "page",
            "pageSize",
            "allPages",
            "table",
            "text",
            "userId",
            "recordKeys",
            "from",
            "to"
        );
    else if (profile == "activity")
        evidenceFields(selection, "profile", "page", "pageSize", "allPages", "activityType", "text", "order");
    evidenceFlag(selection, "allPages");
    // Avoid pageSize+1 overflow. Lookahead is one existence query, not an unsupported row-count ceiling.
    if (profile == "changeTables")
    {
        var query = Db
            .ChgLog.Where(row => row.Company == Session.CompanyID)
            .Select(row => row.TableName)
            .Distinct()
            .OrderBy(name => name);
        var selected = query.Skip(skip).Take(pageSize).ToList();
        more = query.Skip(skip).Skip(selected.Count).Any();
        rows = selected.Select(name => new { TableName = name }).ToArray();
    }
    else if (profile == "changeHistory")
    {
        var query = Db.ChgLog.Where(row => row.Company == Session.CompanyID);
        string table = selection.Value<string>("table"),
            text = selection.Value<string>("text"),
            user = selection.Value<string>("userId");
        if (table != null)
            query = query.Where(row => row.TableName == table);
        if (text != null)
            query = query.Where(row => row.LogText.Contains(text));
        if (user != null)
            query = query.Where(row => row.UserID == user);
        if (selection["recordKeys"] != null)
        {
            var keys =
                selection["recordKeys"] as Newtonsoft.Json.Linq.JObject
                ?? throw fault("INVALID_REQUEST", "Exact key1/key2/key3 record keys are required.");
            evidenceFields(keys, "key1", "key2", "key3");
            string key1 = evidenceString(keys, "key1", true),
                key2 = evidenceString(keys, "key2", true),
                key3 = evidenceString(keys, "key3", true);
            query = query.Where(row => row.Key1 == key1 && row.Key2 == key2 && row.Key3 == key3);
        }
        var from = evidenceDbCalendar(selection, "from");
        var to = evidenceDbCalendar(selection, "to");
        if (from.HasValue)
        {
            DateTime boundary = from.Value;
            query = query.Where(row => row.DateStampedOn >= boundary);
        }
        if (to.HasValue)
        {
            DateTime boundary = to.Value;
            query = query.Where(row => row.DateStampedOn <= boundary);
        }
        var ordered = query.OrderByDescending(row => row.SysRevID).ThenBy(row => row.SysRowID);
        var selected = ordered
            .Skip(skip)
            .Take(pageSize)
            .Select(row => new
            {
                row.Company,
                row.TableName,
                row.LogText,
                row.SysRowID,
                row.Key1,
                row.Key2,
                row.Key3,
                row.UserID,
                row.ChgLogSeq,
                row.DateStampedOn,
                row.SysRevID,
            })
            .ToList();
        more = ordered.Skip(skip).Skip(selected.Count).Any();
        rows = selected;
    }
    else if (profile == "activity")
    {
        int type = evidenceInt(selection, "activityType", 0);
        string text = selection.Value<string>("text"),
            order = evidenceString(selection, "order");
        if (!new[] { "recent", "count", "runtime" }.Contains(order))
            throw fault("INVALID_REQUEST", "Activity order must be recent, count or runtime.");
        var query = Db.SysActivity.Where(row =>
            row.Company == Session.CompanyID
            && row.ActivityType == type
            && (text == null || row.ActivityID.Contains(text) || row.Description.Contains(text))
        );
        var ordered =
            order == "count" ? query.OrderByDescending(row => row.ActivityCount)
            : order == "runtime" ? query.OrderByDescending(row => row.MaxRunTime)
            : query.OrderByDescending(row => row.LastUpdated);
        var selected = ordered
            .ThenBy(row => row.ActivitySeq)
            .Skip(skip)
            .Take(pageSize)
            .Select(row => new
            {
                row.Company,
                row.ActivitySeq,
                row.ActivityType,
                row.ActivityID,
                row.Description,
                row.ActivityCount,
                row.CreatedOn,
                row.LastUpdated,
                row.Key1,
                row.Key2,
                row.Key3,
                row.Key4,
                row.Key5,
                row.Key6,
                row.Key7,
                row.Key8,
                row.Key9,
                row.Key10,
                row.AvgRunTime,
                row.MinRunTime,
                row.MaxRunTime,
                row.AvgRows,
                row.MinRows,
                row.MaxRows,
            })
            .ToList();
        more = ordered.ThenBy(row => row.ActivitySeq).Skip(skip).Skip(selected.Count).Any();
        rows = selected;
    }
    else
        throw fault("INVALID_REQUEST", "Choose an admitted Db page profile.");
    var output = evidenceDataset(rows, profile);
    output["profile"] = profile;
    output["page"] = page;
    output["pageSize"] = pageSize;
    output["hasMore"] = more;
    output["selectionComplete"] = !more;
    output["consistency"] = "live ordered page and separate lookahead; concurrent changes can alter membership";
    output["scope"] = "current company; declared projection";
    if (profile == "changeHistory")
        foreach (
            var cell in ((Newtonsoft.Json.Linq.JArray)output["cells"])
                .OfType<Newtonsoft.Json.Linq.JObject>()
                .Where(item =>
                    item.Value<string>("column") == "SysRevID" && item.Value<bool>("isNull") == false
                )
        )
        {
            if (cell.Value<string>("valueType") == "System.Byte[]")
            {
                var bytes = Convert.FromBase64String(cell.Value<string>("valueText"));
                if (bytes.Length != 8)
                    throw fault(
                        "UNQUALIFIED_NATIVE_SHAPE",
                        "Native Db rowversion must be eight big-endian bytes."
                    );
                ulong revision = 0;
                foreach (byte part in bytes)
                    revision = (revision << 8) | part;
                cell["rowversionDecimalText"] = revision.ToString(
                    System.Globalization.CultureInfo.InvariantCulture
                );
            }
        }
    return output;
}
Newtonsoft.Json.Linq.JObject evidenceDbDetails(Newtonsoft.Json.Linq.JObject selection, int page, int pageSize)
{
    if (evidenceString(selection, "profile") != "activityDetails")
        throw fault("INVALID_REQUEST", "Only the exact activity parent has a Db detail profile.");
    evidenceDbServiceAccess("activityDetails");
    evidenceFields(
        selection,
        "profile",
        "activityType",
        "activitySeq",
        "activityId",
        "page",
        "pageSize",
        "includeRendering",
        "allPages"
    );
    evidenceFlag(selection, "includeRendering");
    evidenceFlag(selection, "allPages");
    int type = evidenceInt(selection, "activityType", 0),
        sequence = evidenceInt(selection, "activitySeq", 1),
        skip = evidenceDbSkip(page, pageSize);
    string id = evidenceString(selection, "activityId");
    // Two observations suffice to distinguish zero, one and ambiguous parents; this is not a content limit.
    var parents = Db
        .SysActivity.Where(row =>
            row.Company == Session.CompanyID
            && row.ActivityType == type
            && row.ActivitySeq == sequence
            && row.ActivityID == id
        )
        .Select(row => new
        {
            row.Company,
            row.ActivityType,
            row.ActivitySeq,
            row.ActivityID,
        })
        .Take(2)
        .ToList();
    // No current-company row means the activity parent was purged, not that access was denied.
    if (parents.Count == 0)
        throw evidenceSourceGone("The activity parent");
    if (
        parents.Count != 1
        || parents[0].Company != Session.CompanyID
        || parents[0].ActivityType != type
        || parents[0].ActivityID != id
        || parents[0].ActivitySeq != sequence
    )
        throw fault(
            "ACCESS_DENIED",
            "Activity parent is unavailable or ambiguous in this exact company/type/identity."
        );
    var query = Db
        .SysActivityDetail.Where(row =>
            row.Company == Session.CompanyID
            && row.ActivityType == type
            && row.ActivitySeq == sequence
            && row.ActivityID == id
        )
        .OrderByDescending(row => row.CreatedOn)
        .ThenBy(row => row.SysRowID);
    var rows = query
        .Skip(skip)
        .Take(pageSize)
        .Select(row => new
        {
            row.Company,
            row.ActivityType,
            row.ActivitySeq,
            row.ActivityID,
            row.CreatedOn,
            row.UserID,
            row.SysRowID,
        })
        .ToList();
    bool more = query.Skip(skip).Skip(rows.Count).Any();
    var data = new Newtonsoft.Json.Linq.JObject
    {
        ["Parent"] = Newtonsoft.Json.Linq.JArray.FromObject(parents),
        ["RecordedDetails"] = Newtonsoft.Json.Linq.JArray.FromObject(rows),
    };
    if (selection.Value<bool?>("includeRendering") == true)
    {
        __EVIDENCE_DB_RENDERING__
    }
    var output = evidenceDataset(data, "activityDetails");
    output["profile"] = "activityDetails";
    output["page"] = page;
    output["pageSize"] = pageSize;
    output["hasMore"] = more;
    output["selectionComplete"] = !more;
    output["scope"] = "validated current-company exact parent; rendering requires globally unique parent";
    output["consistency"] =
        "separate live parent, child and rendering reads; aggregate fields are not individual runs";
    return output;
}
void evidenceAuthorizeSelection(Newtonsoft.Json.Linq.JObject selection)
{
    if (evidenceString(selection, "profile") == "activityDetails")
        evidenceDbDetails(selection, 1, 1);
    else
        evidenceDbPage(selection, 1, 1);
}
Newtonsoft.Json.Linq.JObject evidenceDbRead(
    Newtonsoft.Json.Linq.JObject selection,
    Action<Newtonsoft.Json.Linq.JObject> emit
)
{
    int page = evidenceInt(selection, "page", 1),
        pageSize = evidenceInt(selection, "pageSize", 1),
        start = page;
    bool more;
    do
    {
        var result =
            evidenceString(selection, "profile") == "activityDetails"
                ? evidenceDbDetails(selection, page, pageSize)
                : evidenceDbPage(selection, page, pageSize);
        more = result.Value<bool>("hasMore");
        emit(result);
        if (selection.Value<bool?>("allPages") != true || !more)
            break;
        if (page == Int32.MaxValue)
            throw fault("NATIVE_RANGE", "Native page representation exceeded Int32.");
        page++;
    } while (true);
    return new Newtonsoft.Json.Linq.JObject
    {
        ["part"] = evidenceString(selection, "profile"),
        ["complete"] = !more,
        ["hasMore"] = more,
        ["startPage"] = start,
        ["lastPage"] = page,
        ["pageSize"] = pageSize,
        ["scope"] = "explicit selected pages and projection; live membership",
    };
}
