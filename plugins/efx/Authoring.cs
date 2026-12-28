// Publisher TypeRefData setters require the exact enum underlying type, not JSON Int64.
Func<Newtonsoft.Json.Linq.JToken, Epicor.Customization.Metadata.TypeRefData> nativeTypeData = null;
nativeTypeData = token =>
{
    if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null)
        return null;
    var row = (Newtonsoft.Json.Linq.JObject)token;
    return new Epicor.Customization.Metadata.TypeRefData
    {
        WellknownType = (Epicor.Customization.Metadata.EcfTypeKind)row.Value<int>("wellknownType"),
        Namespace = row.Value<string>("namespace"),
        Name = row.Value<string>("name"),
        Assembly = row.Value<string>("assembly"),
        Options = row.Value<int>("options"),
        ElementType = nativeTypeData(row["elementType"]),
        GenericArguments = (row["genericArguments"] as Newtonsoft.Json.Linq.JArray)
            ?.Select(nativeTypeData)
            .ToArray(),
    };
};
Func<Newtonsoft.Json.Linq.JToken, Epicor.Customization.Metadata.TypeRef> nativeTypeRef = token =>
    Epicor.Customization.Metadata.TypeRef.FromData(nativeTypeData(token));
if (a["typeRefs"] is Newtonsoft.Json.Linq.JArray typeRows)
{
    var records = typeRows
        .OfType<Newtonsoft.Json.Linq.JObject>()
        .ToDictionary(row => row.Value<string>("typeId"), StringComparer.Ordinal);
    var arguments = a["typeArguments"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
    var active = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    Func<string, Newtonsoft.Json.Linq.JObject> buildType = null;
    buildType = id =>
    {
        if (id == null || !records.ContainsKey(id) || !active.Add(id))
            throw ferryError(
                "INVALID_REQUEST",
                "Type references must identify an existing acyclic input graph."
            );
        var row = (Newtonsoft.Json.Linq.JObject)records[id].DeepClone();
        var element = row.Value<string>("elementTypeId");
        if (element != null)
            row["elementType"] = buildType(element);
        var generic = arguments
            .Where(argument => argument.Value<string>("typeId") == id)
            .OrderBy(argument => argument.Value<int>("order"))
            .ToArray();
        if (
            generic.Select(argument => argument.Value<int>("order")).Distinct().Count() != generic.Length
            || generic.Any(argument => argument.Value<int>("order") < 0)
        )
            throw ferryError("INVALID_REQUEST", "Generic argument order must be explicit and unique.");
        row["genericArguments"] = new Newtonsoft.Json.Linq.JArray(
            generic.Select(argument => buildType(argument.Value<string>("argumentTypeId")))
        );
        active.Remove(id);
        return row;
    };
    a["typeRef"] = buildType(required("typeRefId"));
}
if (
    op.StartsWith("validation.", StringComparison.Ordinal)
    || op.StartsWith("completion.", StringComparison.Ordinal)
    || op.StartsWith("authoring.", StringComparison.Ordinal)
    || op == "expression.preprocess"
)
{
    object result = null;
    if (
        op.StartsWith("validation.", StringComparison.Ordinal)
        || op.StartsWith("completion.", StringComparison.Ordinal)
    )
    {
        var definition = getLibrary(required("libraryId"));
        if (
            a.Value<string>("expectedDigest") != null
            && a.Value<string>("expectedDigest") != digest(definition)
        )
            throw ferryError("CONFLICT", "The unsaved draft's base definition changed.");
        definition = applyChanges(definition, a);
        var selectedFunction = definition["EfxFunction"]
            .SingleOrDefault(row => row.Value<string>("FunctionID") == required("functionId"));
        if (selectedFunction == null)
            throw ferryError("NOT_FOUND", "Draft Function not found.");
        if (
            op == "validation.workflow"
            && (selectedFunction.Value<string>("Body") ?? "")
                .TrimStart()
                .StartsWith("<", StringComparison.Ordinal)
        )
        {
            string workflow = null;
            this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
                workflow = svc.GetKineticFunction(libraryId, functionId)
            );
            selectedFunction["Body"] = normalizeWorkflow(parseObject(workflow))
                .ToString(Newtonsoft.Json.Formatting.None);
        }
        var context = new Newtonsoft.Json.Linq.JObject
        {
            ["FunctionKind"] = selectedFunction.Value<int>("Kind") == 2 ? 3 : 2,
            ["SupportsAdvancedFeatures"] = true,
            ["EfxLibrary"] = definition,
            ["EfxCurrentFunctionId"] = functionId,
        };
        var snippet = new Newtonsoft.Json.Linq.JObject
        {
            ["Code"] = a.Value<string>("source"),
            ["IsCondition"] = a.Value<bool?>("isCondition") ?? false,
        };
        string functionDefinition = context.ToString(Newtonsoft.Json.Formatting.None);
        string snippetWithScope = snippet.ToString(Newtonsoft.Json.Formatting.None);
        this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
        {
            switch (op)
            {
                case "validation.code":
                    result = svc.ValidateCustomCode(
                        snippetWithScope,
                        functionDefinition,
                        a.Value<bool?>("isAsync") ?? false
                    );
                    break;
                case "completion.code":
                    result = svc.GetCustomCodeCompletionInfo(
                        snippetWithScope,
                        a.Value<int>("position"),
                        functionDefinition,
                        a.Value<bool?>("isAsync") ?? false
                    );
                    break;
                case "validation.expression":
                    result = svc.ValidateExpression(a.Value<string>("expressionWithScope"), functionDefinition);
                    break;
                case "completion.expression":
                    result = svc.GetExpressionCodeCompletionInfo(
                        a.Value<string>("expressionWithScope"),
                        a.Value<int>("position"),
                        functionDefinition
                    );
                    break;
                case "validation.workflow":
                    result = svc.ValidateKineticWidgetFunction(
                        definition.ToString(Newtonsoft.Json.Formatting.None),
                        functionId
                    );
                    break;
            }
        });
        if (result == null)
            throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "The native draft validator returned no result.");
        var output = Newtonsoft.Json.Linq.JObject.FromObject(result);
        output["draftRevision"] = required("draftRevision");
        if (op.StartsWith("validation.", StringComparison.Ordinal))
        {
            var errors =
                output["diagnostics"] as Newtonsoft.Json.Linq.JArray
                ?? output["BpValidation"] as Newtonsoft.Json.Linq.JArray
                ?? new Newtonsoft.Json.Linq.JArray();
            output["diagnostics"] = errors;
            // Workflow validation treats severity 1 or lower as an error. ValidateCustomCode and ValidateExpression
            // return CodeDiagnostic rows, where severity 2 is CodeDiagnosticSevertity.Error.
            output["valid"] = !errors.Any(row =>
                op == "validation.workflow"
                    ? row.Value<int?>("Severity") <= 1
                    : (row.Value<int?>("Severity") ?? row.Value<int?>("severity")) == 2
            );
            output["diagnosticOrigin"] = "native-unsaved-validator";
        }
        respond(output);
        return;
    }
    if (
        op == "authoring.serviceKinds"
        || op == "authoring.services"
        || op == "authoring.serviceApi"
        || op == "authoring.tableset"
        || op == "authoring.tablesetInCompany"
    )
    {
        this.CallService<Ice.Contracts.EcfToolsSvcContract>(svc =>
        {
            switch (op)
            {
                case "authoring.serviceKinds":
                    result = svc.GetAvailableServiceKinds();
                    break;
                case "authoring.services":
                    result = svc.GetAvailableServices(required("systemCode"), required("serviceKind"));
                    break;
                case "authoring.serviceApi":
                    result = svc.GetServiceApi(
                        new Epicor.Typed.ServiceId(
                            Epicor.Typed.ProductCode.FromString(
                                a["serviceId"]["product"].Value<string>("value")
                            ),
                            Epicor.Typed.ServiceKind.FromString(a["serviceId"]["kind"].Value<string>("value")),
                            a["serviceId"].Value<string>("name")
                        )
                    );
                    break;
                case "authoring.tableset":
                    result = svc.GetTablesetInfo(
                        nativeTypeRef(a["typeRef"]),
                        a.Value<bool?>("ignoreExtensions") ?? false
                    );
                    break;
                case "authoring.tablesetInCompany":
                    result = svc.GetTablesetInfoInCompany(nativeTypeRef(a["typeRef"]), required("inCompany"));
                    break;
            }
        });
    }
    else
        this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
        {
            switch (op)
            {
                case "authoring.widgets":
                    result = svc.GetWidgets();
                    break;
                case "authoring.eol":
                    result = svc.GetEndOfLineSequence();
                    break;
                case "authoring.references":
                    result = svc.GetAvailableReferencesWithFilter(
                        required("referenceGroup"),
                        a.Value<string>("filter"),
                        a.Value<int>("pageNum"),
                        a.Value<int>("pageSize")
                    );
                    break;
                case "authoring.dbEntities":
                    result = svc.GetDBEntityList(a.Value<string>("nameStartsWith"));
                    break;
                case "authoring.entities":
                    result = svc.GetEntityList(
                        required("source"),
                        (Ice.Contracts.BO.BpMethod.EntityFilter)a.Value<int>("filter"),
                        a.Value<bool?>("withDirectivesOnly") ?? false
                    );
                    break;
                case "authoring.identifier":
                    result = svc.IsValidIdentifier(required("varName"));
                    break;
                case "authoring.types":
                    result = svc.GetMatchedTypes(
                        required("assemblyId"),
                        a.Value<string>("baseType"),
                        a.Value<string>("typeStartsWith"),
                        a.Value<string>("typeEndsWith")
                    );
                    break;
                case "expression.preprocess":
                    result = svc.PreProcessExpression(
                        required("expressionDefinition"),
                        (
                            (Newtonsoft.Json.Linq.JObject)(
                                a["rowVariables"] ?? new Newtonsoft.Json.Linq.JObject()
                            )
                        )
                            .Properties()
                            .ToDictionary(
                                row => row.Name,
                                row => nativeTypeRef(row.Value),
                                StringComparer.Ordinal
                            )
                    );
                    break;
            }
        });
    if (
        result != null
        && new[]
        {
            "authoring.serviceKinds",
            "authoring.serviceApi",
            "authoring.tableset",
            "authoring.tablesetInCompany",
        }.Contains(op)
    )
    {
        respond(authoringMetadata(op, result));
        return;
    }
    if (result == null)
        respond(new { available = false });
    else if (result is string || result is bool)
        respond(new { value = result });
    else if (result is System.Collections.IEnumerable && !(result is Newtonsoft.Json.Linq.JObject))
        respond(new { items = result });
    else
        respond(result);
    return;
}
