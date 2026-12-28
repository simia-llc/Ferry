object designerResult = null;
if (
    new[]
    {
        "libraries.search",
        "libraries.list",
        "functions.search",
        "functions.list",
        "library.info",
        "function.info",
        "workflow.get",
        "dependencies.cycle",
        "dependencies.order",
        "identifier.library",
        "identifier.function",
        "identifier.parameter",
    }.Contains(op)
)
{
    if (op == "functions.search")
        validateOptions(options, "Ice.Lib.EfxLibraryDesigner.FunctionSearchOptions");
    if (op == "function.info")
        validateOptions(options, "Ice.Lib.EfxLibraryDesigner.FunctionInfoSearchOptions");
    if (op == "library.info")
        validateOptions(options, "Ice.Lib.EfxLibraryDesigner.LibraryInfoSearchOptions");
    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
    {
        switch (op)
        {
            case "libraries.search":
                designerResult = svc.GetLibraryList(makeLibrarySearch(options));
                break;
            case "libraries.list":
                designerResult = svc.GetLibraryList2(
                    a.Value<string>("startsWith"),
                    a.Value<int>("kind"),
                    a.Value<int>("rollOutMode"),
                    a.Value<int>("status")
                );
                break;
            case "functions.search":
                designerResult = svc.GetFunctionList(
                    new Ice.Lib.EfxLibraryDesigner.FunctionSearchOptions(
                        (string)option(options, "libraryID"),
                        (Ice.Lib.EfxLibraryDesigner.SearchKind)optionInt(options, "kind"),
                        (string)option(options, "functionIDStartsWith")
                    )
                );
                break;
            // The server takes (libraryID, kind, functionIDStartsWith) on every lane; 12.2 and 12.1 refused the reverse order.
            case "functions.list":
                designerResult = svc.GetFunctionList2(
                    required("libraryId"),
                    a.Value<int>("kind"),
                    a.Value<string>("functionIDStartsWith")
                );
                break;
            case "library.info":
                designerResult = svc.GetLibraryInfo(
                    new Ice.Lib.EfxLibraryDesigner.LibraryInfoSearchOptions(
                        (string)option(options, "libraryId")
                    )
                );
                break;
            case "function.info":
                designerResult = svc.GetFunctionInfo(
                    new Ice.Lib.EfxLibraryDesigner.FunctionInfoSearchOptions(
                        (string)option(options, "libraryId"),
                        (string)option(options, "functionId")
                    )
                );
                break;
            case "workflow.get":
                designerResult = svc.GetKineticFunction(required("libraryId"), required("functionId"));
                break;
            case "dependencies.cycle":
                designerResult = svc.DetectCircularReferences(
                    required("libraryId"),
                    selectedIds("referencedLibraries")
                );
                break;
            case "dependencies.order":
                designerResult = svc.DetermineInstallationOrder(selectedIds("libraryIds"));
                break;
            case "identifier.library":
                designerResult = svc.IsValidLibraryId(required("proposedValue"));
                break;
            case "identifier.function":
                designerResult = svc.IsValidFunctionId(required("proposedValue"));
                break;
            case "identifier.parameter":
                designerResult = svc.IsValidFunctionParam(required("proposedValue"));
                break;
        }
    });
    if (op == "library.info")
    {
        var info = Newtonsoft.Json.Linq.JObject.FromObject(designerResult);
        var signatures = new Newtonsoft.Json.Linq.JArray();
        foreach (
            var function in (
                (Newtonsoft.Json.Linq.JArray)info["Functions"]
            ).OfType<Newtonsoft.Json.Linq.JObject>()
        )
        {
            var rows = function["SignatureData"] as Newtonsoft.Json.Linq.JArray;
            if (rows != null)
                foreach (var signature in rows.OfType<Newtonsoft.Json.Linq.JObject>())
                {
                    var row = (Newtonsoft.Json.Linq.JObject)signature.DeepClone();
                    row["LibraryId"] = function["LibraryId"];
                    row["FunctionId"] = function["FunctionId"];
                    signatures.Add(row);
                }
            function.Remove("SignatureData");
        }
        info["signatures"] = signatures;
        // Library identity: the stored GlobalID and Revision, and definitionSha256.
        // The digest covers library settings, Functions, signatures and references. It costs one extra GetLibrary.
        // A failure here never fails library.info. Identity is then null and identityError names the reason.
        try
        {
            string identityId = info.Value<string>("LibraryId")
                ?? info.Value<string>("LibraryID")
                ?? (string)option(options, "libraryId");
            var identityDefinition = readLibrary(identityId);
            var identityRow = (identityDefinition["EfxLibrary"] as Newtonsoft.Json.Linq.JArray)
                ?.OfType<Newtonsoft.Json.Linq.JObject>()
                .FirstOrDefault(row =>
                    String.Equals(
                        row.Value<string>("LibraryID"),
                        identityId,
                        StringComparison.OrdinalIgnoreCase
                    )
                );
            if (identityRow == null)
                throw ferryError("NOT_FOUND", "The native library definition is unavailable.");
            // Row-version, audit and environment-bound columns are left out. Then one library gives one digest in every environment.
            // Environment-bound means owner, owning company, publish state, Epicor version and the company mapping table.
            var volatileColumn = new System.Text.RegularExpressions.Regex(
                "^(SysRowID|SysRevID|RowMod|BitFlag|Revision|GlobalID|Locked(By|On|From)|(Created|Changed|Updated|LastUpdated)(By|On|Date)?|Owner|OwnedByCompany|Company|EpicorVersion|Published|PackageVersion|Publisher)$"
            );
            var identityTables = new Newtonsoft.Json.Linq.JObject();
            foreach (
                var table in identityDefinition
                    .Properties()
                    .Where(p => p.Value is Newtonsoft.Json.Linq.JArray && p.Name != "EfxLibraryMapping")
                    .OrderBy(p => p.Name, StringComparer.Ordinal)
            )
            {
                // Rows are kept as objects (no re-parse: Json.NET would turn date-like strings into dates) and ordered by their compact text.
                var rows = ((Newtonsoft.Json.Linq.JArray)table.Value)
                    .OfType<Newtonsoft.Json.Linq.JObject>()
                    .Select(row =>
                    {
                        var kept = new Newtonsoft.Json.Linq.JObject();
                        foreach (
                            var cell in row.Properties()
                                .Where(c => !volatileColumn.IsMatch(c.Name))
                                .OrderBy(c => c.Name, StringComparer.Ordinal)
                        )
                            kept[cell.Name] = cell.Value.DeepClone();
                        return kept;
                    })
                    .OrderBy(kept => kept.ToString(Newtonsoft.Json.Formatting.None), StringComparer.Ordinal)
                    .ToArray();
                identityTables[table.Name] = new Newtonsoft.Json.Linq.JArray(rows);
            }
            info["identity"] = new Newtonsoft.Json.Linq.JObject
            {
                ["globalId"] =
                    identityRow["GlobalID"] == null
                    || identityRow["GlobalID"].Type == Newtonsoft.Json.Linq.JTokenType.Null
                        ? null
                        : identityRow["GlobalID"].ToString(),
                ["revision"] = identityRow["Revision"]?.DeepClone(),
                ["definitionSha256"] = digest(identityTables),
            };
        }
        catch (Exception identityFailure)
        {
            info["identity"] = null;
            info["identityError"] = identityFailure.Data["Ferry.v1.Code"] as string ?? "OPERATION_FAILED";
        }
        respond(info);
        return;
    }
    // Workflow text is a labeled native content representation, not a control request.
    if (designerResult is string && op == "workflow.get")
        respond(
            new
            {
                representation = "workflow.json",
                content = (string)designerResult,
                nativeSourceView = "designer.GetKineticFunction",
            }
        );
    else if (designerResult is string)
        respond(
            new { valid = String.IsNullOrEmpty((string)designerResult), nativeMessage = (string)designerResult }
        );
    else if (designerResult is bool)
        respond(new { valid = (bool)designerResult });
    else if (designerResult is System.Collections.Generic.IEnumerable<string>)
        respond(new { identities = designerResult });
    else
        respond(designerResult);
    return;
}
