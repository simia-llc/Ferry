// Bpm: BPM method/directive definitions, authoring and captures. Composed by typed_contract.py.
// All services execute in the authenticated Function context. No elevated identity, SQL or Db access.
// Modules are pasted into this one Function body. Lambda locals use distinct names, often with a short
// prefix such as nue or pf. C# 7.3 refuses a name that is reused in an enclosing scope.
oResult = ""; oBase64 = "";
Func<string, string, Exception> ferryError = (code, message) =>
{
    var failure = new Ice.BLException(message);
    failure.Data["Ferry.v1.Code"] = code;
    failure.Data["Ferry.v1.Retryable"] = false;
    failure.Data["Ferry.v1.Uncertain"] = false;
    return failure;
};
// Control and retained content strings keep their declared scalar type, including ISO-looking text and code.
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
        if (token is Newtonsoft.Json.Linq.JArray) { if (insideRecord) throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "A nested native record collection needs an explicit Bpm joined-table projection."); foreach (var item in (Newtonsoft.Json.Linq.JArray)token) inspectShape(item, true); }
        else if (token is Newtonsoft.Json.Linq.JObject) foreach (var member in ((Newtonsoft.Json.Linq.JObject)token).Properties()) inspectShape(member.Value, insideRecord);
    };
    inspectShape(publicValue, false); oResult = publicValue.ToString(Newtonsoft.Json.Formatting.None);
};
__BPM_CONTRACT__
if (op == "describe")
{
    respond(new { contractVersion = 1, name = "Bpm", contentType = "epicor.bpm-method",
        operations = new[] { __BPM_OPERATIONS__ }, operationEffects = bpmOperationEffects,
        locationFields = new[] {
            new { name = "source", type = "string", required = false },
            new { name = "methodCode", type = "string", required = false },
            new { name = "directiveId", type = "string", required = false },
            new { name = "representation", type = "string", required = false },
            new { name = "captureId", type = "string", required = false } },
        metadataFields = new[] { new { name = "nativeSourceView", type = "string", editable = false, filterable = false } },
        capabilities = new { publication = "unavailable", replacement = new string[0],
            readSnapshot = true, snapshotRequired = true, rangeRead = true,
            wholeObjectBuffering = true, qualification = "experimental; see schema.describe for per-target qualification",
            nativeSourceView = "BpMethodSvc.GetRowsEx", execution = "directive execution is external to this provider",
            // A browse section is in schema.describe as JSON text; consumers that don't know version 2 ignore this.
            browse = 2 } });
    return;
}
if (op == "schema.describe") { respond(bpmSchema); return; }
if (!bpmOperationEffects.Any(row => row.Value<string>("operation") == op))
    throw ferryError("INVALID_REQUEST", "Unknown Bpm operation.");
if (!bpmWriteTarget && !bpmQualifiedWrites.Contains(op) && bpmOperationEffects.Any(row => row.Value<string>("operation") == op && row.Value<string>("effect") == "nativeMutation"))
    throw ferryError("UNQUALIFIED_TARGET", "Bpm native writes require qualification of this target profile.");
Func<string, string> required = name =>
{
    var value = a.Value<string>(name);
    if (String.IsNullOrEmpty(value)) throw ferryError("INVALID_REQUEST", "Required Bpm value: " + name);
    return value;
};
// Only the three supported directive sources. UQ is also a native source value, but it is not tested, so it is refused.
Func<string, string> checkedSource = value =>
{
    if (value != "BO" && value != "DB" && value != "DQ") throw ferryError("INVALID_REQUEST", "Bpm source must be BO, DB or DQ.");
    return value;
};
Func<string, Guid> directiveGuid = value =>
{
    Guid parsed;
    if (!Guid.TryParse(value ?? "", out parsed) || parsed == Guid.Empty) throw ferryError("INVALID_REQUEST", "A nonempty directive UUID is required.");
    return parsed;
};
// Native where clauses are built only from equality facts; values are quoted with doubled single quotes.
Func<string, string, string> whereEquals = (column, value) => column + " = '" + (value ?? "").Replace("'", "''") + "'";
// BpDirective.VisibilityScope holds the Epicor Ice.BO.BpMethod.DirectiveScope constants: CompanySpecific 0,
// TenantSpecific 1, Global 2 (the same on 11.3.200, 12.1 and 12.2 contract assemblies). The flags enum
// DirectiveVisibilityScope is a different encoding used only by GetMethodsByDirectiveFlags. Writes accept only
// the three stored values, so a caller cannot store a code Epicor does not define.
Action<long> requireVisibilityScope = scope =>
{
    if (scope != 0 && scope != 1 && scope != 2) throw ferryError("INVALID_REQUEST", "VisibilityScope must be 0 (company specific), 1 (tenant specific) or 2 (global).");
};
Action<Newtonsoft.Json.Linq.JObject> nativeRows = tableset =>
{
    foreach (var nativeTable in tableset.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var nativeRow in ((Newtonsoft.Json.Linq.JArray)nativeTable.Value).OfType<Newtonsoft.Json.Linq.JObject>())
        {
            nativeRow.Remove("ColumnNames"); nativeRow.Remove("SpecifiedProperties"); if (nativeRow["UserDefinedColumns"] is Newtonsoft.Json.Linq.JObject userColumns && !userColumns.HasValues) nativeRow.Remove("UserDefinedColumns");
            // Native Guid cells become canonical strings once, so digests, comparisons and views share one representation.
            foreach (var guidCell in nativeRow.Properties().Where(p => p.Value.Type == Newtonsoft.Json.Linq.JTokenType.Guid).ToArray())
                guidCell.Value = ((Guid)guidCell.Value).ToString("D");
        }
};
Func<string, string, string, Newtonsoft.Json.Linq.JObject> readRows = (rowSource, whereMethod, whereDirective) =>
{
    Newtonsoft.Json.Linq.JObject rows = null;
    this.CallService<Ice.Contracts.BpMethodSvcContract>(svc => { bool morePages; rows = Newtonsoft.Json.Linq.JObject.FromObject(svc.GetRowsEx(rowSource, whereMethod, whereDirective, 0, 0, out morePages)); });
    nativeRows(rows);
    foreach (string tableName in new[] { "BpMethod", "BpArgument", "BpDirective" })
        if (!(rows[tableName] is Newtonsoft.Json.Linq.JArray)) throw ferryError("INTEGRITY", "The native method tableset has no " + tableName + " table.");
    return rows;
};
// One method's rows in a stable shape. methods.read, method.get and every digest use this projection.
Func<Newtonsoft.Json.Linq.JObject, string, string, Newtonsoft.Json.Linq.JObject> methodSubset = (rows, subsetSource, subsetCode) =>
{
    Func<Newtonsoft.Json.Linq.JToken, bool> owned = row => row.Value<string>("Source") == subsetSource && row.Value<string>("BpMethodCode") == subsetCode;
    return new Newtonsoft.Json.Linq.JObject {
        ["BpMethod"] = new Newtonsoft.Json.Linq.JArray(rows["BpMethod"].Where(owned).Select(row => row.DeepClone())),
        ["BpArgument"] = new Newtonsoft.Json.Linq.JArray(rows["BpArgument"].Where(owned).OrderBy(row => row.Value<int>("Order")).Select(row => row.DeepClone())),
        ["BpDirective"] = new Newtonsoft.Json.Linq.JArray(rows["BpDirective"].Where(owned).OrderBy(row => row.Value<int>("DirectiveType")).ThenBy(row => row.Value<int>("Order")).ThenBy(row => row.Value<string>("DirectiveID"), StringComparer.Ordinal).Select(row => row.DeepClone())) };
};
// A DQ method code is Ice.<BusinessObject>.<Method>, where BusinessObject is <company>/<queryId> with
// '-' written as '_' ("_" stands for an all-company BAQ). Returns null when the code has another shape.
Func<string, string> dqBusinessObject = methodCode =>
{
    string dqCode = methodCode ?? ""; int dqMethodDot = dqCode.LastIndexOf('.');
    if (!dqCode.StartsWith("Ice.", StringComparison.Ordinal) || dqMethodDot <= 4) return null;
    return dqCode.Substring(4, dqMethodDot - 4);
};
// The QueryID part of a DQ business object. Epicor writes '-' as '_' there: a DQ method's BusinessObject
// is <company>/<QueryID with '-' as '_'>. Native calls that take a QueryID (RegenUpdatableQueryBpm, BAQDesigner GetByID) keep the real ID.
Func<string, string> dqQueryName = queryId => (queryId ?? "").Replace('-', '_');
// The real QueryID behind the QueryID part of a DQ business object, in the session company. The '_' in a
// business object may stand for '_' or '-', so it cannot simply be reversed. '_' is also SQL's LIKE
// single-character wildcard, so "QueryID LIKE '<name>'" finds every BAQ whose name maps to <name>; the exact
// mapping then selects one. A name without '_' needs no lookup. GetList pageSize 0 is the Epicor unpaged read.
// The pattern selects only the BAQs that map to this one name, so no page bound is needed.
Func<string, string> dqQueryIdFor = queryName =>
{
    if (String.IsNullOrEmpty(queryName) || queryName.IndexOf('_') < 0) return queryName;
    string likePattern = queryName.Replace("[", "[[]").Replace("%", "[%]").Replace("'", "''");
    object queryList = null;
    this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc => { bool moreQueryPages; queryList = svc.GetList("QueryID LIKE '" + likePattern + "'", 0, 0, out moreQueryPages); });
    var queryIds = (Newtonsoft.Json.Linq.JObject.FromObject(queryList)["DynamicQueryDesignerList"] ?? new Newtonsoft.Json.Linq.JArray())
        .Select(row => row.Value<string>("QueryID")).Where(id => id != null && dqQueryName(id) == queryName).Distinct(StringComparer.Ordinal).ToArray();
    if (queryIds.Length == 0) throw ferryError("NOT_FOUND", "No readable BAQ in this company has the name " + queryName + ".");
    if (queryIds.Length > 1) throw ferryError("CONFLICT", "More than one BAQ maps to " + queryName + ": " + String.Join(", ", queryIds) + ".");
    return queryIds[0];
};
// Exact native identity. A case-insensitive database match does not stand in for the requested spelling.
// DQ rows are read by their exact BusinessObject. Without that exact clause, DQ GetRowsEx returns only
// updatable, non-system BAQs of the session company that the caller owns or that are shared. It leaves out
// system-BAQ hooks and other users' private BAQ hooks, although GetList still lists them.
// An exact "BusinessObject = '...'" clause returns system and company-scoped hooks with their methods,
// arguments and directives. So this read includes other users' private BAQ hooks.
// methodSubset then keeps only the exact BpMethodCode, so digests and row identities match every other read.
Func<string, string, Newtonsoft.Json.Linq.JObject> readMethod = (methodSource, methodCode) =>
{
    string methodWhere = whereEquals("BpMethodCode", methodCode);
    if (checkedSource(methodSource) == "DQ" && dqBusinessObject(methodCode) != null) methodWhere = whereEquals("BusinessObject", dqBusinessObject(methodCode));
    var rows = readRows(methodSource, methodWhere, "");
    var subset = methodSubset(rows, methodSource, methodCode);
    if (rows["ExtensionTables"] is Newtonsoft.Json.Linq.JArray extensions && extensions.Any()) subset["extensionRowsPresent"] = true;
    return subset;
};
Func<string, string, Newtonsoft.Json.Linq.JObject> getMethod = (methodSource, methodCode) =>
{
    var subset = readMethod(methodSource, methodCode);
    if (subset["BpMethod"].Count() != 1) throw ferryError("NOT_FOUND", "The exact native BPM method is absent.");
    return subset;
};
Func<Newtonsoft.Json.Linq.JObject, string> methodDigest = subset =>
{
    var digestBasis = (Newtonsoft.Json.Linq.JObject)subset.DeepClone(); digestBasis.Remove("extensionRowsPresent");
    return digest(digestBasis);
};
// Int64 revisions stay exact on the public wire; native conversion occurs at save.
Action<Newtonsoft.Json.Linq.JObject> lossless = value =>
{
    foreach (var losslessTable in value.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var losslessRow in ((Newtonsoft.Json.Linq.JArray)losslessTable.Value).OfType<Newtonsoft.Json.Linq.JObject>())
            if (losslessRow["SysRevID"] != null && losslessRow["SysRevID"].Type != Newtonsoft.Json.Linq.JTokenType.Null)
                losslessRow["SysRevID"] = losslessRow["SysRevID"].ToString();
};
// The Kinetic directive JSON: strip CLR collection wrappers only; keep model types.
Func<Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JToken> normalizeWorkflow = null;
normalizeWorkflow = token =>
{
    if (token is Newtonsoft.Json.Linq.JArray) return new Newtonsoft.Json.Linq.JArray(((Newtonsoft.Json.Linq.JArray)token).Select(normalizeWorkflow));
    if (!(token is Newtonsoft.Json.Linq.JObject)) return token.DeepClone();
    var input = (Newtonsoft.Json.Linq.JObject)token;
    if (input["$values"] is Newtonsoft.Json.Linq.JArray && (input.Value<string>("$type") ?? "").StartsWith("System.Collections.", StringComparison.Ordinal)) return normalizeWorkflow(input["$values"]);
    var output = new Newtonsoft.Json.Linq.JObject();
    foreach (var member in input.Properties())
        if (member.Name != "$type" || !((string)member.Value ?? "").StartsWith("System.Collections.", StringComparison.Ordinal)) output[member.Name] = normalizeWorkflow(member.Value);
    return output;
};
Func<Guid, string> liveWorkflow = id =>
{
    string graph = null;
    this.CallService<Ice.Contracts.BpMethodSvcContract>(svc => graph = svc.GetKineticDirective(id));
    if (String.IsNullOrEmpty(graph)) throw ferryError("REPRESENTATION_UNAVAILABLE", "The native service returned no Kinetic directive JSON.");
    return normalizeWorkflow(parseObject(graph)).ToString(Newtonsoft.Json.Formatting.None);
};
// ICE 5.1 saves bodyless directives, but it cannot import its own export of one (native null reference).
// The 12.1 lane therefore saves new bodyless directives with this valid empty Kinetic workflow.
const string emptyKineticWorkflow = "{\"$type\":\"Workflow\",\"Version\":1,\"Nodes\":[],\"Links\":{},\"Variables\":[]}";
__BPM_CHANGES__
__BPM_COPY_CHECKS__
__BPM_STATE__
__BPM_CONTENT__
__BPM_INPUT__
__BPM_VIEWS__
__BPM_CAPTURE__
__BPM_READS__
__BPM_AUTHORING__
__BPM_COPY__
__BPM_ADMIN__
throw ferryError("UNQUALIFIED_OPERATION", "This Bpm operation has a pending implementation or qualification disposition in schema.describe.");
