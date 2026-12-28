// Compare workflow semantics without changing acquisition or the submitted native document.
// Native 12.2 readback materializes an empty reference list and the
// LinkConverter's three empty dictionaries from a submitted empty Links object.
// Preserve unknown members, node model types, nonempty links and references.
Func<Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JObject> workflowComparison = graph =>
{
    var value = (Newtonsoft.Json.Linq.JObject)normalizeWorkflow(graph);
    value.Remove("$type"); value.Remove("Version");
    if (value.Value<string>("AdditionalUsings") == "") value.Remove("AdditionalUsings");
    var references = value["AdditionalReferences"] as Newtonsoft.Json.Linq.JArray;
    if (references != null && references.Count == 0) value.Remove("AdditionalReferences");
    var links = value["Links"] as Newtonsoft.Json.Linq.JObject;
    if (links != null)
    {
        string model = links.Value<string>("$type");
        bool nativeConverter = model != null && model.Split(',')[0].Trim() == "Ice.Lib.Blaq.Json.Converters.LinkConverter";
        if (nativeConverter) links.Remove("$type");
        if (model == null || nativeConverter)
            foreach (string member in new[] { "NextNodes", "TrueNodes", "FalseNodes" })
            {
                var map = links[member] as Newtonsoft.Json.Linq.JObject;
                if (map != null && !map.HasValues) links.Remove(member);
            }
    }
    return value;
};
Func<Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JToken, bool> sameWorkflow = (requested, stored) =>
    Newtonsoft.Json.Linq.JToken.DeepEquals(workflowComparison(requested), workflowComparison(stored));
