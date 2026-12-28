// Typed patch engine over one method's rows. Changes name an existing row by SysRowID and exact
// SysRevID; values are scalar typed cells. Protected and designer-generated (##) directives are refused.
__WORKFLOW_COMPARISON__
Func<string, string, Newtonsoft.Json.Linq.JObject> fieldOf = (tableName, fieldName) =>
    bpmFields.SingleOrDefault(f =>
        f.Value<string>("table") == tableName && f.Value<string>("name") == fieldName
    );
Func<Newtonsoft.Json.Linq.JObject, bool> generatedDirective = row =>
    (row.Value<string>("Name") ?? "").StartsWith("##", StringComparison.Ordinal);
Action<Newtonsoft.Json.Linq.JObject> requireReviewedShape = subset =>
{
    if (subset.Value<bool?>("extensionRowsPresent") == true)
        throw ferryError(
            "SCHEMA_DRIFT",
            "Native extension rows are present; this field profile cannot save them."
        );
    foreach (var shapeTable in subset.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
    {
        if (!bpmKeys.ContainsKey(shapeTable.Name))
            throw ferryError("SCHEMA_DRIFT", "Unreviewed native table: " + shapeTable.Name);
        foreach (
            var shapeRow in (
                (Newtonsoft.Json.Linq.JArray)shapeTable.Value
            ).OfType<Newtonsoft.Json.Linq.JObject>()
        )
        foreach (var shapeField in shapeRow.Properties())
            if (fieldOf(shapeTable.Name, shapeField.Name) == null)
                throw ferryError(
                    "SCHEMA_DRIFT",
                    "The native update unit contains an unreviewed field: "
                        + shapeTable.Name
                        + "."
                        + shapeField.Name
                );
    }
};
// Body.Workflow accepts Kinetic workflow JSON (stored by the native service as XAML) or native XAML text.
Func<string, string> workflowBody = text =>
{
    var trimmed = (text ?? "").TrimStart();
    if (trimmed.StartsWith("{", StringComparison.Ordinal))
        return normalizeWorkflow(parseObject(text)).ToString(Newtonsoft.Json.Formatting.None);
    if (trimmed.StartsWith("<", StringComparison.Ordinal))
        return text;
    throw ferryError("INVALID_REQUEST", "Body.Workflow needs Kinetic workflow JSON or native directive XAML.");
};
Func<
    Newtonsoft.Json.Linq.JObject,
    Newtonsoft.Json.Linq.JObject,
    string,
    string,
    Newtonsoft.Json.Linq.JToken
> typedCell = (cell, declared, tableName, fieldName) =>
{
    string valueType = cell.Value<string>("valueType");
    if (
        !new[] { "null", "boolean", "integer", "string" }.Contains(valueType)
        || valueType != "null"
            && (
                valueType == "boolean" ? cell["booleanValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.Boolean
                : valueType == "integer" ? cell["integerValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.String
                : cell["stringValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.String
            )
    )
        throw ferryError("INVALID_REQUEST", "A typed value requires its exact non-null value cell.");
    if (valueType == "null")
    {
        if (declared.Value<bool?>("nullable") == false)
            throw ferryError(
                "INVALID_REQUEST",
                "The native field is not nullable: " + tableName + "." + fieldName
            );
        return Newtonsoft.Json.Linq.JValue.CreateNull();
    }
    if (valueType == "boolean" && declared.Value<string>("type") == "boolean")
        return new Newtonsoft.Json.Linq.JValue(cell.Value<bool>("booleanValue"));
    if (valueType == "integer" && declared.Value<string>("type") == "integer")
    {
        long number;
        if (
            !Int64.TryParse(
                cell.Value<string>("integerValue"),
                System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture,
                out number
            )
        )
            throw ferryError("INVALID_REQUEST", "Invalid integer value.");
        if (number < Int32.MinValue || number > Int32.MaxValue)
            throw ferryError(
                "NATIVE_REPRESENTATION",
                "The native field is a 32-bit integer: " + tableName + "." + fieldName
            );
        if (tableName == "BpDirective" && fieldName == "VisibilityScope")
            requireVisibilityScope(number);
        return new Newtonsoft.Json.Linq.JValue(number);
    }
    if (valueType == "string" && declared.Value<string>("type") == "string")
        return new Newtonsoft.Json.Linq.JValue(cell.Value<string>("stringValue"));
    throw ferryError(
        "INVALID_REQUEST",
        "Typed value does not match the native field: " + tableName + "." + fieldName
    );
};
// Applies typed values to selected rows. createRow, when present, is the native-defaulted new directive.
Func<
    Newtonsoft.Json.Linq.JObject,
    Newtonsoft.Json.Linq.JObject,
    Newtonsoft.Json.Linq.JObject,
    Newtonsoft.Json.Linq.JObject
> applyChanges = (baseSubset, request, createRow) =>
{
    requireReviewedShape(baseSubset);
    var changed = (Newtonsoft.Json.Linq.JObject)baseSubset.DeepClone();
    foreach (var markTable in bpmKeys.Keys)
    foreach (var markRow in changed[markTable].OfType<Newtonsoft.Json.Linq.JObject>())
        markRow["RowMod"] = "";
    var changes = request["changes"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
    var values = request["values"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
    var changeIds = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    if (createRow != null)
    {
        var created = (Newtonsoft.Json.Linq.JObject)createRow.DeepClone();
        created["RowMod"] = "A";
        ((Newtonsoft.Json.Linq.JArray)changed["BpDirective"]).Add(created);
        changeIds.Add("directive");
        foreach (
            var createCell in values
                .OfType<Newtonsoft.Json.Linq.JObject>()
                .Where(cell => cell.Value<string>("changeId") == "directive")
        )
        {
            string createField = createCell.Value<string>("field");
            if (createField == "Body.Workflow")
            {
                if (createCell.Value<string>("valueType") != "string")
                    throw ferryError("INVALID_REQUEST", "Body.Workflow needs a string value.");
                created["Body"] = workflowBody(createCell.Value<string>("stringValue"));
                continue;
            }
            var createDeclared = fieldOf("BpDirective", createField);
            if (createDeclared == null)
                throw ferryError("SCHEMA_DRIFT", "Unknown native field: BpDirective." + createField);
            if (createDeclared.Value<string>("writeStatus") != "editable")
                throw ferryError(
                    "FIELD_READ_ONLY",
                    "The field is not settable on a new directive: " + createField
                );
            created[createField] = typedCell(createCell, createDeclared, "BpDirective", createField);
        }
    }
    foreach (var change in changes.OfType<Newtonsoft.Json.Linq.JObject>())
    {
        string changeId = change.Value<string>("changeId"),
            tableName = change.Value<string>("table"),
            kind = change.Value<string>("changeKind");
        if (
            String.IsNullOrEmpty(changeId)
            || !changeIds.Add(changeId)
            || !bpmKeys.ContainsKey(tableName ?? "")
            || !new[] { "update", "delete" }.Contains(kind)
        )
            throw ferryError(
                "INVALID_REQUEST",
                "A change needs a unique ChangeId, native table and explicit update/delete kind. New directives use directive.create."
            );
        if (tableName == "BpArgument")
            throw ferryError("FIELD_READ_ONLY", "Method arguments are native signature rows.");
        // DeleteByID removes the method but leaves its argument rows, and native services cannot read or
        // remove those rows. A later registration then fails on PK_BpArgument, so method deletion is refused.
        if (tableName == "BpMethod" && kind == "delete")
            throw ferryError(
                "INVALID_REQUEST",
                "Method rows are not deleted: the Epicor DeleteByID leaves argument rows that block re-registration."
            );
        var selectedRows = (Newtonsoft.Json.Linq.JArray)changed[tableName];
        string sysRowId = change.Value<string>("sysRowId"),
            sysRevId = change.Value<string>("sysRevId");
        var target = selectedRows
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .SingleOrDefault(row =>
                String.Equals(row["SysRowID"]?.ToString(), sysRowId, StringComparison.OrdinalIgnoreCase)
            );
        if (target == null || target["SysRevID"]?.ToString() != sysRevId)
            throw ferryError("CONFLICT", "The original row identity and exact revision are required.");
        if (tableName == "BpDirective" && target.Value<bool?>("IsProtected") == true)
            throw ferryError("DIRECTIVE_PROTECTED", "Epicor marks this directive as protected.");
        if (tableName == "BpDirective" && generatedDirective(target))
            throw ferryError(
                "DIRECTIVE_GENERATED",
                "The BAQ designer generates this directive; use ubaq.regenerate."
            );
        var cells = values
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .Where(cell => cell.Value<string>("changeId") == changeId)
            .ToArray();
        if (
            cells.Select(cell => cell.Value<string>("field")).Distinct(StringComparer.Ordinal).Count()
            != cells.Length
        )
            throw ferryError("INVALID_REQUEST", "A field cannot be patched twice in one change.");
        if (kind == "delete" && cells.Length > 0)
            throw ferryError("INVALID_REQUEST", "A deletion carries no field values.");
        foreach (var cell in cells)
        {
            string fieldName = cell.Value<string>("field");
            if (fieldName == "Body.Workflow")
            {
                if (tableName != "BpDirective" || cell.Value<string>("valueType") != "string")
                    throw ferryError("INVALID_REQUEST", "Body.Workflow is a directive string field.");
                target["Body"] = workflowBody(cell.Value<string>("stringValue"));
                continue;
            }
            var declared = fieldOf(tableName, fieldName);
            if (declared == null)
                throw ferryError("SCHEMA_DRIFT", "Unknown native field: " + tableName + "." + fieldName);
            if (declared.Value<string>("writeStatus") != "editable")
                throw ferryError(
                    "FIELD_READ_ONLY",
                    "The field is not editable on this adapter: " + tableName + "." + fieldName
                );
            target[fieldName] = typedCell(cell, declared, tableName, fieldName);
        }
        target["RowMod"] = kind == "delete" ? "D" : "U";
    }
    if (
        values
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .Any(cell => !changeIds.Contains(cell.Value<string>("changeId") ?? ""))
    )
        throw ferryError("INVALID_REQUEST", "A typed value names no change.");
    if (!changed["BpDirective"].Concat(changed["BpMethod"]).Any(row => row.Value<string>("RowMod") != ""))
        throw ferryError("INVALID_REQUEST", "The request changes nothing.");
    return changed;
};
// Preserve unchanged method and argument rows.
// Send each changed row beside its unchanged original.
// Send a new row with RowMod A.
// Send the original row with RowMod D for deletion.
Func<
    Newtonsoft.Json.Linq.JObject,
    Newtonsoft.Json.Linq.JObject,
    Newtonsoft.Json.Linq.JObject
> updateTableset = (original, changed) =>
{
    Func<string, Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JObject> originalOf = (tableName, row) =>
        original[tableName]
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .Single(other =>
                bpmKeys[tableName].All(key => Newtonsoft.Json.Linq.JToken.DeepEquals(other[key], row[key]))
            );
    Func<Newtonsoft.Json.Linq.JToken, string, Newtonsoft.Json.Linq.JObject> withMod = (row, mod) =>
    {
        var copy = (Newtonsoft.Json.Linq.JObject)row.DeepClone();
        copy["RowMod"] = mod;
        return copy;
    };
    var methodRows = new Newtonsoft.Json.Linq.JArray();
    foreach (var methodRow in changed["BpMethod"])
    {
        if (methodRow.Value<string>("RowMod") == "U")
        {
            methodRows.Add(withMod(originalOf("BpMethod", methodRow), ""));
            methodRows.Add(withMod(methodRow, "U"));
        }
        else
            methodRows.Add(withMod(methodRow, ""));
    }
    var directiveRows = new Newtonsoft.Json.Linq.JArray();
    foreach (var directiveRow in changed["BpDirective"])
    {
        string mod = directiveRow.Value<string>("RowMod");
        if (mod == "A")
            directiveRows.Add(withMod(directiveRow, "A"));
        else if (mod == "D")
            directiveRows.Add(withMod(originalOf("BpDirective", directiveRow), "D"));
        else if (mod == "U")
        {
            directiveRows.Add(withMod(originalOf("BpDirective", directiveRow), ""));
            directiveRows.Add(withMod(directiveRow, "U"));
        }
    }
    return new Newtonsoft.Json.Linq.JObject
    {
        ["BpMethod"] = methodRows,
        ["BpArgument"] = new Newtonsoft.Json.Linq.JArray(changed["BpArgument"].Select(row => withMod(row, ""))),
        ["BpDirective"] = directiveRows,
        ["ExtensionTables"] = new Newtonsoft.Json.Linq.JArray(),
    };
};
Func<Newtonsoft.Json.Linq.JObject, Ice.Tablesets.BpMethodTableset> nativeTableset = rows =>
{
    // Revisions travel as exact decimal strings; native rows need Int64.
    var nativeCopy = (Newtonsoft.Json.Linq.JObject)rows.DeepClone();
    foreach (var nativeTableName in bpmKeys.Keys)
    foreach (var nativeCopyRow in nativeCopy[nativeTableName].OfType<Newtonsoft.Json.Linq.JObject>())
        if (
            nativeCopyRow["SysRevID"] != null
            && nativeCopyRow["SysRevID"].Type == Newtonsoft.Json.Linq.JTokenType.String
        )
            nativeCopyRow["SysRevID"] = Int64.Parse(
                (string)nativeCopyRow["SysRevID"],
                System.Globalization.CultureInfo.InvariantCulture
            );
    var tableset = nativeCopy.ToObject<Ice.Tablesets.BpMethodTableset>();
    // JSON deserialization fills IceTable through the base list and skips IceTable.Add, which sets row.Table.
    // Native services reject unowned rows ("Row is not a part of tableset"); re-add each row.
    var attachMethods = tableset.BpMethod.ToList();
    tableset.BpMethod.Clear();
    foreach (var attachMethod in attachMethods)
        tableset.BpMethod.Add(attachMethod);
    var attachArguments = tableset.BpArgument.ToList();
    tableset.BpArgument.Clear();
    foreach (var attachArgument in attachArguments)
        tableset.BpArgument.Add(attachArgument);
    var attachDirectives = tableset.BpDirective.ToList();
    tableset.BpDirective.Clear();
    foreach (var attachDirective in attachDirectives)
        tableset.BpDirective.Add(attachDirective);
    return tableset;
};
// Fields the server sets on save are not refusals when they differ.
var serverMaintained = new[]
{
    "SysRevID",
    "SysRowID",
    "RowMod",
    "BitFlag",
    "IsUpToDate",
    "CompilerDiagnostics",
    "DisplayOrder",
    "CGCCode",
    "Thumbnail",
    "Body",
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray> compareChanges = (
    expected,
    persisted
) =>
{
    var differences = new Newtonsoft.Json.Linq.JArray();
    foreach (var compareTable in new[] { "BpMethod", "BpDirective" })
    foreach (
        var row in expected[compareTable]
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .Where(r => new[] { "A", "U", "D" }.Contains(r.Value<string>("RowMod")))
    )
    {
        var actual = persisted[compareTable]
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .SingleOrDefault(other =>
                bpmKeys[compareTable]
                    .All(key =>
                        String.Equals(
                            other[key]?.ToString(),
                            row[key]?.ToString(),
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
            );
        if (row.Value<string>("RowMod") == "D")
        {
            if (actual != null)
                differences.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["table"] = compareTable,
                        ["key"] = row[bpmKeys[compareTable][0]]?.ToString(),
                        ["field"] = "RowMod",
                        ["difference"] = "delete-not-observed",
                    }
                );
            continue;
        }
        if (actual == null)
        {
            differences.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["table"] = compareTable,
                    ["key"] = row[bpmKeys[compareTable][0]]?.ToString(),
                    ["field"] = "RowMod",
                    ["difference"] = "row-not-observed",
                }
            );
            continue;
        }
        foreach (var member in row.Properties().Where(p => !serverMaintained.Contains(p.Name)))
            if (
                !Newtonsoft.Json.Linq.JToken.DeepEquals(member.Value, actual[member.Name])
                && member.Value?.ToString() != actual[member.Name]?.ToString()
            )
                differences.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["table"] = compareTable,
                        ["key"] = row[bpmKeys[compareTable][0]]?.ToString(),
                        ["field"] = member.Name,
                        ["expected"] = member.Value.DeepClone(),
                        ["actual"] = actual[member.Name]?.DeepClone()
                            ?? Newtonsoft.Json.Linq.JValue.CreateNull(),
                    }
                );
        if (
            compareTable == "BpDirective"
            && row["Body"] != null
            && row["Body"].Type == Newtonsoft.Json.Linq.JTokenType.String
        )
        {
            string requested = (string)row["Body"];
            bool equal;
            if (requested.TrimStart().StartsWith("{", StringComparison.Ordinal))
            {
                // JSON is stored as XAML; compare the native JSON projection of the stored body.
                equal = sameWorkflow(
                    parseObject(requested),
                    parseObject(liveWorkflow(Guid.Parse(row.Value<string>("DirectiveID"))))
                );
            }
            // A bodyless directive can read back with a null Body; null and "" are the same empty body.
            else
                equal = requested == (actual.Value<string>("Body") ?? "");
            if (!equal)
                differences.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["table"] = compareTable,
                        ["key"] = row.Value<string>("DirectiveID"),
                        ["field"] = "Body",
                        ["difference"] = "workflow-differs",
                    }
                );
        }
    }
    return differences;
};
