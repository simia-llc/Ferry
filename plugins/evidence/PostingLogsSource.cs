void evidenceSources() =>
    respond(
        new
        {
            sourceRoutes = new[]
            {
                new { profile = "headers", selection = "native page/pageSize" },
                new
                {
                    profile = "node",
                    selection = "postingId GUID and canonical nonnegative Int64 nodeId text",
                },
                new
                {
                    profile = "find",
                    selection = "postingId, nodeId, recorded text; found and next IDs remain distinct",
                },
            },
            authority = "PeLogViewer native service rights and exact posting context",
            coverage = "returned response and expanded subtree are distinct",
            rootConvention = "caller chooses native root 0; parent -1 is a retained sentinel",
        }
    );
string evidencePostingNode(Newtonsoft.Json.Linq.JObject selection)
{
    string text = evidenceString(selection, "nodeId");
    long number;
    if (
        !Int64.TryParse(
            text,
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out number
        )
        || number < 0
        || number.ToString(System.Globalization.CultureInfo.InvariantCulture) != text
    )
        throw fault("INVALID_REQUEST", "Posting node requires canonical nonnegative Int64 decimal text.");
    return text;
}
string evidencePostingId(Newtonsoft.Json.Linq.JObject selection) =>
    Guid.Parse(guid(evidenceString(selection, "postingId"))).ToString("D");
Newtonsoft.Json.Linq.JArray evidencePostingFlatten(object nativeTree, string postingId, string requested)
{
    var tree = Newtonsoft.Json.Linq.JToken.FromObject(nativeTree);
    var stack = new System.Collections.Generic.Stack<System.Collections.Generic.KeyValuePair<
        Newtonsoft.Json.Linq.JObject,
        string
    >>();
    if (tree is Newtonsoft.Json.Linq.JObject)
        stack.Push(
            new System.Collections.Generic.KeyValuePair<Newtonsoft.Json.Linq.JObject, string>(
                (Newtonsoft.Json.Linq.JObject)tree,
                null
            )
        );
    else if (tree is Newtonsoft.Json.Linq.JArray)
        foreach (var node in ((Newtonsoft.Json.Linq.JArray)tree).Reverse())
        {
            if (!(node is Newtonsoft.Json.Linq.JObject))
                throw fault("UNQUALIFIED_NATIVE_SHAPE", "Posting response contains a non-node.");
            stack.Push(
                new System.Collections.Generic.KeyValuePair<Newtonsoft.Json.Linq.JObject, string>(
                    (Newtonsoft.Json.Linq.JObject)node,
                    null
                )
            );
        }
    else
        throw fault("UNQUALIFIED_NATIVE_SHAPE", "Native posting response is not a tree.");
    var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    var rows = new Newtonsoft.Json.Linq.JArray();
    while (stack.Count > 0)
    {
        var item = stack.Pop();
        var node = item.Key;
        string id = evidencePostingNode(
            new Newtonsoft.Json.Linq.JObject { ["nodeId"] = node["UID"]?.ToString() }
        );
        if (!seen.Add(id))
            throw fault(
                "UNQUALIFIED_NATIVE_SHAPE",
                "Duplicate or cyclic posting node identity in a returned tree."
            );
        // The root's ParentID arrives as "" from GetNodeById (observed on Epicor 12.2); like null, it means no parent.
        string parent =
            node["ParentID"]?.Type == Newtonsoft.Json.Linq.JTokenType.Null
                ? null
                : node["ParentID"]?.ToString();
        if (parent == "")
            parent = null;
        if (parent != null && parent != "-1")
            evidencePostingNode(new Newtonsoft.Json.Linq.JObject { ["nodeId"] = parent });
        if (item.Value != null && parent != item.Value)
            throw fault("UNQUALIFIED_NATIVE_SHAPE", "Posting nested child has a different recorded parent.");
        if (
            node["Data"] != null
            && node["Data"].Type != Newtonsoft.Json.Linq.JTokenType.Null
            && node["Data"].Type != Newtonsoft.Json.Linq.JTokenType.String
        )
            throw fault("UNQUALIFIED_NATIVE_SHAPE", "Posting Data must be recorded text.");
        var children = node["Children"];
        if (
            children != null
            && children.Type != Newtonsoft.Json.Linq.JTokenType.Null
            && !(children is Newtonsoft.Json.Linq.JArray)
        )
            throw fault("UNQUALIFIED_NATIVE_SHAPE", "Posting Children is not a collection.");
        var childArray = children as Newtonsoft.Json.Linq.JArray;
        var row = new Newtonsoft.Json.Linq.JObject
        {
            ["postingId"] = postingId,
            ["nodeId"] = id,
            ["parentNodeId"] = parent,
            ["hasChildren"] = node["HasChildren"]?.DeepClone() ?? Newtonsoft.Json.Linq.JValue.CreateNull(),
            ["nodeStatus"] = node["NodeStatus"]?.ToString(),
            ["data"] = node["Data"]?.DeepClone() ?? Newtonsoft.Json.Linq.JValue.CreateNull(),
            ["returnedChildren"] = childArray?.Count ?? 0,
            ["order"] = rows.Count,
        };
        if (
            row["hasChildren"].Type != Newtonsoft.Json.Linq.JTokenType.Null
            && row["hasChildren"].Type != Newtonsoft.Json.Linq.JTokenType.Boolean
        )
            throw fault("UNQUALIFIED_NATIVE_SHAPE", "Posting HasChildren must be Boolean or unknown.");
        if (row.Value<bool?>("hasChildren") == false && childArray?.Count > 0)
            throw fault("UNQUALIFIED_NATIVE_SHAPE", "Posting child flag contradicts its returned tree.");
        rows.Add(row);
        if (childArray != null)
            foreach (var child in childArray.Reverse())
            {
                if (!(child is Newtonsoft.Json.Linq.JObject))
                    throw fault("UNQUALIFIED_NATIVE_SHAPE", "Posting child is not a node.");
                stack.Push(
                    new System.Collections.Generic.KeyValuePair<Newtonsoft.Json.Linq.JObject, string>(
                        (Newtonsoft.Json.Linq.JObject)child,
                        id
                    )
                );
            }
    }
    if (!seen.Contains(requested))
        throw fault("UNQUALIFIED_NATIVE_SHAPE", "Returned tree omits its requested node identity.");
    return rows;
}
Newtonsoft.Json.Linq.JObject evidencePostingReadNode(Newtonsoft.Json.Linq.JObject selection)
{
    evidenceFields(selection, "postingId", "nodeId", "traverse");
    evidenceFlag(selection, "traverse");
    string posting = evidencePostingId(selection),
        node = evidencePostingNode(selection);
    object tree = null;
    CallService<Erp.Contracts.PeLogViewerSvcContract>(service => tree = service.GetNodeById(posting, node));
    // An empty native response names no node: the posting log or node is gone, not denied.
    // A thrown native failure is not reclassified as absence.
    var returned = tree == null ? null : Newtonsoft.Json.Linq.JToken.FromObject(tree);
    if (
        returned == null
        || returned.Type == Newtonsoft.Json.Linq.JTokenType.Null
        || (returned is Newtonsoft.Json.Linq.JArray && ((Newtonsoft.Json.Linq.JArray)returned).Count == 0)
    )
        throw evidenceSourceGone("The posting log node");
    // A node whose children were returned is expanded; only lazy or unknown nodes remain unread.
    var nodes = evidencePostingFlatten(tree, posting, node);
    long unread = nodes
        .OfType<Newtonsoft.Json.Linq.JObject>()
        .LongCount(row => row.Value<bool?>("hasChildren") != false && row.Value<int>("returnedChildren") == 0);
    return new Newtonsoft.Json.Linq.JObject
    {
        ["postingId"] = posting,
        ["requestedNodeId"] = node,
        ["nodes"] = nodes,
        ["responseComplete"] = true,
        ["subtreeComplete"] = unread == 0,
        ["lazyOrUnknownNodes"] = unread.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["consistency"] = "one native returned tree; HasChildren does not prove descendants were returned",
    };
}
void evidenceAuthorizeSelection(Newtonsoft.Json.Linq.JObject selection) => evidencePostingReadNode(selection);
Newtonsoft.Json.Linq.JObject evidencePostingCapture(string id, Newtonsoft.Json.Linq.JObject selection)
{
    string posting = evidencePostingId(selection),
        root = evidencePostingNode(selection);
    bool traverse = selection.Value<bool?>("traverse") == true;
    return evidenceCapture(id, selection, () =>
    {
        var pending = new System.Collections.Generic.Queue<string>();
        pending.Enqueue(root);
        var expanded = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        var identities = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(
            StringComparer.Ordinal
        );
        var unresolved = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
        long responses = 0;
        owned(
            () =>
                native.File.Open(
                    evidencePath("capture", id, "data.jsonl"),
                    System.IO.FileMode.CreateNew,
                    System.IO.FileAccess.Write,
                    System.IO.FileShare.None
                ),
            stream =>
            {
                using (
                    var writer = new System.IO.StreamWriter(
                        (System.IO.Stream)stream,
                        new System.Text.UTF8Encoding(false, true),
                        1024,
                        true
                    )
                )
                {
                    while (pending.Count > 0)
                    {
                        string requested = pending.Dequeue();
                        if (!expanded.Add(requested))
                            continue;
                        var request = new Newtonsoft.Json.Linq.JObject
                        {
                            ["postingId"] = posting,
                            ["nodeId"] = requested,
                        };
                        var response = evidencePostingReadNode(request);
                        response["observedUtc"] = DateTime.UtcNow.ToString("o");
                        writer.WriteLine(response.ToString(Newtonsoft.Json.Formatting.None));
                        responses = checked(responses + 1);
                        foreach (
                            var row in (
                                (Newtonsoft.Json.Linq.JArray)response["nodes"]
                            ).OfType<Newtonsoft.Json.Linq.JObject>()
                        )
                        {
                            string node = row.Value<string>("nodeId");
                            string fingerprint = digest(
                                new Newtonsoft.Json.Linq.JObject
                                {
                                    ["parent"] = row["parentNodeId"].DeepClone(),
                                    ["data"] = row["data"].DeepClone(),
                                    ["status"] = row["nodeStatus"].DeepClone(),
                                }
                            );
                            if (
                                identities.ContainsKey(node)
                                && identities[node].Value<string>("fingerprint") != fingerprint
                            )
                                unresolved[node] = "recorded node changed between live tree reads";
                            // Retain identity metadata, not every posting text payload.
                            identities[node] = new Newtonsoft.Json.Linq.JObject
                            {
                                ["parentNodeId"] = row["parentNodeId"].DeepClone(),
                                ["fingerprint"] = fingerprint,
                            };
                            if (row.Value<bool?>("hasChildren") != false)
                            {
                                // Returned children already expand this node, so it is never fetched again.
                                if (row.Value<int>("returnedChildren") > 0)
                                    expanded.Add(node);
                                else if (!traverse)
                                    unresolved[node] = "lazy or unknown children not expanded";
                                else if (node == requested)
                                    unresolved[node] =
                                        "native expansion returned no children while child coverage is asserted or unknown";
                                else if (!expanded.Contains(node))
                                    pending.Enqueue(node);
                            }
                        }
                    }
                    writer.Flush();
                    ((System.IO.Stream)stream).Flush();
                }
            }
        );
        // Parent-chain validation proves that traversal did not accept a cycle split across native responses.
        foreach (var identity in identities)
        {
            var ancestry = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            string node = identity.Key;
            while (node != null && node != "-1" && identities.ContainsKey(node))
            {
                if (!ancestry.Add(node))
                    throw fault("UNQUALIFIED_NATIVE_SHAPE", "Posting cycle spans multiple responses.");
                node = identities[node].Value<string>("parentNodeId");
            }
        }
        return new Newtonsoft.Json.Linq.JObject
        {
            ["artifacts"] = new Newtonsoft.Json.Linq.JArray(
                evidenceArtifact(id, "data.jsonl", "posting-responses-jsonl", "posting.jsonl")
            ),
            ["coverage"] = new Newtonsoft.Json.Linq.JArray(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["part"] = "selected-posting-subtree",
                    ["complete"] = unresolved.Count == 0,
                    ["responseCount"] = responses.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["nodeCount"] = identities.Count,
                    ["unresolvedCount"] = unresolved.Count,
                    ["traversalRequested"] = traverse,
                }
            ),
            ["unresolvedNodes"] = new Newtonsoft.Json.Linq.JArray(
                unresolved.Select(pair => new Newtonsoft.Json.Linq.JObject
                {
                    ["nodeId"] = pair.Key,
                    ["reason"] = pair.Value,
                })
            ),
            ["consistency"] = "independent live tree reads; captured responses stable; no transaction snapshot",
        };
    });
}
