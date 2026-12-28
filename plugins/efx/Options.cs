Func<Newtonsoft.Json.Linq.JObject, string, Newtonsoft.Json.Linq.JToken> option = (value, name) =>
    value.GetValue(name, StringComparison.OrdinalIgnoreCase);
Action<Newtonsoft.Json.Linq.JObject, string> validateOptions = (value, nativeClass) =>
{
    var names = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var field in value.Properties())
    {
        if (!names.Add(field.Name))
            throw ferryError("INVALID_REQUEST", "Duplicate native option identity.");
        var declared = efxSchema["optionFields"]
            .SingleOrDefault(row =>
                row.Value<string>("nativeClass") == nativeClass
                && String.Equals(row.Value<string>("name"), field.Name, StringComparison.OrdinalIgnoreCase)
            );
        if (declared == null)
            throw ferryError("INVALID_REQUEST", "Unknown native option: " + field.Name);
        var token = field.Value;
        string type = declared.Value<string>("type");
        if (token.Type == Newtonsoft.Json.Linq.JTokenType.Null)
        {
            if (declared.Value<bool?>("nullable") == false)
                throw ferryError("INVALID_REQUEST", "Native option is not nullable.");
            continue;
        }
        int parsedInteger;
        bool parsedBoolean;
        bool integer =
            token.Type == Newtonsoft.Json.Linq.JTokenType.Integer
            || token.Type == Newtonsoft.Json.Linq.JTokenType.Float
                && token.Value<double>() >= Int32.MinValue
                && token.Value<double>() <= Int32.MaxValue
                && Math.Truncate(token.Value<double>()) == token.Value<double>()
            || token.Type == Newtonsoft.Json.Linq.JTokenType.String
                && Int32.TryParse(
                    (string)token,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out parsedInteger
                );
        bool boolean =
            token.Type == Newtonsoft.Json.Linq.JTokenType.Boolean
            || token.Type == Newtonsoft.Json.Linq.JTokenType.String
                && Boolean.TryParse((string)token, out parsedBoolean);
        if (
            type == "integer" && !integer
            || type == "boolean" && !boolean
            || type == "string" && token.Type != Newtonsoft.Json.Linq.JTokenType.String
        )
            throw ferryError(
                "INVALID_REQUEST",
                "Native option has the wrong scalar type: " + field.Name + " (" + token.Type.ToString() + ")"
            );
        var enums = efxSchema["optionEnums"]
            .Where(row =>
                row.Value<string>("nativeClass") == nativeClass
                && String.Equals(row.Value<string>("field"), field.Name, StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();
        if (enums.Length > 0 && !enums.Any(row => row.Value<long>("value") == token.Value<long>()))
            throw ferryError(
                "INVALID_REQUEST",
                "Native option enum value is not defined by this target schema."
            );
    }
};
Func<Newtonsoft.Json.Linq.JObject, string, int> optionInt = (value, name) =>
    option(value, name) == null ? 0 : (int)option(value, name);
Func<Newtonsoft.Json.Linq.JObject, string, bool> optionBool = (value, name) =>
    option(value, name) != null && (bool)option(value, name);
Func<Newtonsoft.Json.Linq.JObject, Ice.Lib.EfxLibraryDesigner.ExportOptions> makeExportOptions = value =>
{
    validateOptions(value, "Ice.Lib.EfxLibraryDesigner.ExportOptions");
    return new Ice.Lib.EfxLibraryDesigner.ExportOptions
    {
        Mode = (Ice.Lib.EfxLibraryDesigner.ExportMode)optionInt(value, "Mode"),
        Format = (Ice.Lib.EfxLibraryDesigner.ExportFileFormat)optionInt(value, "Format"),
        Package = (string)option(value, "Package"),
        PackageVersion =
            option(value, "PackageVersion") == null
            || option(value, "PackageVersion").Type == Newtonsoft.Json.Linq.JTokenType.Null
                ? null
                : new System.Version((string)option(value, "PackageVersion")),
        Publisher = (string)option(value, "Publisher"),
        InstallAsHidden = optionBool(value, "InstallAsHidden"),
    };
};
Func<Newtonsoft.Json.Linq.JObject, Ice.Lib.EfxLibraryDesigner.ImportOptions> makeImportOptions = value =>
{
    validateOptions(value, "Ice.Lib.EfxLibraryDesigner.ImportOptions");
    return new Ice.Lib.EfxLibraryDesigner.ImportOptions
    {
        NewLibraryId = (string)option(value, "NewLibraryId"),
        OverwriteMode = (Ice.Lib.EfxLibraryDesigner.OverwriteOnImportMode)optionInt(value, "OverwriteMode"),
        IsProtected = optionBool(value, "IsProtected"),
    };
};
Func<Newtonsoft.Json.Linq.JObject, Ice.Lib.EfxLibraryDesigner.InstallOptions> makeInstallOptions = value =>
{
    validateOptions(value, "Ice.Lib.EfxLibraryDesigner.InstallOptions");
    return new Ice.Lib.EfxLibraryDesigner.InstallOptions
    {
        AllowUpgrade = optionBool(value, "AllowUpgrade"),
        EnableIn = (Ice.Lib.EfxLibraryDesigner.EnableLibraryIn)optionInt(value, "EnableIn"),
        IsProtected = optionBool(value, "IsProtected"),
    };
};
Func<Newtonsoft.Json.Linq.JObject, Ice.Lib.EfxLibraryDesigner.LibrarySearchOptions> makeLibrarySearch = value =>
{
    validateOptions(value, "Ice.Lib.EfxLibraryDesigner.LibrarySearchOptions");
    return new Ice.Lib.EfxLibraryDesigner.LibrarySearchOptions(
        (string)option(value, "startsWith"),
        (Ice.Lib.EfxLibraryDesigner.SearchKind)optionInt(value, "kind"),
        (Ice.Lib.EfxLibraryDesigner.RollOutMode)optionInt(value, "rollOutMode"),
        (Ice.Lib.EfxLibraryDesigner.EnableStatus)optionInt(value, "status")
    );
};
