// Native backup/import composite. Preview allocates no owned state or database rows.
if (op == "copy.preview" || op == "copy.apply")
{
    string sourceId = required("sourceLibraryId"),
        targetId = required("targetLibraryId");
    // Native ImportLibrary on 12.2 rejected identifiers with more than 30 UTF-16 units,
    // although IsValidLibraryId accepted it. This is its identity constraint.
    if (targetId.Length > 30)
        throw ferryError(
            "INVALID_REQUEST",
            "Native library copy target IDs cannot exceed 30 UTF-16 code units."
        );
    if (sourceId == targetId)
        throw ferryError("CONFLICT", "A copy requires a distinct absent target library.");
    string rewrite = a.Value<string>("rewriteSelfReferences") ?? "none",
        mappingMode = a.Value<string>("companyMappings") ?? "current";
    if (
        !new[] { "none", "rewrite" }.Contains(rewrite)
        || !new[] { "current", "same-as-source" }.Contains(mappingMode)
    )
        throw ferryError("INVALID_REQUEST", "Unknown copy rewrite or company mapping policy.");
    if (
        a["description"] != null
        && a["description"].Type != Newtonsoft.Json.Linq.JTokenType.Null
        && a["description"].Type != Newtonsoft.Json.Linq.JTokenType.String
    )
        throw ferryError("INVALID_REQUEST", "Copy description must be a string or null when supplied.");
    if (a.Property("targetGlobalId") != null)
        throw ferryError(
            "INVALID_REQUEST",
            "Copy generates and journals its own new GlobalID during apply; a caller cannot select an existing identity."
        );
    // The all-zero identity is a preview template only. It is never sent to native import.
    Guid targetGlobal = Guid.Empty;
    object identifier = null;
    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
        identifier = svc.IsValidLibraryId(targetId)
    );
    if (
        identifier is bool && !(bool)identifier
        || identifier is string && !String.IsNullOrEmpty((string)identifier)
    )
        throw ferryError(
            "INVALID_REQUEST",
            "Native library identifier validation refused the target: " + Convert.ToString(identifier)
        );
    var source = getLibrary(sourceId);
    string sourceDigest = digest(source);
    if (readLibrary(targetId)["EfxLibrary"].Any())
        throw ferryError("CONFLICT", "The exact target library already exists; copy never replaces it.");
    var selected =
        a["functions"] == null
            ? source["EfxFunction"].Select(row => row.Value<string>("FunctionID")).ToArray()
            : selectedIds("functions");
    if (selected.Any(id => !source["EfxFunction"].Any(row => row.Value<string>("FunctionID") == id)))
        throw ferryError("NOT_FOUND", "A selected source function is absent.");
    // Query only the current caller through the native UserFile service. No role or account is changed.
    object caller = null;
    this.CallService<Ice.Contracts.UserFileSvcContract>(svc => caller = svc.GetByID(Session.UserID));
    var callerRows = Newtonsoft.Json.Linq.JObject.FromObject(caller)["UserFile"];
    if (
        callerRows == null
        || callerRows.Count() != 1
        || callerRows[0].Value<string>("UserID") != Session.UserID
    )
        throw ferryError("ACCESS_DENIED", "The native current-user role record is unavailable.");
    var groups = new System.Collections.Generic.HashSet<string>(
        (callerRows[0].Value<string>("GroupList") ?? "").Split('~'),
        StringComparer.OrdinalIgnoreCase
    );
    bool admin = groups.Contains("EfxAdmin"),
        developer = groups.Contains("EfxDeveloper"),
        power = groups.Contains("EfxPowerDeveloper");
    var sourceLibrary = (Newtonsoft.Json.Linq.JObject)source["EfxLibrary"][0];
    bool needsPower =
        sourceLibrary.Value<bool?>("AllowCustomCodeFunctions") == true
        || sourceLibrary.Value<bool?>("AllowCustomCodeWidgets") == true
        || sourceLibrary.Value<int?>("DirectDBAccess") > 0
        || source["EfxFunction"]
            .Any(row => selected.Contains(row.Value<string>("FunctionID")) && row.Value<int>("Kind") == 2);
    var problems = new Newtonsoft.Json.Linq.JArray();
    if (!admin && !developer && !power)
        problems.Add(
            new Newtonsoft.Json.Linq.JObject
            {
                ["code"] = "ACCESS_DENIED",
                ["reason"] = "Native Efx authoring role membership is absent",
            }
        );
    if (needsPower && !power)
        problems.Add(
            new Newtonsoft.Json.Linq.JObject
            {
                ["code"] = "ACCESS_DENIED",
                ["reason"] = "Selected custom code or native code/database flags require EfxPowerDeveloper",
            }
        );
    object defaults = null;
    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => defaults = svc.GetDefaults());
    byte[] exported = null;
    // ExportMode 0 is Backup and ExportFileFormat 1 is PlainText (EFXJ). The package check below confirms both.
    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
        exported = svc.ExportLibrary(
            sourceId,
            new Ice.Lib.EfxLibraryDesigner.ExportOptions
            {
                Mode = (Ice.Lib.EfxLibraryDesigner.ExportMode)0,
                Format = (Ice.Lib.EfxLibraryDesigner.ExportFileFormat)1,
            }
        )
    );
    if (sourceDigest != digest(getLibrary(sourceId)))
        throw ferryError(
            "CONFLICT",
            "The source changed during its native backup export; make a fresh copy preview."
        );
    var package = parseObject(System.Text.Encoding.UTF8.GetString(exported).TrimStart('\uFEFF'));
    if (package.Value<string>("LibraryId") != sourceId || package.Value<string>("Mode") != "Backup")
        throw ferryError("INTEGRITY", "Native backup identity or format differs from the source.");
    var nativeLibrary = (Newtonsoft.Json.Linq.JObject)package["Library"];
    nativeLibrary["Functions"] = new Newtonsoft.Json.Linq.JArray(
        nativeLibrary["Functions"]
            .Where(row => selected.Contains(row.Value<string>("FunctionID")))
            .Select(row => row.DeepClone())
    );
    var sites = new Newtonsoft.Json.Linq.JArray();
    bool rewriteComplete = true;
    foreach (var function in nativeLibrary["Functions"].OfType<Newtonsoft.Json.Linq.JObject>())
    {
        string fid = function.Value<string>("FunctionID"),
            bodyText = function.Value<string>("Body");
        if (String.IsNullOrEmpty(bodyText))
            continue;
        if (function.Value<int>("Kind") == 2)
        {
            var body = parseObject(bodyText);
            string code = body.Value<string>("Code");
            var patches = new System.Collections.Generic.List<Tuple<int, int, string>>();
            try
            {
                var tokens = contentTokens(code);
                var document = new Newtonsoft.Json.Linq.JObject
                {
                    ["identity"] = new Newtonsoft.Json.Linq.JObject
                    {
                        ["libraryId"] = sourceId,
                        ["functionId"] = fid,
                    },
                    ["representation"] = "source.cs",
                    ["text"] = code,
                    ["tokens"] = tokens,
                };
                for (int index = 0; index < tokens.Count; index++)
                {
                    var edge = contentEdge(document, index);
                    if (edge == null)
                    {
                        if (
                            tokens[index].Value<string>("value") == "EfxLib"
                            && index + 1 < tokens.Count
                            && tokens[index + 1].Value<string>("value") == "."
                        )
                        {
                            var unresolvedMember = new Newtonsoft.Json.Linq.JObject
                            {
                                ["functionId"] = fid,
                                ["representation"] = "source.cs",
                                ["status"] = "unresolved",
                                ["reason"] = "Member reference or invocation outside csharp-lexical-efxlib/1",
                            };
                            contentPosition(unresolvedMember, code, tokens[index].Value<int>("offset"));
                            sites.Add(unresolvedMember);
                            rewriteComplete = false;
                        }
                        continue;
                    }
                    bool unresolved =
                        edge["to"] == null || edge["to"].Type == Newtonsoft.Json.Linq.JTokenType.Null;
                    if (!unresolved && edge["to"].Value<string>("libraryId") != sourceId)
                        continue;
                    var site = new Newtonsoft.Json.Linq.JObject
                    {
                        ["functionId"] = fid,
                        ["representation"] = "source.cs",
                        ["kind"] = edge["kind"],
                        ["method"] = "csharp-lexical-efxlib/1",
                        ["offset"] = edge["offset"],
                        ["line"] = edge["line"],
                        ["column"] = edge["column"],
                        ["status"] = unresolved ? "unresolved" : "observed",
                        ["reason"] = edge["reason"],
                    };
                    if (!unresolved)
                    {
                        bool call = tokens[index + 2].Value<string>("value") == "CallLib";
                        var token = tokens[index + (call ? 6 : 2)];
                        int offset = token.Value<int>("offset");
                        int length = call
                            ? token.Value<int>("length")
                            : sourceId.Length + (code[offset] == '@' ? 1 : 0);
                        string replacement = call
                            ? Newtonsoft.Json.JsonConvert.SerializeObject(targetId)
                            : "@" + targetId;
                        // C# identifier categories are a language constraint, independent of native ID validity.
                        if (
                            rewrite == "rewrite"
                            && !call
                            && !System.Text.RegularExpressions.Regex.IsMatch(
                                targetId,
                                @"^[_\p{L}\p{Nl}][_\p{L}\p{Nl}\p{Nd}\p{Pc}\p{Mn}\p{Mc}\p{Cf}]*$"
                            )
                        )
                            problems.Add(
                                new Newtonsoft.Json.Linq.JObject
                                {
                                    ["code"] = "UNSUPPORTED_REPRESENTATION",
                                    ["reason"] =
                                        "A direct C# source call cannot use this target ID as an identifier; literal CallLib targets remain representable",
                                }
                            );
                        site["targetFunctionId"] = edge["to"]["functionId"];
                        site["targetLibraryId"] = sourceId;
                        site["replacementLibraryId"] = targetId;
                        site["length"] = length;
                        if (rewrite == "rewrite")
                        {
                            patches.Add(Tuple.Create(offset, length, replacement));
                            site["status"] = "rewrite";
                        }
                    }
                    else
                        rewriteComplete = false;
                    sites.Add(site);
                }
                foreach (var patch in patches.OrderByDescending(value => value.Item1))
                    code =
                        code.Substring(0, patch.Item1)
                        + patch.Item3
                        + code.Substring(patch.Item1 + patch.Item2);
                body["Code"] = code;
                function["Body"] = body.ToString(Newtonsoft.Json.Formatting.None);
            }
            catch (Exception failure)
            {
                rewriteComplete = false;
                sites.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["functionId"] = fid,
                        ["representation"] = "source.cs",
                        ["status"] = "unresolved",
                        ["reason"] = failure.Message,
                    }
                );
            }
        }
        else
        {
            try
            {
                var xml = System.Xml.Linq.XDocument.Parse(
                    bodyText,
                    System.Xml.Linq.LoadOptions.PreserveWhitespace | System.Xml.Linq.LoadOptions.SetLineInfo
                );
                foreach (var element in xml.Descendants())
                {
                    bool invoke = element
                        .AncestorsAndSelf()
                        .Any(node =>
                            node.Name.LocalName.IndexOf("Invoke", StringComparison.OrdinalIgnoreCase) >= 0
                            && node.Name.LocalName.IndexOf("Function", StringComparison.OrdinalIgnoreCase) >= 0
                        );
                    if (!invoke)
                        continue;
                    var cells = new System.Collections.Generic.List<
                        Tuple<string, string, Action<string>, System.Xml.IXmlLineInfo>
                    >();
                    foreach (var attribute in element.Attributes())
                        cells.Add(
                            Tuple.Create(
                                attribute.Name.LocalName,
                                attribute.Value,
                                new Action<string>(value => attribute.Value = value),
                                (System.Xml.IXmlLineInfo)attribute
                            )
                        );
                    if (!element.HasElements)
                        cells.Add(
                            Tuple.Create(
                                element.Name.LocalName,
                                element.Value,
                                new Action<string>(value => element.Value = value),
                                (System.Xml.IXmlLineInfo)element
                            )
                        );
                    foreach (var cell in cells)
                    {
                        Func<string, bool> libraryField = name =>
                            new[] { "Library", "LibraryID", "LibraryId", "LibraryIdentifier" }.Contains(
                                name.Split('.').Last()
                            );
                        bool known =
                            libraryField(cell.Item1)
                            || element.AncestorsAndSelf().Any(node => libraryField(node.Name.LocalName));
                        bool dynamic =
                            known
                            && (
                                cell.Item2.StartsWith("[", StringComparison.Ordinal)
                                || cell.Item2.StartsWith("{", StringComparison.Ordinal)
                            );
                        if (cell.Item2 != sourceId && !dynamic)
                            continue;
                        string path =
                            String.Join(
                                "/",
                                element
                                    .AncestorsAndSelf()
                                    .Reverse()
                                    .Select(node =>
                                        node.Name.LocalName
                                        + "["
                                        + node.ElementsBeforeSelf(node.Name).Count()
                                        + "]"
                                    )
                            )
                            + "/"
                            + cell.Item1;
                        var site = new Newtonsoft.Json.Linq.JObject
                        {
                            ["functionId"] = fid,
                            ["representation"] = "workflow.native.xml",
                            ["kind"] = "declared-widget-function-call",
                            ["path"] = path,
                            ["line"] = cell.Item4.HasLineInfo() ? cell.Item4.LineNumber : 0,
                            ["column"] = cell.Item4.HasLineInfo() ? cell.Item4.LinePosition : 0,
                            ["targetLibraryId"] = dynamic ? null : sourceId,
                            ["replacementLibraryId"] = dynamic ? null : targetId,
                            ["status"] =
                                dynamic || !known ? "unresolved"
                                : rewrite == "rewrite" ? "rewrite"
                                : "observed",
                            ["method"] = "native-xml-invoke-library-field/1",
                        };
                        if (dynamic || !known)
                        {
                            rewriteComplete = false;
                            site["reason"] = dynamic
                                ? "Expression-valued library target"
                                : "An exact source spelling occurs in an unqualified Invoke Function field";
                        }
                        else if (rewrite == "rewrite")
                            cell.Item3(targetId);
                        sites.Add(site);
                    }
                }
                if (rewrite == "rewrite")
                    function["Body"] = xml.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
            }
            catch (Exception failure)
            {
                rewriteComplete = false;
                sites.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["functionId"] = fid,
                        ["representation"] = "workflow.native.xml",
                        ["status"] = "unresolved",
                        ["reason"] = failure.Message,
                    }
                );
            }
        }
    }
    package["LibraryId"] = targetId;
    nativeLibrary["OriginalID"] = targetId;
    if (nativeLibrary["LibraryID"] != null)
        nativeLibrary["LibraryID"] = targetId;
    nativeLibrary["GlobalID"] = targetGlobal.ToString("D");
    nativeLibrary["Published"] = false;
    nativeLibrary["Owner"] = Session.UserID;
    nativeLibrary["OwnedByCompany"] = Session.CompanyID;
    nativeLibrary["Revision"] = 1;
    if (nativeLibrary["Frozen"] != null)
        nativeLibrary["Frozen"] = false;
    if (a["description"] != null)
        nativeLibrary["Description"] = a["description"].DeepClone();
    if (mappingMode == "current")
        nativeLibrary["LibraryMappings"] = new Newtonsoft.Json.Linq.JArray(
            new Newtonsoft.Json.Linq.JObject { ["Company"] = Session.CompanyID, ["Allowed"] = true }
        );
    var expected = (Newtonsoft.Json.Linq.JObject)source.DeepClone();
    foreach (
        var table in expected
            .Properties()
            .Where(property => property.Value is Newtonsoft.Json.Linq.JArray)
            .ToArray()
    )
    {
        var rows = (Newtonsoft.Json.Linq.JArray)table.Value;
        foreach (var row in rows.OfType<Newtonsoft.Json.Linq.JObject>().ToArray())
        {
            if (row["FunctionID"] != null && !selected.Contains(row.Value<string>("FunctionID")))
            {
                row.Remove();
                continue;
            }
            if (row["LibraryID"] != null)
                row["LibraryID"] = targetId;
            row["RowMod"] = "A";
        }
    }
    var expectedLibrary = (Newtonsoft.Json.Linq.JObject)expected["EfxLibrary"][0];
    expectedLibrary["OriginalID"] = targetId;
    expectedLibrary["GlobalID"] = targetGlobal;
    expectedLibrary["Published"] = false;
    expectedLibrary["Frozen"] = false;
    expectedLibrary["Owner"] = Session.UserID;
    expectedLibrary["OwnedByCompany"] = Session.CompanyID;
    if (a["description"] != null)
        expectedLibrary["Description"] = a["description"].DeepClone();
    if (mappingMode == "current")
        expected["EfxLibraryMapping"] = new Newtonsoft.Json.Linq.JArray(
            new Newtonsoft.Json.Linq.JObject
            {
                ["LibraryID"] = targetId,
                ["Company"] = Session.CompanyID,
                ["Allowed"] = true,
                ["RowMod"] = "A",
            }
        );
    foreach (var function in expected["EfxFunction"])
        function["Body"] = nativeLibrary["Functions"]
            .Single(row => row.Value<string>("FunctionID") == function.Value<string>("FunctionID"))["Body"]
            .DeepClone();
    // Tells compareChanges this is a whole-library copy: extra target rows count as differences,
    // and code bodies compare as parsed JSON.
    expected["_copyComplete"] = true;
    byte[] payload = System.Text.Encoding.UTF8.GetBytes(
        "\uFEFF" + package.ToString(Newtonsoft.Json.Formatting.None)
    );
    var facts = new Newtonsoft.Json.Linq.JObject
    {
        ["sourceLibraryId"] = sourceId,
        ["targetLibraryId"] = targetId,
        ["targetGlobalIdPolicy"] = "new-guid-on-apply",
        ["sourceDigest"] = sourceDigest,
        ["functions"] = new Newtonsoft.Json.Linq.JArray(
            selected.OrderBy(value => value, StringComparer.Ordinal)
        ),
        ["rewriteSelfReferences"] = rewrite,
        ["companyMappings"] = mappingMode,
        ["description"] = nativeLibrary["Description"],
        ["payloadTemplateSha256"] = sha(payload),
        ["company"] = Session.CompanyID,
        ["user"] = Session.UserID,
    };
    string planDigest = digest(
        new Newtonsoft.Json.Linq.JObject
        {
            ["facts"] = facts,
            ["sites"] = sites,
            ["problems"] = problems,
        }
    );
    if (op == "copy.preview")
    {
        respond(
            new
            {
                schema = "efx-copy/1",
                facts,
                planDigest,
                canApply = problems.Count == 0,
                sites,
                problems,
                rewriteCoverageComplete = rewriteComplete,
                permissionEvidence = new
                {
                    nativeCurrentUserRoles = true,
                    efxAdmin = admin,
                    efxDeveloper = developer,
                    efxPowerDeveloper = power,
                    nativeDefaultsReadable = defaults != null,
                    nativeImportRechecksPermissions = true,
                },
                allocation = "native backup and definition allocate whole library; preview creates no native or owned resources",
            }
        );
        return;
    }
    if (required("planDigest") != planDigest)
        throw ferryError(
            "CONFLICT",
            "Copy source, target, roles or immutable preview facts changed; make a fresh preview."
        );
    if (problems.Count != 0)
        throw ferryError("ACCESS_DENIED", "Copy preview has unresolved permission or representation problems.");
    targetGlobal = Guid.NewGuid();
    nativeLibrary["GlobalID"] = targetGlobal.ToString("D");
    expectedLibrary["GlobalID"] = targetGlobal;
    payload = System.Text.Encoding.UTF8.GetBytes("\uFEFF" + package.ToString(Newtonsoft.Json.Formatting.None));
    mutate(
        required("operationId"),
        targetId,
        () =>
        {
            if (readLibrary(targetId)["EfxLibrary"].Any() || digest(getLibrary(sourceId)) != sourceDigest)
                throw ferryError("CONFLICT", "The guarded copy source or target changed before native import.");
            object imported = null;
            // OverwriteOnImportMode 0 is None: never overwrite. The target was checked absent above.
            this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
            {
                bridgeNativeEffectInvoked = true;
                imported = svc.ImportLibrary(
                    payload,
                    new Ice.Lib.EfxLibraryDesigner.ImportOptions
                    {
                        NewLibraryId = targetId,
                        OverwriteMode = (Ice.Lib.EfxLibraryDesigner.OverwriteOnImportMode)0,
                    }
                );
            });
            var result = nativeUpdateErrors(imported, "Native copy import");
            result["sourceLibraryId"] = sourceId;
            result["targetLibraryId"] = targetId;
            result["targetGlobalId"] = targetGlobal.ToString("D");
            result["planDigest"] = planDigest;
            result["rewriteCoverageComplete"] = rewriteComplete;
            return result;
        },
        expected
    );
    return;
}
