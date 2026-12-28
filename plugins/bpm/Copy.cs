// Copy is a native GetNew/Update composite. Preview is read-only; apply journals every native ID
// before the first Update. A lost reply never authorizes replay under another operation ID.
if (op == "copy.preview" || op == "copy.apply")
{
    string copySource = checkedSource(required("source")),
        targetSource = checkedSource(a.Value<string>("targetSource") ?? copySource);
    string sourceCode = a.Value<string>("methodCode"),
        sourceGroup = a.Value<string>("directiveGroup"),
        targetCode = a.Value<string>("targetMethodCode");
    if (
        copySource == "DQ"
        && sourceCode != null
        && !sourceCode.StartsWith("Ice." + Session.CompanyID + "/", StringComparison.Ordinal)
    )
        throw ferryError("INVALID_REQUEST", "DQ copy is limited to the current company.");
    string targetGroup = a.Value<string>("targetGroup"),
        rewrite = a.Value<string>("rewriteMethodReferences") ?? "none";
    if (rewrite != "none" && rewrite != "rewrite")
        throw ferryError("INVALID_REQUEST", "rewriteMethodReferences is none or rewrite.");
    if (
        a["enable"] != null
        && (a["enable"].Type != Newtonsoft.Json.Linq.JTokenType.Boolean || a.Value<bool>("enable"))
    )
        throw ferryError(
            "INVALID_REQUEST",
            "Copies are created disabled. Enable them separately with setEnabled and validation require."
        );
    if (String.IsNullOrEmpty(sourceCode) && sourceGroup == null)
        throw ferryError("INVALID_REQUEST", "Select an exact methodCode or directiveGroup.");
    var chosenIds = a["directiveIds"] as Newtonsoft.Json.Linq.JArray;
    var ids = chosenIds
        ?.Select(row =>
            directiveGuid(
                    row.Type == Newtonsoft.Json.Linq.JTokenType.String
                        ? (string)row
                        : row.Value<string>("value")
                )
                .ToString("D")
        )
        .ToArray();
    if (
        ids != null
        && (ids.Length == 0 || ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Length)
    )
        throw ferryError("INVALID_REQUEST", "directiveIds must contain unique nonempty native IDs.");
    var sourceRows =
        sourceCode != null
            ? getMethod(copySource, sourceCode)
            : readRows(copySource, "", whereEquals("DirectiveGroup", sourceGroup));
    var selected = sourceRows["BpDirective"]
        .OfType<Newtonsoft.Json.Linq.JObject>()
        .Where(row =>
            (sourceGroup == null || row.Value<string>("DirectiveGroup") == sourceGroup)
            && (ids == null || ids.Contains(row.Value<string>("DirectiveID"), StringComparer.OrdinalIgnoreCase))
        )
        .ToArray();
    if (
        ids != null
        && ids.Any(id =>
            !selected.Any(row =>
                String.Equals(row.Value<string>("DirectiveID"), id, StringComparison.OrdinalIgnoreCase)
            )
        )
    )
        throw ferryError("NOT_FOUND", "A selected source directive is absent from the exact method/group.");
    var suppliedMappings =
        a["methodMappings"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
    if (
        suppliedMappings.Any(row =>
            !(row is Newtonsoft.Json.Linq.JObject)
            || String.IsNullOrEmpty(row.Value<string>("methodCode"))
            || String.IsNullOrEmpty(row.Value<string>("targetMethodCode"))
        )
        || suppliedMappings
            .Select(row => row.Value<string>("methodCode"))
            .Distinct(StringComparer.Ordinal)
            .Count() != suppliedMappings.Count
    )
        throw ferryError(
            "INVALID_REQUEST",
            "methodMappings needs one exact source methodCode and targetMethodCode per mapped method."
        );
    var mappings = new Newtonsoft.Json.Linq.JArray();
    var selections = new Newtonsoft.Json.Linq.JArray();
    var skipped = new Newtonsoft.Json.Linq.JArray();
    var problems = new Newtonsoft.Json.Linq.JArray();
    var compatibility = new Newtonsoft.Json.Linq.JArray();
    var variables = new Newtonsoft.Json.Linq.JArray();
    var sites = new Newtonsoft.Json.Linq.JArray();
    var prepared = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(
        StringComparer.Ordinal
    );
    var targetBases = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(
        StringComparer.Ordinal
    );
    var names = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.HashSet<string>>(
        StringComparer.Ordinal
    );
    bool compatibilityComplete = true,
        rewriteComplete = true;
    foreach (
        var byMethod in selected
            .GroupBy(row => row.Value<string>("BpMethodCode"), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
    )
    {
        string fromCode = byMethod.Key;
        var from = methodSubset(sourceRows, copySource, fromCode);
        requireReviewedShape(from);
        string mapped = suppliedMappings
            .SingleOrDefault(row => row.Value<string>("methodCode") == fromCode)
            ?.Value<string>("targetMethodCode")
            ?? targetCode;
        string queryTarget = a.Value<string>("targetQueryId");
        // targetQueryId is the real BAQ ID; its method code spells '-' as '_' as Epicor does.
        if (mapped == null && queryTarget != null && copySource == "DQ" && targetSource == "DQ")
            mapped =
                "Ice."
                + Session.CompanyID
                + "/"
                + dqQueryName(queryTarget)
                + fromCode.Substring(fromCode.LastIndexOf('.'));
        if (String.IsNullOrEmpty(mapped))
            throw ferryError(
                "INVALID_REQUEST",
                "A group with multiple methods needs explicit methodMappings, or targetQueryId for matching DQ methods."
            );
        if (
            targetSource == "DQ"
            && !mapped.StartsWith("Ice." + Session.CompanyID + "/", StringComparison.Ordinal)
        )
            throw ferryError("INVALID_REQUEST", "The DQ target must be in the current company.");
        if (
            copySource == "DQ"
            && !fromCode.StartsWith("Ice." + Session.CompanyID + "/", StringComparison.Ordinal)
        )
            throw ferryError("INVALID_REQUEST", "The DQ source group contains another company's method.");
        if (
            selected.Select(row => row.Value<string>("BpMethodCode")).Distinct(StringComparer.Ordinal).Count()
                > 1
            && targetCode != null
            && suppliedMappings.Count == 0
            && queryTarget == null
        )
            throw ferryError(
                "INVALID_REQUEST",
                "A single targetMethodCode cannot implicitly map a multi-method group; use methodMappings."
            );
        string targetKey = targetSource + "\0" + mapped;
        var target = readMethod(targetSource, mapped);
        bool registered = target["BpMethod"].Count() == 1;
        mappings.Add(
            new Newtonsoft.Json.Linq.JObject
            {
                ["methodCode"] = fromCode,
                ["targetMethodCode"] = mapped,
                ["sourceDigest"] = methodDigest(from),
                ["targetDigest"] = methodDigest(target),
                ["targetRegistered"] = registered,
            }
        );
        if (!registered)
            problems.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["code"] = "METHOD_NOT_REGISTERED",
                    ["source"] = targetSource,
                    ["methodCode"] = mapped,
                    ["reason"] = "Register the target as a separate explicit operation before copying",
                }
            );
        else
            requireReviewedShape(target);
        if (!targetBases.ContainsKey(targetKey))
        {
            targetBases[targetKey] = target;
            prepared[targetKey] = (Newtonsoft.Json.Linq.JObject)target.DeepClone();
            names[targetKey] = new System.Collections.Generic.HashSet<string>(
                target["BpDirective"].Select(row => row.Value<string>("Name")),
                StringComparer.OrdinalIgnoreCase
            );
        }
        var fromArgs = from["BpArgument"].OrderBy(row => row.Value<int>("Order")).ToArray();
        var toArgs = target["BpArgument"].OrderBy(row => row.Value<int>("Order")).ToArray();
        foreach (
            int order in fromArgs
                .Select(row => row.Value<int>("Order"))
                .Concat(toArgs.Select(row => row.Value<int>("Order")))
                .Distinct()
                .OrderBy(value => value)
        )
        {
            var left = fromArgs.SingleOrDefault(row => row.Value<int>("Order") == order);
            var right = toArgs.SingleOrDefault(row => row.Value<int>("Order") == order);
            foreach (string field in new[] { "BpArgumentName", "Direction", "Type", "TypeInfo" })
                if (!Newtonsoft.Json.Linq.JToken.DeepEquals(left?[field], right?[field]))
                    compatibility.Add(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["methodCode"] = fromCode,
                            ["targetMethodCode"] = mapped,
                            ["kind"] = "argument-difference",
                            ["order"] = order,
                            ["field"] = field,
                            ["sourceValue"] = left?[field],
                            ["targetValue"] = right?[field],
                        }
                    );
        }
        if (copySource == "DQ" && targetSource == "DQ")
        {
            try
            {
                Func<string, Newtonsoft.Json.Linq.JArray> columns = code =>
                {
                    string head = code.Substring(0, code.LastIndexOf('.'));
                    int slash = head.IndexOf('/');
                    if (slash < 0 || head.Substring(4, slash - 4) != Session.CompanyID)
                        throw ferryError("INVALID_REQUEST", "DQ copy metadata must be in the current company.");
                    // GetByID takes the real QueryID, which the method code's '_' may hide (dqQueryIdFor).
                    string realQueryId = dqQueryIdFor(head.Substring(slash + 1));
                    object query = null;
                    this.CallService<Ice.Contracts.BAQDesignerSvcContract>(svc =>
                        query = svc.GetByID(realQueryId)
                    );
                    var dataset = Newtonsoft.Json.Linq.JObject.FromObject(query);
                    var tops = dataset["QuerySubQueryDesigner"]
                        .Where(row => row.Value<string>("Type") == "TopLevel")
                        .Select(row => row["SubQueryID"].ToString())
                        .ToArray();
                    if (tops.Length != 1)
                        throw ferryError(
                            "UNQUALIFIED_NATIVE_SHAPE",
                            "No unique top-level BAQ subquery metadata."
                        );
                    return new Newtonsoft.Json.Linq.JArray(
                        dataset["QueryFieldDesigner"]
                            .Where(row => row["SubQueryID"].ToString() == tops[0])
                            .Select(row => new Newtonsoft.Json.Linq.JObject
                            {
                                ["alias"] = row["Alias"],
                                ["dataType"] = row["DataType"],
                            })
                    );
                };
                var left = columns(fromCode);
                var right = columns(mapped);
                foreach (var column in left)
                {
                    string alias = column.Value<string>("alias");
                    if (String.IsNullOrEmpty(alias))
                    {
                        compatibilityComplete = false;
                        compatibility.Add(
                            new Newtonsoft.Json.Linq.JObject
                            {
                                ["methodCode"] = fromCode,
                                ["kind"] = "result-column-alias-unavailable",
                            }
                        );
                        continue;
                    }
                    var match = right.SingleOrDefault(row => row.Value<string>("alias") == alias);
                    compatibility.Add(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["methodCode"] = fromCode,
                            ["targetMethodCode"] = mapped,
                            ["kind"] =
                                match == null ? "result-column-missing"
                                : column.Value<string>("dataType") == match.Value<string>("dataType")
                                    ? "result-column-present"
                                : "result-column-type-difference",
                            ["alias"] = alias,
                            ["sourceType"] = column["dataType"],
                            ["targetType"] = match?["dataType"],
                        }
                    );
                }
            }
            catch (Exception failure)
            {
                compatibilityComplete = false;
                compatibility.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["methodCode"] = fromCode,
                        ["targetMethodCode"] = mapped,
                        ["kind"] = "result-columns-unavailable",
                        ["reason"] = failure.Message,
                    }
                );
            }
        }
        foreach (
            var original in byMethod
                .OrderBy(row => row.Value<int>("DirectiveType"))
                .ThenBy(row => row.Value<int>("Order"))
                .ThenBy(row => row.Value<string>("DirectiveID"), StringComparer.Ordinal)
        )
        {
            string id = original.Value<string>("DirectiveID"),
                name = original.Value<string>("Name");
            if (generatedDirective(original))
            {
                skipped.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["directiveId"] = id,
                        ["methodCode"] = fromCode,
                        ["code"] = "DIRECTIVE_GENERATED",
                        ["reason"] = "Target BAQ owns its generated ## directives",
                    }
                );
                continue;
            }
            if (original.Value<bool?>("IsProtected") == true)
            {
                problems.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["code"] = "DIRECTIVE_PROTECTED",
                        ["directiveId"] = id,
                        ["methodCode"] = fromCode,
                    }
                );
                continue;
            }
            int type = original.Value<int>("DirectiveType");
            if (targetSource == "DB" ? type < 0 || type > 1 : type < 1 || type > 3)
                problems.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["code"] = "DIRECTIVE_TYPE_INCOMPATIBLE",
                        ["directiveId"] = id,
                        ["directiveType"] = type,
                        ["targetSource"] = targetSource,
                    }
                );
            string newName = name;
            long suffix = 1;
            while (names[targetKey].Contains(newName))
            {
                newName =
                    name + " (copy " + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
                suffix = checked(suffix + 1);
            }
            names[targetKey].Add(newName);
            string body = original.Value<string>("Body") ?? "";
            Newtonsoft.Json.Linq.JObject copyGraph = null;
            if (body.Length > 0)
            {
                try
                {
                    copyGraph = parseObject(liveWorkflow(directiveGuid(id)));
                    if (copyGraph["Variables"] is Newtonsoft.Json.Linq.JArray locals)
                        foreach (var local in locals)
                            variables.Add(
                                new Newtonsoft.Json.Linq.JObject
                                {
                                    ["directiveId"] = id,
                                    ["name"] = local["Name"],
                                    ["typeJson"] = (local["TypeData"] ?? local["Type"])?.ToString(
                                        Newtonsoft.Json.Formatting.None
                                    ),
                                }
                            );
                }
                catch (Exception failure)
                {
                    compatibilityComplete = false;
                    compatibility.Add(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["directiveId"] = id,
                            ["kind"] = "local-variables-unavailable",
                            ["reason"] = "Native workflow metadata could not be read: " + failure.Message,
                        }
                    );
                }
                // ICE 4.3.200 refuses its own GetKineticDirective JSON on save (Links.$type), so that profile
                // rewrites the stored native body instead. The graph is still read above for its local variables.
                if (copyGraph != null && !bpmClassicApi)
                {
                    bool changedGraph = false;
                    Action<Newtonsoft.Json.Linq.JToken, string> walkCopy = null;
                    walkCopy = (token, path) =>
                    {
                        var array = token as Newtonsoft.Json.Linq.JArray;
                        if (array != null)
                        {
                            for (int n = 0; n < array.Count; n++)
                                walkCopy(array[n], path + "[" + n + "]");
                            return;
                        }
                        var obj = token as Newtonsoft.Json.Linq.JObject;
                        if (obj == null)
                            return;
                        string kind = obj.Value<string>("$type") ?? "";
                        if (
                            kind.Contains("CustomCode")
                            && obj["Code"]?.Type == Newtonsoft.Json.Linq.JTokenType.String
                        )
                        {
                            string sourceText = obj.Value<string>("Code");
                            try
                            {
                                var tokens = contentTokens(sourceText);
                                var patches = new System.Collections.Generic.List<Tuple<int, int, string>>();
                                foreach (
                                    var literal in tokens.Where(item =>
                                        item.Value<string>("kind") == "string"
                                        && item.Value<string>("value") == fromCode
                                    )
                                )
                                {
                                    var site = new Newtonsoft.Json.Linq.JObject
                                    {
                                        ["directiveId"] = id,
                                        ["representation"] = "code",
                                        ["path"] = path + ".Code",
                                        ["kind"] = "literal-method-identity",
                                        ["sourceMethodCode"] = fromCode,
                                        ["targetMethodCode"] = mapped,
                                        ["status"] = rewrite == "rewrite" ? "rewrite" : "observed",
                                        ["method"] = "csharp-literal-method-identity/1",
                                    };
                                    contentPosition(site, sourceText, literal.Value<int>("offset"));
                                    sites.Add(site);
                                    if (rewrite == "rewrite")
                                        patches.Add(
                                            Tuple.Create(
                                                literal.Value<int>("offset"),
                                                literal.Value<int>("length"),
                                                Newtonsoft.Json.JsonConvert.SerializeObject(mapped)
                                            )
                                        );
                                }
                                var document = new Newtonsoft.Json.Linq.JObject
                                {
                                    ["identity"] = new Newtonsoft.Json.Linq.JObject
                                    {
                                        ["source"] = copySource,
                                        ["methodCode"] = fromCode,
                                        ["directiveId"] = id,
                                    },
                                    ["representation"] = "code",
                                    ["text"] = sourceText,
                                    ["tokens"] = tokens,
                                };
                                for (int n = 0; n < tokens.Count; n++)
                                {
                                    var edge = contentEdge(document, n);
                                    if (
                                        edge == null
                                        || edge["to"] != null
                                            && edge["to"].Type != Newtonsoft.Json.Linq.JTokenType.Null
                                    )
                                        continue;
                                    var site = (Newtonsoft.Json.Linq.JObject)edge.DeepClone();
                                    site["directiveId"] = id;
                                    site["path"] = path + ".Code";
                                    site["status"] = "unresolved";
                                    sites.Add(site);
                                    rewriteComplete = false;
                                }
                                foreach (var patch in patches.OrderByDescending(item => item.Item1))
                                    sourceText =
                                        sourceText.Substring(0, patch.Item1)
                                        + patch.Item3
                                        + sourceText.Substring(patch.Item1 + patch.Item2);
                                if (patches.Count > 0)
                                {
                                    obj["Code"] = sourceText;
                                    changedGraph = true;
                                }
                            }
                            catch (Exception failure)
                            {
                                rewriteComplete = false;
                                sites.Add(
                                    new Newtonsoft.Json.Linq.JObject
                                    {
                                        ["directiveId"] = id,
                                        ["representation"] = "code",
                                        ["path"] = path + ".Code",
                                        ["status"] = "unresolved",
                                        ["reason"] = failure.Message,
                                    }
                                );
                            }
                        }
                        if (
                            System.Text.RegularExpressions.Regex.IsMatch(
                                kind,
                                "InvokeBOMethod|InvokeMethod|InvokeExternalMethod|InvokeEpicorFunction"
                            )
                        )
                        {
                            foreach (
                                var property in obj.Properties()
                                    .Where(member =>
                                        new[] { "MethodCode", "BpMethodCode", "Method" }.Contains(member.Name)
                                    )
                                    .ToArray()
                            )
                            {
                                if (property.Value.Type != Newtonsoft.Json.Linq.JTokenType.String)
                                {
                                    rewriteComplete = false;
                                    sites.Add(
                                        new Newtonsoft.Json.Linq.JObject
                                        {
                                            ["directiveId"] = id,
                                            ["representation"] = "workflow.json",
                                            ["path"] = path + "." + property.Name,
                                            ["status"] = "unresolved",
                                            ["reason"] = "Non-literal native method target",
                                        }
                                    );
                                    continue;
                                }
                                string value = (string)property.Value;
                                bool exact = value == fromCode,
                                    dynamic =
                                        value.StartsWith("[", StringComparison.Ordinal)
                                        || value.StartsWith("{", StringComparison.Ordinal);
                                if (!exact && !dynamic)
                                    continue;
                                sites.Add(
                                    new Newtonsoft.Json.Linq.JObject
                                    {
                                        ["directiveId"] = id,
                                        ["representation"] = "workflow.json",
                                        ["path"] = path + "." + property.Name,
                                        ["widget"] = kind,
                                        ["kind"] = "declared-widget-method-call",
                                        ["sourceMethodCode"] = exact ? fromCode : null,
                                        ["targetMethodCode"] = exact ? mapped : null,
                                        ["status"] =
                                            dynamic ? "unresolved"
                                            : rewrite == "rewrite" ? "rewrite"
                                            : "observed",
                                        ["method"] = "native-kinetic-exact-method-field/1",
                                    }
                                );
                                if (dynamic)
                                    rewriteComplete = false;
                                else if (rewrite == "rewrite")
                                {
                                    property.Value = mapped;
                                    changedGraph = true;
                                }
                            }
                        }
                        foreach (var property in obj.Properties().ToArray())
                            if (property.Name != "Code" || !kind.Contains("CustomCode"))
                                walkCopy(property.Value, path + "." + property.Name);
                    };
                    walkCopy(copyGraph, "$");
                    if (changedGraph)
                        body = copyGraph.ToString(Newtonsoft.Json.Formatting.None);
                }
                else
                    try
                    {
                        var xml = System.Xml.Linq.XDocument.Parse(
                            body,
                            System.Xml.Linq.LoadOptions.PreserveWhitespace
                                | System.Xml.Linq.LoadOptions.SetLineInfo
                        );
                        // Exact native method-code fields are qualified; expression-valued targets remain unresolved.
                        foreach (var element in xml.Descendants())
                        {
                            var cells = new System.Collections.Generic.List<
                                Tuple<string, string, Action<string>>
                            >();
                            foreach (var attribute in element.Attributes())
                                cells.Add(
                                    Tuple.Create(
                                        attribute.Name.LocalName,
                                        attribute.Value,
                                        new Action<string>(value => attribute.Value = value)
                                    )
                                );
                            if (!element.HasElements)
                                cells.Add(
                                    Tuple.Create(
                                        element.Name.LocalName,
                                        element.Value,
                                        new Action<string>(value => element.Value = value)
                                    )
                                );
                            foreach (var cell in cells)
                            {
                                string field = cell.Item1.Split('.').Last();
                                if (field == "Code")
                                {
                                    var tokens = contentTokens(cell.Item2);
                                    var patches = new System.Collections.Generic.List<
                                        Tuple<int, int, string>
                                    >();
                                    foreach (
                                        var token in tokens.Where(token =>
                                            token.Value<string>("kind") == "string"
                                            && token.Value<string>("value") == fromCode
                                        )
                                    )
                                    {
                                        var site = new Newtonsoft.Json.Linq.JObject
                                        {
                                            ["directiveId"] = id,
                                            ["representation"] = "code",
                                            ["field"] = field,
                                            ["kind"] = "literal-method-identity",
                                            ["sourceMethodCode"] = fromCode,
                                            ["targetMethodCode"] = mapped,
                                            ["status"] = rewrite == "rewrite" ? "rewrite" : "observed",
                                            ["method"] = "csharp-literal-method-identity/1",
                                        };
                                        contentPosition(site, cell.Item2, token.Value<int>("offset"));
                                        sites.Add(site);
                                        if (rewrite == "rewrite")
                                            patches.Add(
                                                Tuple.Create(
                                                    token.Value<int>("offset"),
                                                    token.Value<int>("length"),
                                                    Newtonsoft.Json.JsonConvert.SerializeObject(mapped)
                                                )
                                            );
                                    }
                                    string code = cell.Item2;
                                    foreach (var patch in patches.OrderByDescending(value => value.Item1))
                                        code =
                                            code.Substring(0, patch.Item1)
                                            + patch.Item3
                                            + code.Substring(patch.Item1 + patch.Item2);
                                    if (patches.Count > 0)
                                        cell.Item3(code);
                                    continue;
                                }
                                if (field != "MethodCode" && field != "BpMethodCode")
                                    continue;
                                bool exact = cell.Item2 == fromCode;
                                bool dynamic =
                                    cell.Item2.StartsWith("[", StringComparison.Ordinal)
                                    || cell.Item2.StartsWith("{", StringComparison.Ordinal);
                                if (!exact && !dynamic)
                                    continue;
                                if (dynamic)
                                    rewriteComplete = false;
                                var line = (System.Xml.IXmlLineInfo)element;
                                sites.Add(
                                    new Newtonsoft.Json.Linq.JObject
                                    {
                                        ["directiveId"] = id,
                                        ["representation"] = "workflow.native.xml",
                                        ["field"] = cell.Item1,
                                        ["kind"] = "declared-widget-method-call",
                                        ["line"] = line.HasLineInfo() ? line.LineNumber : 0,
                                        ["column"] = line.HasLineInfo() ? line.LinePosition : 0,
                                        ["sourceMethodCode"] = exact ? fromCode : null,
                                        ["targetMethodCode"] = exact ? mapped : null,
                                        ["status"] =
                                            dynamic ? "unresolved"
                                            : rewrite == "rewrite" ? "rewrite"
                                            : "observed",
                                        ["method"] = "native-xml-exact-method-field/1",
                                    }
                                );
                                if (exact && rewrite == "rewrite")
                                    cell.Item3(mapped);
                            }
                        }
                        if (rewrite == "rewrite")
                            body = xml.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
                    }
                    catch (Exception failure)
                    {
                        rewriteComplete = false;
                        sites.Add(
                            new Newtonsoft.Json.Linq.JObject
                            {
                                ["directiveId"] = id,
                                ["representation"] = "workflow.native.xml",
                                ["status"] = "unresolved",
                                ["reason"] = failure.Message,
                            }
                        );
                        if (rewrite == "rewrite")
                            problems.Add(
                                new Newtonsoft.Json.Linq.JObject
                                {
                                    ["code"] = "UNSUPPORTED_REPRESENTATION",
                                    ["directiveId"] = id,
                                    ["reason"] = "Requested rewrite cannot parse this native workflow",
                                }
                            );
                    }
            }
            // A 12.1 copy of a bodyless directive saves the empty workflow, as directive.create does.
            bool materializedEmpty = bpmTarget121 && body.Length == 0;
            if (materializedEmpty)
                body = emptyKineticWorkflow;
            var planned = (Newtonsoft.Json.Linq.JObject)original.DeepClone();
            planned["Name"] = newName;
            planned["Body"] = body;
            planned["IsEnabled"] = false;
            planned["Source"] = targetSource;
            planned["BpMethodCode"] = mapped;
            if (targetGroup != null)
                planned["DirectiveGroup"] = targetGroup;
            planned["_copySourceId"] = id;
            ((Newtonsoft.Json.Linq.JArray)prepared[targetKey]["BpDirective"]).Add(planned);
            selections.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["sourceDirectiveId"] = id,
                    ["methodCode"] = fromCode,
                    ["targetMethodCode"] = mapped,
                    ["name"] = name,
                    ["targetName"] = newName,
                    ["nameCollision"] = name != newName,
                    ["directiveType"] = type,
                    ["isEnabled"] = false,
                    ["bodySha256"] = sha(System.Text.Encoding.UTF8.GetBytes(body)),
                    ["emptyWorkflowMaterialized"] = materializedEmpty,
                }
            );
        }
    }
    if (
        suppliedMappings.Any(row =>
            !mappings.Any(mapped => mapped.Value<string>("methodCode") == row.Value<string>("methodCode"))
        )
    )
        throw ferryError("INVALID_REQUEST", "A supplied method mapping names no selected source method.");
    var facts = new Newtonsoft.Json.Linq.JObject
    {
        ["source"] = copySource,
        ["targetSource"] = targetSource,
        ["methodCode"] = sourceCode,
        ["directiveGroup"] = sourceGroup,
        ["targetMethodCode"] = targetCode,
        ["targetQueryId"] = a["targetQueryId"],
        ["targetGroup"] = targetGroup,
        ["rewriteMethodReferences"] = rewrite,
        ["enable"] = false,
        ["methodMappings"] = suppliedMappings.DeepClone(),
        ["company"] = Session.CompanyID,
        ["user"] = Session.UserID,
    };
    if (ids != null)
        facts["directiveIds"] = new Newtonsoft.Json.Linq.JArray(ids);
    string planDigest = digest(
        new Newtonsoft.Json.Linq.JObject
        {
            ["facts"] = facts,
            ["methods"] = mappings,
            ["selections"] = selections,
            ["skipped"] = skipped,
            ["problems"] = problems,
            ["compatibility"] = compatibility,
            ["variables"] = variables,
            ["sites"] = sites,
        }
    );
    if (op == "copy.preview")
    {
        respond(
            new
            {
                schema = "bpm-copy/1",
                facts,
                planDigest,
                canApply = problems.Count == 0,
                methods = mappings,
                selections,
                skipped,
                problems,
                compatibility,
                variables,
                sites,
                compatibilityComplete,
                rewriteCoverageComplete = rewriteComplete,
                referenceCoverage = "exact native MethodCode/BpMethodCode fields and literal method identities; dynamic and other grammars remain unresolved",
                allocation = "complete selected native method definitions and workflows; no native or owned write",
            }
        );
        return;
    }
    if (required("planDigest") != planDigest)
        throw ferryError("CONFLICT", "Copy source, target or preview facts changed; make a fresh preview.");
    if (problems.Count != 0)
    {
        string code = problems.Any(row => row.Value<string>("code") == "DIRECTIVE_PROTECTED")
            ? "DIRECTIVE_PROTECTED"
            : "COPY_PREVIEW_REFUSED";
        throw ferryError(
            code,
            "Copy preview contains a protected, absent or incompatible target. Nothing was updated."
        );
    }
    var expected = new Newtonsoft.Json.Linq.JObject
    {
        ["BpMethod"] = new Newtonsoft.Json.Linq.JArray(),
        ["BpDirective"] = new Newtonsoft.Json.Linq.JArray(),
        ["targets"] = new Newtonsoft.Json.Linq.JArray(),
    };
    var outcomes = new Newtonsoft.Json.Linq.JArray();
    foreach (var entry in prepared)
    {
        var current = targetBases[entry.Key];
        var changed = entry.Value;
        string code = current["BpMethod"][0].Value<string>("BpMethodCode");
        foreach (
            var planned in changed["BpDirective"]
                .OfType<Newtonsoft.Json.Linq.JObject>()
                .Where(row => row["_copySourceId"] != null)
                .ToArray()
        )
        {
            var defaults = nativeTableset(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["BpMethod"] = current["BpMethod"],
                    ["BpArgument"] = current["BpArgument"],
                    ["BpDirective"] = new Newtonsoft.Json.Linq.JArray(),
                    ["ExtensionTables"] = new Newtonsoft.Json.Linq.JArray(),
                }
            );
            int type = planned.Value<int>("DirectiveType");
            this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
                svc.GetNewBpDirectiveEx(ref defaults, targetSource, code, type)
            );
            var returned = Newtonsoft.Json.Linq.JObject.FromObject(defaults);
            nativeRows(returned);
            var created = (Newtonsoft.Json.Linq.JObject)
                returned["BpDirective"].Single(row => row.Value<string>("RowMod") == "A").DeepClone();
            foreach (
                var field in bpmFields.Where(row =>
                    row.Value<string>("table") == "BpDirective"
                    && (row.Value<string>("writeStatus") == "editable" || row.Value<string>("name") == "Body")
                )
            )
                created[field.Value<string>("name")] = planned[field.Value<string>("name")]?.DeepClone();
            created["IsEnabled"] = false;
            created["RowMod"] = "A";
            // Refuse a native row without a valid directive ID.
            directiveGuid(created.Value<string>("DirectiveID"));
            outcomes.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["sourceDirectiveId"] = planned["_copySourceId"],
                    ["directiveId"] = created["DirectiveID"],
                    ["source"] = targetSource,
                    ["methodCode"] = code,
                    ["name"] = created["Name"],
                    ["isEnabled"] = false,
                }
            );
            planned.Replace(created);
            ((Newtonsoft.Json.Linq.JArray)expected["BpDirective"]).Add(created.DeepClone());
        }
        ((Newtonsoft.Json.Linq.JArray)expected["targets"]).Add(
            new Newtonsoft.Json.Linq.JObject { ["source"] = targetSource, ["methodCode"] = code }
        );
    }
    // IDs and expected bodies enter receipt.json before the first database write in mutate.
    var scope = new Newtonsoft.Json.Linq.JObject { ["copySet"] = true };
    mutate(
        required("operationId"),
        scope,
        () =>
        {
            foreach (var mapping in mappings)
                if (
                    methodDigest(getMethod(copySource, mapping.Value<string>("methodCode")))
                    != mapping.Value<string>("sourceDigest")
                )
                    throw ferryError("CONFLICT", "The copy source changed before the first native update.");
            foreach (var entry in prepared)
            {
                var current = targetBases[entry.Key];
                string code = current["BpMethod"][0].Value<string>("BpMethodCode");
                if (methodDigest(getMethod(targetSource, code)) != methodDigest(current))
                    throw ferryError(
                        "CONFLICT",
                        "The copy target changed before its native update; reconcile any preceding group members."
                    );
                var update = updateTableset(current, entry.Value);
                var native = nativeTableset(update);
                if (entry.Value["BpDirective"].Any(row => row.Value<string>("RowMod") == "A"))
                    this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
                    {
                        bridgeNativeEffectInvoked = true;
                        svc.Update(ref native);
                    });
            }
            return new Newtonsoft.Json.Linq.JObject
            {
                ["copied"] = outcomes,
                ["skippedCount"] = skipped.Count,
                ["planDigest"] = planDigest,
                ["rewriteCoverageComplete"] = rewriteComplete,
            };
        },
        expected,
        () => observeCopy(expected),
        observed => compareCopy(expected, observed)
    );
    return;
}
