// Ferry typed native Function wrapper. Build embeds the verified core body in-process.
System.Data.DataSet forwardedErrorData = null;
bool bridgeNativeEffectInvoked = false;
bool descriptorRefused = false; // Only this bridge's own descriptor check may answer DESCRIPTOR_CHANGED.
oData = new System.Data.DataSet("FerryData");
oErrorData = new System.Data.DataSet("FerryErrors");
oBase64 = "";
oSuccess = false;
oErrorCode = "";
oErrorMessage = "";
oEpicorMessage = "";
oRetryable = false;
oUncertain = false;
oNextCursor = "";
Func<string, string, Exception> bridgeError = (code, message) =>
{
    var failure = new Ice.BLException(message);
    failure.Data["Ferry.v1.Code"] = code;
    return failure;
};
try
{
    const bool host = __HOST__;
    if (iRequest != null && iRequest.Tables.Contains("Request") && iRequest.Tables["Request"].Rows.Count > 1)
        throw bridgeError("INVALID_REQUEST", "Invalid request: at most one Request row is allowed.");
    Func<string, string> camel = value =>
        value.Length == 0 ? value : char.ToLowerInvariant(value[0]) + value.Substring(1);
    Func<string, string> pascal = value =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value.Substring(1);
    Func<System.Data.DataRow, Newtonsoft.Json.Linq.JObject> rowObject = row =>
    {
        var obj = new Newtonsoft.Json.Linq.JObject();
        foreach (System.Data.DataColumn col in row.Table.Columns)
        {
            string key = camel(col.ColumnName);
            if (obj.Property(key) != null)
                throw bridgeError("INVALID_REQUEST", "Duplicate normalized request field.");
            obj[key] = row.IsNull(col)
                ? Newtonsoft.Json.Linq.JValue.CreateNull()
                : Newtonsoft.Json.Linq.JToken.FromObject(row[col]);
        }
        return obj;
    };
    var collections = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    if (iRequest != null && iRequest.Tables.Contains("CollectionTables"))
    {
        var marker = iRequest.Tables["CollectionTables"];
        if (
            marker.Columns.Count != 1
            || !marker.Columns.Contains("Path")
            || marker.Columns["Path"].DataType != typeof(string)
        )
            throw bridgeError("INVALID_REQUEST", "Invalid collection marker schema.");
        foreach (System.Data.DataRow row in marker.Rows)
        {
            if (row.RowState == System.Data.DataRowState.Deleted || row.IsNull("Path"))
                throw bridgeError("INVALID_REQUEST", "Invalid collection marker row.");
            string path = (string)row["Path"];
            if (
                path == "Request"
                || path == "CollectionTables"
                || !System.Text.RegularExpressions.Regex.IsMatch(
                    path,
                    "^[A-Z][A-Za-z0-9]*(?:__[A-Z][A-Za-z0-9]*)*$"
                )
                || !iRequest.Tables.Contains(path)
                || !collections.Add(path)
            )
                throw bridgeError("INVALID_REQUEST", "Invalid or duplicate collection path.");
        }
        foreach (string path in collections)
        foreach (System.Data.DataTable table in iRequest.Tables)
            if (table.TableName.StartsWith(path + "__", StringComparison.Ordinal))
                throw bridgeError("INVALID_REQUEST", "Collections cannot contain nested tables.");
    }
    if (iRequest != null)
        foreach (System.Data.DataTable table in iRequest.Tables)
        {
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
                    throw bridgeError("INVALID_REQUEST", "Non-scalar request cells are forbidden.");
            foreach (System.Data.DataRow row in table.Rows)
                if (row.RowState == System.Data.DataRowState.Deleted)
                    throw bridgeError("INVALID_REQUEST", "Deleted request rows are forbidden.");
        }
    var bridgeRequest =
        iRequest != null && iRequest.Tables.Contains("Request") && iRequest.Tables["Request"].Rows.Count == 1
            ? rowObject(iRequest.Tables["Request"].Rows[0])
            : new Newtonsoft.Json.Linq.JObject();
    if (iRequest != null)
        foreach (System.Data.DataTable table in iRequest.Tables)
        {
            if (table.TableName == "Request" || table.TableName == "CollectionTables")
                continue;
            var parts = table.TableName.Split(new[] { "__" }, StringSplitOptions.None);
            Newtonsoft.Json.Linq.JObject parent = bridgeRequest;
            for (int index = 0; index < parts.Length - 1; index++)
            {
                var key = camel(parts[index]);
                if (parent.Property(key) != null && !(parent[key] is Newtonsoft.Json.Linq.JObject))
                    throw bridgeError("INVALID_REQUEST", "Conflicting request table path.");
                if (parent.Property(key) == null)
                    parent[key] = new Newtonsoft.Json.Linq.JObject();
                parent = (Newtonsoft.Json.Linq.JObject)parent[key];
            }
            var field = camel(parts[parts.Length - 1]);
            if (parent.Property(field) != null && !(parent[field] is Newtonsoft.Json.Linq.JObject))
                throw bridgeError(
                    "INVALID_REQUEST",
                    "Request table overlaps an existing scalar or collection."
                );
            if (collections.Contains(table.TableName) && parent[field] != null)
                throw bridgeError("INVALID_REQUEST", "Object/collection overlap.");
            if (table.Rows.Count == 1 && !collections.Contains(table.TableName))
            {
                var fields = rowObject(table.Rows[0]);
                var existing = parent[field] as Newtonsoft.Json.Linq.JObject;
                if (existing == null)
                    parent[field] = fields;
                else
                    foreach (var property in fields.Properties())
                    {
                        if (existing.Property(property.Name) != null)
                            throw bridgeError("INVALID_REQUEST", "Duplicate normalized request fact.");
                        existing[property.Name] = property.Value.DeepClone();
                    }
            }
            else
            {
                if (parent.Property(field) != null)
                    throw bridgeError("INVALID_REQUEST", "Object/collection overlap.");
                var values = new Newtonsoft.Json.Linq.JArray();
                foreach (System.Data.DataRow row in table.Rows)
                    values.Add(rowObject(row));
                parent[field] = values;
            }
        }
    var bridgeOperation = iOperation ?? "";
    Newtonsoft.Json.Linq.JObject legacyRequest = bridgeRequest;
    if (
        host
        && (
            bridgeOperation == "plugin.call"
            || bridgeOperation == "stat"
            || bridgeOperation == "read"
            || bridgeOperation == "list"
            || bridgeOperation == "updateMetadata"
            || bridgeOperation == "delete"
        )
    )
    {
        var plugin = bridgeRequest.Value<string>("plugin") ?? "";
        bridgeRequest.Remove("plugin");
        var pluginOperation = bridgeRequest.Value<string>("pluginOperation");
        bridgeRequest.Remove("pluginOperation");
        legacyRequest = new Newtonsoft.Json.Linq.JObject { ["plugin"] = plugin, ["arguments"] = bridgeRequest };
        if (pluginOperation != null)
            legacyRequest["pluginOperation"] = pluginOperation;
    }
    // Descriptor check: a host that reuses a cached descriptor sends its
    // fingerprint. The provider compares it with its current descriptor before running the operation.
    // The host also sends the effect it will classify the operation with, so a cached descriptor cannot relabel it.
    string descriptorCheck = null,
        descriptorEffect = null;
    if (!host && legacyRequest.Property("ferryDescriptorSha256") != null)
    {
        var claimedDescriptor = legacyRequest["ferryDescriptorSha256"];
        descriptorCheck =
            claimedDescriptor.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)claimedDescriptor : "";
        var claimedEffect = legacyRequest["ferryDescriptorEffect"];
        descriptorEffect =
            claimedEffect != null && claimedEffect.Type == Newtonsoft.Json.Linq.JTokenType.String
                ? (string)claimedEffect
                : null;
    }
    if (!host)
    {
        legacyRequest.Remove("ferryDescriptorSha256");
        legacyRequest.Remove("ferryDescriptorEffect");
    }
    Func<Newtonsoft.Json.Linq.JObject, System.Data.DataSet> typedRequest = obj =>
    {
        var dataset = new System.Data.DataSet("FerryRequest");
        var collectionPaths = new System.Collections.Generic.List<string>();
        Action<Newtonsoft.Json.Linq.JObject, string> addObject = null;
        addObject = (current, name) =>
        {
            var table = new System.Data.DataTable(name);
            var values = new System.Collections.Generic.Dictionary<string, object>();
            foreach (var property in current.Properties())
            {
                if (property.Value is Newtonsoft.Json.Linq.JObject)
                {
                    addObject(
                        (Newtonsoft.Json.Linq.JObject)property.Value,
                        name == "Request" ? pascal(property.Name) : name + "__" + pascal(property.Name)
                    );
                    continue;
                }
                if (property.Value is Newtonsoft.Json.Linq.JArray)
                {
                    string path =
                        name == "Request" ? pascal(property.Name) : name + "__" + pascal(property.Name);
                    if (path == "CollectionTables")
                        throw bridgeError("INVALID_REQUEST", "Reserved collection transport field.");
                    var array = (Newtonsoft.Json.Linq.JArray)property.Value;
                    var records = array
                        .Select(item =>
                            item is Newtonsoft.Json.Linq.JObject
                                ? (Newtonsoft.Json.Linq.JObject)item
                                : new Newtonsoft.Json.Linq.JObject { ["value"] = item.DeepClone() }
                        )
                        .ToArray();
                    var collection = dataset.Tables.Add(path);
                    foreach (
                        var collectionColumn in records
                            .SelectMany(item => item.Properties())
                            .Select(p => p.Name)
                            .Distinct(StringComparer.Ordinal)
                    )
                    {
                        var cells = records
                            .Where(item =>
                                item[collectionColumn] != null
                                && item[collectionColumn].Type != Newtonsoft.Json.Linq.JTokenType.Null
                            )
                            .Select(item => item[collectionColumn])
                            .ToArray();
                        if (
                            cells.Any(cell =>
                                cell is Newtonsoft.Json.Linq.JObject || cell is Newtonsoft.Json.Linq.JArray
                            )
                        )
                            throw bridgeError("INVALID_REQUEST", "Collection cells must be scalar.");
                        bool numeric =
                            cells.Length > 0
                            && cells.All(cell =>
                                cell.Type == Newtonsoft.Json.Linq.JTokenType.Integer
                                || cell.Type == Newtonsoft.Json.Linq.JTokenType.Float
                            );
                        if (cells.Select(cell => cell.Type).Distinct().Count() > 1 && !numeric)
                            throw bridgeError(
                                "INVALID_REQUEST",
                                "Mixed collection scalar types require discriminated fields."
                            );
                        Type collectionType =
                            cells.Length > 0
                            && cells.All(cell => cell.Type == Newtonsoft.Json.Linq.JTokenType.Boolean)
                                ? typeof(bool)
                            : cells.Length > 0
                            && cells.All(cell => cell.Type == Newtonsoft.Json.Linq.JTokenType.Integer)
                                ? typeof(long)
                            : numeric ? typeof(double)
                            : typeof(string);
                        if (
                            collectionType == typeof(double)
                            && cells.Any(cell =>
                                cell.Type == Newtonsoft.Json.Linq.JTokenType.Integer
                                && ((long)cell > 9007199254740991L || (long)cell < -9007199254740991L)
                            )
                        )
                            throw bridgeError(
                                "INVALID_REQUEST",
                                "Mixed numeric collection cannot preserve this Int64; use a lossless string field."
                            );
                        collection.Columns.Add(pascal(collectionColumn), collectionType);
                    }
                    foreach (var item in records)
                    {
                        var collectionRow = collection.NewRow();
                        foreach (var cell in item.Properties())
                        {
                            if (
                                cell.Value is Newtonsoft.Json.Linq.JObject
                                || cell.Value is Newtonsoft.Json.Linq.JArray
                            )
                                throw bridgeError("INVALID_REQUEST", "Collection cells must be scalar.");
                            var collectionType = collection.Columns[pascal(cell.Name)].DataType;
                            collectionRow[pascal(cell.Name)] =
                                cell.Value.Type == Newtonsoft.Json.Linq.JTokenType.Null ? (object)DBNull.Value
                                : collectionType == typeof(bool) ? (object)(bool)cell.Value
                                : collectionType == typeof(long) ? (object)(long)cell.Value
                                : collectionType == typeof(double) ? (object)(double)cell.Value
                                : (object)(string)cell.Value;
                        }
                        collection.Rows.Add(collectionRow);
                    }
                    collectionPaths.Add(path);
                    continue;
                }
                var token = property.Value;
                var type =
                    token.Type == Newtonsoft.Json.Linq.JTokenType.Boolean ? typeof(bool)
                    : token.Type == Newtonsoft.Json.Linq.JTokenType.Integer ? typeof(long)
                    : token.Type == Newtonsoft.Json.Linq.JTokenType.Float ? typeof(double)
                    : typeof(string);
                var column = pascal(property.Name);
                table.Columns.Add(column, type);
                values[column] =
                    token.Type == Newtonsoft.Json.Linq.JTokenType.Null ? (object)DBNull.Value
                    : type == typeof(bool) ? (object)(bool)token
                    : type == typeof(long) ? (object)(long)token
                    : type == typeof(double) ? (object)(double)token
                    : (object)(string)token;
            }
            var row = table.NewRow();
            foreach (var pair in values)
                row[pair.Key] = pair.Value;
            table.Rows.Add(row);
            dataset.Tables.Add(table);
        };
        addObject(obj, "Request");
        if (collectionPaths.Count > 0)
        {
            var markers = dataset.Tables.Add("CollectionTables");
            markers.Columns.Add("Path", typeof(string));
            foreach (var path in collectionPaths)
                markers.Rows.Add(path);
        }
        return dataset;
    };
    Func<System.Data.DataRow, Newtonsoft.Json.Linq.JObject> decodeRow = row =>
    {
        var obj = new Newtonsoft.Json.Linq.JObject();
        foreach (System.Data.DataColumn column in row.Table.Columns)
        {
            var parts = column.ColumnName.Split(new[] { "__" }, StringSplitOptions.None);
            var parent = obj;
            for (int index = 0; index < parts.Length - 1; index++)
            {
                var key = camel(parts[index]);
                if (parent.Property(key) != null && !(parent[key] is Newtonsoft.Json.Linq.JObject))
                    throw bridgeError("INTEGRITY", "Conflicting provider field path.");
                if (parent.Property(key) == null)
                    parent[key] = new Newtonsoft.Json.Linq.JObject();
                parent = (Newtonsoft.Json.Linq.JObject)parent[key];
            }
            string field = camel(parts[parts.Length - 1]);
            if (parent.Property(field) != null)
                throw bridgeError("INTEGRITY", "Duplicate normalized provider field.");
            parent[field] = row.IsNull(column)
                ? Newtonsoft.Json.Linq.JValue.CreateNull()
                : Newtonsoft.Json.Linq.JToken.FromObject(row[column]);
        }
        return obj;
    };
    Func<System.Data.DataSet, string, string, Newtonsoft.Json.Linq.JObject> decodeData = (
        dataset,
        requestedOperation,
        cursor
    ) =>
    {
        if (dataset == null)
            throw bridgeError("INTEGRITY", "Plugin returned no native result dataset.");
        foreach (System.Data.DataTable checkedTable in dataset.Tables)
        {
            if (
                checkedTable
                    .Columns.Cast<System.Data.DataColumn>()
                    .Any(column =>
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
            )
                throw bridgeError("INTEGRITY", "Provider result cells must be scalar.");
            if (
                checkedTable
                    .Rows.Cast<System.Data.DataRow>()
                    .Any(row => row.RowState == System.Data.DataRowState.Deleted)
            )
                throw bridgeError("INTEGRITY", "Deleted provider result rows are invalid.");
        }
        if (dataset.Tables.Contains("Result") && dataset.Tables["Result"].Rows.Count > 1)
            throw bridgeError("INTEGRITY", "Multiple singular provider result rows.");
        var obj =
            dataset.Tables.Contains("Result") && dataset.Tables["Result"].Rows.Count > 0
                ? decodeRow(dataset.Tables["Result"].Rows[0])
                : new Newtonsoft.Json.Linq.JObject();
        foreach (System.Data.DataTable table in dataset.Tables)
        {
            if (table.TableName == "Result")
                continue;
            if (table.TableName == "Files")
            {
                var files = new Newtonsoft.Json.Linq.JArray();
                foreach (System.Data.DataRow row in table.Rows)
                    files.Add(decodeRow(row));
                string filesKey =
                    requestedOperation == "stat" || requestedOperation == "updateMetadata" ? "file" : "files";
                if (obj.Property(filesKey) != null)
                    throw bridgeError("INTEGRITY", "Provider Files table overlaps an existing result field.");
                if (requestedOperation == "stat" || requestedOperation == "updateMetadata")
                {
                    if (files.Count > 1)
                        throw bridgeError("INTEGRITY", "Multiple singular provider file rows.");
                    if (files.Count > 0)
                        obj["file"] = files[0];
                }
                else
                    obj["files"] = files;
                continue;
            }
            if (table.TableName == "EnumValues" || table.TableName == "CapabilityValues")
            {
                var key = table.TableName == "EnumValues" ? "enums" : "capabilities";
                if (obj.Property(key) != null && !(obj[key] is Newtonsoft.Json.Linq.JObject))
                    throw bridgeError("INTEGRITY", "Provider values table overlaps a scalar result field.");
                if (obj.Property(key) == null)
                    obj[key] = new Newtonsoft.Json.Linq.JObject();
                foreach (System.Data.DataRow row in table.Rows)
                {
                    var field = Convert.ToString(row["Field"]);
                    var parent = (Newtonsoft.Json.Linq.JObject)obj[key];
                    if (parent.Property(field) != null && !(parent[field] is Newtonsoft.Json.Linq.JArray))
                        throw bridgeError(
                            "INTEGRITY",
                            "Provider value collection overlaps an existing result field."
                        );
                    if (parent.Property(field) == null)
                        parent[field] = new Newtonsoft.Json.Linq.JArray();
                    ((Newtonsoft.Json.Linq.JArray)parent[field]).Add(
                        row.IsNull("Value")
                            ? Newtonsoft.Json.Linq.JValue.CreateNull()
                            : Newtonsoft.Json.Linq.JToken.FromObject(row["Value"])
                    );
                }
                continue;
            }
            var array = new Newtonsoft.Json.Linq.JArray();
            foreach (System.Data.DataRow row in table.Rows)
                array.Add(
                    table.Columns.Count == 1 && table.Columns.Contains("Value")
                        ? row.IsNull("Value")
                            ? Newtonsoft.Json.Linq.JValue.CreateNull()
                            : Newtonsoft.Json.Linq.JToken.FromObject(row["Value"])
                        : decodeRow(row)
                );
            var path = table.TableName.Split(new[] { "__" }, StringSplitOptions.None);
            var destination = obj;
            for (int index = 0; index < path.Length - 1; index++)
            {
                var key = camel(path[index]);
                if (destination.Property(key) != null && !(destination[key] is Newtonsoft.Json.Linq.JObject))
                    throw bridgeError("INTEGRITY", "Conflicting provider result table path.");
                if (destination.Property(key) == null)
                    destination[key] = new Newtonsoft.Json.Linq.JObject();
                destination = (Newtonsoft.Json.Linq.JObject)destination[key];
            }
            string destinationField = camel(path[path.Length - 1]);
            if (destination.Property(destinationField) != null)
                throw bridgeError("INTEGRITY", "Provider result table overlaps an existing result field.");
            destination[destinationField] = array;
        }
        if (requestedOperation == "list" || cursor.Length != 0 || obj.Property("pageComplete") != null)
            obj["nextCursor"] =
                cursor.Length == 0
                    ? Newtonsoft.Json.Linq.JValue.CreateNull()
                    : new Newtonsoft.Json.Linq.JValue(cursor);
        return obj;
    };
    System.Data.DataSet nativeCapabilities = null;
    string coreResult = "",
        coreOutputBase64 = "";
    string coreOperation = bridgeOperation,
        coreArguments = legacyRequest.ToString(Newtonsoft.Json.Formatting.None);
    string coreInputBase64 = iBase64 ?? "";
    Action runCore = () =>
    {
        __CORE_BODY__
    };
    // The provider's published descriptor: its own describe reply plus the build's projected fields.
    Action<Newtonsoft.Json.Linq.JObject> projectDescriptor = descriptor =>
    {
        /*__DESCRIPTOR_PROJECTION__*/
    };
    Func<Newtonsoft.Json.Linq.JObject, string> descriptorFingerprint = descriptor =>
    {
        using (var digest = System.Security.Cryptography.SHA256.Create())
            return BitConverter
                .ToString(
                    digest.ComputeHash(
                        System.Text.Encoding.UTF8.GetBytes(descriptor.ToString(Newtonsoft.Json.Formatting.None))
                    )
                )
                .Replace("-", "")
                .ToLowerInvariant();
    };
    Func<string, Newtonsoft.Json.Linq.JObject> parseCoreResult = text =>
    {
        using (var reader = new System.IO.StringReader(text))
        using (
            var json = new Newtonsoft.Json.JsonTextReader(reader)
            {
                DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
            }
        )
            return Newtonsoft.Json.Linq.JObject.Load(json);
    };
    if (descriptorCheck != null && bridgeOperation != "describe")
    {
        // In-process describe: no native effect, no nested Call. A mismatch refuses before the operation runs.
        string requestedOperation = coreOperation,
            requestedArguments = coreArguments,
            requestedInput = coreInputBase64;
        coreOperation = "describe";
        coreArguments = "{}";
        coreInputBase64 = "";
        runCore();
        var currentDescriptor = parseCoreResult(coreResult);
        projectDescriptor(currentDescriptor);
        bool descriptorMatches = descriptorFingerprint(currentDescriptor) == descriptorCheck;
        // The declared effect of this operation, as the host reads it: one declaration, or "" when there is none.
        var listedOperations = currentDescriptor["operations"] as Newtonsoft.Json.Linq.JArray;
        var declaredEffects = (
            currentDescriptor["operationEffects"] as Newtonsoft.Json.Linq.JArray
            ?? new Newtonsoft.Json.Linq.JArray()
        )
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .Where(row => row.Value<string>("operation") == requestedOperation)
            .ToArray();
        string currentEffect =
            declaredEffects.Length == 1 ? declaredEffects[0].Value<string>("effect") ?? ""
            : declaredEffects.Length == 0 ? ""
            : null;
        descriptorMatches =
            descriptorMatches
            && listedOperations != null
            && listedOperations.Any(item => (string)item == requestedOperation)
            && descriptorEffect != null
            && currentEffect == descriptorEffect;
        coreResult = "";
        coreOutputBase64 = "";
        nativeCapabilities = null;
        coreOperation = requestedOperation;
        coreArguments = requestedArguments;
        coreInputBase64 = requestedInput;
        if (!descriptorMatches)
        {
            descriptorRefused = true;
            throw bridgeError(
                "DESCRIPTOR_CHANGED",
                "This provider's descriptor changed; describe it again before calling it."
            );
        }
    }
    Action<System.Data.DataSet> acknowledgeDescriptor = data =>
    {
        if (descriptorCheck == null || bridgeOperation == "describe")
            return;
        // The operation has already run here, so a collision is reported as an uncertain outcome.
        if (data.Tables.Contains("FerryDescriptorCheck"))
        {
            bridgeNativeEffectInvoked = true;
            throw bridgeError("INTEGRITY", "Reserved descriptor acknowledgement table.");
        }
        var acknowledgement = data.Tables.Add("FerryDescriptorCheck");
        acknowledgement.Columns.Add("Sha256", typeof(string));
        acknowledgement.Rows.Add(descriptorCheck);
    };
    runCore();
    if (nativeCapabilities != null)
    {
        acknowledgeDescriptor(nativeCapabilities);
        oData = nativeCapabilities;
        oSuccess = true;
        return;
    }
    var raw = parseCoreResult(coreResult);
    Newtonsoft.Json.Linq.JToken decodedValue = raw;
    if (host)
    {
        if (raw.Value<bool?>("ok") != true)
        {
            var error = raw["error"] as Newtonsoft.Json.Linq.JObject;
            oErrorCode = error == null ? "FERRY_ERROR" : error.Value<string>("code") ?? "FERRY_ERROR";
            oErrorMessage =
                error == null
                    ? "Ferry request failed."
                    : error.Value<string>("message") ?? "Ferry request failed.";
            oRetryable = error != null && error.Value<bool?>("retryable") == true;
            oUncertain = error != null && error.Value<bool?>("uncertain") == true;
            oEpicorMessage = (error?["context"] as Newtonsoft.Json.Linq.JObject)?.Value<string>("epicorMessage")
                ?? "";
            if (forwardedErrorData != null)
                oErrorData = forwardedErrorData.Copy();
            var cleanup = error?["context"]?["cleanupErrors"] as Newtonsoft.Json.Linq.JArray;
            if (cleanup != null && cleanup.Count > 0 && !oErrorData.Tables.Contains("CleanupErrors"))
            {
                var table = new System.Data.DataTable("CleanupErrors");
                foreach (var column in new[] { "Action", "Resource", "Code", "Message" })
                    table.Columns.Add(column, typeof(string));
                foreach (var record in cleanup.OfType<Newtonsoft.Json.Linq.JObject>())
                    table.Rows.Add(
                        record.Value<string>("Action") ?? "",
                        record.Value<string>("Resource") ?? "",
                        record.Value<string>("Code") ?? "",
                        record.Value<string>("Message") ?? ""
                    );
                oErrorData.Tables.Add(table);
            }
            return;
        }
        decodedValue = raw["value"] ?? Newtonsoft.Json.Linq.JValue.CreateNull();
    }
    if (decodedValue is Newtonsoft.Json.Linq.JObject)
    {
        var publicValue = (Newtonsoft.Json.Linq.JObject)decodedValue;
        if (!host && bridgeOperation == "describe")
        {
            projectDescriptor(publicValue);
            publicValue["descriptorSha256"] = descriptorFingerprint(publicValue);
        }
        publicValue.Remove("stateHash");
        // hashWords and hashTail are fields an older build wrote; they are not part of the public state.
        publicValue.Remove("hashWords");
        publicValue.Remove("hashTail");
        if (publicValue.Value<string>("protocol") == "ferry/1")
            publicValue["protocol"] = "ferry/2";
    }
    oBase64 = coreOutputBase64;
    if (decodedValue is Newtonsoft.Json.Linq.JObject)
        oNextCursor = ((Newtonsoft.Json.Linq.JObject)decodedValue).Value<string>("nextCursor") ?? "";

    Func<string, Newtonsoft.Json.Linq.JToken, object> typedValue = (name, token) =>
    {
        if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null)
            return DBNull.Value;
        if (name == "ByteLength" || name == "Offset" || name == "BytesRead")
            return Convert.ToInt64((string)token, System.Globalization.CultureInfo.InvariantCulture);
        if (
            name == "CreatedAt"
            || name == "ModifiedAt"
            || name == "Provider__PublishedAt"
            || name == "Provider__MetadataUpdatedAt"
        )
            return DateTime.Parse(
                (string)token,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind
            );
        if (token.Type == Newtonsoft.Json.Linq.JTokenType.Date)
            return (DateTime)token;
        if (token.Type == Newtonsoft.Json.Linq.JTokenType.Boolean)
            return (bool)token;
        if (token.Type == Newtonsoft.Json.Linq.JTokenType.Integer)
            return (long)token;
        if (token.Type == Newtonsoft.Json.Linq.JTokenType.Float)
            return (double)token;
        return (string)token;
    };
    Func<string, Type> commonType = name =>
        name == "ByteLength" || name == "Offset" || name == "BytesRead" ? typeof(long)
        : name == "CreatedAt"
        || name == "ModifiedAt"
        || name == "Provider__PublishedAt"
        || name == "Provider__MetadataUpdatedAt"
            ? typeof(DateTime)
        : typeof(string);
    Action<
        Newtonsoft.Json.Linq.JToken,
        string,
        System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken>
    > flatten = null;
    flatten = (token, prefix, cells) =>
    {
        if (token is Newtonsoft.Json.Linq.JObject)
        {
            foreach (var property in ((Newtonsoft.Json.Linq.JObject)token).Properties())
            {
                if (property.Value is Newtonsoft.Json.Linq.JArray)
                    continue;
                flatten(
                    property.Value,
                    prefix.Length == 0 ? pascal(property.Name) : prefix + "__" + pascal(property.Name),
                    cells
                );
            }
        }
        else if (prefix.Length > 0)
        {
            if (cells.ContainsKey(prefix))
                throw bridgeError("INTEGRITY", "Duplicate normalized output field.");
            cells[prefix] = token;
        }
    };
    Action<string, System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken>, bool> addTable = (
        tableName,
        items,
        files
    ) =>
    {
        var table = new System.Data.DataTable(tableName);
        if (files)
        {
            foreach (
                var pair in new[]
                {
                    Tuple.Create("Kind", typeof(string)),
                    Tuple.Create("FileName", typeof(string)),
                    Tuple.Create("ContentType", typeof(string)),
                    Tuple.Create("ByteLength", typeof(long)),
                    Tuple.Create("Revision", typeof(string)),
                    Tuple.Create("CreatedAt", typeof(DateTime)),
                    Tuple.Create("ModifiedAt", typeof(DateTime)),
                    Tuple.Create("CreatedBy", typeof(string)),
                    Tuple.Create("ModifiedBy", typeof(string)),
                }
            )
                table.Columns.Add(pair.Item1, pair.Item2);
        }
        var flattened = new System.Collections.Generic.List<System.Collections.Generic.Dictionary<
            string,
            Newtonsoft.Json.Linq.JToken
        >>();
        foreach (var item in items)
        {
            var cells = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken>(
                StringComparer.Ordinal
            );
            if (item is Newtonsoft.Json.Linq.JObject)
                flatten(item, "", cells);
            else
                cells["Value"] = item;
            flattened.Add(cells);
        }
        foreach (var key in flattened.SelectMany(row => row.Keys).Distinct(StringComparer.Ordinal))
        {
            if (table.Columns.Contains(key))
                continue;
            var tokens = flattened
                .Where(row => row.ContainsKey(key))
                .Select(row => row[key])
                .Where(cell => cell != null && cell.Type != Newtonsoft.Json.Linq.JTokenType.Null)
                .ToArray();
            var token = tokens.FirstOrDefault();
            bool numeric =
                tokens.Length > 0
                && tokens.All(cell =>
                    cell.Type == Newtonsoft.Json.Linq.JTokenType.Integer
                    || cell.Type == Newtonsoft.Json.Linq.JTokenType.Float
                );
            if (tokens.Select(cell => cell.Type).Distinct().Count() > 1 && !numeric)
                throw bridgeError(
                    "INTEGRITY",
                    "Mixed output scalar types require discriminated fields: " + tableName + "." + key
                );
            var dataType =
                files && commonType(key) != typeof(string) ? commonType(key)
                : token != null && token.Type == Newtonsoft.Json.Linq.JTokenType.Boolean ? typeof(bool)
                : numeric && tokens.Any(cell => cell.Type == Newtonsoft.Json.Linq.JTokenType.Float)
                    ? typeof(double)
                : token != null && token.Type == Newtonsoft.Json.Linq.JTokenType.Integer ? typeof(long)
                : token != null && token.Type == Newtonsoft.Json.Linq.JTokenType.Float ? typeof(double)
                : token != null && token.Type == Newtonsoft.Json.Linq.JTokenType.Date ? typeof(DateTime)
                : typeof(string);
            if (
                dataType == typeof(double)
                && tokens.Any(cell =>
                    cell.Type == Newtonsoft.Json.Linq.JTokenType.Integer
                    && ((long)cell > 9007199254740991L || (long)cell < -9007199254740991L)
                )
            )
                throw bridgeError(
                    "INTEGRITY",
                    "Mixed output numeric column cannot preserve Int64; use a lossless string field."
                );
            table.Columns.Add(key, dataType);
        }
        foreach (System.Data.DataColumn column in table.Columns)
            if (column.DataType == typeof(DateTime))
            {
                var dates = flattened
                    .Where(row =>
                        row.ContainsKey(column.ColumnName)
                        && row[column.ColumnName] != null
                        && row[column.ColumnName].Type != Newtonsoft.Json.Linq.JTokenType.Null
                    )
                    .Select(row => (DateTime)typedValue(column.ColumnName, row[column.ColumnName]))
                    .ToArray();
                column.DateTimeMode =
                    dates.Length > 0 && dates.All(date => date.Kind == DateTimeKind.Utc)
                        ? System.Data.DataSetDateTime.Utc
                        : System.Data.DataSetDateTime.Unspecified;
            }
        foreach (var cells in flattened)
        {
            var row = table.NewRow();
            foreach (var cell in cells)
                row[cell.Key] = typedValue(cell.Key, cell.Value);
            table.Rows.Add(row);
        }
        oData.Tables.Add(table);
    };

    var descriptorRows = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken>();
    var descriptorTables = new System.Collections.Generic.Dictionary<
        string,
        System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken>
    >(StringComparer.Ordinal);
    Action<string, Newtonsoft.Json.Linq.JObject> descriptorRow = (name, row) =>
    {
        if (!descriptorTables.ContainsKey(name))
            descriptorTables[name] = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken>();
        descriptorTables[name].Add(row);
    };
    Action<Newtonsoft.Json.Linq.JObject, string> collectDescriptor = (descriptor, pluginId) =>
    {
        var copy = (Newtonsoft.Json.Linq.JObject)descriptor.DeepClone();
        if (pluginId.Length > 0)
            copy["pluginId"] = pluginId;
        descriptorRows.Add(copy);
        foreach (
            var field in new[]
            {
                "operations",
                "operationEffects",
                "locationFields",
                "metadataFields",
                "ioOperations",
                "ioPolicies",
                "ioConditions",
                "ioMetadata",
                "ioRelations",
            }
        )
        {
            var array = descriptor[field] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
            if (!descriptorTables.ContainsKey(pascal(field)))
                descriptorTables[pascal(field)] =
                    new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken>();
            foreach (var item in array)
            {
                var row =
                    item is Newtonsoft.Json.Linq.JObject
                        ? (Newtonsoft.Json.Linq.JObject)item.DeepClone()
                        : new Newtonsoft.Json.Linq.JObject { ["value"] = item.DeepClone() };
                if (pluginId.Length > 0)
                    row["pluginId"] = pluginId;
                descriptorRow(pascal(field), row);
            }
        }
        foreach (
            var group in new[]
            {
                Tuple.Create("enums", "EnumValues"),
                Tuple.Create("capabilities", "CapabilityValues"),
            }
        )
        {
            if (!descriptorTables.ContainsKey(group.Item2))
                descriptorTables[group.Item2] =
                    new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken>();
            var obj = descriptor[group.Item1] as Newtonsoft.Json.Linq.JObject;
            if (obj == null)
                continue;
            foreach (var field in obj.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
            foreach (var item in (Newtonsoft.Json.Linq.JArray)field.Value)
            {
                var row = new Newtonsoft.Json.Linq.JObject
                {
                    ["field"] = field.Name,
                    ["value"] = item.DeepClone(),
                };
                if (pluginId.Length > 0)
                    row["pluginId"] = pluginId;
                descriptorRow(group.Item2, row);
            }
        }
    };

    if (bridgeOperation == "list")
    {
        var listing = decodedValue as Newtonsoft.Json.Linq.JObject;
        var array = listing?["files"] as Newtonsoft.Json.Linq.JArray;
        if (array == null)
            throw bridgeError("INTEGRITY", "Listing returned no file rows.");
        addTable("Files", array.Cast<Newtonsoft.Json.Linq.JToken>().ToList(), true);
        // Page facts such as incomplete, omittedEntries and incompleteReason travel in the
        // singular Result row; the cursor travels separately as oNextCursor.
        var listingFacts = (Newtonsoft.Json.Linq.JObject)listing.DeepClone();
        listingFacts.Remove("files");
        listingFacts.Remove("nextCursor");
        if (listingFacts.HasValues)
            addTable(
                "Result",
                new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken> { listingFacts },
                false
            );
    }
    else if (
        bridgeOperation == "stat"
        || (
            decodedValue is Newtonsoft.Json.Linq.JObject
            && ((Newtonsoft.Json.Linq.JObject)decodedValue)["file"] is Newtonsoft.Json.Linq.JObject
        )
    )
    {
        var obj = decodedValue as Newtonsoft.Json.Linq.JObject;
        var file = obj?["file"];
        addTable(
            "Files",
            file == null || file.Type == Newtonsoft.Json.Linq.JTokenType.Null
                ? new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken>()
                : new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken> { file },
            true
        );
        var facts =
            obj == null ? new Newtonsoft.Json.Linq.JObject() : (Newtonsoft.Json.Linq.JObject)obj.DeepClone();
        facts.Remove("file");
        if (facts.HasValues)
            addTable(
                "Result",
                new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken> { facts },
                false
            );
    }
    else if (
        decodedValue is Newtonsoft.Json.Linq.JObject
        && ((Newtonsoft.Json.Linq.JObject)decodedValue)["plugins"] is Newtonsoft.Json.Linq.JObject
    )
    {
        var obj = (Newtonsoft.Json.Linq.JObject)decodedValue;
        foreach (var plugin in ((Newtonsoft.Json.Linq.JObject)obj["plugins"]).Properties())
            if (plugin.Value is Newtonsoft.Json.Linq.JObject)
                collectDescriptor((Newtonsoft.Json.Linq.JObject)plugin.Value, plugin.Name);
        addTable("Plugins", descriptorRows, false);
        foreach (var table in descriptorTables)
            addTable(table.Key, table.Value, false);
        if (obj["errors"] is Newtonsoft.Json.Linq.JArray)
        {
            addTable(
                "DiscoveryErrors",
                ((Newtonsoft.Json.Linq.JArray)obj["errors"]).Cast<Newtonsoft.Json.Linq.JToken>().ToList(),
                false
            );
            var errors = oData.Tables["DiscoveryErrors"];
            oData.Tables.Remove(errors);
            oErrorData.Tables.Add(errors);
        }
        var discoveryFacts = new Newtonsoft.Json.Linq.JObject { ["protocol"] = "ferry/2" };
        foreach (var discoveryField in new[] { "ioContractVersion", "release", "generation" })
            if (obj[discoveryField] != null)
                discoveryFacts[discoveryField] = obj[discoveryField].DeepClone();
        addTable(
            "Result",
            new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken> { discoveryFacts },
            false
        );
    }
    else if (
        decodedValue is Newtonsoft.Json.Linq.JObject
        && ((Newtonsoft.Json.Linq.JObject)decodedValue)["contractVersion"] != null
        && ((Newtonsoft.Json.Linq.JObject)decodedValue)["operations"] is Newtonsoft.Json.Linq.JArray
    )
    {
        collectDescriptor((Newtonsoft.Json.Linq.JObject)decodedValue, "");
        addTable("Result", descriptorRows, false);
        foreach (var table in descriptorTables)
            addTable(table.Key, table.Value, false);
    }
    else if (decodedValue is Newtonsoft.Json.Linq.JObject)
    {
        var obj = (Newtonsoft.Json.Linq.JObject)decodedValue;
        Action<Newtonsoft.Json.Linq.JObject, string> collectArrays = null;
        collectArrays = (parent, prefix) =>
        {
            foreach (var property in parent.Properties())
            {
                var path = prefix.Length == 0 ? pascal(property.Name) : prefix + "__" + pascal(property.Name);
                if (property.Value is Newtonsoft.Json.Linq.JArray)
                {
                    var items = ((Newtonsoft.Json.Linq.JArray)property.Value)
                        .Cast<Newtonsoft.Json.Linq.JToken>()
                        .ToList();
                    if (property.Name == "metadataOutcomes")
                        items = items
                            .Select(item =>
                            {
                                var outcome = item as Newtonsoft.Json.Linq.JObject;
                                if (outcome == null || outcome.Property("observedValue") == null)
                                    return item;
                                var tagged = (Newtonsoft.Json.Linq.JObject)outcome.DeepClone();
                                var observed = tagged["observedValue"];
                                tagged.Remove("observedValue");
                                string valueType =
                                    observed.Type == Newtonsoft.Json.Linq.JTokenType.Null ? "null"
                                    : observed.Type == Newtonsoft.Json.Linq.JTokenType.Boolean ? "boolean"
                                    : observed.Type == Newtonsoft.Json.Linq.JTokenType.Integer
                                    || observed.Type == Newtonsoft.Json.Linq.JTokenType.Float
                                        ? "number"
                                    : "string";
                                tagged["valueType"] = valueType;
                                if (valueType != "null")
                                    tagged[valueType + "Value"] = observed.DeepClone();
                                return (Newtonsoft.Json.Linq.JToken)tagged;
                            })
                            .ToList();
                    if (property.Name == "differences")
                        items = items
                            .Select(item =>
                            {
                                var difference = item as Newtonsoft.Json.Linq.JObject;
                                if (difference == null)
                                    return item;
                                var tagged = (Newtonsoft.Json.Linq.JObject)difference.DeepClone();
                                foreach (string field in new[] { "expected", "actual" })
                                    if (tagged.Property(field) != null)
                                    {
                                        var cell = tagged[field];
                                        tagged.Remove(field);
                                        string kind =
                                            cell.Type == Newtonsoft.Json.Linq.JTokenType.Null ? "null"
                                            : cell.Type == Newtonsoft.Json.Linq.JTokenType.Boolean ? "boolean"
                                            : cell.Type == Newtonsoft.Json.Linq.JTokenType.Integer
                                            || cell.Type == Newtonsoft.Json.Linq.JTokenType.Float
                                                ? "number"
                                            : cell.Type == Newtonsoft.Json.Linq.JTokenType.String ? "string"
                                            : "json";
                                        tagged[field + "ValueType"] = kind;
                                        if (kind != "null")
                                            tagged[field + pascal(kind) + "Value"] =
                                                kind == "json"
                                                    ? new Newtonsoft.Json.Linq.JValue(
                                                        cell.ToString(Newtonsoft.Json.Formatting.None)
                                                    )
                                                    : cell.DeepClone();
                                    }
                                return (Newtonsoft.Json.Linq.JToken)tagged;
                            })
                            .ToList();
                    addTable(path, items, false);
                }
                else if (property.Value is Newtonsoft.Json.Linq.JObject)
                    collectArrays((Newtonsoft.Json.Linq.JObject)property.Value, path);
            }
        };
        collectArrays(obj, "");
        var scalars = (Newtonsoft.Json.Linq.JObject)obj.DeepClone();
        scalars.Remove("nextCursor");
        if (scalars.HasValues)
            addTable(
                "Result",
                new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken> { scalars },
                false
            );
    }
    else if (decodedValue != null && decodedValue.Type != Newtonsoft.Json.Linq.JTokenType.Null)
        addTable(
            "Result",
            new System.Collections.Generic.List<Newtonsoft.Json.Linq.JToken> { decodedValue },
            false
        );
    acknowledgeDescriptor(oData);
    oSuccess = true;
}
catch (Exception ex)
{
    oData.Reset();
    oErrorData.Reset();
    oBase64 = "";
    oSuccess = false;
    Exception classified = ex;
    string explicitCode = null;
    for (Exception current = ex; current != null; current = current.InnerException)
    {
        classified = current;
        explicitCode = current.Data["Ferry.v1.Code"] as string;
        if (explicitCode != null)
            break;
    }
    // A relayed DESCRIPTOR_CHANGED (from a nested call) must not look like this provider's own pre-run refusal.
    if (explicitCode == "DESCRIPTOR_CHANGED" && !descriptorRefused)
        explicitCode = "OPERATION_FAILED";
    bool nativeIo = classified is System.IO.IOException || classified is System.IO.InvalidDataException;
    bool nativeMissing =
        classified is System.IO.FileNotFoundException || classified is System.IO.DirectoryNotFoundException;
    // Windows: ERROR_FILE_EXISTS (0x80070050) and ERROR_SHARING_VIOLATION (0x80070020). Linux: EEXIST (17) and EAGAIN/EWOULDBLOCK (11).
    bool nativeConflict =
        nativeIo
        && (
            System.Environment.OSVersion.Platform == PlatformID.Win32NT
                && (classified.HResult == -2147024816 || classified.HResult == -2147024864)
            || System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                System.Runtime.InteropServices.OSPlatform.Linux
            ) && (classified.HResult == 17 || classified.HResult == 11)
        );
    oUncertain =
        bridgeNativeEffectInvoked
        || (explicitCode == "PUBLICATION_UNCERTAIN" || explicitCode == "OPERATION_UNCERTAIN")
        || classified.Data["Ferry.v1.Uncertain"] is bool && (bool)classified.Data["Ferry.v1.Uncertain"];
    oErrorCode = oUncertain
        ? (
            bridgeNativeEffectInvoked || explicitCode == "OPERATION_UNCERTAIN"
                ? "OPERATION_UNCERTAIN"
                : "PUBLICATION_UNCERTAIN"
        )
        : explicitCode
            ?? (
                classified is UnauthorizedAccessException || classified is System.Security.SecurityException
                    ? "ACCESS_DENIED"
                : nativeMissing ? "NOT_FOUND"
                : classified is ArgumentException
                || classified is InvalidCastException
                || classified is FormatException
                || classified is OverflowException
                    ? "INVALID_REQUEST"
                : nativeConflict ? "CONFLICT"
                : nativeIo ? "IO_ERROR"
                : "OPERATION_FAILED"
            );
    var message = classified.Message;
    oErrorMessage =
        oErrorCode == "ACCESS_DENIED" ? "You do not have access to this Ferry operation or file." : message;
    oEpicorMessage = classified.Data["Ferry.v1.EpicorMessage"] as string ?? message;
    oRetryable =
        !oUncertain
        && classified.Data["Ferry.v1.Retryable"] is bool
        && (bool)classified.Data["Ferry.v1.Retryable"];
    if (classified.Data["Ferry.v1.ErrorData"] is System.Data.DataSet typedErrors)
    {
        bool scalarErrors = typedErrors
            .Tables.Cast<System.Data.DataTable>()
            .All(table =>
                table
                    .Columns.Cast<System.Data.DataColumn>()
                    .All(column =>
                        new[]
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
            );
        if (scalarErrors)
            foreach (System.Data.DataTable table in typedErrors.Tables)
                oErrorData.Tables.Add(table.Copy());
        else
        {
            if (!oUncertain)
                oErrorCode = "INTEGRITY";
            oErrorMessage = "Native error records contain unsupported non-scalar cells.";
            oRetryable = false;
        }
    }
    if (classified.Data["Ferry.v1.CallDetails"] is System.Data.DataTable callDetails)
        if (!oErrorData.Tables.Contains(callDetails.TableName))
            oErrorData.Tables.Add(callDetails.Copy());
    if (
        !oErrorData.Tables.Contains("CleanupErrors")
        && classified.Data["Ferry.v1.CleanupErrors"] is System.Data.DataTable
    )
    {
        var cleanup = new System.Data.DataTable("CleanupErrors");
        foreach (var column in new[] { "Action", "Resource", "Code", "Message" })
            cleanup.Columns.Add(column, typeof(string));
        foreach (
            System.Data.DataRow record in (
                (System.Data.DataTable)classified.Data["Ferry.v1.CleanupErrors"]
            ).Rows
        )
            cleanup.Rows.Add(
                cleanup
                    .Columns.Cast<System.Data.DataColumn>()
                    .Select(column =>
                        record.Table.Columns.Contains(column.ColumnName) && record[column.ColumnName] is string
                            ? record[column.ColumnName]
                            : ""
                    )
                    .ToArray()
            );
        oErrorData.Tables.Add(cleanup);
    }
    oNextCursor = "";
}
