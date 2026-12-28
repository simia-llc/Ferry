// Compare only the new native IDs; unrelated target directives remain outside the copy's update unit.
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> observeCopy = expected =>
{
    var observed = new Newtonsoft.Json.Linq.JObject
    {
        ["BpMethod"] = new Newtonsoft.Json.Linq.JArray(),
        ["BpDirective"] = new Newtonsoft.Json.Linq.JArray(),
    };
    foreach (var target in expected["targets"])
    {
        var current = getMethod(target.Value<string>("source"), target.Value<string>("methodCode"));
        foreach (
            var row in current["BpDirective"]
                .Where(row =>
                    expected["BpDirective"]
                        .Any(wanted =>
                            String.Equals(
                                wanted.Value<string>("DirectiveID"),
                                row.Value<string>("DirectiveID"),
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                )
        )
            ((Newtonsoft.Json.Linq.JArray)observed["BpDirective"]).Add(row.DeepClone());
    }
    return observed;
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JArray> compareCopy = (
    expected,
    observed
) =>
{
    var differences = compareChanges(expected, observed);
    foreach (var wanted in expected["BpDirective"])
    {
        var actual = observed["BpDirective"]
            .SingleOrDefault(row =>
                String.Equals(
                    row.Value<string>("DirectiveID"),
                    wanted.Value<string>("DirectiveID"),
                    StringComparison.OrdinalIgnoreCase
                )
            );
        if (actual == null)
            continue;
        if (wanted.Value<string>("Thumbnail") != actual.Value<string>("Thumbnail"))
            differences.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["directiveId"] = wanted["DirectiveID"],
                    ["field"] = "Thumbnail",
                    ["difference"] = "copy-thumbnail-differs",
                }
            );
    }
    return differences;
};
