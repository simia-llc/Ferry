__CONTENT_SCAN__
string[] contentAllowedFields = new[] { "names", "descriptions", "groups", "code", "workflow" };
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray> contentSelect = request =>
{
    var selected = request["selection"] as Newtonsoft.Json.Linq.JArray;
    if (request.Value<string>("selectionMode") == "all-readable")
    {
        var scopes = request["sourceScopes"] as Newtonsoft.Json.Linq.JArray;
        if (scopes == null)
            throw ferryError(
                "INVALID_REQUEST",
                "All-readable BPM selection needs explicit BO/DB/DQ sourceScopes."
            );
        selected = new Newtonsoft.Json.Linq.JArray();
        var seenScopes = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in scopes)
        {
            string source = checkedSource(
                scope.Type == Newtonsoft.Json.Linq.JTokenType.String
                    ? (string)scope
                    : scope.Value<string>("value")
            );
            if (!seenScopes.Add(source))
                throw ferryError("INVALID_REQUEST", "Duplicate BPM source scope.");
            object catalog = null;
            this.CallService<Ice.Contracts.BpMethodSvcContract>(svc =>
            {
                bool more;
                catalog = svc.GetList(whereEquals("Source", source), 0, 0, out more);
                if (more)
                    throw ferryError("SELECTION_INCOMPLETE", "Native complete method list is partial.");
            });
            foreach (var row in Newtonsoft.Json.Linq.JObject.FromObject(catalog)["BpMethodList"])
                selected.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["source"] = source,
                        ["methodCode"] = row["BpMethodCode"],
                    }
                );
        }
    }
    if (selected == null)
        throw ferryError("INVALID_REQUEST", "Explicit Selection rows are required.");
    var groups = new Newtonsoft.Json.Linq.JArray();
    var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    foreach (var selectedRow in selected.OfType<Newtonsoft.Json.Linq.JObject>())
    {
        string source = checkedSource(selectedRow.Value<string>("source")),
            method = selectedRow.Value<string>("methodCode"),
            directive = selectedRow.Value<string>("directiveId");
        if (
            String.IsNullOrEmpty(method)
            || selectedRow["methodCode"].Type != Newtonsoft.Json.Linq.JTokenType.String
            || directive != null && directiveGuid(directive) == Guid.Empty
            || selectedRow
                .Properties()
                .Any(p => p.Name != "source" && p.Name != "methodCode" && p.Name != "directiveId")
            || !seen.Add(source + "\0" + method + "\0" + directive?.ToLowerInvariant())
        )
            throw ferryError("INVALID_REQUEST", "Select exact unique method/directive identities.");
        var group = groups
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .SingleOrDefault(row =>
                row.Value<string>("source") == source && row.Value<string>("methodCode") == method
            );
        if (group == null)
        {
            group = new Newtonsoft.Json.Linq.JObject
            {
                ["source"] = source,
                ["methodCode"] = method,
                ["allDirectives"] = directive == null,
                ["directiveIds"] = new Newtonsoft.Json.Linq.JArray(),
            };
            groups.Add(group);
        }
        else if (directive == null || group.Value<bool>("allDirectives"))
            throw ferryError("INVALID_REQUEST", "Whole-method and directive selections cannot overlap.");
        if (directive != null)
            ((Newtonsoft.Json.Linq.JArray)group["directiveIds"]).Add(directive);
    }
    if (selected.Any(row => !(row is Newtonsoft.Json.Linq.JObject)))
        throw ferryError("INVALID_REQUEST", "Selection cells must be scalar identity records.");
    return groups;
};
// The report engine sets these before each acquisition: the selection and the index being acquired. Bpm does not use them.
Newtonsoft.Json.Linq.JArray contentSelection = null;
int contentSelectionIndex = 0;
Action<Newtonsoft.Json.Linq.JObject> contentCheck = selected =>
{
    getMethod(selected.Value<string>("source"), selected.Value<string>("methodCode"));
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> contentAcquire =
    (selected, facts) =>
    {
        string source = selected.Value<string>("source"),
            method = selected.Value<string>("methodCode");
        var definition = getMethod(source, method);
        var documents = new Newtonsoft.Json.Linq.JArray();
        var outcomes = new Newtonsoft.Json.Linq.JArray();
        var provenance = new Newtonsoft.Json.Linq.JObject
        {
            ["source"] = source,
            ["methodCode"] = method,
            ["nativeSourceView"] = "BpMethodSvc.GetRowsEx",
            ["sourceDigest"] = methodDigest(definition),
            ["observedAt"] = DateTime.UtcNow.ToString("o"),
        };
        var fields = new System.Collections.Generic.HashSet<string>(
            (
                facts["fields"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()
            ).Values<string>(),
            StringComparer.Ordinal
        );
        bool relationships = facts.Value<string>("operation") == "content.relationships";
        Action<Newtonsoft.Json.Linq.JObject, string, string, string> add = (
            identity,
            representation,
            field,
            text
        ) =>
        {
            if (!String.IsNullOrEmpty(text))
                documents.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["identity"] = identity.DeepClone(),
                        ["representation"] = representation,
                        ["field"] = field,
                        ["text"] = text,
                        ["provenance"] = provenance.DeepClone(),
                    }
                );
        };
        var methodIdentity = new Newtonsoft.Json.Linq.JObject { ["source"] = source, ["methodCode"] = method };
        if (fields.Contains("names"))
            add(methodIdentity, "metadata.json", "BpMethodCode", method);
        var directives = definition["BpDirective"]
            .Where(row =>
                selected.Value<bool>("allDirectives")
                || selected["directiveIds"]
                    .Values<string>()
                    .Any(id =>
                        String.Equals(id, row.Value<string>("DirectiveID"), StringComparison.OrdinalIgnoreCase)
                    )
            )
            .ToArray();
        foreach (
            string missing in selected["directiveIds"]
                .Values<string>()
                .Where(id =>
                    !directives.Any(row =>
                        String.Equals(id, row.Value<string>("DirectiveID"), StringComparison.OrdinalIgnoreCase)
                    )
                )
        )
            outcomes.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["source"] = source,
                    ["methodCode"] = method,
                    ["directiveId"] = missing,
                    ["status"] = "failed",
                    ["errorCode"] = "NOT_FOUND",
                }
            );
        foreach (var directive in directives)
        {
            string id = directive.Value<string>("DirectiveID");
            var identity = (Newtonsoft.Json.Linq.JObject)methodIdentity.DeepClone();
            identity["directiveId"] = id;
            foreach (string category in new[] { "names", "descriptions", "groups" })
                if (fields.Contains(category))
                {
                    string field =
                        category == "names" ? "Name"
                        : category == "descriptions" ? "Description"
                        : "DirectiveGroup";
                    add(identity, "metadata.json", field, directive.Value<string>(field));
                }
            string nativeBody = directive.Value<string>("Body"),
                workflow = null;
            Newtonsoft.Json.Linq.JToken parsed = null;
            if (
                !String.IsNullOrEmpty(nativeBody)
                && (relationships || fields.Contains("code") || fields.Contains("workflow"))
            )
            {
                try
                {
                    workflow = liveWorkflow(directiveGuid(id));
                    parsed = parseObject(workflow);
                }
                catch (Exception failure)
                {
                    var outcome = (Newtonsoft.Json.Linq.JObject)identity.DeepClone();
                    outcome["representation"] = "workflow.json";
                    outcome["status"] = "failed";
                    outcome["message"] = failure.Message;
                    outcomes.Add(outcome);
                }
            }
            var codeDocuments = new Newtonsoft.Json.Linq.JArray();
            var widgetDocuments = new Newtonsoft.Json.Linq.JArray();
            Action<Newtonsoft.Json.Linq.JToken, string, string> walk = null;
            walk = (token, path, nodeId) =>
            {
                var array = token as Newtonsoft.Json.Linq.JArray;
                if (array != null)
                {
                    for (int index = 0; index < array.Count; index++)
                        walk(array[index], path + "[" + index + "]", nodeId);
                    return;
                }
                var obj = token as Newtonsoft.Json.Linq.JObject;
                if (obj == null)
                    return;
                string currentNode =
                    obj["Id"]?.Type == Newtonsoft.Json.Linq.JTokenType.String ? obj.Value<string>("Id")
                    : obj["NodeId"]?.Type == Newtonsoft.Json.Linq.JTokenType.String
                        ? obj.Value<string>("NodeId")
                    : nodeId;
                string type = obj.Value<string>("$type") ?? "";
                if (
                    (relationships || fields.Contains("code"))
                    && type.Contains("CustomCode")
                    && obj["Code"]?.Type == Newtonsoft.Json.Linq.JTokenType.String
                )
                {
                    var snippet = (Newtonsoft.Json.Linq.JObject)identity.DeepClone();
                    snippet["nodeId"] = currentNode;
                    codeDocuments.Add(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["identity"] = snippet,
                            ["representation"] = "code",
                            ["field"] = path + ".Code",
                            ["text"] = obj["Code"].DeepClone(),
                            ["provenance"] = provenance.DeepClone(),
                        }
                    );
                }
                if (
                    relationships
                    && System.Text.RegularExpressions.Regex.IsMatch(
                        type,
                        "InvokeEpicorFunction|InvokeBOMethod|InvokeMethod|InvokeExternalMethod"
                    )
                )
                {
                    var observedFields = new Newtonsoft.Json.Linq.JObject();
                    foreach (var property in obj.Properties())
                        if (
                            System.Text.RegularExpressions.Regex.IsMatch(
                                property.Name,
                                "Library|Function|Service|Method|BO|Assembly",
                                System.Text.RegularExpressions.RegexOptions.IgnoreCase
                                    | System.Text.RegularExpressions.RegexOptions.CultureInvariant
                            )
                            && (
                                property.Value.Type == Newtonsoft.Json.Linq.JTokenType.String
                                || property.Value.Type == Newtonsoft.Json.Linq.JTokenType.Integer
                                || property.Value.Type == Newtonsoft.Json.Linq.JTokenType.Float
                            )
                        )
                            observedFields[property.Name] = property.Value.DeepClone();
                    var edge = new Newtonsoft.Json.Linq.JObject
                    {
                        ["kind"] = type.Contains("EpicorFunction")
                            ? "declared-widget-function-call"
                            : "declared-widget-method-call",
                        ["from"] = identity.DeepClone(),
                        ["widget"] = type,
                        ["path"] = path,
                        ["fields"] = observedFields,
                        ["method"] = "workflow-widget-fields/1",
                        ["provenance"] = provenance.DeepClone(),
                    };
                    widgetDocuments.Add(
                        new Newtonsoft.Json.Linq.JObject
                        {
                            ["identity"] = identity.DeepClone(),
                            ["edge"] = edge,
                        }
                    );
                }
                foreach (var property in obj.Properties())
                    if (property.Name != "Code" || !type.Contains("CustomCode"))
                        walk(property.Value, path + "." + property.Name, currentNode);
            };
            if (parsed != null)
                walk(parsed, "$", null);
            foreach (var document in widgetDocuments)
                documents.Add(document);
            foreach (var document in codeDocuments)
                documents.Add(document);
            if (!relationships && fields.Contains("workflow"))
                add(
                    identity,
                    workflow != null ? "workflow.json" : "workflow.native.xml",
                    workflow != null ? "workflow" : "Body",
                    workflow ?? nativeBody
                );
        }
        return new Newtonsoft.Json.Linq.JObject { ["documents"] = documents, ["outcomes"] = outcomes };
    };
__CONTENT_REPORT__
