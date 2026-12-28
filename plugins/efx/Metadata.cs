// Explicit native metadata projection. Joined rows preserve TypeRef recursion and schema arrays.
Func<string, object, object> authoringMetadata = (operation, native) =>
{
    var output = new Newtonsoft.Json.Linq.JObject();
    var types = new Newtonsoft.Json.Linq.JArray();
    var genericArguments = new Newtonsoft.Json.Linq.JArray();
    Func<Newtonsoft.Json.Linq.JToken, int?> typeRef = null;
    typeRef = token =>
    {
        if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null) return null;
        var row = (Newtonsoft.Json.Linq.JObject)token.DeepClone();
        int id = types.Count; types.Add(row); row["typeId"] = id;
        row["elementTypeId"] = typeRef(row["elementType"]); row.Remove("elementType");
        var arguments = row["genericArguments"] as Newtonsoft.Json.Linq.JArray;
        if (arguments != null) for (int index = 0; index < arguments.Count; index++) genericArguments.Add(new Newtonsoft.Json.Linq.JObject { ["typeId"] = id, ["order"] = index, ["argumentTypeId"] = typeRef(arguments[index]) });
        row.Remove("genericArguments"); return id;
    };
    var data = Newtonsoft.Json.Linq.JToken.FromObject(native);
    if (operation == "authoring.serviceKinds")
    {
        var products = new Newtonsoft.Json.Linq.JArray(); var kinds = new Newtonsoft.Json.Linq.JArray();
        foreach (var item in ((Newtonsoft.Json.Linq.JArray)data).OfType<Newtonsoft.Json.Linq.JObject>())
        {
            var product = (Newtonsoft.Json.Linq.JObject)item.DeepClone(); var nativeKinds = product["serviceKinds"] as Newtonsoft.Json.Linq.JArray;
            if (nativeKinds != null) foreach (var kind in nativeKinds) kinds.Add(new Newtonsoft.Json.Linq.JObject { ["systemCode"] = product["systemCode"], ["serviceKind"] = kind });
            product.Remove("serviceKinds"); products.Add(product);
        }
        output["products"] = products; output["serviceKinds"] = kinds; return output;
    }
    if (operation == "authoring.serviceApi")
    {
        output = (Newtonsoft.Json.Linq.JObject)data.DeepClone(); var arguments = new Newtonsoft.Json.Linq.JArray();
        var methods = output["methods"] as Newtonsoft.Json.Linq.JArray;
        if (methods != null) for (int index = 0; index < methods.Count; index++)
        {
            var method = (Newtonsoft.Json.Linq.JObject)methods[index]; method["methodIndex"] = index;
            var methodArgs = method["arguments"] as Newtonsoft.Json.Linq.JArray;
            if (methodArgs != null) for (int argIndex = 0; argIndex < methodArgs.Count; argIndex++)
            {
                var argument = (Newtonsoft.Json.Linq.JObject)methodArgs[argIndex].DeepClone();
                argument["methodIndex"] = index; argument["order"] = argIndex; argument["typeId"] = typeRef(argument["type"]); argument.Remove("type"); arguments.Add(argument);
            }
            method.Remove("arguments"); method["resultTypeId"] = typeRef(method["resultType"]); method.Remove("resultType");
        }
        output["arguments"] = arguments;
    }
    else if (operation == "authoring.tableset" || operation == "authoring.tablesetInCompany")
    {
        output = (Newtonsoft.Json.Linq.JObject)data.DeepClone(); output["typeId"] = typeRef(output["type"]); output.Remove("type");
        var columns = new Newtonsoft.Json.Linq.JArray(); var keys = new Newtonsoft.Json.Linq.JArray(); var relationColumns = new Newtonsoft.Json.Linq.JArray();
        foreach (string group in new[] { "tables", "extensionTables" })
        {
            var tables = output[group] as Newtonsoft.Json.Linq.JArray;
            if (tables == null) continue;
            for (int index = 0; index < tables.Count; index++)
            {
                var table = (Newtonsoft.Json.Linq.JObject)tables[index]; table["group"] = group; table["tableIndex"] = index;
                var nativeColumns = table["columns"] as Newtonsoft.Json.Linq.JArray;
                if (nativeColumns != null) foreach (var column in nativeColumns.OfType<Newtonsoft.Json.Linq.JObject>())
                { var projected = (Newtonsoft.Json.Linq.JObject)column.DeepClone(); projected["group"] = group; projected["tableIndex"] = index; columns.Add(projected); }
                var nativeKeys = table["keyColumns"] as Newtonsoft.Json.Linq.JArray;
                if (nativeKeys != null) for (int order = 0; order < nativeKeys.Count; order++) keys.Add(new Newtonsoft.Json.Linq.JObject { ["group"] = group, ["tableIndex"] = index, ["order"] = order, ["column"] = nativeKeys[order].DeepClone() });
                table.Remove("columns"); table.Remove("keyColumns");
            }
        }
        var relations = output["relations"] as Newtonsoft.Json.Linq.JArray;
        if (relations != null) for (int index = 0; index < relations.Count; index++)
        {
            var relation = (Newtonsoft.Json.Linq.JObject)relations[index]; relation["relationIndex"] = index;
            if (relation["columns"] is Newtonsoft.Json.Linq.JArray) foreach (var column in ((Newtonsoft.Json.Linq.JArray)relation["columns"]).OfType<Newtonsoft.Json.Linq.JObject>())
            { var projected = (Newtonsoft.Json.Linq.JObject)column.DeepClone(); projected["relationIndex"] = index; relationColumns.Add(projected); }
            relation.Remove("columns");
        }
        output["columns"] = columns; output["keyColumns"] = keys; output["relationColumns"] = relationColumns;
    }
    else return native;
    output["types"] = types; output["genericArguments"] = genericArguments; return output;
};
