// Ferry.Dispatch - Epicor Function custom-code body (Kind 2).
// Internal core: JSON strings. TypedBridge exposes the public ferry/2 DataSet signature.
// References: Newtonsoft.Json.dll, ICE:BO:DynamicQuery,
// Ice.Contracts.BO.DynamicQuery.dll, Ice.Core.Session.dll.
Func<string, string, Exception> ferryError = (code, message) =>
{
    if (String.IsNullOrEmpty(code) || !System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z][A-Z0-9_]*$"))
        code = "OPERATION_FAILED";
    var error = new Ice.BLException(message);
    error.Data["Ferry.v1.Code"] = code;
    error.Data["Ferry.v1.Retryable"] = false;
    error.Data["Ferry.v1.Uncertain"] = code == "PUBLICATION_UNCERTAIN";
    return error;
};
oResult = "";
oBase64 = "";
bool publicationUncertain = false;
bool providerMutationInvoked = false;
// Accessors for host state that the I/O and bundle code changes while host delegates read it. They let that code
// run in a separate framework function (docs/HOST-SPLIT.md) with the same effect as a direct assignment.
Action markProviderMutation = () => providerMutationInvoked = true;
Func<System.Data.DataSet> takeNativeCapabilities = () =>
{
    var taken = nativeCapabilities;
    nativeCapabilities = null;
    return taken;
};
System.Data.DataTable ownedCheckpointCleanup = null;
try
{
    if (iArguments == null)
        throw ferryError("INVALID_REQUEST", "Ferry request metadata is required.");
    Func<string, Newtonsoft.Json.Linq.JObject> parseObject = json =>
        Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
            json,
            new Newtonsoft.Json.JsonSerializerSettings
            {
                DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
            }
        );
    var a = parseObject(iArguments);
    var op = iOperation ?? "";
    Func<byte[], string> sha = bytes =>
    {
        using (var d = System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(d.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    };
    Func<string[], Ice.Customization.Sandbox.FilePath> userPath = segments =>
    {
        var current = new Ice.Customization.Sandbox.FilePath(
            Ice.Customization.Sandbox.ServerFolder.UserData,
            segments[0]
        );
        for (int index = 1; index < segments.Length; index++)
            current = new Ice.Customization.Sandbox.FilePath(current, segments[index]);
        return current;
    };
    Func<string, bool> goodHash = value =>
        value != null && System.Text.RegularExpressions.Regex.IsMatch(value, "^[a-f0-9]{64}$");
    Action<object> respond = value =>
    {
        bridgeNativeEffectInvoked |= providerMutationInvoked;
        oResult = Newtonsoft.Json.JsonConvert.SerializeObject(new { ok = true, value });
    };
    Action lazyCleanup = () =>
    {
        if (op == "upload.cleanup" || op == "upload.cleanup.scan")
            return;
        var root = userPath(new[] { "Ferry", Session.CompanyID });
        if (!Sandbox.IO.Directory.Exists(root))
            return;
        var currentId = a.Value<string>("requestId") ?? "";
        foreach (var folder in Sandbox.IO.Directory.GetDirectories(root))
        {
            var name = System.IO.Path.GetFileName(folder.Subpath.TrimEnd('/', '\\'));
            Guid id;
            if (
                name.Length != 32
                || !Guid.TryParseExact(name, "N", out id)
                || id.ToString("N") == currentId.Replace("-", "").ToLowerInvariant()
            )
                continue;
            bool eligible = false;
            for (int slot = 0; slot < 2; slot++)
            {
                var statePath = userPath(
                    new[] { "Ferry", Session.CompanyID, name, "state." + slot.ToString() + ".json" }
                );
                if (!Sandbox.IO.File.Exists(statePath))
                    continue;
                try
                {
                    var saved = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
                        Sandbox.IO.File.ReadAllText(statePath),
                        new Newtonsoft.Json.JsonSerializerSettings
                        {
                            DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
                        }
                    );
                    var claimed = saved.Value<string>("stateHash") ?? "";
                    saved.Remove("stateHash");
                    if (
                        claimed
                            == sha(
                                System.Text.Encoding.UTF8.GetBytes(
                                    saved.ToString(Newtonsoft.Json.Formatting.None)
                                )
                            )
                        && saved.Value<string>("protocol") == "ferry/1"
                        && saved.Value<string>("company") == Session.CompanyID
                        && saved.Value<string>("user") == Session.UserID
                        && saved.Value<string>("requestId") == name
                        && saved.Value<string>("phase") == "closed"
                    )
                        eligible = true;
                }
                catch { }
            }
            if (!eligible)
                continue;
            try
            {
                foreach (var leaf in new[] { "data.partial", "state.0.json", "state.1.json", "writer.lock" })
                {
                    var item = userPath(new[] { "Ferry", Session.CompanyID, name, leaf });
                    if (Sandbox.IO.File.Exists(item))
                        Sandbox.IO.File.Delete(item);
                }
                Sandbox.IO.Directory.Delete(folder); // Exact, non-recursive, current user/company only.
                break; // One closed transfer per request; no guessed retention interval.
            }
            catch { } // Cleanup is retried on another request and cannot mask the requested operation.
        }
    };
    // PROVIDER ALIASES BEGIN.
    // Two providers were renamed after they had been installed: the earlier address on the left, the current one on
    // the right. Installations from before the rename still hold libraries under the earlier names, and their callers
    // and stored references still use them. Every address resolves through this table, so both keep working, and
    // discovery shows only the current names. server/host.mjs holds the same table; tests/ferry-host.test.mjs checks it.
    var pluginAliases = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["FerryEpicorBOExport/FerryPlugin_EpicorBOExport"] = "FerryBOExport/FerryPlugin_BOExport",
        ["FerryEpicorDbExport/FerryPlugin_EpicorDbExport"] = "FerryDbExport/FerryPlugin_DbExport",
    };
    Func<string, string> canonicalAddress = value =>
    {
        string current;
        return value != null && pluginAliases.TryGetValue(value, out current) ? current : value;
    };
    // The installed library behind each current address, filled by the catalog. It differs from the address only
    // when an installation still has a provider under its earlier name.
    var installedAddress = new System.Collections.Generic.Dictionary<string, Tuple<string, string>>(
        StringComparer.Ordinal
    );
    // Turns the installed (library, function) pairs into current addresses. A provider installed under an earlier
    // name is listed under its current name. When both are installed, the library under the current name wins.
    Func<
        System.Collections.Generic.List<Tuple<string, string>>,
        System.Collections.Generic.List<Tuple<string, string>>
    > currentAddresses = found =>
    {
        installedAddress.Clear();
        var current = new System.Collections.Generic.List<Tuple<string, string>>();
        foreach (
            var physical in found.OrderBy(item =>
                pluginAliases.ContainsKey(item.Item1 + "/" + item.Item2) ? 1 : 0
            )
        )
        {
            var address = canonicalAddress(physical.Item1 + "/" + physical.Item2);
            if (installedAddress.ContainsKey(address))
                continue;
            installedAddress[address] = physical;
            var slash = address.IndexOf('/');
            current.Add(Tuple.Create(address.Substring(0, slash), address.Substring(slash + 1)));
        }
        return current;
    };
    Func<System.Collections.Generic.List<Tuple<string, string>>> catalog = null;
    // The library a call to a current address reaches. Only a renamed provider can sit under another name,
    // so only its address consults the catalog.
    Func<string, string, Tuple<string, string>> installedTarget = (libraryID, functionID) =>
    {
        var address = libraryID + "/" + functionID;
        if (!pluginAliases.ContainsValue(address))
            return Tuple.Create(libraryID, functionID);
        Tuple<string, string> installed;
        if (!installedAddress.TryGetValue(address, out installed))
        {
            catalog();
            installedAddress.TryGetValue(address, out installed);
        }
        return installed ?? Tuple.Create(libraryID, functionID);
    };
    // PROVIDER ALIASES END
    Func<string, Tuple<string, string>> parseAddress = value =>
    {
        if (String.IsNullOrEmpty(value))
            throw ferryError("INVALID_REQUEST", "Plugin address is required.");
        value = canonicalAddress(value);
        var slash = value.IndexOf('/');
        if (
            slash < 1
            || slash != value.LastIndexOf('/')
            || slash == value.Length - 1
            || !System.Text.RegularExpressions.Regex.IsMatch(
                value.Substring(slash + 1),
                "^FerryPlugin_[A-Za-z0-9]+$"
            )
        )
            throw ferryError("INVALID_REQUEST", "Invalid Ferry plugin address.");
        return Tuple.Create(value.Substring(0, slash), value.Substring(slash + 1));
    };
    __CALL_DISPATCH__
    var typedPlugins = new System.Collections.Generic.Dictionary<string, bool>(StringComparer.Ordinal);
    // Fingerprints a provider confirmed for this request; "" means a malformed acknowledgement.
    var descriptorAcknowledgements = new System.Collections.Generic.Dictionary<string, string>(
        StringComparer.Ordinal
    );
    // Addresses called with a fingerprint right now; only their replies may carry the reserved acknowledgement table.
    var descriptorChecksSent = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    // Host-made bytes for one provider call (bundle manifest staging). Null means the caller's iBase64.
    string invokeBase64 = null;
    Action<string> setInvokeBase64 = value => invokeBase64 = value;
    Func<string, string, string, string, Tuple<string, string>> invoke = (
        libraryID,
        functionID,
        operation,
        json
    ) =>
    {
        object[] returned = null;
        var target = installedTarget(libraryID, functionID);
        Action<bool> run = native =>
        {
            using (var nativeRequest = native ? typedRequest(parseObject(json)) : null)
            {
                returned = callProvider(
                    target.Item1,
                    target.Item2,
                    new object[]
                    {
                        operation,
                        native ? (object)nativeRequest : json,
                        operation == "describe" ? "" : invokeBase64 ?? iBase64 ?? "",
                    }
                );
            }
        };
        var address = libraryID + "/" + functionID;
        bool nativeMode;
        bool useNative =
            operation == "describe" || (typedPlugins.TryGetValue(address, out nativeMode) && nativeMode);
        try
        {
            run(useNative);
        }
        catch (Exception error)
            when (operation == "describe"
                && useNative
                && error.Data["Ferry.v1.CallDetails"] is System.Data.DataTable details
                && details.Rows.Count == 1
                && Convert.ToString(details.Rows[0]["Status"]) == "Failed"
            )
        {
            // Only the read-only descriptor may fall back to the string signature.
            // Unknown outcomes and all mutating operations are never retried.
            useNative = false;
            run(false);
            typedPlugins[address] = false;
        }
        if (
            returned != null
            && returned.Length == 10
            && returned[0] is System.Data.DataSet
            && returned[1] is string
            && returned[2] is bool
            && returned[8] is string
        )
        {
            typedPlugins[address] = true;
            if (!(bool)returned[2])
            {
                var backendMessage = Convert.ToString(returned[5]);
                var failure = ferryError(Convert.ToString(returned[3]), Convert.ToString(returned[4]));
                failure.Data["Ferry.v1.EpicorMessage"] = backendMessage;
                failure.Data["Ferry.v1.Retryable"] = returned[6] is bool && (bool)returned[6];
                failure.Data["Ferry.v1.Uncertain"] =
                    Convert.ToString(returned[3]) == "PUBLICATION_UNCERTAIN"
                    || returned[7] is bool && (bool)returned[7];
                failure.Data["Ferry.v1.ProviderReply"] = true; // The provider itself answered with this typed failure.
                var errorData = returned[9] as System.Data.DataSet;
                if (errorData != null)
                {
                    foreach (System.Data.DataTable table in errorData.Tables)
                    foreach (System.Data.DataColumn column in table.Columns)
                        if (
                            !new[]
                            {
                                typeof(string),
                                typeof(bool),
                                typeof(int),
                                typeof(long),
                                typeof(double),
                                typeof(decimal),
                                typeof(DateTime),
                            }.Contains(column.DataType)
                        )
                            throw ferryError("INTEGRITY", "Provider error cells must be scalar.");
                    forwardedErrorData = errorData.Copy();
                    failure.Data["Ferry.v1.ErrorData"] = forwardedErrorData;
                }
                if (errorData != null && errorData.Tables.Contains("CleanupErrors"))
                {
                    var cleanup = new System.Data.DataTable("CleanupErrors");
                    foreach (var column in new[] { "Action", "Resource", "Code", "Message" })
                        cleanup.Columns.Add(column, typeof(string));
                    foreach (System.Data.DataRow record in errorData.Tables["CleanupErrors"].Rows)
                        cleanup.Rows.Add(
                            cleanup
                                .Columns.Cast<System.Data.DataColumn>()
                                .Select(column =>
                                    record.Table.Columns.Contains(column.ColumnName)
                                    && record[column.ColumnName] is string
                                        ? record[column.ColumnName]
                                        : ""
                                )
                                .ToArray()
                        );
                    failure.Data["Ferry.v1.CleanupErrors"] = cleanup;
                }
                throw failure;
            }
            var acknowledged = (System.Data.DataSet)returned[0];
            if (
                descriptorChecksSent.Contains(address)
                && operation != "describe"
                && acknowledged.Tables.Contains("FerryDescriptorCheck")
            )
            {
                var acknowledgement = acknowledged.Tables["FerryDescriptorCheck"];
                descriptorAcknowledgements[address] =
                    acknowledgement.Rows.Count == 1 && acknowledgement.Columns.Contains("Sha256")
                        ? Convert.ToString(acknowledgement.Rows[0]["Sha256"])
                        : "";
                acknowledged.Tables.Remove(acknowledgement);
            }
            if (
                operation == "read.request.acquire"
                || operation == "archive.read.acquire"
                || operation == "read.acquire"
                || operation == "read.session.acquire"
                || operation == "read.entries.acquire"
            )
            {
                nativeCapabilities = (System.Data.DataSet)returned[0];
                return Tuple.Create("{}", "");
            }
            var value = decodeData((System.Data.DataSet)returned[0], operation, (string)returned[8]);
            return Tuple.Create(value.ToString(Newtonsoft.Json.Formatting.None), (string)returned[1]);
        }
        if (operation == "describe" && useNative)
        {
            // A provider built before the typed ferry/2 signature answers only the string signature.
            // Only describe, which is read-only, may fall back to it.
            // Mutating operations use the established signature and are never retried.
            run(false);
            typedPlugins[address] = false;
        }
        if (returned == null || returned.Length != 2 || !(returned[0] is string) || !(returned[1] is string))
        {
            throw ferryError("INVALID_REQUEST", "Ferry plugin returned the wrong native signature.");
        }
        return Tuple.Create((string)returned[0], (string)returned[1]);
    };
    // Discover public, enabled, company-mapped plugin Functions through an unsaved BAQ.
    // Returns current addresses: a provider installed under an earlier name is listed under its current name,
    // and when both are installed the current library wins.
    catalog = () =>
    {
        var query = Newtonsoft.Json.JsonConvert.DeserializeObject<Ice.Tablesets.DynamicQueryTableset>(
            @"{""DynamicQuery"":[{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""IsShared"":true,""XCompany"":false,""Updatable"":false,""ExtQuery"":false,""ExtDatasourceName"":"""",""SystemFlag"":false,""AllCompanies"":false,""UseLiveDB"":false}],""QuerySubQuery"":[{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""Name"":""Main"",""Type"":""TopLevel"",""Seq"":1,""IsUnion"":false,""LeftP"":"""",""RightP"":"""",""SelectListClause"":""All"",""TopRowExpr"":0,""TopInPercent"":false,""TopWithTies"":false,""OrderByOffSet"":"""",""OrderByFetch"":""""}],""QueryRelation"":[{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""RelationID"":""a8c26400-d65e-446d-8edf-4cd3ee6d8886"",""IsFK"":false,""ParentTableID"":""l"",""ChildTableID"":""m"",""JoinType"":""Inner"",""OuterJoin"":false},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""RelationID"":""4a27a8c8-581d-4618-8c38-52a5170d546d"",""IsFK"":false,""ParentTableID"":""l"",""ChildTableID"":""f"",""JoinType"":""Inner"",""OuterJoin"":false}],""QueryRelationField"":[{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""RelationID"":""a8c26400-d65e-446d-8edf-4cd3ee6d8886"",""Seq"":1,""ParentFieldName"":""LibraryID"",""ParentFieldDataType"":""nvarchar"",""ParentFieldIsExpr"":false,""ChildFieldName"":""LibraryID"",""ChildFieldDataType"":""nvarchar"",""ChildFieldIsExpr"":false,""AndOr"":"""",""Neg"":false,""LeftP"":"""",""RightP"":"""",""CompOp"":""=""},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""RelationID"":""4a27a8c8-581d-4618-8c38-52a5170d546d"",""Seq"":1,""ParentFieldName"":""LibraryID"",""ParentFieldDataType"":""nvarchar"",""ParentFieldIsExpr"":false,""ChildFieldName"":""LibraryID"",""ChildFieldDataType"":""nvarchar"",""ChildFieldIsExpr"":false,""AndOr"":"""",""Neg"":false,""LeftP"":"""",""RightP"":"""",""CompOp"":""=""}],""QueryWhereItem"":[{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""f"",""CriteriaID"":""f8d2b3d0-0b77-4f77-a692-3256e3de8095"",""Seq"":4,""FieldName"":""Disabled"",""DataType"":""bit"",""CompOp"":""="",""AndOr"":""And"",""Neg"":false,""LeftP"":"""",""RightP"":"""",""IsConst"":true,""CriteriaType"":0,""ToTableID"":"""",""ToFieldName"":"""",""ToDataType"":""bit"",""RValue"":""0"",""ExtSecurity"":false},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""f"",""CriteriaID"":""929e20b5-a4e4-4493-8229-ac06344d5d98"",""Seq"":8,""FieldName"":""FunctionID"",""DataType"":""nvarchar"",""CompOp"":""LIKE"",""AndOr"":""And"",""Neg"":false,""LeftP"":"""",""RightP"":"""",""IsConst"":true,""CriteriaType"":0,""ToTableID"":"""",""ToFieldName"":"""",""ToDataType"":""nvarchar"",""RValue"":""'FerryPlugin%'"",""ExtSecurity"":false},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""f"",""CriteriaID"":""b68ff9f9-0746-4d31-a31e-d55535d704f1"",""Seq"":5,""FieldName"":""Private"",""DataType"":""nvarchar"",""CompOp"":""="",""AndOr"":""And"",""Neg"":false,""LeftP"":"""",""RightP"":"""",""IsConst"":true,""CriteriaType"":0,""ToTableID"":"""",""ToFieldName"":"""",""ToDataType"":""nvarchar"",""RValue"":""0"",""ExtSecurity"":false},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""l"",""CriteriaID"":""76d04a66-f5e9-4c7b-a008-62ea66083d55"",""Seq"":3,""FieldName"":""Private"",""DataType"":""nvarchar"",""CompOp"":""="",""AndOr"":""And"",""Neg"":false,""LeftP"":"""",""RightP"":"""",""IsConst"":true,""CriteriaType"":0,""ToTableID"":"""",""ToFieldName"":"""",""ToDataType"":""nvarchar"",""RValue"":""0"",""ExtSecurity"":false},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""l"",""CriteriaID"":""929db943-6d96-42a2-b39c-8656206e08fe"",""Seq"":2,""FieldName"":""Disabled"",""DataType"":""bit"",""CompOp"":""="",""AndOr"":"""",""Neg"":false,""LeftP"":"""",""RightP"":"""",""IsConst"":true,""CriteriaType"":0,""ToTableID"":"""",""ToFieldName"":"""",""ToDataType"":""bit"",""RValue"":""0"",""ExtSecurity"":false},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""m"",""CriteriaID"":""116a2a10-8d76-4e61-a917-77b19bea6f4b"",""Seq"":6,""FieldName"":""Allowed"",""DataType"":""nvarchar"",""CompOp"":""="",""AndOr"":""And"",""Neg"":false,""LeftP"":"""",""RightP"":"""",""IsConst"":true,""CriteriaType"":0,""ToTableID"":"""",""ToFieldName"":"""",""ToDataType"":""nvarchar"",""RValue"":""1"",""ExtSecurity"":false},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""m"",""CriteriaID"":""51968d40-20fa-484f-8298-d8b5bb4ccf53"",""Seq"":7,""FieldName"":""Company"",""DataType"":""nvarchar"",""CompOp"":""="",""AndOr"":""And"",""Neg"":false,""LeftP"":"""",""RightP"":"""",""IsConst"":true,""CriteriaType"":0,""ToTableID"":"""",""ToFieldName"":"""",""ToDataType"":""nvarchar"",""RValue"":""'FERRYDEMO'"",""ExtSecurity"":false}],""QueryTable"":[{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""f"",""Seq"":2,""DBSchemaName"":""Ecf"",""DBTableName"":""EfxFunction"",""TableType"":""DB"",""IsSummaryTable"":false,""IsVisibleInDesigner"":true,""Modifiers"":"""",""SystemFlag"":false},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""l"",""Seq"":1,""DBSchemaName"":""Ecf"",""DBTableName"":""EfxLibrary"",""TableType"":""DB"",""IsSummaryTable"":false,""IsVisibleInDesigner"":true,""Modifiers"":"""",""SystemFlag"":false},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""m"",""Seq"":3,""DBSchemaName"":""Ecf"",""DBTableName"":""EfxLibraryMapping"",""TableType"":""DB"",""IsSummaryTable"":false,""IsVisibleInDesigner"":true,""Modifiers"":"""",""SystemFlag"":false}],""QueryField"":[{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""f"",""FieldName"":""FunctionID"",""Seq"":2,""DBSchemaName"":""Ecf"",""DBTableName"":""EfxFunction"",""DBFieldName"":""FunctionID"",""DataType"":""nvarchar"",""External"":false,""IsCalculated"":false,""Formula"":"""",""Aggregation"":"""",""IsGroupBy"":false,""UseLike"":false,""Updatable"":false,""RaiseEvent"":false,""DropDown"":false,""Alias"":""f_FunctionID""},{""Company"":""FERRYDEMO"",""QueryID"":""FerryMemoryCatalog"",""SubQueryID"":""b532f8b6-2f5c-4bc9-a08b-326fe6adfd16"",""TableID"":""l"",""FieldName"":""LibraryID"",""Seq"":1,""DBSchemaName"":""Ecf"",""DBTableName"":""EfxLibrary"",""DBFieldName"":""LibraryID"",""DataType"":""nvarchar"",""External"":false,""IsCalculated"":false,""Formula"":"""",""Aggregation"":"""",""IsGroupBy"":false,""UseLike"":false,""Updatable"":false,""RaiseEvent"":false,""DropDown"":false,""Alias"":""l_LibraryID""}],""QueryCtrl"":[],""QueryCtrlValues"":[],""QueryCustomAction"":[],""QueryExecuteSetting"":[],""QueryParameter"":[],""QueryReference"":[],""QueryParameterBinding"":[],""QuerySortBy"":[],""QueryGroupBy"":[],""QueryFieldAttribute"":[],""QueryFunctionCall"":[],""QueryUpdateField"":[],""QueryUpdateSettings"":[],""QueryValueSetItems"":[],""ExtensionTables"":[]}"
        );
        if (query == null)
            throw ferryError("INVALID_REQUEST", "Ferry plugin catalog could not be constructed.");
        const string queryId = "FerryMemoryCatalog";
        // The serialized query contains sample identities only. Bind every populated
        // table and the mapping criterion to the authenticated company before Execute.
        foreach (var row in query.DynamicQuery)
        {
            row.Company = Session.CompanyID;
            row.QueryID = queryId;
        }
        foreach (var row in query.QuerySubQuery)
        {
            row.Company = Session.CompanyID;
            row.QueryID = queryId;
        }
        foreach (var row in query.QueryRelation)
        {
            row.Company = Session.CompanyID;
            row.QueryID = queryId;
        }
        foreach (var row in query.QueryRelationField)
        {
            row.Company = Session.CompanyID;
            row.QueryID = queryId;
        }
        foreach (var row in query.QueryWhereItem)
        {
            row.Company = Session.CompanyID;
            row.QueryID = queryId;
        }
        foreach (var row in query.QueryTable)
        {
            row.Company = Session.CompanyID;
            row.QueryID = queryId;
        }
        foreach (var row in query.QueryField)
        {
            row.Company = Session.CompanyID;
            row.QueryID = queryId;
        }
        var companyCriterion = query.QueryWhereItem.FirstOrDefault(row =>
            row.TableID == "m" && row.FieldName == "Company"
        );
        if (companyCriterion == null)
            throw ferryError("INVALID_REQUEST", "Ferry plugin catalog company filter is missing.");
        companyCriterion.RValue = "'" + Session.CompanyID.Replace("'", "''") + "'";
        var found = new System.Collections.Generic.List<Tuple<string, string>>();
        CallService<Ice.Contracts.DynamicQuerySvcContract>(dq =>
        {
            var result = dq.Execute(query, new Ice.Tablesets.QueryExecutionTableset());
            var rows = result == null ? null : result.Tables["Results"];
            if (rows == null || !rows.Columns.Contains("l_LibraryID") || !rows.Columns.Contains("f_FunctionID"))
                throw ferryError("INVALID_REQUEST", "Ferry plugin catalog returned an invalid result.");
            foreach (System.Data.DataRow row in rows.Rows)
            {
                var libraryID = Convert.ToString(row["l_LibraryID"]) ?? "";
                var functionID = Convert.ToString(row["f_FunctionID"]) ?? "";
                if (
                    libraryID.Length == 0
                    || !System.Text.RegularExpressions.Regex.IsMatch(functionID, "^FerryPlugin_[A-Za-z0-9]+$")
                )
                    continue;
                found.Add(Tuple.Create(libraryID, functionID));
            }
        });
        return currentAddresses(found);
    };
    // Fingerprints from describe replies in this request. A provider without the descriptor check returns none.
    var descriptorFingerprints = new System.Collections.Generic.Dictionary<string, string>(
        StringComparer.Ordinal
    );
    Func<string, string, Newtonsoft.Json.Linq.JObject> readDescriptor = (libraryID, functionID) =>
    {
        var id = libraryID + "/" + functionID;
        var result = invoke(libraryID, functionID, "describe", "{}");
        if (result.Item2.Length != 0)
            throw ferryError("INVALID_REQUEST", "Ferry descriptor returned unexpected byte output.");
        var descriptor = parseObject(result.Item1);
        var fingerprint = descriptor.Value<string>("descriptorSha256");
        descriptor.Remove("descriptorSha256");
        // Only the typed bridge publishes a fingerprint; a string-signature reply is never cached.
        bool typedReply;
        if (goodHash(fingerprint) && typedPlugins.TryGetValue(id, out typedReply) && typedReply)
            descriptorFingerprints[id] = fingerprint;
        else
            descriptorFingerprints.Remove(id);
        if (
            descriptor.Value<int?>("contractVersion") != 1
            || String.IsNullOrWhiteSpace(descriptor.Value<string>("name"))
            || !(descriptor["operations"] is Newtonsoft.Json.Linq.JArray)
            || !(descriptor["locationFields"] is Newtonsoft.Json.Linq.JArray)
            || !(descriptor["enums"] is Newtonsoft.Json.Linq.JObject)
            || !(descriptor["capabilities"] is Newtonsoft.Json.Linq.JObject)
        )
            throw ferryError("INVALID_REQUEST", "Incompatible Ferry plugin descriptor: " + id);
        if (descriptor["ioContractVersion"] != null)
        {
            if (descriptor.Value<int>("ioContractVersion") != 1)
                throw ferryError("INVALID_CONTRACT", "Unknown provider I/O extension.");
            foreach (
                var collection in new[]
                {
                    Tuple.Create("ioOperations", new[] { "operation", "route" }),
                    Tuple.Create("ioPolicies", new[] { "operation", "policyKind", "value" }),
                    Tuple.Create("ioConditions", new[] { "operation", "tokenKind", "enforcementPoint" }),
                    Tuple.Create("ioMetadata", new[] { "field" }),
                    Tuple.Create("ioRelations", new[] { "relation", "evidenceKind" }),
                }
            )
            {
                var rows = descriptor[collection.Item1] as Newtonsoft.Json.Linq.JArray;
                if (rows == null)
                    throw ferryError("INVALID_CONTRACT", "Missing I/O semantic table.");
                var identities = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                foreach (var token in rows)
                {
                    var row = token as Newtonsoft.Json.Linq.JObject;
                    if (row == null || row.Properties().Any(p => p.Value is Newtonsoft.Json.Linq.JContainer))
                        throw ferryError("INVALID_CONTRACT", "Non-scalar semantic row.");
                    var keys = collection.Item2.Select(key => row.Value<string>(key)).ToArray();
                    if (
                        keys.Any(String.IsNullOrEmpty)
                        || !identities.Add(Newtonsoft.Json.JsonConvert.SerializeObject(keys))
                    )
                        throw ferryError("INVALID_CONTRACT", "Duplicate or missing I/O semantic identity.");
                }
            }
        }
        return descriptor;
    };
    Func<string, Newtonsoft.Json.Linq.JObject> getDescriptor = id =>
    {
        var parts = parseAddress(id);
        if (!catalog().Any(candidate => candidate.Item1 == parts.Item1 && candidate.Item2 == parts.Item2))
            throw ferryError("PLUGIN_UNAVAILABLE", "Ferry plugin is unavailable: " + id);
        return readDescriptor(parts.Item1, parts.Item2);
    };
    // Descriptor cache in the caller's own UserData, one file per provider address. It saves the describe
    // call only; admission (catalog) still runs on every request. The provider confirms the fingerprint
    // before each cached call, so a changed provider is described again. Every cache fault falls back to describe.
    Func<string, Ice.Customization.Sandbox.FilePath> descriptorCachePath = id =>
        userPath(
            new[]
            {
                "FerryDescriptorCache",
                Session.CompanyID,
                sha(System.Text.Encoding.UTF8.GetBytes(id)) + ".json",
            }
        );
    Func<Newtonsoft.Json.Linq.JObject, string> descriptorContentHash = descriptor =>
        sha(System.Text.Encoding.UTF8.GetBytes(descriptor.ToString(Newtonsoft.Json.Formatting.None)));
    Func<string, Newtonsoft.Json.Linq.JObject> readCachedDescriptor = id =>
    {
        try
        {
            var cachePath = descriptorCachePath(id);
            if (!Sandbox.IO.File.Exists(cachePath))
                return null;
            var saved = parseObject(Sandbox.IO.File.ReadAllText(cachePath));
            var cachedDescriptor = saved["descriptor"] as Newtonsoft.Json.Linq.JObject;
            if (
                saved.Value<int?>("cacheVersion") != 1
                || saved.Value<string>("plugin") != id
                || saved.Value<string>("company") != Session.CompanyID
                || !goodHash(saved.Value<string>("descriptorSha256"))
                || cachedDescriptor == null
                || descriptorContentHash(cachedDescriptor) != saved.Value<string>("contentSha256")
            )
                return null;
            return saved;
        }
        catch
        {
            return null;
        }
    };
    Action<string> forgetCachedDescriptor = id =>
    {
        try
        {
            var cachePath = descriptorCachePath(id);
            if (Sandbox.IO.File.Exists(cachePath))
                Sandbox.IO.File.Delete(cachePath);
        }
        catch { }
    };
    Action<string, Newtonsoft.Json.Linq.JObject> rememberDescriptor = (id, descriptor) =>
    {
        string fingerprint;
        if (!descriptorFingerprints.TryGetValue(id, out fingerprint))
        {
            forgetCachedDescriptor(id);
            return;
        }
        try
        {
            Sandbox.IO.Directory.CreateDirectory(userPath(new[] { "FerryDescriptorCache", Session.CompanyID }));
            Sandbox.IO.File.WriteAllText(
                descriptorCachePath(id),
                new Newtonsoft.Json.Linq.JObject
                {
                    ["cacheVersion"] = 1,
                    ["plugin"] = id,
                    ["company"] = Session.CompanyID,
                    ["descriptorSha256"] = fingerprint,
                    ["contentSha256"] = descriptorContentHash(descriptor),
                    ["descriptor"] = descriptor.DeepClone(),
                }.ToString(Newtonsoft.Json.Formatting.None)
            );
        }
        catch { } // A cache that cannot be written only costs the next describe.
    };
    if (op == "plugins.list" || op == "plugins.refresh")
    {
        // Plugin discovery does not maintain unrelated retained upload journals.
        var registry = new Newtonsoft.Json.Linq.JObject();
        var errors = new Newtonsoft.Json.Linq.JArray();
        foreach (var candidate in catalog())
        {
            var id = candidate.Item1 + "/" + candidate.Item2;
            try
            {
                if (registry[id] != null)
                    throw ferryError("INVALID_REQUEST", "Duplicate canonical plugin address.");
                registry[id] = readDescriptor(candidate.Item1, candidate.Item2);
                rememberDescriptor(id, (Newtonsoft.Json.Linq.JObject)registry[id]);
            }
            catch (Exception ex)
            {
                errors.Add(new Newtonsoft.Json.Linq.JObject { ["plugin"] = id, ["message"] = ex.Message });
            }
        }
        respond(
            new
            {
                protocol = "ferry/1",
                ioContractVersion = 1,
                release = "__FERRY_RELEASE__",
                generation = Guid.NewGuid().ToString("N"),
                plugins = registry,
                errors,
            }
        );
        return;
    }
    if (
        op == "plugin.call"
        || op == "stat"
        || op == "read"
        || op == "list"
        || op == "updateMetadata"
        || op == "delete"
    )
    {
        // Keep provider operations independent of upload-history size and cleanup.
        var id = canonicalAddress(a.Value<string>("plugin") ?? "");
        var parts = parseAddress(id);
        // Admission is never cached: published, enabled and company-mapped are checked on every request.
        if (!catalog().Any(candidate => candidate.Item1 == parts.Item1 && candidate.Item2 == parts.Item2))
            throw ferryError("PLUGIN_UNAVAILABLE", "Ferry plugin is unavailable: " + id);
        var operation = op == "plugin.call" ? a.Value<string>("pluginOperation") ?? "" : op;
        var args = a["arguments"] as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject();
        args.Remove("ferryDescriptorSha256");
        args.Remove("ferryDescriptorEffect"); // Reserved for the host; a caller cannot supply them.
        // The effect this descriptor declares for the operation, before host overrides: what the provider confirms.
        Func<Newtonsoft.Json.Linq.JObject, string> declaredEffect = descriptor =>
        {
            var declarations = (
                descriptor["operationEffects"] as Newtonsoft.Json.Linq.JArray
                ?? new Newtonsoft.Json.Linq.JArray()
            )
                .OfType<Newtonsoft.Json.Linq.JObject>()
                .Where(row => row.Value<string>("operation") == operation)
                .ToArray();
            return declarations.Length == 1 ? declarations[0].Value<string>("effect") ?? "" : "";
        };
        Func<Newtonsoft.Json.Linq.JObject, string> operationEffect = descriptor =>
        {
            if (!((Newtonsoft.Json.Linq.JArray)descriptor["operations"]).Any(x => (string)x == operation))
                throw ferryError("INVALID_REQUEST", "Plugin operation is unavailable.");
            string effect = "unknown";
            var effects = descriptor["operationEffects"] as Newtonsoft.Json.Linq.JArray;
            // The typed bridge emits an empty table for legacy providers that do not
            // declare effects. Only a nonempty declaration set opts into full coverage.
            if (effects != null && effects.Count > 0)
            {
                var declarations = effects
                    .OfType<Newtonsoft.Json.Linq.JObject>()
                    .Where(row => row.Value<string>("operation") == operation)
                    .ToArray();
                if (declarations.Length != 1)
                    throw ferryError("INTEGRITY", "An operation needs one server-owned effect declaration.");
                effect = declarations[0].Value<string>("effect");
                if (
                    !new[]
                    {
                        "read",
                        "ownedState",
                        "publication",
                        "nativeMutation",
                        "execution",
                        "unknown",
                    }.Contains(effect)
                )
                    throw ferryError("INTEGRITY", "Invalid server-owned operation effect.");
            }
            else if (op == "stat" || op == "read" || op == "list")
                effect = "read";
            if (
                new[]
                {
                    "delete",
                    "updateMetadata",
                    "rename",
                    "directory.create",
                    "directory.ensure",
                    "directory.remove",
                    "directory.rename",
                    "directory.move",
                }.Contains(operation)
            )
                effect = "nativeMutation";
            if (operation == "publish" || operation == "archive.save")
                effect = "publication";
            return effect;
        };
        var cached = readCachedDescriptor(id);
        Newtonsoft.Json.Linq.JObject currentDescriptor = null;
        string sentFingerprint = null,
            checkedEffect = null;
        if (cached != null)
        {
            try
            {
                checkedEffect = operationEffect((Newtonsoft.Json.Linq.JObject)cached["descriptor"]);
                currentDescriptor = (Newtonsoft.Json.Linq.JObject)cached["descriptor"];
                sentFingerprint = cached.Value<string>("descriptorSha256");
                typedPlugins[id] = true; // Only the typed bridge publishes a fingerprint, so a cached provider uses the typed signature.
            }
            catch
            {
                forgetCachedDescriptor(id);
            } // A cached descriptor never refuses on its own: the provider may have changed.
        }
        if (currentDescriptor == null)
        {
            currentDescriptor = readDescriptor(parts.Item1, parts.Item2);
            rememberDescriptor(id, currentDescriptor);
            checkedEffect = operationEffect(currentDescriptor);
        }
        providerMutationInvoked = checkedEffect != "read" && checkedEffect != "ownedState";
        Func<string, string> providerArguments = fingerprint =>
        {
            if (fingerprint == null)
                return args.ToString(Newtonsoft.Json.Formatting.None);
            var withCheck = (Newtonsoft.Json.Linq.JObject)args.DeepClone();
            withCheck["ferryDescriptorSha256"] = fingerprint;
            withCheck["ferryDescriptorEffect"] = declaredEffect(currentDescriptor);
            return withCheck.ToString(Newtonsoft.Json.Formatting.None);
        };
        Func<Exception, bool> providerReplied = failure =>
            failure.Data["Ferry.v1.ProviderReply"] is bool && (bool)failure.Data["Ferry.v1.ProviderReply"];
        Tuple<string, string> result;
        if (sentFingerprint != null)
            descriptorChecksSent.Add(id);
        try
        {
            result = invoke(parts.Item1, parts.Item2, operation, providerArguments(sentFingerprint));
        }
        catch (Exception changed)
            when (sentFingerprint != null
                && changed.Data["Ferry.v1.Code"] as string == "DESCRIPTOR_CHANGED"
                && providerReplied(changed)
                && !(changed.Data["Ferry.v1.Uncertain"] is bool && (bool)changed.Data["Ferry.v1.Uncertain"])
            )
        {
            descriptorChecksSent.Remove(id);
            // The provider refused before running the operation. Describe it again, recheck, and call once without the check.
            forgetCachedDescriptor(id);
            providerMutationInvoked = false;
            currentDescriptor = readDescriptor(parts.Item1, parts.Item2);
            rememberDescriptor(id, currentDescriptor);
            checkedEffect = operationEffect(currentDescriptor);
            providerMutationInvoked = checkedEffect != "read" && checkedEffect != "ownedState";
            sentFingerprint = null;
            result = invoke(parts.Item1, parts.Item2, operation, providerArguments(null));
        }
        catch (Exception unanswered) when (sentFingerprint != null && !providerReplied(unanswered))
        {
            // The provider never answered (for example its signature changed): the cached descriptor cannot be trusted.
            forgetCachedDescriptor(id);
            throw;
        }
        finally
        {
            descriptorChecksSent.Remove(id);
        }
        string confirmed;
        // A provider that ignored the check (for example an older build put back) cannot keep a cached descriptor.
        if (
            sentFingerprint != null
            && (!descriptorAcknowledgements.TryGetValue(id, out confirmed) || confirmed != sentFingerprint)
        )
            forgetCachedDescriptor(id);
        respond(parseObject(result.Item1));
        oBase64 = result.Item2;
        return;
    }
    Func<Guid, string> transferDir = id => id.ToString("N");
    Func<Guid, string, Ice.Customization.Sandbox.FilePath> path = (id, leaf) =>
        userPath(new[] { "Ferry", Session.CompanyID, transferDir(id), leaf });
    Func<Guid, Newtonsoft.Json.Linq.JObject> load = id =>
    {
        Newtonsoft.Json.Linq.JObject best = null;
        bool foundFile = false;
        for (int slot = 0; slot < 2; slot++)
        {
            var p = path(id, "state." + slot.ToString() + ".json");
            if (!Sandbox.IO.File.Exists(p))
                continue;
            foundFile = true;
            try
            {
                var candidate = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
                    Sandbox.IO.File.ReadAllText(p),
                    new Newtonsoft.Json.JsonSerializerSettings
                    {
                        DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
                    }
                );
                var claimed = candidate.Value<string>("stateHash") ?? "";
                candidate.Remove("stateHash");
                var actual = sha(
                    System.Text.Encoding.UTF8.GetBytes(candidate.ToString(Newtonsoft.Json.Formatting.None))
                );
                if (
                    claimed != actual
                    || candidate.Value<string>("protocol") != "ferry/1"
                    || candidate.Value<string>("company") != Session.CompanyID
                    || candidate.Value<string>("user") != Session.UserID
                    || candidate.Value<string>("requestId") != id.ToString("N")
                )
                    continue;
                candidate["stateHash"] = claimed;
                if (best == null || candidate.Value<long>("sequence") > best.Value<long>("sequence"))
                    best = candidate;
            }
            catch { }
        }
        if (best == null)
            throw ferryError(
                foundFile ? "INTEGRITY" : "NOT_FOUND",
                foundFile ? "Ferry state is corrupt." : "Ferry transfer not found."
            );
        return best;
    };
    Action<Guid, Newtonsoft.Json.Linq.JObject> save = (id, state) =>
    {
        state["sequence"] = state.Value<long>("sequence") + 1;
        state["updatedUtc"] = DateTime.UtcNow.ToString("o");
        state.Remove("stateHash");
        state["stateHash"] = sha(
            System.Text.Encoding.UTF8.GetBytes(state.ToString(Newtonsoft.Json.Formatting.None))
        );
        var slot = state.Value<long>("sequence") % 2;
        Sandbox.IO.File.WriteAllText(
            path(id, "state." + slot.ToString() + ".json"),
            state.ToString(Newtonsoft.Json.Formatting.None)
        );
    };
    Func<string, Guid> requestGuid = value =>
    {
        Guid id;
        if (!Guid.TryParse(value, out id) || id == Guid.Empty)
            throw ferryError("INVALID_REQUEST", "A stable request GUID is required.");
        return id;
    };
    __IO_OPERATIONS__
    __BUNDLES__
    if (op == "settings.effective")
    {
        lazyCleanup();
        respond(
            new
            {
                protocol = "ferry/1",
                ioContractVersion = 1,
                release = "__FERRY_RELEASE__",
                ioScopeAvailable = ioTenant != null,
                scope = new
                {
                    user = Session.UserID,
                    company = Session.CompanyID,
                    staging = "current-user UserData/Ferry",
                },
                transfer = new
                {
                    requestedChunkBytes = "caller-selected positive Int32",
                    verificationSliceBytes = (int?)null,
                    verification = "single-pass native SHA-256",
                    nativeStaging = "upload.acquire",
                    maxObjectBytes = "unknown",
                    transportMaximumBytes = "unknown",
                },
                cleanup = new
                {
                    incomplete = "retain until canceled or closed",
                    closed = "one verified closed transfer on the next different request",
                    automaticAgeLimit = (string)null,
                    explicitMaintenance = true,
                },
            }
        );
        return;
    }
    // Verification is one bounded-memory native hash pass, not one Function call per MiB.
    // An interrupted verification restarts from the durable staged file; upload resume is unchanged.
    Func<Guid, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> advanceVerification = (id, state) =>
    {
        long expected = state["source"].Value<long>("byteLength");
        if (state.Value<long>("acceptedBytes") != expected)
            throw ferryError("INVALID_REQUEST", "Transfer is incomplete.");
        if (!new[] { "transfer", "verifying" }.Contains(state.Value<string>("phase")))
            throw ferryError("INVALID_REQUEST", "Transfer is not verifying.");
        // hashWords and hashTail are fields an older build wrote; removing them keeps retained states clean.
        state["phase"] = "verifying";
        state["verifiedBytes"] = 0;
        state.Remove("hashWords");
        state.Remove("hashTail");
        save(id, state);
        using (var stream = Sandbox.IO.File.OpenRead(path(id, "data.partial")))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            if (stream.Length != expected)
                throw ferryError("INTEGRITY", "Staged length changed.");
            var actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            if (actual != state["source"].Value<string>("sha256"))
                throw ferryError("INTEGRITY", "Persisted source hash mismatch.");
            state["verifiedSha256"] = actual;
        }
        state["verifiedBytes"] = expected;
        state["phase"] = "ready";
        save(id, state);
        return state;
    };
    __NATIVE_STAGE__
    if (op == "upload.begin")
    {
        lazyCleanup();
        if (!String.IsNullOrEmpty(iBase64))
            throw ferryError("INVALID_REQUEST", "Unexpected upload bytes.");
        var id = requestGuid(a.Value<string>("requestId"));
        var source = a["source"] as Newtonsoft.Json.Linq.JObject;
        var destination = a["destination"] as Newtonsoft.Json.Linq.JObject;
        if (source == null || destination == null)
            throw ferryError("INVALID_REQUEST", "Source and destination are required.");
        var name = source.Value<string>("fileName") ?? "";
        var size = source.Value<long?>("byteLength") ?? -1;
        var hash = source.Value<string>("sha256") ?? "";
        if (
            source["byteLength"]?.Type == Newtonsoft.Json.Linq.JTokenType.Float
            && source.Value<double>("byteLength") != Math.Truncate(source.Value<double>("byteLength"))
        )
            throw ferryError("INVALID_REQUEST", "Source byte length must be an integer.");
        if (
            name.Length == 0
            || name.Any(c => char.IsControl(c) || c == '/' || c == '\\')
            || size < 0
            || !goodHash(hash)
        )
            throw ferryError("INVALID_REQUEST", "Invalid Ferry source metadata.");
        var onExists = a.Value<string>("onExists") ?? "fail";
        if (onExists != "fail" && onExists != "replace" && onExists != "overwrite")
            throw ferryError("INVALID_REQUEST", "Invalid replacement policy.");
        string ioParentId = null;
        if (a["ioParentId"] != null)
        {
            ioParentId = requestGuid(a.Value<string>("ioParentId")).ToString("N");
            var parentState = ioLoad(ioParentId);
            if (
                parentState.Value<string>("uploadId") != id.ToString("N")
                || parentState.Value<string>("phase") != "uploadIntent"
                || !Newtonsoft.Json.Linq.JToken.DeepEquals(parentState["intent"]?["destination"], destination)
                || parentState["intent"]?.Value<string>("onExists") != onExists
                || parentState["capture"]?.Value<long?>("byteLength") != size
                || parentState["capture"]?.Value<string>("contentSha256") != hash
                || (parentState.Value<string>("fileName") ?? "capture.bin") != name
            )
                throw ferryError(
                    "CONFLICT",
                    "Upload facts do not match this active I/O operation's captured source and destination."
                );
        }
        Func<Newtonsoft.Json.Linq.JObject, bool> sameTransferFacts = prior =>
        {
            // REST DataSets may carry integral counts as Double while a provider
            // capture stores Int64. Compare the validated length by value and
            // preserve exact comparison of every other source fact.
            var priorSource = prior["source"] as Newtonsoft.Json.Linq.JObject;
            var comparableSource =
                priorSource == null ? null : (Newtonsoft.Json.Linq.JObject)priorSource.DeepClone();
            if (comparableSource != null && priorSource.Value<long?>("byteLength") == size)
                comparableSource["byteLength"] = source["byteLength"].DeepClone();
            return Newtonsoft.Json.Linq.JToken.DeepEquals(comparableSource, source)
                && Newtonsoft.Json.Linq.JToken.DeepEquals(prior["destination"], destination)
                && prior.Value<string>("onExists") == onExists
                && prior.Value<string>("ioParentId") == ioParentId;
        };
        // Read the kept state of this request first. A publication that happened, or may have
        // happened, has already written the file. The destination precheck below would then
        // refuse it and hide the real outcome.
        if (
            Sandbox.IO.File.Exists(path(id, "state.0.json")) || Sandbox.IO.File.Exists(path(id, "state.1.json"))
        )
        {
            var retained = load(id);
            var retainedPhase = retained.Value<string>("phase");
            if ((retainedPhase == "publishing" || retainedPhase == "uncertain") && sameTransferFacts(retained))
            {
                publicationUncertain = true;
                throw ferryError(
                    "PUBLICATION_UNCERTAIN",
                    "Reconcile the same transfer before uploading again."
                );
            }
            // A completed transfer, closed or not, answers with its saved receipt.
            if (
                (
                    retainedPhase == "complete"
                    || (retainedPhase == "closed" && retained["receipt"] is Newtonsoft.Json.Linq.JObject)
                ) && sameTransferFacts(retained)
            )
            {
                respond(retained);
                return;
            }
        }
        var pluginId = destination.Value<string>("plugin") ?? "";
        var desc = getDescriptor(pluginId);
        var cap = desc["capabilities"] as Newtonsoft.Json.Linq.JObject;
        var supported = cap["replacement"] as Newtonsoft.Json.Linq.JArray;
        if (
            !((Newtonsoft.Json.Linq.JArray)desc["operations"]).Any(x => (string)x == "publish")
            || supported == null
            || !supported.Any(x => (string)x == onExists)
        )
            throw ferryError("INVALID_REQUEST", "Plugin does not support publication policy.");
        long? pluginLimit = cap.Value<long?>("maxObjectBytes");
        if (pluginLimit.HasValue && size > pluginLimit.Value)
            throw ferryError("INVALID_REQUEST", "Plugin object size limit exceeded.");
        int requested = a.Value<int?>("requestedChunkBytes") ?? 0;
        if (requested < 1)
            throw ferryError("INVALID_REQUEST", "Invalid requested chunk size.");
        int pluginChunk = cap.Value<int?>("maxChunkBytes") ?? int.MaxValue;
        int actualChunk = Math.Min(requested, pluginChunk);
        if (actualChunk < 1)
            throw ferryError("INVALID_REQUEST", "No compatible chunk size.");
        var parts = parseAddress(pluginId);
        var check = invoke(
            parts.Item1,
            parts.Item2,
            "stat",
            new Newtonsoft.Json.Linq.JObject
            {
                ["location"] = destination["location"]?.DeepClone(),
                ["validateOnly"] = true,
                ["onExists"] = onExists,
            }.ToString(Newtonsoft.Json.Formatting.None)
        );
        if (!parseObject(check.Item1).Value<bool>("valid"))
            throw ferryError("INVALID_REQUEST", "Plugin rejected the destination.");
        var dir = userPath(new[] { "Ferry", Session.CompanyID, transferDir(id) });
        Sandbox.IO.Directory.CreateDirectory(dir);
        using (
            var beginLock = Sandbox.IO.File.Open(
                path(id, "writer.lock"),
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.None
            )
        )
        {
            var state0 = path(id, "state.0.json");
            var state1 = path(id, "state.1.json");
            if (Sandbox.IO.File.Exists(state0) || Sandbox.IO.File.Exists(state1))
            {
                var prior = load(id);
                if (!sameTransferFacts(prior))
                    throw ferryError(
                        "CONFLICT",
                        "Request ID belongs to different transfer facts or ownership."
                    );
                if (prior.Value<string>("phase") == "admissionPending")
                {
                    if (ioParentId == null)
                        throw ferryError(
                            "RECOVERY_REQUIRED",
                            "Pending admission requires its retained I/O parent."
                        );
                    var pendingData = path(id, "data.partial");
                    if (Sandbox.IO.File.Exists(pendingData))
                    {
                        using (var pendingStream = Sandbox.IO.File.OpenRead(pendingData))
                            if (pendingStream.Length != 0)
                                throw ferryError(
                                    "RECOVERY_REQUIRED",
                                    "Pending admission contains unexpected bytes."
                                );
                    }
                    else
                        using (
                            var pendingStream = Sandbox.IO.File.Open(
                                pendingData,
                                System.IO.FileMode.CreateNew,
                                System.IO.FileAccess.Write
                            )
                        )
                            pendingStream.Flush();
                    prior["chunkBytes"] = actualChunk;
                    prior["phase"] = "transfer";
                    save(id, prior);
                }
                respond(prior);
                return;
            }
            if (ioParentId != null)
                throw ferryError(
                    "RECOVERY_REQUIRED",
                    "Reserved child upload is missing; it cannot be recreated."
                );
            var partial = path(id, "data.partial");
            if (Sandbox.IO.File.Exists(partial))
                Sandbox.IO.File.Delete(partial); // No checkpoint was ever acknowledged.
            using (
                var data = Sandbox.IO.File.Open(
                    partial,
                    System.IO.FileMode.CreateNew,
                    System.IO.FileAccess.Write
                )
            )
                data.Flush();
            var state = new Newtonsoft.Json.Linq.JObject
            {
                ["protocol"] = "ferry/1",
                ["requestId"] = id.ToString("N"),
                ["company"] = Session.CompanyID,
                ["user"] = Session.UserID,
                ["source"] = source.DeepClone(),
                ["destination"] = destination.DeepClone(),
                ["pluginContractMajor"] = 1,
                ["onExists"] = onExists,
                ["chunkBytes"] = actualChunk,
                ["acceptedBytes"] = 0,
                ["phase"] = "transfer",
                ["sequence"] = 0,
            };
            if (ioParentId != null)
                state["ioParentId"] = ioParentId;
            save(id, state);
            respond(state);
            return;
        }
    }
    if (op == "upload.cleanup")
    {
        var id = requestGuid(a.Value<string>("requestId"));
        var state = load(id);
        if (state.Value<string>("phase") != "closed")
            throw ferryError("INVALID_REQUEST", "Only a closed transfer may be cleaned up.");
        bool dryRun = a.Value<bool?>("dryRun") ?? true;
        int removed = 0;
        bool directoryRemoved = false;
        if (!dryRun)
        {
            foreach (var leaf in new[] { "data.partial", "state.0.json", "state.1.json", "writer.lock" })
            {
                var item = path(id, leaf);
                if (Sandbox.IO.File.Exists(item))
                {
                    Sandbox.IO.File.Delete(item);
                    removed++;
                }
            }
            var dir = userPath(new[] { "Ferry", Session.CompanyID, transferDir(id) });
            if (Sandbox.IO.Directory.Exists(dir))
            {
                Sandbox.IO.Directory.Delete(dir); // Non-recursive: unknown files are never removed.
                directoryRemoved = true;
            }
        }
        respond(
            new
            {
                requestId = id.ToString("N"),
                eligible = true,
                dryRun,
                removedFiles = removed,
                directoryRemoved,
                scope = "current authenticated UserData and company",
            }
        );
        return;
    }
    if (op == "upload.cleanup.scan")
    {
        int pageSize = a.Value<int?>("pageSize") ?? 0;
        if (pageSize < 1)
            throw ferryError("INVALID_REQUEST", "A positive cleanup pageSize is required.");
        var cursor = a.Value<string>("cursor") ?? "";
        var cutoffText = a.Value<string>("inactiveBeforeUtc") ?? "";
        DateTime cutoff;
        if (
            !DateTime.TryParse(
                cutoffText,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out cutoff
            )
        )
            throw ferryError("INVALID_REQUEST", "A valid inactiveBeforeUtc is required.");
        bool dryRun = a.Value<bool?>("dryRun") ?? true;
        var root = userPath(new[] { "Ferry", Session.CompanyID });
        if (!Sandbox.IO.Directory.Exists(root))
        {
            respond(
                new
                {
                    dryRun,
                    scanned = 0,
                    eligible = new string[0],
                    removedFiles = 0,
                    removedDirectories = 0,
                    nextCursor = (string)null,
                }
            );
            return;
        }
        var all = Sandbox
            .IO.Directory.GetDirectories(root)
            .Select(dir => System.IO.Path.GetFileName(dir.Subpath.TrimEnd('/', '\\')))
            .Where(name => String.CompareOrdinal(name, cursor) > 0)
            .OrderBy(name => name)
            .ToArray();
        var page = all.Take(pageSize).ToArray();
        var eligible = new System.Collections.Generic.List<string>();
        int removed = 0;
        int removedDirectories = 0;
        foreach (var name in page)
        {
            Guid id;
            if (name.Length != 32 || !Guid.TryParseExact(name, "N", out id))
                continue;
            Newtonsoft.Json.Linq.JObject state;
            try
            {
                state = load(id);
            }
            catch
            {
                continue;
            }
            DateTime updated;
            if (
                state.Value<string>("phase") != "closed"
                || !DateTime.TryParse(
                    state.Value<string>("updatedUtc"),
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind,
                    out updated
                )
                || updated >= cutoff
            )
                continue;
            eligible.Add(name);
            if (!dryRun)
            {
                foreach (var leaf in new[] { "data.partial", "state.0.json", "state.1.json", "writer.lock" })
                {
                    var item = path(id, leaf);
                    if (Sandbox.IO.File.Exists(item))
                    {
                        Sandbox.IO.File.Delete(item);
                        removed++;
                    }
                }
                var dir = userPath(new[] { "Ferry", Session.CompanyID, transferDir(id) });
                if (Sandbox.IO.Directory.Exists(dir))
                {
                    Sandbox.IO.Directory.Delete(dir); // Non-recursive, scoped to the verified transfer.
                    removedDirectories++;
                }
            }
        }
        respond(
            new
            {
                dryRun,
                scanned = page.Length,
                eligible,
                removedFiles = removed,
                removedDirectories,
                nextCursor = all.Length > page.Length ? page[page.Length - 1] : null,
            }
        );
        return;
    }
    if (
        op == "upload.status"
        || op == "upload.write"
        || op == "upload.advance"
        || op == "upload.publish"
        || op == "upload.reconcile"
        || op == "upload.cancel"
        || op == "upload.close"
    )
    {
        lazyCleanup();
        var id = requestGuid(a.Value<string>("requestId"));
        var state = load(id);
        var dataPath = path(id, "data.partial");
        if (op == "upload.status")
        {
            respond(state);
            return;
        }
        var lockPath = path(id, "writer.lock");
        using (
            var writer = Sandbox.IO.File.Open(
                lockPath,
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.None
            )
        )
        {
            state = load(id);
            if (op == "upload.write")
            {
                if (state.Value<string>("phase") != "transfer")
                    throw ferryError("INVALID_REQUEST", "Transfer is not accepting bytes.");
                long offset = a.Value<long?>("offset") ?? -1;
                long accepted = state.Value<long>("acceptedBytes");
                var chunkHash = a.Value<string>("sha256") ?? "";
                if (offset < 0 || !goodHash(chunkHash) || String.IsNullOrEmpty(iBase64))
                    throw ferryError("INVALID_REQUEST", "Invalid upload chunk.");
                byte[] chunk = Convert.FromBase64String(iBase64);
                if (
                    chunk.Length < 1
                    || chunk.Length > state.Value<int>("chunkBytes")
                    || sha(chunk) != chunkHash
                    || offset > state["source"].Value<long>("byteLength") - chunk.Length
                )
                    throw ferryError("INTEGRITY", "Upload chunk limit or hash mismatch.");
                using (
                    var data = Sandbox.IO.File.Open(
                        dataPath,
                        System.IO.FileMode.Open,
                        System.IO.FileAccess.ReadWrite,
                        System.IO.FileShare.None
                    )
                )
                {
                    if (data.Length < accepted)
                        throw ferryError("INTEGRITY", "Staged bytes missing after checkpoint.");
                    if (data.Length > accepted)
                        data.SetLength(accepted);
                    if (offset < accepted)
                    {
                        if (offset + chunk.Length > accepted)
                            throw ferryError("CONFLICT", "Overlapping retry conflicts with checkpoint.");
                        var previous = new byte[chunk.Length];
                        data.Seek(offset, System.IO.SeekOrigin.Begin);
                        int got = 0;
                        while (got < previous.Length)
                        {
                            int n = data.Read(previous, got, previous.Length - got);
                            if (n <= 0)
                                break;
                            got += n;
                        }
                        if (got != previous.Length || sha(previous) != chunkHash)
                            throw ferryError("CONFLICT", "Conflicting retried chunk.");
                        respond(state);
                        return;
                    }
                    if (offset != accepted)
                        throw ferryError("CONFLICT", "Non-sequential upload offset.");
                    data.Seek(offset, System.IO.SeekOrigin.Begin);
                    data.Write(chunk, 0, chunk.Length);
                    data.Flush();
                }
                state["acceptedBytes"] = accepted + chunk.Length;
                save(id, state);
                respond(state);
                return;
            }
            if (op == "upload.advance")
            {
                if (state.Value<string>("phase") == "ready")
                {
                    respond(state);
                    return;
                }
                respond(advanceVerification(id, state));
                return;
            }
            if (op == "upload.cancel")
            {
                if (state.Value<string>("phase") == "cancelled")
                {
                    respond(state);
                    return;
                }
                if (
                    state.Value<string>("phase") != "transfer"
                    && state.Value<string>("phase") != "verifying"
                    && state.Value<string>("phase") != "ready"
                )
                    throw ferryError(
                        "INVALID_REQUEST",
                        "Transfer is finalizing or finished; reconcile publication before canceling."
                    );
                state["phase"] = "cancelled";
                save(id, state);
                respond(state);
                return;
            }
            if (op == "upload.close")
            {
                if (state.Value<string>("ioParentId") != null)
                {
                    var parentState = ioLoad(state.Value<string>("ioParentId"));
                    if (!new[] { "complete", "partial", "closed" }.Contains(parentState.Value<string>("phase")))
                        throw ferryError(
                            "RECOVERY_REQUIRED",
                            "Parent must retain the authoritative receipt before child closure."
                        );
                }
                if (state.Value<string>("phase") == "closed")
                {
                    respond(state);
                    return;
                }
                if (state.Value<string>("phase") != "complete" && state.Value<string>("phase") != "cancelled")
                    throw ferryError("INVALID_REQUEST", "Active transfer cannot be closed.");
                if (Sandbox.IO.File.Exists(dataPath))
                    Sandbox.IO.File.Delete(dataPath);
                state["phase"] = "closed";
                save(id, state);
                respond(state);
                return;
            }
            if (op == "upload.reconcile")
            {
                if (state.Value<string>("phase") == "complete" || state.Value<string>("phase") == "closed")
                {
                    // Only a completed transfer is closed with a receipt. One closed without a receipt
                    // was canceled, and cancel is refused once a publication may have happened.
                    if (state["receipt"] is Newtonsoft.Json.Linq.JObject)
                        respond(new { status = "complete", receipt = state["receipt"] });
                    else
                        respond(new { status = "notCommitted", cancellable = false });
                    return;
                }
                // The same holds before close. The canceled transfer stays as it is, still closable.
                if (state.Value<string>("phase") == "cancelled")
                {
                    respond(new { status = "notCommitted", cancellable = false });
                    return;
                }
                if (state.Value<string>("phase") != "uncertain" && state.Value<string>("phase") != "publishing")
                    throw ferryError(
                        "PUBLICATION_UNCERTAIN",
                        "Only an uncertain publication can be reconciled."
                    );
                var reconcilePluginId = state["destination"].Value<string>("plugin");
                var descriptor = getDescriptor(reconcilePluginId);
                if (!((Newtonsoft.Json.Linq.JArray)descriptor["operations"]).Any(x => (string)x == "reconcile"))
                    throw ferryError("INVALID_REQUEST", "Plugin does not support publication reconciliation.");
                var parts = parseAddress(reconcilePluginId);
                var request = new Newtonsoft.Json.Linq.JObject
                {
                    ["location"] = state["destination"]["location"].DeepClone(),
                    ["operationId"] = id.ToString("N"),
                    ["onExists"] = state.Value<string>("onExists"),
                    ["byteLength"] = state["source"].Value<long>("byteLength"),
                    ["sha256"] = state["source"].Value<string>("sha256"),
                };
                var reply = invoke(
                    parts.Item1,
                    parts.Item2,
                    "reconcile",
                    request.ToString(Newtonsoft.Json.Formatting.None)
                );
                if (reply.Item2.Length != 0)
                    throw ferryError("INVALID_REQUEST", "Reconciliation returned unexpected bytes.");
                var result = parseObject(reply.Item1);
                var status = result.Value<string>("status");
                if (status == "notCommitted")
                {
                    state["phase"] =
                        state.Value<string>("verifiedSha256") == state["source"].Value<string>("sha256")
                            ? "ready"
                            : "transfer";
                    if (state.Value<string>("phase") == "transfer")
                        state["verifiedBytes"] = 0;
                    save(id, state);
                    respond(new { status = "notCommitted", cancellable = true });
                    return;
                }
                if (
                    status == "complete"
                    && result.Value<bool?>("destinationVerified") == true
                    && result.Value<long?>("byteLength") == state["source"].Value<long>("byteLength")
                    && result.Value<string>("sha256") == state["source"].Value<string>("sha256")
                    && result["destination"]?["location"] is Newtonsoft.Json.Linq.JObject
                )
                {
                    ((Newtonsoft.Json.Linq.JObject)result["destination"])["plugin"] = reconcilePluginId;
                    result["transferId"] = id.ToString("N");
                    result["stagedSha256"] = state["source"].Value<string>("sha256");
                    state["receipt"] = result;
                    state["phase"] = "complete";
                    save(id, state);
                    respond(new { status = "complete", receipt = result });
                    return;
                }
                respond(new { status = "unknown", cancellable = false });
                return;
            }
            if (state.Value<string>("phase") == "complete")
            {
                respond(state["receipt"]);
                return;
            }
            if (state.Value<string>("phase") == "publishing" || state.Value<string>("phase") == "uncertain")
            {
                publicationUncertain = true;
                throw ferryError(
                    "PUBLICATION_UNCERTAIN",
                    "Reconcile the same transfer before publishing again."
                );
            }
            if (
                state.Value<string>("phase") != "transfer"
                && state.Value<string>("phase") != "verifying"
                && state.Value<string>("phase") != "ready"
            )
                throw ferryError("INVALID_REQUEST", "Transfer cannot be published.");
            long expected = state["source"].Value<long>("byteLength");
            if (state.Value<long>("acceptedBytes") != expected)
                throw ferryError("INVALID_REQUEST", "Transfer is incomplete.");
            if (state.Value<string>("phase") == "transfer" || state.Value<string>("phase") == "verifying")
            {
                state = advanceVerification(id, state);
                if (state.Value<string>("phase") != "ready")
                {
                    respond(
                        new
                        {
                            status = "pending",
                            phase = "verifying",
                            verifiedBytes = state.Value<long>("verifiedBytes"),
                            totalBytes = expected,
                        }
                    );
                    return;
                }
            }
            string actualHash = state.Value<string>("verifiedSha256")
                ?? state["source"].Value<string>("sha256");
            var pluginId = state["destination"].Value<string>("plugin");
            getDescriptor(pluginId); // Reject a missing or inaccessible plugin before publication starts.
            state["phase"] = "publishing";
            save(id, state);
            try
            {
                var parts = parseAddress(pluginId);
                var request = new Newtonsoft.Json.Linq.JObject
                {
                    ["location"] = state["destination"]["location"].DeepClone(),
                    ["operationId"] = id.ToString("N"),
                    ["stagingRef"] = id.ToString("N"),
                    ["onExists"] = state.Value<string>("onExists"),
                    ["fileName"] = state["source"].Value<string>("fileName"),
                    ["byteLength"] = expected,
                    ["sha256"] = actualHash,
                };
                bridgeNativeEffectInvoked = true;
                var reply = invoke(
                    parts.Item1,
                    parts.Item2,
                    "publish",
                    request.ToString(Newtonsoft.Json.Formatting.None)
                );
                if (reply.Item2.Length != 0)
                    throw ferryError("INVALID_REQUEST", "Publish returned unexpected bytes.");
                var receipt = parseObject(reply.Item1);
                if (
                    receipt.Value<string>("status") != "complete"
                    || !(receipt["destination"]?["location"] is Newtonsoft.Json.Linq.JObject)
                    || receipt.Value<long?>("byteLength") != expected
                    || receipt.Value<string>("sha256") != actualHash
                    || receipt.Value<bool?>("destinationVerified") != true
                )
                    throw ferryError("INVALID_REQUEST", "Plugin did not confirm destination readback.");
                ((Newtonsoft.Json.Linq.JObject)receipt["destination"])["plugin"] = pluginId;
                receipt["transferId"] = id.ToString("N");
                receipt["stagedSha256"] = actualHash;
                state["receipt"] = receipt;
                state["phase"] = "complete";
                save(id, state);
                respond(receipt);
                return;
            }
            catch (Exception failure)
            {
                // A typed refusal answered by the provider itself, reporting no possible effect, leaves the transfer publishable.
                // Lost replies, host checks after the call and untyped failures stay uncertain: the provider may have written.
                if (
                    failure.Data["Ferry.v1.ProviderReply"] is bool
                    && (bool)failure.Data["Ferry.v1.ProviderReply"]
                    && failure.Data["Ferry.v1.Code"] is string
                    && failure.Data["Ferry.v1.Uncertain"] is bool
                    && !(bool)failure.Data["Ferry.v1.Uncertain"]
                )
                {
                    state["phase"] = "ready";
                    save(id, state);
                    throw;
                }
                publicationUncertain = true;
                state["phase"] = "uncertain";
                try
                {
                    save(id, state);
                }
                catch (Exception secondary)
                {
                    var cleanup = failure.Data["Ferry.v1.CleanupErrors"] as System.Data.DataTable;
                    if (cleanup == null)
                    {
                        cleanup = ownedCheckpointCleanup = new System.Data.DataTable("CleanupErrors");
                        foreach (var column in new[] { "Action", "Resource", "Code", "Message" })
                            cleanup.Columns.Add(column, typeof(string));
                    }
                    cleanup.Rows.Add("checkpoint", id.ToString("N"), "IO_ERROR", secondary.Message);
                    failure.Data["Ferry.v1.CleanupErrors"] = cleanup;
                }
                throw;
            }
        }
    }
    throw ferryError("INVALID_REQUEST", "Unknown Ferry host operation.");
}
catch (Exception ex)
{
    oBase64 = "";
    var relevant = ex;
    for (Exception current = ex; current != null; current = current.InnerException)
    {
        relevant = current;
        if (current.Data["Ferry.v1.Code"] is string)
            break;
    }
    bool nativeIo = relevant is System.IO.IOException || relevant is System.IO.InvalidDataException;
    bool nativeMissing =
        relevant is System.IO.FileNotFoundException || relevant is System.IO.DirectoryNotFoundException;
    // Windows: ERROR_FILE_EXISTS (0x80070050) and ERROR_SHARING_VIOLATION (0x80070020). Linux: EEXIST (17) and EAGAIN/EWOULDBLOCK (11).
    bool nativeConflict =
        nativeIo
        && (
            System.Environment.OSVersion.Platform == PlatformID.Win32NT
                && (relevant.HResult == -2147024816 || relevant.HResult == -2147024864)
            || System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                System.Runtime.InteropServices.OSPlatform.Linux
            ) && (relevant.HResult == 17 || relevant.HResult == 11)
        );
    bool uncertain =
        publicationUncertain
        || providerMutationInvoked
            && !(
                relevant.Data["Ferry.v1.Code"] is string
                && relevant.Data["Ferry.v1.Uncertain"] is bool
                && !(bool)relevant.Data["Ferry.v1.Uncertain"]
            )
        || relevant.Data["Ferry.v1.Uncertain"] is bool && (bool)relevant.Data["Ferry.v1.Uncertain"];
    string code = uncertain
        ? (publicationUncertain ? "PUBLICATION_UNCERTAIN" : "OPERATION_UNCERTAIN")
        : relevant.Data["Ferry.v1.Code"] as string
            ?? (
                relevant is UnauthorizedAccessException || relevant is System.Security.SecurityException
                    ? "ACCESS_DENIED"
                : nativeMissing ? "NOT_FOUND"
                : relevant is ArgumentException
                || relevant is InvalidCastException
                || relevant is FormatException
                || relevant is OverflowException
                    ? "INVALID_REQUEST"
                : nativeConflict ? "CONFLICT"
                : nativeIo ? "IO_ERROR"
                : "OPERATION_FAILED"
            );
    var epicorMessage = relevant.Data["Ferry.v1.EpicorMessage"] as string ?? relevant.Message;
    var cleanupErrors = relevant.Data["Ferry.v1.CleanupErrors"] as System.Data.DataTable;
    bool retryable =
        !uncertain && relevant.Data["Ferry.v1.Retryable"] is bool && (bool)relevant.Data["Ferry.v1.Retryable"];
    var message =
        code == "ACCESS_DENIED" ? "You do not have access to this Ferry operation or file."
        : code == "PLUGIN_UNAVAILABLE" ? "The requested storage plugin is unavailable to this user."
        : code == "PUBLICATION_UNCERTAIN"
            ? "Publication result is uncertain. Check the same transfer ID before retrying."
        : epicorMessage;
    oResult = Newtonsoft.Json.JsonConvert.SerializeObject(
        new
        {
            ok = false,
            error = new
            {
                code,
                message,
                context = new { epicorMessage, cleanupErrors },
                retryable,
                uncertain,
            },
        }
    );
}
finally
{
    ownedCheckpointCleanup?.Dispose();
}
