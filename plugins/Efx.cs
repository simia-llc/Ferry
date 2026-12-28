// Efx: named native Function authoring operations. Composed by typed_contract.py.
// All services execute in the authenticated Function context. No elevated identity.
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
// Control and retained content strings keep their declared scalar type, including ISO-looking notes/code.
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
        if (token is Newtonsoft.Json.Linq.JArray) { if (insideRecord) throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "A nested native record collection needs an explicit Efx joined-table projection."); foreach (var item in (Newtonsoft.Json.Linq.JArray)token) inspectShape(item, true); }
        else if (token is Newtonsoft.Json.Linq.JObject) foreach (var field in ((Newtonsoft.Json.Linq.JObject)token).Properties()) inspectShape(field.Value, insideRecord);
    };
    inspectShape(publicValue, false); oResult = publicValue.ToString(Newtonsoft.Json.Formatting.None);
};
__EFX_CONTRACT__
if (op == "describe")
{
    respond(new { contractVersion = 1, name = "Efx", contentType = "epicor.function-library",
        operations = new[] { __EFX_OPERATIONS__ }, operationEffects = efxOperationEffects,
        locationFields = new[] {
            new { name = "libraryId", type = "string", required = false },
            new { name = "inputId", type = "string", required = false },
            new { name = "functionId", type = "string", required = false },
            new { name = "representation", type = "string", required = false },
            new { name = "captureId", type = "string", required = false } },
        metadataFields = new[] { new { name = "nativeSourceView", type = "string", editable = false, filterable = false } },
        capabilities = new { publication = "unavailable", replacement = new string[0],
            readSnapshot = true, snapshotRequired = true, rangeRead = true,
            wholeObjectBuffering = true, qualification = "experimental; see per-operation evidence",
            nativeSourceView = "designer.GetLibrary", execution = "existing Call contract, external to this provider" } });
    return;
}
if (op == "schema.describe") { respond(efxSchema); return; }
// The native catalog/LibraryInfo DTOs omit revision tokens. The receiving Function
// ErpContext does not expose EfxLibrary/EfxFunction or their child revision tables
// (verified with the native compiler). A full-definition read is not lightweight, so it is not used instead.
if (op == "libraries.stamps") throw ferryError("CAPABILITY_UNAVAILABLE", "Efx library stamps are unavailable: the native catalog omits revision tokens and the Function Db context does not expose the Efx revision tables.");
if (!efxOperationEffects.Any(row => row.Value<string>("operation") == op))
    throw ferryError("INVALID_REQUEST", "Unknown Efx operation.");
if (!efxWriteTarget && efxOperationEffects.Any(row => row.Value<string>("operation") == op && row.Value<string>("effect") == "nativeMutation"))
    throw ferryError("UNQUALIFIED_TARGET", "Efx native writes require qualification of this target profile.");
if (efxTarget121 && new[] { "lifecycle.lock", "lifecycle.release", "lifecycle.regenerate", "lifecycle.regenerateAll" }.Contains(op))
    throw ferryError("UNQUALIFIED_OPERATION", "This lifecycle operation is not qualified on 12.1.");
string libraryId = a.Value<string>("libraryId");
string functionId = a.Value<string>("functionId");
var options = a["options"] as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject();
__EFX_OPTIONS__
Func<string, string> required = name =>
{
    var value = a.Value<string>(name);
    if (String.IsNullOrEmpty(value)) throw ferryError("INVALID_REQUEST", "Required Efx value: " + name);
    return value;
};
Func<string, string[]> selectedIds = name =>
{
    var rows = a[name] as Newtonsoft.Json.Linq.JArray;
    if (rows == null) throw ferryError("INVALID_REQUEST", "An explicit identity collection is required.");
    var result = rows.Select(row => row is Newtonsoft.Json.Linq.JObject ? row.Value<string>("value") : (string)row).ToArray();
    if (result.Any(String.IsNullOrEmpty) || result.Distinct(StringComparer.Ordinal).Count() != result.Length)
        throw ferryError("INVALID_REQUEST", "Identities must be exact, nonempty and unique.");
    return result;
};
Action<Newtonsoft.Json.Linq.JObject> nativeDefinition = definition =>
{
    foreach (var table in definition.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var row in ((Newtonsoft.Json.Linq.JArray)table.Value).OfType<Newtonsoft.Json.Linq.JObject>())
        { row.Remove("ColumnNames"); row.Remove("SpecifiedProperties"); if (row["UserDefinedColumns"] is Newtonsoft.Json.Linq.JObject userColumns && !userColumns.HasValues) row.Remove("UserDefinedColumns"); }
};
Func<string, Newtonsoft.Json.Linq.JObject> readLibrary = id =>
{
    Newtonsoft.Json.Linq.JObject value = null;
    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => value = Newtonsoft.Json.Linq.JObject.FromObject(svc.GetLibrary(id)));
    nativeDefinition(value); return value;
};
Func<string, Newtonsoft.Json.Linq.JObject> getLibrary = id =>
{
    var value = readLibrary(id);
    if (value["EfxLibrary"] == null) throw ferryError("INTEGRITY", "The native definition has no library table.");
    if (!value["EfxLibrary"].Any()) throw ferryError("NOT_FOUND", "The native library is absent.");
    if (!value["EfxLibrary"].Any(row => row.Value<string>("LibraryID") == id)) throw ferryError("INTEGRITY", "Native identity mismatch.");
    return value;
};
// Int64 revisions stay exact on the public wire; native conversion occurs at save.
Action<Newtonsoft.Json.Linq.JObject> lossless = value =>
{
    foreach (var table in value.Properties().Where(p => p.Value is Newtonsoft.Json.Linq.JArray))
        foreach (var row in ((Newtonsoft.Json.Linq.JArray)table.Value).OfType<Newtonsoft.Json.Linq.JObject>())
            if (row["SysRevID"] != null && row["SysRevID"].Type != Newtonsoft.Json.Linq.JTokenType.Null)
                row["SysRevID"] = row["SysRevID"].ToString();
};
__EFX_CHANGES__
__EFX_STATE__
__EFX_CONTENT__
__EFX_INPUT__
__EFX_INPUT_VIEWS__
__EFX_VIEWS__
if (op == "definition.get")
{
    var definition = getLibrary(required("libraryId"));
    var sourceDigest = digest(definition); lossless(definition);
    definition["sourceDigest"] = sourceDigest; definition["nativeSourceView"] = "designer.GetLibrary";
    respond(definition); return;
}
if (op == "definitions.get")
{
    object result = null;
    var ids = selectedIds("libraryIds");
    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => result = svc.GetLibraries(ids));
    var definition = Newtonsoft.Json.Linq.JObject.FromObject(result); nativeDefinition(definition); lossless(definition); respond(definition); return;
}
if (op == "defaults.get")
{
    object result = null; this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => result = svc.GetDefaults());
    var definition = Newtonsoft.Json.Linq.JObject.FromObject(result); lossless(definition); respond(definition); return;
}
__EFX_CAPTURE__
__EFX_SELECTION__
__EFX_COPY__
if (op == "changes.preview" || op == "changes.apply")
{
    var target = required("libraryId");
    var current = getLibrary(target);
    if (required("expectedDigest") != digest(current))
    {
        var failure = ferryError("CONFLICT", "The definition changed. Preserve the draft and reread its native tokens.");
        var conflicts = new System.Data.DataSet("EfxErrors"); var table = conflicts.Tables.Add("Conflicts");
        foreach (string field in new[] { "LibraryId", "ExpectedDigest", "ObservedDigest" }) table.Columns.Add(field);
        table.Rows.Add(target, required("expectedDigest"), digest(current)); failure.Data["Ferry.v1.ErrorData"] = conflicts; throw failure;
    }
    var changed = applyChanges(current, a);
    if (op == "changes.preview") { lossless(changed); respond(changed); return; }
    mutate(required("operationId"), target, () =>
    {
        var native = changed.ToObject<Ice.Tablesets.EfxLibraryTableset>();
        System.Collections.Generic.IEnumerable<string> diagnostics = null;
        this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
        {
            bridgeNativeEffectInvoked = true;
            svc.ApplyChangesWithDiagnostics(ref native, out diagnostics);
        });
        return new Newtonsoft.Json.Linq.JObject { ["diagnostics"] = new Newtonsoft.Json.Linq.JArray(diagnostics ?? new string[0]) };
    }, changed);
    return;
}
if (op == "library.create")
{
    var target = required("libraryId");
    // The Epicor identifier check runs before any effect, so a refused ID is a definite refusal.
    object createIdentifier = null; this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => createIdentifier = svc.IsValidLibraryId(target));
    if (createIdentifier is bool && !(bool)createIdentifier || createIdentifier is string && !String.IsNullOrEmpty((string)createIdentifier)) throw ferryError("INVALID_REQUEST", "Native library identifier validation refused the library ID: " + Convert.ToString(createIdentifier));
    if (readLibrary(target)["EfxLibrary"].Any()) throw ferryError("CONFLICT", "Library creation requires an absent exact identity.");
    object defaults = null;
    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => defaults = svc.GetDefaults());
    var definition = Newtonsoft.Json.Linq.JObject.FromObject(defaults); nativeDefinition(definition);
    var row = (Newtonsoft.Json.Linq.JObject)definition["EfxLibrary"][0];
    row["LibraryID"] = target; row["OriginalID"] = target; row["GlobalID"] = Guid.NewGuid(); row["RowMod"] = "A";
    definition["EfxFunction"] = new Newtonsoft.Json.Linq.JArray();
    var libraryFields = a["library"] as Newtonsoft.Json.Linq.JObject;
    if (libraryFields != null) foreach (var field in libraryFields.Properties())
    {
        var declared = efxFields.SingleOrDefault(f => f.Value<string>("table") == "EfxLibrary" && String.Equals(f.Value<string>("name"), field.Name, StringComparison.OrdinalIgnoreCase));
        if (declared == null || declared.Value<bool?>("key") == true || new[] { "native-generated", "ignored" }.Contains(declared.Value<string>("writeStatus"))) throw ferryError("FIELD_READ_ONLY", "Invalid creation field.");
        var creationType = field.Value.Type;
        if (creationType == Newtonsoft.Json.Linq.JTokenType.Null ? declared.Value<bool?>("nullable") == false :
            declared.Value<string>("type") == "boolean" ? creationType != Newtonsoft.Json.Linq.JTokenType.Boolean :
            declared.Value<string>("type") == "integer" ? creationType != Newtonsoft.Json.Linq.JTokenType.Integer :
            creationType != Newtonsoft.Json.Linq.JTokenType.String) throw ferryError("INVALID_REQUEST", "Creation field type differs from the declared native type.");
        row[declared.Value<string>("name")] = field.Value.DeepClone();
    }
    var changed = applyChanges(definition, a);
    mutate(required("operationId"), target, () =>
    {
        var native = changed.ToObject<Ice.Tablesets.EfxLibraryTableset>();
        // Creation returns the native save diagnostics, as changes.apply does.
        System.Collections.Generic.IEnumerable<string> diagnostics = null;
        this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => { bridgeNativeEffectInvoked = true; svc.ApplyChangesWithDiagnostics(ref native, out diagnostics); });
        return new Newtonsoft.Json.Linq.JObject { ["created"] = true, ["diagnostics"] = new Newtonsoft.Json.Linq.JArray(diagnostics ?? new string[0]) };
    }, changed);
    return;
}
__EFX_NATIVE_READS__
__EFX_METADATA__
__EFX_AUTHORING__
__EFX_LIFECYCLE__
throw ferryError("UNQUALIFIED_OPERATION", "This Efx operation has a pending implementation or qualification disposition in schema.describe.");
