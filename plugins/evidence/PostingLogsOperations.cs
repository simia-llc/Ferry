var postingSelection =
    a["selection"] as Newtonsoft.Json.Linq.JObject
    ?? throw fault("INVALID_REQUEST", "An explicit posting selection is required.");
if (op == "details")
{
    respond(evidencePostingReadNode(postingSelection));
    return;
}
if (op == "capture.open")
{
    evidenceAuthorizeSelection(postingSelection);
    respond(evidencePostingCapture(a.Value<string>("captureId"), postingSelection));
    return;
}
if (op == "query")
{
    string profile = evidenceString(postingSelection, "profile");
    if (profile == "headers")
    {
        evidenceFields(postingSelection, "profile", "page", "pageSize");
        int page = evidenceInt(postingSelection, "page", 1),
            pageSize = evidenceInt(postingSelection, "pageSize", 1);
        bool more = false;
        var list = new Erp.Tablesets.PeLogViewerListTableset();
        CallService<Erp.Contracts.PeLogViewerSvcContract>(service =>
            service.GetList("", pageSize, page, out more, ref list)
        );
        var output = evidenceDataset(list, "PostingHeaders");
        output["profile"] = profile;
        output["page"] = page;
        output["pageSize"] = pageSize;
        output["hasMore"] = more;
        output["selectionComplete"] = !more;
        output["consistency"] = "native live header page";
        respond(output);
        return;
    }
    if (profile == "find")
    {
        evidenceFields(postingSelection, "profile", "postingId", "nodeId", "text");
        string posting = evidencePostingId(postingSelection),
            node = evidencePostingNode(postingSelection),
            text = evidenceString(postingSelection, "text");
        string found = "",
            next = "";
        object tree = null;
        CallService<Erp.Contracts.PeLogViewerSvcContract>(service =>
            tree = service.FindNode(posting, text, 0, out found, out next, node)
        );
        if (!String.IsNullOrEmpty(found))
            evidencePostingNode(new Newtonsoft.Json.Linq.JObject { ["nodeId"] = found });
        if (!String.IsNullOrEmpty(next))
            evidencePostingNode(new Newtonsoft.Json.Linq.JObject { ["nodeId"] = next });
        var nodes = String.IsNullOrEmpty(found)
            ? new Newtonsoft.Json.Linq.JArray()
            : evidencePostingFlatten(tree, posting, found);
        respond(
            new
            {
                postingId = posting,
                foundNodeId = found,
                nextNodeId = next,
                nodes,
                scope = "native search continuation; no global search index or subtree-completion claim",
            }
        );
        return;
    }
    throw fault("INVALID_REQUEST", "Choose headers or find for a posting query.");
}
