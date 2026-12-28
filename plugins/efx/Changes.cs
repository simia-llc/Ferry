// Native workflow content adapter. Strip only CLR collection wrappers; keep model types.
Func<Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JToken> normalizeWorkflow = null;
normalizeWorkflow = token =>
{
    if (token is Newtonsoft.Json.Linq.JArray)
        return new Newtonsoft.Json.Linq.JArray(((Newtonsoft.Json.Linq.JArray)token).Select(normalizeWorkflow));
    if (!(token is Newtonsoft.Json.Linq.JObject))
        return token.DeepClone();
    var input = (Newtonsoft.Json.Linq.JObject)token;
    if (
        input["$values"] is Newtonsoft.Json.Linq.JArray
        && (input.Value<string>("$type") ?? "").StartsWith("System.Collections.", StringComparison.Ordinal)
    )
        return normalizeWorkflow(input["$values"]);
    var output = new Newtonsoft.Json.Linq.JObject();
    foreach (var field in input.Properties())
        if (
            field.Name != "$type"
            || !((string)field.Value ?? "").StartsWith("System.Collections.", StringComparison.Ordinal)
        )
            output[field.Name] = normalizeWorkflow(field.Value);
    // Native empty-workflow readback materializes omitted AdditionalUsings as an empty string.
    if (
        output["Nodes"] is Newtonsoft.Json.Linq.JArray
        && output["Links"] is Newtonsoft.Json.Linq.JObject
        && output["AdditionalUsings"] == null
    )
        output["AdditionalUsings"] = "";
    return output;
};
__WORKFLOW_COMPARISON__
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> applyChanges = (
    baseDefinition,
    request
) =>
{
    var definition = (Newtonsoft.Json.Linq.JObject)baseDefinition.DeepClone();
    foreach (
        var table in definition.Properties().Where(property => property.Value is Newtonsoft.Json.Linq.JArray)
    )
    {
        if (!efxKeys.ContainsKey(table.Name))
        {
            if (table.Value.Any())
                throw ferryError(
                    "SCHEMA_DRIFT",
                    "Unreviewed native extension rows cannot be saved by this field profile."
                );
            continue;
        }
        foreach (
            var nativeRow in ((Newtonsoft.Json.Linq.JArray)table.Value).OfType<Newtonsoft.Json.Linq.JObject>()
        )
        foreach (var field in nativeRow.Properties())
            if (
                !efxFields.Any(declared =>
                    declared.Value<string>("table") == table.Name
                    && declared.Value<string>("name") == field.Name
                )
            )
                throw ferryError(
                    "SCHEMA_DRIFT",
                    "The native update unit contains an unreviewed field: " + table.Name + "." + field.Name
                );
    }
    var changes = request["changes"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
    var values = request["values"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
    var ids = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    foreach (var change in changes.OfType<Newtonsoft.Json.Linq.JObject>())
    {
        string id = change.Value<string>("changeId"),
            table = change.Value<string>("table"),
            kind = change.Value<string>("changeKind");
        if (
            String.IsNullOrEmpty(id)
            || !ids.Add(id)
            || !efxKeys.ContainsKey(table ?? "")
            || !new[] { "add", "update", "delete" }.Contains(kind)
        )
            throw ferryError(
                "INVALID_REQUEST",
                "A change needs a unique ChangeId, native table and explicit add/update/delete kind."
            );
        var rows = definition[table] as Newtonsoft.Json.Linq.JArray;
        if (rows == null)
            throw ferryError("SCHEMA_DRIFT", "The native update unit is missing a declared table.");
        var selected = values
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .Where(row => row.Value<string>("changeId") == id)
            .ToArray();
        if (
            selected.Select(row => row.Value<string>("field")).Distinct(StringComparer.Ordinal).Count()
            != selected.Length
        )
            throw ferryError("INVALID_REQUEST", "A field cannot be patched twice in one change.");
        Newtonsoft.Json.Linq.JObject rowToChange;
        if (kind == "add")
        {
            rowToChange = new Newtonsoft.Json.Linq.JObject();
            rows.Add(rowToChange);
        }
        else
        {
            string sysRowId = change.Value<string>("sysRowId"),
                sysRevId = change.Value<string>("sysRevId");
            rowToChange = rows.OfType<Newtonsoft.Json.Linq.JObject>()
                .SingleOrDefault(row =>
                    String.Equals(row["SysRowID"]?.ToString(), sysRowId, StringComparison.OrdinalIgnoreCase)
                );
            if (rowToChange == null || rowToChange["SysRevID"].ToString() != sysRevId)
                throw ferryError("CONFLICT", "The original row identity and exact revision are required.");
        }
        foreach (var cell in selected)
        {
            string field = cell.Value<string>("field"),
                type = cell.Value<string>("valueType");
            if (
                !new[] { "null", "boolean", "integer", "string" }.Contains(type)
                || type != "null"
                    && (
                        type == "boolean"
                            ? cell["booleanValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.Boolean
                        : type == "integer"
                            ? cell["integerValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.String
                        : cell["stringValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.String
                    )
            )
                throw ferryError("INVALID_REQUEST", "A typed value requires its exact non-null value cell.");
            if (field == "Body.Workflow")
            {
                if (
                    table != "EfxFunction"
                    || kind == "delete"
                    || type != "string"
                    || rowToChange.Value<int>("Kind") == 2
                )
                    throw ferryError(
                        "INVALID_REQUEST",
                        "Workflow patches require a widget Function and explicit native workflow JSON."
                    );
                rowToChange["Body"] = normalizeWorkflow(parseObject(cell.Value<string>("stringValue")))
                    .ToString(Newtonsoft.Json.Formatting.None);
                continue;
            }
            if (field == "Body.Code" || field == "Body.Usings")
            {
                if (
                    table != "EfxFunction"
                    || kind == "delete"
                    || type != "string"
                    || rowToChange.Value<int>("Kind") != 2
                )
                    throw ferryError(
                        "INVALID_REQUEST",
                        "Code-field patches require a custom-code Function and string replacement."
                    );
                var body = parseObject(rowToChange.Value<string>("Body"));
                body[field.Substring(5)] = cell.Value<string>("stringValue");
                rowToChange["Body"] = body.ToString(Newtonsoft.Json.Formatting.None);
                continue;
            }
            var declared = efxFields.SingleOrDefault(f =>
                f.Value<string>("table") == table && f.Value<string>("name") == field
            );
            if (declared == null)
                throw ferryError("SCHEMA_DRIFT", "Unknown native field: " + table + "." + field);
            if (
                new[] { "native-generated", "ignored" }.Contains(declared.Value<string>("writeStatus"))
                || kind != "add" && declared.Value<bool?>("key") == true
            )
                throw ferryError("FIELD_READ_ONLY", "The field is read-only on this adapter: " + field);
            Newtonsoft.Json.Linq.JToken value;
            if (type == "null")
            {
                if (declared.Value<bool?>("nullable") == false)
                    throw ferryError("INVALID_REQUEST", "The native field is not nullable.");
                value = Newtonsoft.Json.Linq.JValue.CreateNull();
            }
            else if (type == "boolean" && declared.Value<string>("type") == "boolean")
                value = new Newtonsoft.Json.Linq.JValue(cell.Value<bool>("booleanValue"));
            else if (type == "integer" && declared.Value<string>("type") == "integer")
                value = new Newtonsoft.Json.Linq.JValue(
                    Int64.Parse(
                        cell.Value<string>("integerValue"),
                        System.Globalization.CultureInfo.InvariantCulture
                    )
                );
            else if (type == "string" && declared.Value<string>("type") == "string")
                value = new Newtonsoft.Json.Linq.JValue(cell.Value<string>("stringValue"));
            else
                throw ferryError("INVALID_REQUEST", "Typed value does not match the native field.");
            rowToChange[field] = value;
        }
        if (
            kind == "add"
            && efxKeys[table]
                .Any(key =>
                    rowToChange[key] == null || rowToChange[key].Type == Newtonsoft.Json.Linq.JTokenType.Null
                )
        )
            throw ferryError("INVALID_REQUEST", "New rows need every native key.");
        if (
            kind == "add"
            && rows.OfType<Newtonsoft.Json.Linq.JObject>()
                .Count(other =>
                    efxKeys[table]
                        .All(key => Newtonsoft.Json.Linq.JToken.DeepEquals(rowToChange[key], other[key]))
                ) != 1
        )
            throw ferryError("CONFLICT", "The native key already exists.");
        rowToChange["RowMod"] =
            kind == "add" ? "A"
            : kind == "delete" ? "D"
            : "U";
    }
    if (values.Any(row => !ids.Contains(row.Value<string>("changeId"))))
        throw ferryError("INVALID_REQUEST", "A typed value names no change.");
    return definition;
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray> compareChanges = (
    expected,
    persisted
) =>
{
    var differences = new Newtonsoft.Json.Linq.JArray();
    // _copyComplete marks a whole-library copy (efx/Copy.cs): extra target rows are differences too.
    if (expected.Value<bool?>("_copyComplete") == true)
        foreach (var table in efxKeys.Keys)
        foreach (
            var extra in persisted[table]
                .Where(row =>
                    !expected[table]
                        .Any(wanted =>
                            efxKeys[table]
                                .All(key => Newtonsoft.Json.Linq.JToken.DeepEquals(row[key], wanted[key]))
                        )
                )
        )
            differences.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["table"] = table,
                    ["difference"] = "unexpected-copy-member",
                    ["key"] = String.Join("/", efxKeys[table].Select(key => extra[key]?.ToString())),
                }
            );
    foreach (var table in efxKeys.Keys)
    foreach (
        var row in ((Newtonsoft.Json.Linq.JArray)expected[table])
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .Where(r => new[] { "A", "U", "D" }.Contains(r.Value<string>("RowMod")))
    )
    {
        var actual = ((Newtonsoft.Json.Linq.JArray)persisted[table])
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .SingleOrDefault(other =>
                efxKeys[table].All(key => Newtonsoft.Json.Linq.JToken.DeepEquals(row[key], other[key]))
            );
        if (row.Value<string>("RowMod") == "D")
        {
            if (actual != null)
                differences.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["table"] = table,
                        ["field"] = "RowMod",
                        ["difference"] = "delete-not-observed",
                    }
                );
            continue;
        }
        foreach (
            var field in row.Properties()
                .Where(p =>
                    !new[]
                    {
                        "SysRowID",
                        "SysRevID",
                        "RowMod",
                        "BitFlag",
                        "Revision",
                        "LockedBy",
                        "LockedOn",
                        "LockedFrom",
                    }.Contains(p.Name)
                )
        )
        {
            bool equal =
                actual != null
                && (
                    Newtonsoft.Json.Linq.JToken.DeepEquals(field.Value, actual[field.Name])
                    || actual[field.Name]?.Type == Newtonsoft.Json.Linq.JTokenType.Bytes
                        && field.Value.Type == Newtonsoft.Json.Linq.JTokenType.String
                        && Convert.ToBase64String((byte[])actual[field.Name]) == (string)field.Value
                );
            Guid requestedGuid,
                actualGuid;
            if (
                !equal
                && actual?[field.Name]?.Type == Newtonsoft.Json.Linq.JTokenType.Guid
                && Guid.TryParse(field.Value.ToString(), out requestedGuid)
                && Guid.TryParse(actual[field.Name].ToString(), out actualGuid)
            )
                equal = requestedGuid == actualGuid;
            if (
                !equal
                && actual != null
                && expected.Value<bool?>("_copyComplete") == true
                && table == "EfxFunction"
                && field.Name == "Body"
                && row.Value<int>("Kind") == 2
            )
                try
                {
                    equal = Newtonsoft.Json.Linq.JToken.DeepEquals(
                        parseObject((string)field.Value),
                        parseObject(actual.Value<string>("Body"))
                    );
                }
                catch
                { /* An unparseable body stays a reported difference. */
                }
            if (
                !equal
                && actual != null
                && table == "EfxFunction"
                && field.Name == "Body"
                && row.Value<int>("Kind") != 2
                && field.Value.Type == Newtonsoft.Json.Linq.JTokenType.String
                && ((string)field.Value).TrimStart().StartsWith("{", StringComparison.Ordinal)
            )
            {
                string graph = null;
                this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
                    graph = svc.GetKineticFunction(
                        row.Value<string>("LibraryID"),
                        row.Value<string>("FunctionID")
                    )
                );
                equal = sameWorkflow(parseObject((string)field.Value), parseObject(graph));
            }
            if (!equal)
                differences.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["table"] = table,
                        ["field"] = field.Name,
                        ["expected"] = field.Value.DeepClone(),
                        ["actual"] = actual?[field.Name]?.DeepClone()
                            ?? Newtonsoft.Json.Linq.JValue.CreateNull(),
                    }
                );
        }
    }
    return differences;
};
