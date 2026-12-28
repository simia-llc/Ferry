__CONTENT_SCAN__
string[] contentAllowedFields = new[] { "names", "descriptions", "signatures", "source", "usings", "workflow" };
// The signature text fields a search scans. The ICE 4.3.200 build removes Description (native_api.py): that table has no such column.
string[] contentSignatureFields = new[] { "ArgumentName", "Description", "DataType", "DataTypeInfo" };
// ---- Native search pre-filter ----
// Reading every library with GetLibrary dominates a tenant-wide search.
// So before the scan, an unsaved query per Function catalog table names the rows that may contain the text.
// The tables are Ecf.EfxLibrary, Ecf.EfxFunction and Ecf.EfxFunctionSignature.
// Only libraries with a candidate row are read. In each one, only the candidate parts are scanned:
// library fields when its EfxLibrary row matched, and each Function whose own or signature row matched.
// Every searched document comes from exactly one of those rows, so hits equal a full scan.
// The query runs as the caller through DynamicQuerySvc.Execute. It only narrows the caller's own selection.
// Every scanned library is still read through GetLibrary, so access checks are unchanged.
// An explicit library is excluded only after GetLibrary shows the caller can read it.
// Otherwise exclusion would reveal whether an unreadable library contains the text.
// The LIKE patterns must find every library the scanner would match, under any database collation.
//  - Only printable ASCII queries without " \ < > & ' qualify.
//    Stored JSON and XML bodies escape those characters. For the other characters, stored text equals scanned text.
//  - Case-insensitive letters become [aA] classes.
//    The letters s and k become %, because simple case folding also maps U+017F to s and U+212A to k.
//    Those two may be stored escaped.
//  - LIKE wildcards in the query are bracketed so they match literally.
// Any other query, prefilter "none" or a failed catalog query runs the full scan.
string[] contentPrefilterBodyFields = new[] { "source", "usings", "workflow" };
Func<string, bool, string> contentPrefilterPattern = (pfText, pfSensitive) =>
{
    var pfPattern = new System.Text.StringBuilder("%");
    foreach (char pfChar in pfText)
    {
        if (pfChar == '[' || pfChar == '%' || pfChar == '_')
            pfPattern.Append('[').Append(pfChar).Append(']');
        else if (!pfSensitive && (pfChar == 's' || pfChar == 'S' || pfChar == 'k' || pfChar == 'K'))
            pfPattern.Append('%');
        else if (!pfSensitive && (pfChar >= 'a' && pfChar <= 'z' || pfChar >= 'A' && pfChar <= 'Z'))
            pfPattern
                .Append('[')
                .Append(Char.ToLowerInvariant(pfChar))
                .Append(Char.ToUpperInvariant(pfChar))
                .Append(']');
        else
            pfPattern.Append(pfChar);
    }
    return "'" + pfPattern.Append('%').ToString().Replace("'", "''") + "'";
};
// The LIKE patterns for a query: the plain pattern, and the patterns for stored bodies.
// A '/' may be stored as "\/", so bodies are also asked for that spelling.
Func<string, bool, Tuple<string, string[]>> contentPrefilterPatterns = (ppText, ppSensitive) =>
{
    string ppPlain = contentPrefilterPattern(ppText, ppSensitive);
    var ppBody = new System.Collections.Generic.List<string> { ppPlain };
    if (ppText.IndexOf('/') >= 0)
        ppBody.Add(contentPrefilterPattern(ppText.Replace("/", "\\/"), ppSensitive));
    return Tuple.Create(ppPlain, ppBody.ToArray());
};
// The type the catalog query declares for a field. Every other field read here is text.
Func<string, string> contentCatalogType = ctField =>
    ctField == "Kind" || ctField == "ParameterID" ? "int"
    : ctField == "Response" ? "bit"
    : "nvarchar";
// Runs one unsaved query as the caller on a Function catalog table.
// Returns the rows whose fields match any pattern. With no field, it returns every row.
// When pfLibraries is not null, it returns only rows of those libraries. Column i is pfOutputs[i].
Func<string, string[], string[], string[], string[], System.Data.DataTable> contentCatalogQuery = (
    pfTable,
    pfOutputs,
    pfFields,
    pfPatterns,
    pfLibraries
) =>
{
    const string pfQueryId = "FerryEfxSearch";
    string pfSubQuery = Guid.NewGuid().ToString("D");
    Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> pfKeyed = pfRecord =>
    {
        pfRecord["Company"] = Session.CompanyID;
        pfRecord["QueryID"] = pfQueryId;
        pfRecord["SubQueryID"] = pfSubQuery;
        return pfRecord;
    };
    var pfCriteria = new Newtonsoft.Json.Linq.JArray();
    // Each group is (a OR b OR ...); groups are joined with AND.
    Action<string, string, System.Collections.Generic.IList<Tuple<string, string>>> pfGroup = (
        pfOp,
        pfJoin,
        pfItems
    ) =>
    {
        for (int pfItem = 0; pfItem < pfItems.Count; pfItem++)
            pfCriteria.Add(
                pfKeyed(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["TableID"] = "t",
                        ["CriteriaID"] = Guid.NewGuid().ToString("D"),
                        ["Seq"] = pfCriteria.Count + 1,
                        ["FieldName"] = pfItems[pfItem].Item1,
                        ["DataType"] = "nvarchar",
                        ["CompOp"] = pfOp,
                        ["AndOr"] =
                            pfCriteria.Count == 0 ? ""
                            : pfItem == 0 ? pfJoin
                            : "Or",
                        ["Neg"] = false,
                        ["LeftP"] = pfItem == 0 ? "(" : "",
                        ["RightP"] = pfItem == pfItems.Count - 1 ? ")" : "",
                        ["IsConst"] = true,
                        ["CriteriaType"] = 0,
                        ["ToTableID"] = "",
                        ["ToFieldName"] = "",
                        ["ToDataType"] = "nvarchar",
                        ["RValue"] = pfItems[pfItem].Item2,
                        ["ExtSecurity"] = false,
                    }
                )
            );
    };
    if (pfLibraries != null)
        pfGroup(
            "=",
            "And",
            pfLibraries
                .Select(pfLibrary => Tuple.Create("LibraryID", "'" + pfLibrary.Replace("'", "''") + "'"))
                .ToList()
        );
    pfGroup(
        "LIKE",
        "And",
        pfFields.SelectMany(pfField => pfPatterns.Select(pfValue => Tuple.Create(pfField, pfValue))).ToList()
    );
    var pfOutputFields = new Newtonsoft.Json.Linq.JArray();
    foreach (string pfOutput in pfOutputs)
        pfOutputFields.Add(
            pfKeyed(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["TableID"] = "t",
                    ["FieldName"] = pfOutput,
                    ["Seq"] = pfOutputFields.Count + 1,
                    ["DBSchemaName"] = "Ecf",
                    ["DBTableName"] = pfTable,
                    ["DBFieldName"] = pfOutput,
                    ["DataType"] = contentCatalogType(pfOutput),
                    ["External"] = false,
                    ["IsCalculated"] = false,
                    ["Formula"] = "",
                    ["Aggregation"] = "",
                    ["IsGroupBy"] = false,
                    ["UseLike"] = false,
                    ["Updatable"] = false,
                    ["RaiseEvent"] = false,
                    ["DropDown"] = false,
                    ["Alias"] =
                        "c"
                        + (pfOutputFields.Count + 1).ToString(
                            System.Globalization.CultureInfo.InvariantCulture
                        ),
                }
            )
        );
    var pfQuery = new Newtonsoft.Json.Linq.JObject
    {
        ["DynamicQuery"] = new Newtonsoft.Json.Linq.JArray(
            new Newtonsoft.Json.Linq.JObject
            {
                ["Company"] = Session.CompanyID,
                ["QueryID"] = pfQueryId,
                ["IsShared"] = true,
                ["XCompany"] = false,
                ["Updatable"] = false,
                ["ExtQuery"] = false,
                ["ExtDatasourceName"] = "",
                ["SystemFlag"] = false,
                ["AllCompanies"] = false,
                ["UseLiveDB"] = false,
            }
        ),
        ["QuerySubQuery"] = new Newtonsoft.Json.Linq.JArray(
            pfKeyed(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["Name"] = "Main",
                    ["Type"] = "TopLevel",
                    ["Seq"] = 1,
                    ["IsUnion"] = false,
                    ["LeftP"] = "",
                    ["RightP"] = "",
                    ["SelectListClause"] = "All",
                    ["TopRowExpr"] = 0,
                    ["TopInPercent"] = false,
                    ["TopWithTies"] = false,
                    ["OrderByOffSet"] = "",
                    ["OrderByFetch"] = "",
                }
            )
        ),
        ["QueryTable"] = new Newtonsoft.Json.Linq.JArray(
            pfKeyed(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["TableID"] = "t",
                    ["Seq"] = 1,
                    ["DBSchemaName"] = "Ecf",
                    ["DBTableName"] = pfTable,
                    ["TableType"] = "DB",
                    ["IsSummaryTable"] = false,
                    ["IsVisibleInDesigner"] = true,
                    ["Modifiers"] = "",
                    ["SystemFlag"] = false,
                }
            )
        ),
        ["QueryField"] = pfOutputFields,
        ["QueryWhereItem"] = pfCriteria,
    };
    foreach (
        string pfEmpty in new[]
        {
            "QueryRelation",
            "QueryRelationField",
            "QueryCtrl",
            "QueryCtrlValues",
            "QueryCustomAction",
            "QueryExecuteSetting",
            "QueryParameter",
            "QueryReference",
            "QueryParameterBinding",
            "QuerySortBy",
            "QueryGroupBy",
            "QueryFieldAttribute",
            "QueryFunctionCall",
            "QueryUpdateField",
            "QueryUpdateSettings",
            "QueryValueSetItems",
            "ExtensionTables",
        }
    )
        pfQuery[pfEmpty] = new Newtonsoft.Json.Linq.JArray();
    var pfTableset = Newtonsoft.Json.JsonConvert.DeserializeObject<Ice.Tablesets.DynamicQueryTableset>(
        pfQuery.ToString(Newtonsoft.Json.Formatting.None)
    );
    System.Data.DataSet pfResult = null;
    this.CallService<Ice.Contracts.DynamicQuerySvcContract>(svc =>
        pfResult = svc.Execute(pfTableset, new Ice.Tablesets.QueryExecutionTableset())
    );
    if (pfResult == null || !pfResult.Tables.Contains("Results"))
        throw ferryError("INTEGRITY", "The catalog query returned no Results table.");
    if (pfResult.Tables.Contains("Errors") && pfResult.Tables["Errors"].Rows.Count > 0)
        throw ferryError(
            "QUERY_FAILED",
            "The catalog query reported errors: "
                + String.Join(
                    "; ",
                    pfResult
                        .Tables["Errors"]
                        .Rows.Cast<System.Data.DataRow>()
                        .Select(pfError =>
                            String.Join(
                                " ",
                                pfError
                                    .ItemArray.Where(pfCell => pfCell != null && !(pfCell is DBNull))
                                    .Select(pfCell =>
                                        Convert.ToString(
                                            pfCell,
                                            System.Globalization.CultureInfo.InvariantCulture
                                        )
                                    )
                            )
                        )
                )
        );
    var pfRows = pfResult.Tables["Results"];
    if (pfRows.Columns.Count != pfOutputs.Length)
        throw ferryError(
            "INTEGRITY",
            "The catalog query returned "
                + pfRows.Columns.Count
                + " columns for "
                + pfOutputs.Length
                + " fields."
        );
    return pfRows;
};
Func<object, string> contentCatalogText = ctCell =>
    ctCell == null || ctCell is DBNull
        ? null
        : Convert.ToString(ctCell, System.Globalization.CultureInfo.InvariantCulture);
// The native catalog rows of one table whose fields match any pattern.
// Returns each row's LibraryID, and its FunctionID when the table has one; otherwise null.
Func<
    string,
    string[],
    string[],
    System.Collections.Generic.IEnumerable<Tuple<string, string>>
> contentPrefilterQuery = (pqTable, pqFields, pqPatterns) =>
{
    var pqOutputs = pqTable == "EfxLibrary" ? new[] { "LibraryID" } : new[] { "LibraryID", "FunctionID" };
    var pqRows = contentCatalogQuery(pqTable, pqOutputs, pqFields, pqPatterns, null);
    var pqMatches = pqRows
        .Rows.Cast<System.Data.DataRow>()
        .Select(pqRow =>
            Tuple.Create(
                contentCatalogText(pqRow[0]),
                pqOutputs.Length > 1 ? contentCatalogText(pqRow[1]) : null
            )
        )
        .Where(pqMatch => pqMatch.Item1 != null)
        .ToArray();
    // A Function row without its FunctionID cannot name a Function. The caller then runs the full scan.
    if (pqOutputs.Length > 1 && pqMatches.Any(pqMatch => pqMatch.Item2 == null))
        throw ferryError("INTEGRITY", "The catalog query returned a Function row without a FunctionID.");
    return pqMatches;
};
// Narrows a search selection. Returns the rows to scan; a leading prefilter row reports what happened.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray, Newtonsoft.Json.Linq.JArray> contentPrefilter =
    (pfRequest, pfGroups) =>
    {
        string pfMode = pfRequest.Value<string>("prefilter") ?? "native";
        if (pfMode == "none" || pfGroups.Count == 0)
            return pfGroups;
        var pfInfo = new Newtonsoft.Json.Linq.JObject
        {
            ["prefilter"] = "native-catalog-query",
            ["method"] =
                "DynamicQuerySvc.Execute over Ecf.EfxLibrary, Ecf.EfxFunction and Ecf.EfxFunctionSignature",
            ["selectedCount"] = pfGroups.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        string pfText = pfRequest.Value<string>("query");
        bool pfSensitive = pfRequest.Value<bool>("caseSensitive");
        var pfFieldsSelected = new System.Collections.Generic.HashSet<string>(
            (pfRequest["fields"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).Select(
                pfField =>
                    pfField.Type == Newtonsoft.Json.Linq.JTokenType.String
                        ? (string)pfField
                        : pfField.Value<string>("value")
            ),
            StringComparer.Ordinal
        );
        if (pfText.Any(pfChar => pfChar < ' ' || pfChar > '~' || "\"\\<>&'".IndexOf(pfChar) >= 0))
        {
            pfInfo["applied"] = false;
            pfInfo["reason"] =
                "The query has characters whose stored spelling can differ from the scanned text; every selected library is scanned.";
            var pfAll = new Newtonsoft.Json.Linq.JArray(pfInfo);
            foreach (var pfGroup in pfGroups)
                pfAll.Add(pfGroup.DeepClone());
            return pfAll;
        }
        // Libraries whose EfxLibrary row matched, and per library the Functions whose rows matched.
        // Database collations compare identifiers case-insensitively, so these sets do too.
        var pfLibraryMatches = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pfFunctionMatches = new System.Collections.Generic.Dictionary<
            string,
            System.Collections.Generic.HashSet<string>
        >(StringComparer.OrdinalIgnoreCase);
        Action<System.Collections.Generic.IEnumerable<Tuple<string, string>>> pfAddFunctions = pfMatches =>
        {
            foreach (var pfMatch in pfMatches)
            {
                System.Collections.Generic.HashSet<string> pfSet;
                if (!pfFunctionMatches.TryGetValue(pfMatch.Item1, out pfSet))
                    pfFunctionMatches[pfMatch.Item1] = pfSet = new System.Collections.Generic.HashSet<string>(
                        StringComparer.OrdinalIgnoreCase
                    );
                pfSet.Add(pfMatch.Item2);
            }
        };
        bool pfExplicit = pfRequest.Value<string>("selectionMode") != "all-readable";
        // The libraries the designer lists for the caller. The all-readable selection is that list already.
        System.Collections.Generic.HashSet<string> pfListed = null;
        try
        {
            if (pfExplicit)
            {
                object pfCatalog = null;
                // GetLibraryList2(startsWith, kind, rollOutMode, status): 2, 2, 2 are SearchKind.Management,
                // RollOutMode.Any and EnableStatus.Any, so rollout mode and enabled status do not narrow the list.
                this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
                    pfCatalog = svc.GetLibraryList2("", 2, 2, 2)
                );
                pfListed = new System.Collections.Generic.HashSet<string>(
                    Newtonsoft
                        .Json.Linq.JObject.FromObject(pfCatalog)["EfxLibraryList"]
                        .Select(pfRow => pfRow.Value<string>("LibraryID")),
                    StringComparer.OrdinalIgnoreCase
                );
            }
            var pfPatterns = contentPrefilterPatterns(pfText, pfSensitive);
            string pfPlain = pfPatterns.Item1;
            var pfBodyPatterns = pfPatterns.Item2;
            var pfLibraryFields = new System.Collections.Generic.List<string>();
            if (pfFieldsSelected.Contains("names"))
                pfLibraryFields.Add("LibraryID");
            if (pfFieldsSelected.Contains("descriptions"))
                pfLibraryFields.Add("Description");
            if (pfLibraryFields.Count > 0)
                pfLibraryMatches.UnionWith(
                    contentPrefilterQuery("EfxLibrary", pfLibraryFields.ToArray(), new[] { pfPlain })
                        .Select(pfMatch => pfMatch.Item1)
                );
            var pfFunctionFields = new System.Collections.Generic.List<string>();
            if (pfFieldsSelected.Contains("names"))
                pfFunctionFields.Add("FunctionID");
            if (pfFieldsSelected.Contains("descriptions"))
                pfFunctionFields.Add("Description");
            if (pfFunctionFields.Count > 0)
                pfAddFunctions(
                    contentPrefilterQuery("EfxFunction", pfFunctionFields.ToArray(), new[] { pfPlain })
                );
            if (contentPrefilterBodyFields.Any(pfFieldsSelected.Contains))
                pfAddFunctions(contentPrefilterQuery("EfxFunction", new[] { "Body" }, pfBodyPatterns));
            if (pfFieldsSelected.Contains("signatures"))
                pfAddFunctions(
                    contentPrefilterQuery("EfxFunctionSignature", contentSignatureFields, new[] { pfPlain })
                );
        }
        catch (Exception pfFailure)
        {
            pfInfo["applied"] = false;
            pfInfo["reason"] =
                "The catalog query failed, so every selected library is scanned: " + pfFailure.Message;
            var pfAll = new Newtonsoft.Json.Linq.JArray(pfInfo);
            foreach (var pfGroup in pfGroups)
                pfAll.Add(pfGroup.DeepClone());
            return pfAll;
        }
        var pfSelected = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
        int pfScanned = 0,
            pfExcluded = 0,
            pfFunctionsScanned = 0;
        foreach (var pfGroup in pfGroups.OfType<Newtonsoft.Json.Linq.JObject>())
        {
            string pfLibrary = pfGroup.Value<string>("libraryId");
            bool pfIsListed = pfListed == null || pfListed.Contains(pfLibrary);
            System.Collections.Generic.HashSet<string> pfFunctions;
            bool pfHasFunctions = pfFunctionMatches.TryGetValue(pfLibrary, out pfFunctions);
            if (!pfLibraryMatches.Contains(pfLibrary) && !pfHasFunctions)
            {
                // A listed library without a candidate row cannot contain the text.
                // An unlisted explicit row stays selected, so its scan reports what a full scan reports,
                // and whether it is excluded never depends on its text.
                if (pfIsListed)
                {
                    pfExcluded++;
                    continue;
                }
                pfScanned++;
                pfSelected.Add((Newtonsoft.Json.Linq.JObject)pfGroup.DeepClone());
                continue;
            }
            var pfKept = (Newtonsoft.Json.Linq.JObject)pfGroup.DeepClone();
            pfKept["prefilterLibrary"] = pfLibraryMatches.Contains(pfLibrary);
            pfKept["prefilterFunctions"] = new Newtonsoft.Json.Linq.JArray(
                (pfHasFunctions ? pfFunctions.AsEnumerable() : new string[0]).OrderBy(
                    pfName => pfName,
                    StringComparer.Ordinal
                )
            );
            // A listed library's candidate text is read from the catalog; an unlisted one through the designer.
            pfKept["catalogText"] = pfIsListed;
            pfFunctionsScanned += pfHasFunctions ? pfFunctions.Count : 0;
            pfScanned++;
            pfSelected.Add(pfKept);
        }
        pfInfo["applied"] = true;
        pfInfo["narrowing"] = "library-fields-and-functions";
        pfInfo["scannedCount"] = pfScanned.ToString(System.Globalization.CultureInfo.InvariantCulture);
        pfInfo["excludedCount"] = pfExcluded.ToString(System.Globalization.CultureInfo.InvariantCulture);
        pfInfo["candidateFunctionCount"] = pfFunctionsScanned.ToString(
            System.Globalization.CultureInfo.InvariantCulture
        );
        var pfSelection = new Newtonsoft.Json.Linq.JArray(pfInfo);
        foreach (var pfRow in pfSelected)
            pfSelection.Add(pfRow);
        return pfSelection;
    };
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray> contentSelectAll = request =>
{
    if (request.Value<string>("selectionMode") == "all-readable")
    {
        object catalog = null;
        // The same unnarrowed catalog list as the pre-filter reads (see GetLibraryList2 above).
        this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
            catalog = svc.GetLibraryList2("", 2, 2, 2)
        );
        return new Newtonsoft.Json.Linq.JArray(
            Newtonsoft
                .Json.Linq.JObject.FromObject(catalog)["EfxLibraryList"]
                .Select(row => row.Value<string>("LibraryID"))
                .OrderBy(value => value, StringComparer.Ordinal)
                .Select(value => new Newtonsoft.Json.Linq.JObject { ["libraryId"] = value })
        );
    }
    var selected = request["selection"] as Newtonsoft.Json.Linq.JArray;
    if (selected == null)
        throw ferryError("INVALID_REQUEST", "Explicit Selection rows are required.");
    var groups = new Newtonsoft.Json.Linq.JArray();
    var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    foreach (var selectedRow in selected.OfType<Newtonsoft.Json.Linq.JObject>())
    {
        string lid = selectedRow.Value<string>("libraryId"),
            fid = selectedRow.Value<string>("functionId");
        if (
            String.IsNullOrEmpty(lid)
            || selectedRow["libraryId"].Type != Newtonsoft.Json.Linq.JTokenType.String
            || fid != null
                && (fid.Length == 0 || selectedRow["functionId"].Type != Newtonsoft.Json.Linq.JTokenType.String)
            || selectedRow.Properties().Any(p => p.Name != "libraryId" && p.Name != "functionId")
            || !seen.Add(lid + "\0" + fid)
        )
            throw ferryError("INVALID_REQUEST", "Select exact unique library/function identities.");
        var group = groups
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .SingleOrDefault(row => row.Value<string>("libraryId") == lid);
        if (group == null)
        {
            group = new Newtonsoft.Json.Linq.JObject
            {
                ["libraryId"] = lid,
                ["allFunctions"] = fid == null,
                ["functionIds"] = new Newtonsoft.Json.Linq.JArray(),
            };
            groups.Add(group);
        }
        else if (fid == null || group.Value<bool>("allFunctions"))
            throw ferryError(
                "INVALID_REQUEST",
                "A whole-library selection cannot also select individual functions."
            );
        if (fid != null)
            ((Newtonsoft.Json.Linq.JArray)group["functionIds"]).Add(fid);
    }
    if (selected.Any(row => !(row is Newtonsoft.Json.Linq.JObject)))
        throw ferryError("INVALID_REQUEST", "Selection cells must be scalar identity records.");
    return groups;
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray> contentSelect = request =>
{
    var prefilterMode = request["prefilter"];
    if (
        prefilterMode != null
        && (
            prefilterMode.Type != Newtonsoft.Json.Linq.JTokenType.String
            || (string)prefilterMode != "native" && (string)prefilterMode != "none"
            || request["query"] == null
        )
    )
        throw ferryError("INVALID_REQUEST", "prefilter is a search option: native or none.");
    var selectedGroups = contentSelectAll(request);
    return request["query"]?.Type == Newtonsoft.Json.Linq.JTokenType.String
        ? contentPrefilter(request, selectedGroups)
        : selectedGroups;
};
// A search result is a snapshot of what the caller could read when the scan ran.
// So a page does not read the libraries again. The stored result stays bound to its owner.
Action<Newtonsoft.Json.Linq.JObject> contentCheck = selected => { };
// The report engine sets these before each acquisition: the selection and the index being acquired.
Newtonsoft.Json.Linq.JArray contentSelection = null;
int contentSelectionIndex = 0;
// ---- Catalog text for a pre-filtered search ----
// When a call needs a library it has not read, it reads a batch.
// The batch is that library and the next catalog-text libraries still to acquire.
// It holds, in the GetLibrary shape, the library and Function rows and the bodies and signature rows that may match.
// Every query is limited to the batch by LibraryID.
// Batch sizes double within a call: 1, 2, 4 and so on.
// Reason: an advance stops when the caller's budget is spent, and it cannot know when in advance.
// Its catalog reading should be proportional to its work.
// Doubling reads at most about twice what the advance scans. A large-budget advance needs only a few rounds.
// Reading every remaining library at once would make small budgets cost quadratically.
// The left-out bodies and signature rows cannot contain the text (see the pre-filter rules above).
// So hits equal a full scan.
// It returns null when the library has no catalog row or the catalog cannot be read.
// The caller then reads that library through the designer instead.
var contentCatalog = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(
    StringComparer.OrdinalIgnoreCase
);
var contentCatalogRead = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
bool contentCatalogFailed = false;
int contentCatalogBatch = 1;
Func<string, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> contentCatalogDefinition = (
    cdLibrary,
    cdFacts
) =>
{
    if (contentCatalogFailed)
        return null;
    if (!contentCatalogRead.Contains(cdLibrary))
    {
        var cdBatch = new System.Collections.Generic.List<string> { cdLibrary };
        if (contentSelection != null)
            for (
                int cdIndex = contentSelectionIndex + 1;
                cdIndex < contentSelection.Count && cdBatch.Count < contentCatalogBatch;
                cdIndex++
            )
            {
                var cdLater = contentSelection[cdIndex] as Newtonsoft.Json.Linq.JObject;
                string cdLaterId = cdLater?.Value<string>("libraryId");
                if (
                    cdLaterId != null
                    && cdLater.Value<bool?>("catalogText") == true
                    && !contentCatalogRead.Contains(cdLaterId)
                    && !cdBatch.Contains(cdLaterId, StringComparer.OrdinalIgnoreCase)
                )
                    cdBatch.Add(cdLaterId);
            }
        var cdLibraries = cdBatch.ToArray();
        try
        {
            var cdFields = new System.Collections.Generic.HashSet<string>(
                (
                    cdFacts["fields"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()
                ).Values<string>(),
                StringComparer.Ordinal
            );
            var cdPatterns = contentPrefilterPatterns(
                cdFacts.Value<string>("query"),
                cdFacts.Value<bool>("caseSensitive")
            );
            var cdBuilt = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(
                StringComparer.OrdinalIgnoreCase
            );
            foreach (
                System.Data.DataRow cdRow in contentCatalogQuery(
                    "EfxLibrary",
                    new[] { "LibraryID", "Description" },
                    new string[0],
                    new string[0],
                    cdLibraries
                ).Rows
            )
            {
                string cdId = contentCatalogText(cdRow[0]);
                if (cdId == null)
                    continue;
                cdBuilt[cdId] = new Newtonsoft.Json.Linq.JObject
                {
                    ["EfxLibrary"] = new Newtonsoft.Json.Linq.JArray(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["LibraryID"] = cdId,
                            ["Description"] = contentCatalogText(cdRow[1]),
                        }
                    ),
                    ["EfxFunction"] = new Newtonsoft.Json.Linq.JArray(),
                    ["EfxFunctionSignature"] = new Newtonsoft.Json.Linq.JArray(),
                };
            }
            var cdFunctions = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(
                StringComparer.OrdinalIgnoreCase
            );
            Newtonsoft.Json.Linq.JObject cdOwner;
            foreach (
                System.Data.DataRow cdRow in contentCatalogQuery(
                    "EfxFunction",
                    new[] { "LibraryID", "FunctionID", "Kind", "Description" },
                    new string[0],
                    new string[0],
                    cdLibraries
                ).Rows
            )
            {
                string cdId = contentCatalogText(cdRow[0]),
                    cdFunction = contentCatalogText(cdRow[1]);
                if (cdId == null || cdFunction == null || !cdBuilt.TryGetValue(cdId, out cdOwner))
                    continue;
                var cdRecord = new Newtonsoft.Json.Linq.JObject
                {
                    ["LibraryID"] = cdId,
                    ["FunctionID"] = cdFunction,
                    ["Kind"] = Convert.ToInt32(cdRow[2], System.Globalization.CultureInfo.InvariantCulture),
                    ["Description"] = contentCatalogText(cdRow[3]),
                    ["Body"] = null,
                };
                ((Newtonsoft.Json.Linq.JArray)cdOwner["EfxFunction"]).Add(cdRecord);
                cdFunctions[cdId + "\0" + cdFunction] = cdRecord;
            }
            if (contentPrefilterBodyFields.Any(cdFields.Contains))
                foreach (
                    System.Data.DataRow cdRow in contentCatalogQuery(
                        "EfxFunction",
                        new[] { "LibraryID", "FunctionID", "Body" },
                        new[] { "Body" },
                        cdPatterns.Item2,
                        cdLibraries
                    ).Rows
                )
                {
                    Newtonsoft.Json.Linq.JObject cdRecord;
                    if (
                        cdFunctions.TryGetValue(
                            contentCatalogText(cdRow[0]) + "\0" + contentCatalogText(cdRow[1]),
                            out cdRecord
                        )
                    )
                        cdRecord["Body"] = contentCatalogText(cdRow[2]);
                }
            if (cdFields.Contains("signatures"))
                foreach (
                    System.Data.DataRow cdRow in contentCatalogQuery(
                        "EfxFunctionSignature",
                        new[] { "LibraryID", "FunctionID", "ParameterID", "Response" }
                            .Concat(contentSignatureFields)
                            .ToArray(),
                        contentSignatureFields,
                        new[] { cdPatterns.Item1 },
                        cdLibraries
                    ).Rows
                )
                {
                    string cdId = contentCatalogText(cdRow[0]);
                    if (cdId == null || !cdBuilt.TryGetValue(cdId, out cdOwner))
                        continue;
                    var cdSignature = new Newtonsoft.Json.Linq.JObject
                    {
                        ["LibraryID"] = cdId,
                        ["FunctionID"] = contentCatalogText(cdRow[1]),
                        ["ParameterID"] = Convert.ToInt32(
                            cdRow[2],
                            System.Globalization.CultureInfo.InvariantCulture
                        ),
                        ["Response"] = Convert.ToBoolean(
                            cdRow[3],
                            System.Globalization.CultureInfo.InvariantCulture
                        ),
                    };
                    for (int cdField = 0; cdField < contentSignatureFields.Length; cdField++)
                        cdSignature[contentSignatureFields[cdField]] = contentCatalogText(cdRow[4 + cdField]);
                    ((Newtonsoft.Json.Linq.JArray)cdOwner["EfxFunctionSignature"]).Add(cdSignature);
                }
            foreach (var cdEntry in cdBuilt)
                contentCatalog[cdEntry.Key] = cdEntry.Value;
        }
        catch
        {
            contentCatalogFailed = true;
            return null;
        }
        foreach (string cdRead in cdLibraries)
            contentCatalogRead.Add(cdRead);
        if (contentCatalogBatch <= int.MaxValue / 2)
            contentCatalogBatch *= 2;
    }
    Newtonsoft.Json.Linq.JObject cdDefinition;
    return contentCatalog.TryGetValue(cdLibrary, out cdDefinition) ? cdDefinition : null;
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> contentAcquire =
    (selected, facts) =>
    {
        if (selected["prefilter"] != null)
        {
            var prefilterOutcome = (Newtonsoft.Json.Linq.JObject)selected.DeepClone();
            prefilterOutcome["status"] = "completed";
            return new Newtonsoft.Json.Linq.JObject
            {
                ["documents"] = new Newtonsoft.Json.Linq.JArray(),
                ["outcomes"] = new Newtonsoft.Json.Linq.JArray(prefilterOutcome),
            };
        }
        string lid = selected.Value<string>("libraryId");
        // A pre-filtered search reads a listed library's candidate text from the catalog; everything else uses the designer.
        var definition =
            selected.Value<bool?>("catalogText") == true && facts.Value<string>("operation") == "content.search"
                ? contentCatalogDefinition(lid, facts)
                : null;
        bool fromCatalog = definition != null;
        if (!fromCatalog)
            definition = getLibrary(lid);
        var documents = new Newtonsoft.Json.Linq.JArray();
        var outcomes = new Newtonsoft.Json.Linq.JArray();
        var provenance = new Newtonsoft.Json.Linq.JObject
        {
            ["libraryId"] = lid,
            ["nativeSourceView"] = fromCatalog ? "catalog-query" : "designer.GetLibrary",
            ["sourceDigest"] = digest(definition),
            ["observedAt"] = DateTime.UtcNow.ToString("o"),
            ["permissionEvidence"] = fromCatalog ? "caller-catalog-query" : "authenticated-definition-read",
        };
        var fields = new System.Collections.Generic.HashSet<string>(
            (
                facts["fields"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()
            ).Values<string>(),
            StringComparer.Ordinal
        );
        bool relationships = facts.Value<string>("operation") == "content.relationships";
        // A pre-filtered search source names its candidate parts. Other parts cannot contain the text.
        // A source without these fields is scanned whole.
        var narrowedFunctions =
            !relationships && selected["prefilterFunctions"] is Newtonsoft.Json.Linq.JArray
                ? new System.Collections.Generic.HashSet<string>(
                    selected["prefilterFunctions"].Values<string>(),
                    StringComparer.OrdinalIgnoreCase
                )
                : null;
        bool libraryParts = narrowedFunctions == null || selected.Value<bool?>("prefilterLibrary") == true;
        Action<Newtonsoft.Json.Linq.JObject, string, string, string> add = (
            identity,
            representation,
            field,
            text
        ) =>
        {
            if (text != null)
                documents.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["identity"] = identity.DeepClone(),
                        ["representation"] = representation,
                        ["field"] = field,
                        ["text"] = text,
                        ["provenance"] = provenance.DeepClone(),
                    }
                );
        };
        var libIdentity = new Newtonsoft.Json.Linq.JObject { ["libraryId"] = lid };
        if (libraryParts && fields.Contains("names"))
            add(libIdentity, "metadata", "LibraryID", lid);
        if (libraryParts && fields.Contains("descriptions"))
            add(
                libIdentity,
                "metadata",
                "Description",
                definition["EfxLibrary"][0].Value<string>("Description")
            );
        if (relationships)
        {
            if (!(definition["EfxRefLibrary"] is Newtonsoft.Json.Linq.JArray))
                outcomes.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["libraryId"] = lid,
                        ["representation"] = "references/libraries.json",
                        ["status"] = "unsupported",
                    }
                );
            else
                foreach (var reference in definition["EfxRefLibrary"])
                {
                    string target = reference.Value<string>("LibraryRef")
                        ?? reference.Value<string>("ReferenceID");
                    // Native reference fields are scalar; retain their exact names and spelling.
                    var preservedReference = reference.DeepClone();
                    if (
                        preservedReference["SysRevID"]?.Type != Newtonsoft.Json.Linq.JTokenType.Null
                        && preservedReference["SysRevID"] != null
                    )
                        preservedReference["SysRevID"] = preservedReference["SysRevID"].ToString();
                    var edge = new Newtonsoft.Json.Linq.JObject
                    {
                        ["kind"] = "declared-library-dependency",
                        ["from"] = libIdentity.DeepClone(),
                        ["to"] = new Newtonsoft.Json.Linq.JObject { ["libraryId"] = target },
                        ["nativeReference"] = preservedReference,
                        ["method"] = "native-declared-reference",
                        ["provenance"] = provenance.DeepClone(),
                    };
                    documents.Add(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["identity"] = libIdentity.DeepClone(),
                            ["edge"] = edge,
                        }
                    );
                    if (target == null)
                        outcomes.Add(
                            new Newtonsoft.Json.Linq.JObject
                            {
                                ["libraryId"] = lid,
                                ["representation"] = "references/libraries.json",
                                ["status"] = "unsupported",
                                ["reason"] = "Declared reference has no recognized target identity",
                            }
                        );
                }
        }
        var functions = definition["EfxFunction"]
            .Where(fn =>
                selected["functionIds"] == null
                || selected.Value<bool?>("allFunctions") == true
                || selected["functionIds"]
                    .Values<string>()
                    .Contains(fn.Value<string>("FunctionID"), StringComparer.Ordinal)
            )
            .ToArray();
        if (selected["functionIds"] is Newtonsoft.Json.Linq.JArray requested)
            foreach (
                string missing in requested
                    .Values<string>()
                    .Where(id => !functions.Any(fn => fn.Value<string>("FunctionID") == id))
            )
                outcomes.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["libraryId"] = lid,
                        ["functionId"] = missing,
                        ["status"] = "failed",
                        ["errorCode"] = "NOT_FOUND",
                    }
                );
        foreach (var fn in functions)
        {
            string fid = fn.Value<string>("FunctionID");
            if (narrowedFunctions != null && !narrowedFunctions.Contains(fid))
                continue;
            var identity = new Newtonsoft.Json.Linq.JObject { ["libraryId"] = lid, ["functionId"] = fid };
            if (fields.Contains("names"))
                add(identity, "metadata", "FunctionID", fid);
            if (fields.Contains("descriptions"))
                add(identity, "metadata", "Description", fn.Value<string>("Description"));
            if (fields.Contains("signatures"))
                foreach (
                    var signature in definition["EfxFunctionSignature"]
                        .Where(row => row.Value<string>("FunctionID") == fid)
                )
                {
                    var parameter = (Newtonsoft.Json.Linq.JObject)identity.DeepClone();
                    parameter["parameterId"] = signature["ParameterID"];
                    parameter["response"] = signature["Response"];
                    foreach (string field in contentSignatureFields)
                        add(parameter, "signature", field, signature.Value<string>(field));
                }
            if (
                fn.Value<int>("Kind") == 2
                && (relationships || fields.Contains("source") || fields.Contains("usings"))
            )
            {
                // An empty native body has no code to scan. An absent or null Code/Usings member has no text in
                // that representation (older bodies omit Usings). Only a member of another type is a failure.
                string bodyText = fn.Value<string>("Body");
                if (!String.IsNullOrEmpty(bodyText))
                    try
                    {
                        var body = parseObject(bodyText);
                        foreach (string category in new[] { "source", "usings" })
                            if (category == "source" && relationships || fields.Contains(category))
                            {
                                string field = category == "source" ? "Code" : "Usings";
                                var member = body[field];
                                if (member == null || member.Type == Newtonsoft.Json.Linq.JTokenType.Null)
                                    continue;
                                if (member.Type != Newtonsoft.Json.Linq.JTokenType.String)
                                    throw ferryError("CONTENT_ERROR", "Native body " + field + " is not text");
                                add(identity, category + ".cs", field, body.Value<string>(field));
                            }
                    }
                    catch (Exception failure)
                    {
                        var outcome = (Newtonsoft.Json.Linq.JObject)identity.DeepClone();
                        outcome["representation"] = "code-body";
                        outcome["status"] = "failed";
                        outcome["message"] = failure.Message;
                        outcomes.Add(outcome);
                    }
            }
            else if (fn.Value<int>("Kind") != 2 && (relationships || fields.Contains("workflow")))
            {
                string body = fn.Value<string>("Body");
                if (body != null && body.TrimStart().StartsWith("<", StringComparison.Ordinal))
                {
                    if (!relationships)
                        add(identity, "workflow.native.xml", "Body", body);
                    else
                    {
                        var outcome = (Newtonsoft.Json.Linq.JObject)identity.DeepClone();
                        outcome["representation"] = "workflow.native.xml";
                        outcome["status"] = "unsupported";
                        outcome["reason"] =
                            "Workflow invocation-node semantics are not qualified by this lexical helper";
                        outcomes.Add(outcome);
                    }
                }
                else if (
                    !relationships
                    && body != null
                    && body.TrimStart().StartsWith("{", StringComparison.Ordinal)
                )
                {
                    // Kinetic stores some widget Functions as workflow JSON. A literal search scans that stored text as it is.
                    add(identity, "workflow.json", "Body", body);
                }
                else if (!String.IsNullOrEmpty(body))
                {
                    var outcome = (Newtonsoft.Json.Linq.JObject)identity.DeepClone();
                    outcome["representation"] = "workflow";
                    outcome["status"] = "unsupported";
                    outcome["reason"] = "No recognized native XML body";
                    outcomes.Add(outcome);
                }
            }
        }
        return new Newtonsoft.Json.Linq.JObject { ["documents"] = documents, ["outcomes"] = outcomes };
    };
__CONTENT_REPORT__
