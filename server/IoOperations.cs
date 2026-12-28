// I/O extension 1. Host-owned intent/receipt state, separate from legacy uploads.
// Flush and lock guarantees depend on the host filesystem; shared or network storage is not covered.
Func<Newtonsoft.Json.Linq.JToken, string> ioCanonical = null;
Func<string, string, string> ioRecord = (tag, text) =>
    tag
    + System.Text.Encoding.UTF8.GetByteCount(text).ToString(System.Globalization.CultureInfo.InvariantCulture)
    + ":"
    + text;
ioCanonical = token =>
{
    if (
        token == null
        || token.Type == Newtonsoft.Json.Linq.JTokenType.Null
        || token is Newtonsoft.Json.Linq.JValue && ((Newtonsoft.Json.Linq.JValue)token).Value == null
    )
        return "n0:";
    if (token is Newtonsoft.Json.Linq.JObject)
        return ioRecord(
            "o",
            String.Concat(
                ((Newtonsoft.Json.Linq.JObject)token)
                    .Properties()
                    .OrderBy(p => p.Name, StringComparer.Ordinal)
                    .Select(p => ioCanonical(new Newtonsoft.Json.Linq.JValue(p.Name)) + ioCanonical(p.Value))
            )
        );
    if (token is Newtonsoft.Json.Linq.JArray)
        return ioRecord("a", String.Concat(((Newtonsoft.Json.Linq.JArray)token).Select(ioCanonical)));
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.String)
        return ioRecord("s", (string)token);
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Date)
        return ioRecord(
            "s",
            Newtonsoft.Json.JsonConvert.DeserializeObject<string>(
                token.ToString(Newtonsoft.Json.Formatting.None)
            )
        );
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Boolean)
        return (bool)token ? "b1:1" : "b1:0";
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Integer)
    {
        long number = (long)token;
        if (number > 9007199254740991L || number < -9007199254740991L)
            throw ferryError("INVALID_CONTRACT", "I/O integer is not exactly representable.");
        return ioRecord("d", number.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Float)
    {
        double number = (double)token;
        if (Double.IsNaN(number) || Double.IsInfinity(number))
            throw ferryError("INVALID_CONTRACT", "Invalid I/O number.");
        if (number == Math.Truncate(number))
        {
            if (Math.Abs(number) > 9007199254740991D)
                throw ferryError("INVALID_CONTRACT", "Lossy I/O integer.");
            return ioRecord("d", ((long)number).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        var bytes = BitConverter.GetBytes(number);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(bytes);
        return ioRecord("f", BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant());
    }
    throw ferryError("INVALID_REQUEST", "I/O intent requires scalar JSON facts.");
};
Func<Newtonsoft.Json.Linq.JToken, string> ioDigest = value =>
    sha(System.Text.Encoding.UTF8.GetBytes(ioCanonical(value)));
const string ioHostScope = "Ferry/Dispatch";
// Use the supported Session contract directly. Scoped I/O needs a readable
// tenant; legacy methods can remain available without that additional scope.
// Retain a getter failure so a scoped call reports its actual cause.
string ioTenant = null;
Exception ioTenantFailure = null;
try
{
    object tenantValue = Session.TenantID;
    if (tenantValue != null)
        ioTenant = Convert.ToString(tenantValue, System.Globalization.CultureInfo.InvariantCulture);
}
catch (Exception failure)
{
    ioTenantFailure = failure;
}
if (
    (op.StartsWith("io.", StringComparison.Ordinal) || op.StartsWith("batch.", StringComparison.Ordinal))
    && ioTenant == null
)
{
    if (ioTenantFailure != null)
        throw ioTenantFailure;
    throw ferryError(
        "CAPABILITY_UNKNOWN",
        "Installed Session does not expose a readable tenant identity for scoped I/O state."
    );
}
string ioScopeKey = ioDigest(
    new Newtonsoft.Json.Linq.JObject
    {
        ["tenant"] = ioTenant,
        ["company"] = Session.CompanyID,
        ["user"] = Session.UserID,
        ["hostScope"] = ioHostScope,
    }
);
Func<string, string, Ice.Customization.Sandbox.FilePath> ioPath = (id, leaf) =>
    userPath(new[] { "Ferry", Session.CompanyID, "_io", ioScopeKey, "v1", id, leaf });
var ioStoreIdentityPath = userPath(
    new[] { "Ferry", Session.CompanyID, "_io-v1-" + ioScopeKey + "-identity.json" }
);
// Journal writer locks. A writer holds <id>/writer.lock with FileShare.None.
// A pure reader (io.status, batch.status) holds it with FileShare.Read, so
// readers share and never see a journal append in progress. A held lock is
// waited for, never broken. Waiting retries only the lock open, which has no
// business effect; every journal write still happens after the lock is held.
// Default wait (operating default, tunable per call with lockWaitMs; 0 fails at once).
// It sits between two bounds.
// - Above the holds it waits for. Claim, reconcile and status hold the lock for under a
//   second; a seal of 1,000 items holds it for several seconds. Holds grow with item count,
//   so a very large seal can outlast it.
//   The waiter then gets a retryable CONFLICT with nothing changed.
// - Below the request ceiling, so a waiter ends while its caller still listens.
//   Long-running Epicor Function calls are not cut short.
//   The true ceiling is unmeasured. 60 s leaves the rest of it for the call's own work.
const long ioLockWaitDefaultMs = 60000;
// Poll back-off ceiling. A native round trip takes a large fraction of a second,
// so polling every 50 ms at most adds little delay after a release.
// It also keeps polling to at most 20 times per second.
const int ioLockPollCeilingMs = 50;
Func<long> ioLockWait = () =>
{
    var requested = a["lockWaitMs"];
    if (requested == null || requested.Type == Newtonsoft.Json.Linq.JTokenType.Null)
        return ioLockWaitDefaultMs;
    double value =
        requested.Type == Newtonsoft.Json.Linq.JTokenType.Integer
        || requested.Type == Newtonsoft.Json.Linq.JTokenType.Float
            ? (double)requested
            : -1;
    if (value < 0 || value != Math.Truncate(value) || value > 9007199254740991D)
        throw ferryError("INVALID_REQUEST", "lockWaitMs must be a nonnegative whole number of milliseconds.");
    return (long)value;
};
// A sharing violation is the only failure that means "another holder". Windows
// reports ERROR_SHARING_VIOLATION/ERROR_LOCK_VIOLATION; .NET on Linux reports the
// flock EWOULDBLOCK errno (11). Every other failure propagates unchanged.
Func<Exception, bool> ioLockBusy = failure =>
{
    for (var current = failure; current != null; current = current.InnerException)
    {
        if (
            !(current is System.IO.IOException)
            || current is System.IO.FileNotFoundException
            || current is System.IO.DirectoryNotFoundException
        )
            continue;
        int code = current.HResult;
        if (
            System.Environment.OSVersion.Platform == PlatformID.Win32NT
            && (code == -2147024864 || code == -2147024863)
        )
            return true;
        if (
            System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                System.Runtime.InteropServices.OSPlatform.Linux
            )
            && code == 11
        )
            return true;
    }
    return false;
};
Func<Ice.Customization.Sandbox.FilePath, bool, System.IO.Stream> ioAcquire = (lockFile, shared) =>
{
    long wait = ioLockWait();
    var clock = System.Diagnostics.Stopwatch.StartNew();
    int pause = 1;
    while (true)
    {
        try
        {
            return shared
                ? Sandbox.IO.File.Open(
                    lockFile,
                    System.IO.FileMode.OpenOrCreate,
                    System.IO.FileAccess.Read,
                    System.IO.FileShare.Read
                )
                : Sandbox.IO.File.Open(
                    lockFile,
                    System.IO.FileMode.OpenOrCreate,
                    System.IO.FileAccess.ReadWrite,
                    System.IO.FileShare.None
                );
        }
        catch (Exception failure) when (ioLockBusy(failure))
        {
            long remaining = wait - clock.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                var busy = ferryError(
                    "CONFLICT",
                    "Another call holds this I/O journal; nothing was changed. Retry the same request."
                );
                busy.Data["Ferry.v1.Retryable"] = true;
                throw busy;
            }
            System.Threading.Thread.Sleep((int)Math.Min(pause, remaining));
            pause = Math.Min(pause * 2, ioLockPollCeilingMs);
        }
    }
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, string> ioEndpointIdentity = (
    endpoint,
    descriptor
) =>
{
    var location = (Newtonsoft.Json.Linq.JObject)endpoint["location"];
    var rule = ((descriptor["ioRelations"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray())
        .OfType<Newtonsoft.Json.Linq.JObject>()
        .SingleOrDefault(row =>
            row.Value<string>("relation") == "sameObject"
            && row.Value<string>("evidenceKind") == "canonicalLocation"
            && row.Value<string>("support") == "supported"
        );
    string fields = rule?.Value<string>("identityFields");
    var selected = (Newtonsoft.Json.Linq.JObject)location.DeepClone();
    if (!String.IsNullOrEmpty(fields) && fields.Split(',').All(field => location.Property(field) != null))
    {
        selected = new Newtonsoft.Json.Linq.JObject();
        foreach (string field in fields.Split(','))
        {
            var token = location[field].DeepClone();
            bool guidField = (
                (descriptor["locationFields"] as Newtonsoft.Json.Linq.JArray)
                ?? new Newtonsoft.Json.Linq.JArray()
            )
                .OfType<Newtonsoft.Json.Linq.JObject>()
                .Any(row => row.Value<string>("name") == field && row.Value<string>("type") == "guid");
            Guid parsed;
            if (
                guidField
                && token.Type == Newtonsoft.Json.Linq.JTokenType.String
                && Guid.TryParse((string)token, out parsed)
            )
                token = new Newtonsoft.Json.Linq.JValue(parsed.ToString("N"));
            selected[field] = token;
        }
    }
    return ioDigest(
        new Newtonsoft.Json.Linq.JObject
        {
            ["plugin"] = endpoint["plugin"].DeepClone(),
            ["location"] = selected,
        }
    );
};
// Whether a provider declares a supported delete guard for a token kind: "revision" or "content" (length with SHA-256).
Func<Newtonsoft.Json.Linq.JObject, string, bool> ioDeleteGuard = (descriptor, tokenKind) =>
    ((descriptor["ioConditions"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray())
        .OfType<Newtonsoft.Json.Linq.JObject>()
        .Any(row =>
            row.Value<string>("operation") == "delete"
            && row.Value<string>("tokenKind") == tokenKind
            && row.Value<string>("support") == "supported"
        );
// A whole, non-negative length, or -1. Over REST a DataSet carries numbers as Double, so an integral Double counts.
Func<Newtonsoft.Json.Linq.JToken, long> ioWholeLength = token =>
{
    if (token == null)
        return -1;
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Integer)
    {
        long whole = (long)token;
        return whole < 0 ? -1 : whole;
    }
    if (token.Type != Newtonsoft.Json.Linq.JTokenType.Float)
        return -1;
    double value = (double)token;
    return value >= 0 && value < 9007199254740992d && Math.Floor(value) == value ? (long)value : -1;
};
// A guarded remove's condition names an expected revision, an expected length with SHA-256, or both. Each needs the
// matching supported guard; the provider checks them in its delete call and refuses a changed file with CONFLICT.
Action<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> ioCheckRemoveGuard = (
    condition,
    descriptor
) =>
{
    Func<string, bool> present = field =>
        condition[field] != null && condition[field].Type != Newtonsoft.Json.Linq.JTokenType.Null;
    bool revision = present("expectedRevision"),
        length = present("expectedByteLength"),
        hash = present("expectedSha256");
    if (length != hash)
        throw ferryError("INVALID_REQUEST", "A guarded remove names the expected length and SHA-256 together.");
    if (
        length
        && (
            ioWholeLength(condition["expectedByteLength"]) < 0
            || !System.Text.RegularExpressions.Regex.IsMatch(
                condition.Value<string>("expectedSha256") ?? "",
                "^[0-9A-Fa-f]{64}$"
            )
        )
    )
        throw ferryError("INVALID_REQUEST", "Invalid expected length or SHA-256.");
    if (revision && condition["expectedRevision"].Type != Newtonsoft.Json.Linq.JTokenType.String)
        throw ferryError("INVALID_REQUEST", "The expected revision is text.");
    if (!revision && !length)
        throw ferryError(
            "UNSUPPORTED_CONDITION",
            "A guarded remove names an expected revision or an expected length and SHA-256."
        );
    if (revision && !ioDeleteGuard(descriptor, "revision"))
        throw ferryError("UNSUPPORTED_CONDITION", "This source cannot guard a delete by revision.");
    if (length && !ioDeleteGuard(descriptor, "content"))
        throw ferryError("UNSUPPORTED_CONDITION", "This source cannot guard a delete by content.");
};
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> ioPlan = intent =>
{
    string operation = intent.Value<string>("operation");
    if (
        new[]
        {
            "remove",
            "setMetadata",
            "rename",
            "directory.ensure",
            "directory.remove",
            "directory.create",
            "directory.rename",
            "directory.move",
        }.Contains(operation)
    )
    {
        var endpoint = intent["source"] as Newtonsoft.Json.Linq.JObject;
        if (endpoint == null || !(endpoint["location"] is Newtonsoft.Json.Linq.JObject))
            throw ferryError("INVALID_REQUEST", "Exact mutation endpoint required.");
        var definition = getDescriptor(endpoint.Value<string>("plugin"));
        string providerOperation =
            operation == "remove" ? "delete"
            : operation == "setMetadata" ? "updateMetadata"
            : operation;
        if (definition.Value<int?>("ioContractVersion") != 1)
            throw ferryError("CAPABILITY_UNKNOWN", "Mutation semantics unavailable.");
        if (
            !((definition["ioOperations"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray())
                .OfType<Newtonsoft.Json.Linq.JObject>()
                .Any(row =>
                    row.Value<string>("operation") == providerOperation
                    && row.Value<string>("support") == "supported"
                )
        )
            throw ferryError("UNSUPPORTED_OPERATION", "Provider mutation route unavailable.");
        if (
            intent["guarantees"] is Newtonsoft.Json.Linq.JObject
            && ((Newtonsoft.Json.Linq.JObject)intent["guarantees"]).Properties().Any(p => (bool)p.Value)
        )
            throw ferryError("UNSUPPORTED_CONDITION", "Additional mutation guarantees are unqualified.");
        if (operation == "remove" && intent["condition"]?.Value<string>("mode") == "ifUnchanged")
            ioCheckRemoveGuard((Newtonsoft.Json.Linq.JObject)intent["condition"], definition);
        else if (operation == "remove" || operation == "setMetadata")
        {
            if (intent["condition"]?.Value<string>("mode") != "unguarded")
                throw ferryError(
                    "UNSUPPORTED_CONDITION",
                    "Explicit unguarded condition required"
                        + (
                            operation == "remove"
                                ? ", or ifUnchanged with an expected revision or content."
                                : "."
                        )
                );
        }
        if (operation == "rename" || operation == "directory.ensure")
        {
            string policyKind = operation == "rename" ? "namePolicy" : "parents";
            if (
                !(
                    (definition["ioPolicies"] as Newtonsoft.Json.Linq.JArray)
                    ?? new Newtonsoft.Json.Linq.JArray()
                )
                    .OfType<Newtonsoft.Json.Linq.JObject>()
                    .Any(row =>
                        row.Value<string>("operation") == providerOperation
                        && row.Value<string>("policyKind") == policyKind
                        && row.Value<string>("value") == intent.Value<string>(policyKind)
                    )
            )
                throw ferryError(
                    "UNSUPPORTED_POLICY",
                    "Explicit supported mutation policy required: " + policyKind
                );
        }
        if (
            operation == "rename"
            && (
                String.IsNullOrEmpty(intent.Value<string>("newName"))
                || String.IsNullOrEmpty(intent.Value<string>("expectedRevision"))
            )
        )
            throw ferryError("INVALID_REQUEST", "Rename requires a new name and expected revision.");
        if (operation == "setMetadata" && !(intent["patch"] is Newtonsoft.Json.Linq.JObject))
            throw ferryError("INVALID_REQUEST", "Metadata mutation requires an explicit patch.");
        return new Newtonsoft.Json.Linq.JObject
        {
            ["eligible"] = true,
            ["route"] = "native",
            ["providerOperation"] = providerOperation,
            ["sourceDescriptorDigest"] = ioDigest(definition),
        };
    }
    if (operation != "copy" && operation != "move")
        throw ferryError("UNSUPPORTED_OPERATION", "Only composed copy/move is currently admitted.");
    string route = intent.Value<string>("route") ?? "auto";
    if (route != "auto" && route != "composed")
        throw ferryError("UNSUPPORTED_OPERATION", "Native route is unavailable.");
    var source = intent["source"] as Newtonsoft.Json.Linq.JObject;
    var destination = intent["destination"] as Newtonsoft.Json.Linq.JObject;
    if (
        source == null
        || destination == null
        || !(source["location"] is Newtonsoft.Json.Linq.JObject)
        || !(destination["location"] is Newtonsoft.Json.Linq.JObject)
    )
        throw ferryError("INVALID_REQUEST", "Exact source/destination endpoints required.");
    var sourceDescriptor = getDescriptor(source.Value<string>("plugin"));
    var destinationDescriptor = getDescriptor(destination.Value<string>("plugin"));
    if (
        sourceDescriptor.Value<int?>("ioContractVersion") != 1
        || destinationDescriptor.Value<int?>("ioContractVersion") != 1
    )
        throw ferryError("CAPABILITY_UNKNOWN", "Endpoint I/O semantics are unavailable.");
    Func<Newtonsoft.Json.Linq.JObject, string, bool> supports = (descriptor, operationName) =>
        ((descriptor["ioOperations"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray())
            .OfType<Newtonsoft.Json.Linq.JObject>()
            .Any(row =>
                row.Value<string>("operation") == operationName && row.Value<string>("support") == "supported"
            );
    if (
        !supports(sourceDescriptor, "read.begin")
        || !supports(sourceDescriptor, "read.status")
        || !supports(destinationDescriptor, "publish")
    )
        throw ferryError("UNSUPPORTED_OPERATION", "Recoverable capture/publication route unavailable.");
    string collision = intent.Value<string>("onExists");
    var policy = (
        (destinationDescriptor["ioPolicies"] as Newtonsoft.Json.Linq.JArray)
        ?? new Newtonsoft.Json.Linq.JArray()
    )
        .OfType<Newtonsoft.Json.Linq.JObject>()
        .SingleOrDefault(row =>
            row.Value<string>("operation") == "publish"
            && row.Value<string>("policyKind") == "onExists"
            && row.Value<string>("value") == collision
        );
    if (policy == null)
        throw ferryError("UNSUPPORTED_POLICY", "Explicit destination collision policy required.");
    if (ioEndpointIdentity(source, sourceDescriptor) == ioEndpointIdentity(destination, destinationDescriptor))
        throw ferryError("CONFLICT", "Source and destination are identical.");
    string alias = intent.Value<string>("aliasPolicy") ?? "requireDistinct";
    if (alias != "requireDistinct" && alias != "allowUnproven")
        throw ferryError("INVALID_REQUEST", "Invalid alias policy.");
    if ((operation == "move" || collision != "fail") && alias != "allowUnproven")
        throw ferryError(
            "CAPABILITY_UNKNOWN",
            "Physical aliases are unproven; explicitly select allowUnproven to accept that relation."
        );
    if (operation == "move")
    {
        if (!supports(sourceDescriptor, "delete"))
            throw ferryError("UNSUPPORTED_OPERATION", "Source deletion unavailable.");
        string removal = intent["sourceRemoval"]?.Value<string>("mode");
        // ifUnchanged binds the removal to the host's own capture: revision, length and SHA-256.
        // The source must guard its delete by at least one of those.
        if (removal == "ifUnchanged")
        {
            if (!ioDeleteGuard(sourceDescriptor, "revision") && !ioDeleteGuard(sourceDescriptor, "content"))
                throw ferryError(
                    "UNSUPPORTED_CONDITION",
                    "This source cannot guard its delete; choose unguarded source removal."
                );
        }
        else if (removal != "unguarded")
            throw ferryError("INVALID_REQUEST", "Explicit source removal required: ifUnchanged or unguarded.");
    }
    var metadataActions = new Newtonsoft.Json.Linq.JArray();
    string metadataMode = intent["metadata"]?.Value<string>("mode") ?? "none";
    if (!new[] { "none", "required", "bestEffort" }.Contains(metadataMode))
        throw ferryError("INVALID_REQUEST", "Invalid metadata mode.");
    var requestedActions = intent["metadata"]?["actions"] as Newtonsoft.Json.Linq.JArray;
    if (metadataMode == "none" && requestedActions != null && requestedActions.Count > 0)
        throw ferryError("INVALID_REQUEST", "Metadata none cannot include actions.");
    if (metadataMode != "none")
    {
        if (requestedActions == null)
            throw ferryError("INVALID_REQUEST", "Explicit metadata actions required.");
        var usedFields = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach (var metadataAction in requestedActions.OfType<Newtonsoft.Json.Linq.JObject>())
        {
            string actionKind = metadataAction.Value<string>("action"),
                destinationField = metadataAction.Value<string>("destinationField");
            if (
                String.IsNullOrEmpty(destinationField)
                || !usedFields.Add(destinationField)
                || !new[] { "copy", "set", "clear" }.Contains(actionKind)
            )
                throw ferryError("INVALID_REQUEST", "Duplicate or invalid metadata action.");
            var destinationFieldInfo = (
                (destinationDescriptor["ioMetadata"] as Newtonsoft.Json.Linq.JArray)
                ?? new Newtonsoft.Json.Linq.JArray()
            )
                .OfType<Newtonsoft.Json.Linq.JObject>()
                .SingleOrDefault(row => row.Value<string>("field") == destinationField);
            bool supportedField =
                destinationFieldInfo?.Value<bool?>("writable") == true
                && supports(destinationDescriptor, "updateMetadata");
            if (actionKind == "clear")
                supportedField = supportedField && destinationFieldInfo.Value<bool?>("clearable") == true;
            if (actionKind == "copy")
            {
                var sourceFieldInfo = (
                    (sourceDescriptor["ioMetadata"] as Newtonsoft.Json.Linq.JArray)
                    ?? new Newtonsoft.Json.Linq.JArray()
                )
                    .OfType<Newtonsoft.Json.Linq.JObject>()
                    .SingleOrDefault(row =>
                        row.Value<string>("field") == metadataAction.Value<string>("sourceField")
                    );
                supportedField =
                    supportedField
                    && sourceFieldInfo?.Value<bool?>("readable") == true
                    && sourceFieldInfo.Value<string>("meaning") == "descriptive"
                    && destinationFieldInfo.Value<string>("meaning") == "descriptive"
                    && sourceFieldInfo.Value<string>("valueType")
                        == destinationFieldInfo.Value<string>("valueType");
            }
            if (actionKind == "set" && supportedField)
            {
                string valueType = metadataAction.Value<string>("valueType");
                if (
                    !new[] { "string", "boolean", "number" }.Contains(valueType)
                    || valueType != destinationFieldInfo.Value<string>("valueType")
                    || valueType == "string"
                        && metadataAction["stringValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.String
                    || valueType == "boolean"
                        && metadataAction["booleanValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.Boolean
                    || valueType == "number"
                        && metadataAction["numberValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.Integer
                        && metadataAction["numberValue"]?.Type != Newtonsoft.Json.Linq.JTokenType.Float
                )
                    throw ferryError("INVALID_REQUEST", "Metadata scalar discriminator/type mismatch.");
            }
            if (!supportedField && metadataMode == "required")
                throw ferryError(
                    "UNSUPPORTED_POLICY",
                    "Required metadata mapping unavailable: " + destinationField
                );
            var selectedAction = (Newtonsoft.Json.Linq.JObject)metadataAction.DeepClone();
            selectedAction["supported"] = supportedField;
            metadataActions.Add(selectedAction);
        }
        if (metadataActions.Count != requestedActions.Count)
            throw ferryError("INVALID_REQUEST", "Invalid metadata action row.");
    }
    var guarantees = intent["guarantees"] as Newtonsoft.Json.Linq.JObject;
    if (guarantees != null)
        foreach (var guarantee in guarantees.Properties())
            if (
                guarantee.Value.Type != Newtonsoft.Json.Linq.JTokenType.Boolean
                || (bool)guarantee.Value
                    && !(guarantee.Name == "atomicNoReplace" && policy.Value<string>("enforcement") == "atomic")
            )
                throw ferryError(
                    "UNSUPPORTED_CONDITION",
                    "Required guarantee is unavailable: " + guarantee.Name
                );
    return new Newtonsoft.Json.Linq.JObject
    {
        ["eligible"] = true,
        ["route"] = "composed",
        ["sourceDescriptorDigest"] = ioDigest(sourceDescriptor),
        ["destinationDescriptorDigest"] = ioDigest(destinationDescriptor),
        ["destinationExclusion"] = policy["enforcement"].DeepClone(),
        ["metadataActions"] = metadataActions,
    };
};
Action<Ice.Customization.Sandbox.FilePath, Newtonsoft.Json.Linq.JObject> ioWrite = (file, value) =>
{
    var bytes = System.Text.Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None));
    using (
        var output = Sandbox.IO.File.Open(
            file,
            System.IO.FileMode.CreateNew,
            System.IO.FileAccess.Write,
            System.IO.FileShare.None
        )
    )
    {
        output.Write(bytes, 0, bytes.Length);
        output.Flush();
    }
};
Func<Ice.Customization.Sandbox.FilePath, Newtonsoft.Json.Linq.JObject> ioRead = file =>
{
    try
    {
        return parseObject(Sandbox.IO.File.ReadAllText(file));
    }
    catch (Exception)
    {
        throw ferryError(
            "RECOVERY_REQUIRED",
            "Retained I/O record is unreadable or malformed: " + System.IO.Path.GetFileName(file.Subpath)
        );
    }
};
Func<string, Newtonsoft.Json.Linq.JObject> ioLoad = id =>
{
    var admission = ioPath("", "admission-" + id + ".json");
    if (!Sandbox.IO.File.Exists(admission))
        throw ferryError("RECOVERY_REQUIRED", "Independent operation admission is missing.");
    var reservation = ioPath(id, "reservation.json");
    if (!Sandbox.IO.File.Exists(reservation))
        throw ferryError("RECOVERY_REQUIRED", "Operation reservation is missing.");
    var reserved = ioRead(reservation);
    if (!Newtonsoft.Json.Linq.JToken.DeepEquals(reserved, ioRead(admission)))
        throw ferryError("RECOVERY_REQUIRED", "Independent admission disagrees with operation reservation.");
    if (
        reserved.Value<string>("company") != Session.CompanyID
        || reserved.Value<string>("user") != Session.UserID
        || reserved.Value<string>("tenant") != ioTenant
        || reserved.Value<string>("hostScope") != ioHostScope
        || reserved.Value<string>("requestId") != id
    )
        throw ferryError("ACCESS_DENIED", "I/O owner mismatch.");
    if (Sandbox.IO.File.Exists(ioPath(id, "tombstone.json")))
    {
        var compact = ioRead(ioPath(id, "tombstone.json"));
        string claimed = compact.Value<string>("checksum");
        compact.Remove("checksum");
        if (
            claimed != ioDigest(compact)
            || compact.Value<string>("requestDigest") != reserved.Value<string>("requestDigest")
            || compact.Value<string>("requestId") != id
            || compact.Value<string>("phase") != "closed"
        )
            throw ferryError("RECOVERY_REQUIRED", "Compact I/O receipt is corrupt.");
        return compact;
    }
    Newtonsoft.Json.Linq.JObject latest = null;
    string previous = "";
    long sequence = 0;
    var ioHeads = Sandbox
        .IO.Directory.GetFiles(ioPath(id, ""))
        .Where(file => System.IO.Path.GetFileName(file.Subpath).StartsWith("head-", StringComparison.Ordinal))
        .OrderBy(file => file.Subpath, StringComparer.Ordinal)
        .ToArray();
    var records = Sandbox
        .IO.Directory.GetFiles(ioPath(id, ""))
        .Where(file =>
            System.IO.Path.GetFileName(file.Subpath).StartsWith("checkpoint-", StringComparison.Ordinal)
        )
        .OrderBy(file => file.Subpath, StringComparer.Ordinal);
    foreach (var record in records)
    {
        var checkpoint = ioRead(record);
        string checksum = checkpoint.Value<string>("checksum");
        checkpoint.Remove("checksum");
        if (
            checkpoint.Value<long>("sequence") != ++sequence
            || checkpoint.Value<string>("previous") != previous
            || checksum != ioDigest(checkpoint)
            || sequence > ioHeads.LongLength
        )
            throw ferryError("RECOVERY_REQUIRED", "I/O checkpoint chain is corrupt.");
        var ioHead = ioRead(ioHeads[(int)(sequence - 1)]);
        if (ioHead.Value<long>("sequence") != sequence || ioHead.Value<string>("checksum") != checksum)
            throw ferryError("RECOVERY_REQUIRED", "I/O checkpoint head disagrees.");
        latest = (Newtonsoft.Json.Linq.JObject)checkpoint["state"];
        previous = checksum;
        if (latest.Value<string>("requestDigest") != reserved.Value<string>("requestDigest"))
            throw ferryError("RECOVERY_REQUIRED", "I/O intent changed.");
    }
    if (latest == null || sequence != ioHeads.LongLength)
        throw ferryError("RECOVERY_REQUIRED", "Reserved operation has missing checkpoints.");
    latest["checkpointSequence"] = sequence;
    latest["checkpointHash"] = previous;
    return latest;
};
Action<string, Newtonsoft.Json.Linq.JObject> ioSave = (id, state) =>
{
    long sequence = state.Value<long?>("checkpointSequence") ?? 0;
    string previous = state.Value<string>("checkpointHash") ?? "";
    var copy = (Newtonsoft.Json.Linq.JObject)state.DeepClone();
    copy.Remove("checkpointSequence");
    copy.Remove("checkpointHash");
    var record = new Newtonsoft.Json.Linq.JObject
    {
        ["sequence"] = sequence + 1,
        ["previous"] = previous,
        ["state"] = copy,
    };
    string checksum = ioDigest(record);
    record["checksum"] = checksum;
    ioWrite(
        ioPath(
            id,
            "head-"
                + (sequence + 1).ToString("D20", System.Globalization.CultureInfo.InvariantCulture)
                + ".json"
        ),
        new Newtonsoft.Json.Linq.JObject { ["sequence"] = sequence + 1, ["checksum"] = checksum }
    );
    ioWrite(
        ioPath(
            id,
            "checkpoint-"
                + (sequence + 1).ToString("D20", System.Globalization.CultureInfo.InvariantCulture)
                + ".json"
        ),
        record
    );
    state["checkpointSequence"] = sequence + 1;
    state["checkpointHash"] = checksum;
};
// Read a batch child for outcome reporting without waiting on, or delaying, its
// writer. null means a writer is active: the item is still in progress. While the
// shared lock is held no append can be in flight, so damage still fails closed.
Func<string, Newtonsoft.Json.Linq.JObject> ioObserve = childId =>
{
    System.IO.Stream guard = null;
    try
    {
        guard = Sandbox.IO.File.Open(
            ioPath(childId, "writer.lock"),
            System.IO.FileMode.Open,
            System.IO.FileAccess.Read,
            System.IO.FileShare.Read
        );
    }
    catch (Exception failure) when (ioLockBusy(failure))
    {
        return null;
    }
    catch (System.IO.FileNotFoundException) { }
    catch (System.IO.DirectoryNotFoundException) { }
    using (guard)
        return ioLoad(childId);
};
Func<
    Newtonsoft.Json.Linq.JObject,
    string,
    Newtonsoft.Json.Linq.JObject,
    Newtonsoft.Json.Linq.JObject
> ioProvider = (endpoint, operationName, arguments) =>
{
    var descriptor = getDescriptor(endpoint.Value<string>("plugin"));
    if (!((Newtonsoft.Json.Linq.JArray)descriptor["operations"]).Any(v => (string)v == operationName))
        throw ferryError("UNSUPPORTED_OPERATION", "Provider operation unavailable.");
    var address = parseAddress(endpoint.Value<string>("plugin"));
    arguments["location"] = endpoint["location"].DeepClone();
    return parseObject(
        invoke(
            address.Item1,
            address.Item2,
            operationName,
            arguments.ToString(Newtonsoft.Json.Formatting.None)
        ).Item1
    );
};
Func<Exception, bool> ioKnownNoEffect = failure =>
    failure.Data["Ferry.v1.Uncertain"] is bool
    && !(bool)failure.Data["Ferry.v1.Uncertain"]
    && new[]
    {
        "INVALID_REQUEST",
        "UNSUPPORTED_OPERATION",
        "UNSUPPORTED_POLICY",
        "UNSUPPORTED_CONDITION",
        "CONFLICT",
        "ACCESS_DENIED",
        "NOT_FOUND",
    }.Contains(failure.Data["Ferry.v1.Code"] as string);
Func<string, Newtonsoft.Json.Linq.JObject, string, Newtonsoft.Json.Linq.JObject> ioInitialState = (
    operationId,
    intent,
    initialPhase
) =>
    new Newtonsoft.Json.Linq.JObject
    {
        ["ioContractVersion"] = 1,
        ["requestId"] = operationId,
        ["requestDigest"] = ioDigest(intent),
        ["intent"] = intent.DeepClone(),
        ["source"] = intent["source"]?.DeepClone(),
        ["phase"] = initialPhase,
        ["outcome"] = "notStarted",
        ["sourceDisposition"] = "retained",
        ["snapshotId"] = Guid.NewGuid().ToString("N"),
        ["uploadId"] = Guid.NewGuid().ToString("N"),
        ["mutationId"] = Guid.NewGuid().ToString("N"),
        ["cleanupPending"] = false,
        ["metadataOutcomes"] = new Newtonsoft.Json.Linq.JArray(),
        ["operation"] = intent["operation"]?.DeepClone(),
    };
Func<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> ioSelectSource =
    (intent, plan) =>
    {
        var selected = ioProvider(
            (Newtonsoft.Json.Linq.JObject)intent["source"],
            "stat",
            new Newtonsoft.Json.Linq.JObject()
        );
        if (
            new[] { "copy", "move" }.Contains(intent.Value<string>("operation"))
            && (
                selected.Value<bool?>("exists") != true
                || selected["file"]?.Value<string>("kind") == "directory"
            )
        )
            throw ferryError("NOT_FOUND", "Select an existing source file.");
        if (intent["metadata"]?.Value<string>("mode") == "required")
            foreach (
                var action in (
                    (plan["metadataActions"] as Newtonsoft.Json.Linq.JArray)
                    ?? new Newtonsoft.Json.Linq.JArray()
                )
                    .OfType<Newtonsoft.Json.Linq.JObject>()
                    .Where(row => row.Value<string>("action") == "copy")
            )
            {
                var observed = selected["file"]?.SelectToken(action.Value<string>("sourceField"));
                var destinationMetadata = (
                    (Newtonsoft.Json.Linq.JArray)
                        getDescriptor(intent["destination"].Value<string>("plugin"))["ioMetadata"]
                )
                    .OfType<Newtonsoft.Json.Linq.JObject>()
                    .Single(row => row.Value<string>("field") == action.Value<string>("destinationField"));
                if (
                    observed == null
                    || observed.Type == Newtonsoft.Json.Linq.JTokenType.Null
                        && destinationMetadata.Value<bool?>("clearable") != true
                )
                    throw ferryError(
                        "UNSUPPORTED_POLICY",
                        "Required metadata source value is absent or cannot clear the destination."
                    );
            }
        return selected;
    };
Action<Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject, Newtonsoft.Json.Linq.JObject> ioBindSource =
    (state, plan, selected) =>
    {
        var intent = (Newtonsoft.Json.Linq.JObject)state["intent"];
        var canonicalSource = (Newtonsoft.Json.Linq.JObject)intent["source"].DeepClone();
        if (selected["file"]?["location"] != null)
            canonicalSource["location"] = selected["file"]["location"].DeepClone();
        if (
            intent["destination"] != null
            && ioEndpointIdentity(canonicalSource, getDescriptor(canonicalSource.Value<string>("plugin")))
                == ioEndpointIdentity(
                    (Newtonsoft.Json.Linq.JObject)intent["destination"],
                    getDescriptor(intent["destination"].Value<string>("plugin"))
                )
        )
            throw ferryError("CONFLICT", "Resolved source equals destination.");
        state["plan"] = plan;
        state["source"] = canonicalSource;
        state["fileName"] = selected["file"]?["fileName"]?.DeepClone();
        state["sourceMetadata"] = selected["file"]?.DeepClone();
        state["phase"] = "admitted";
    };
// Reserve batch children before exposing a claim to any driver. Source checks
// then run as an observable child phase, so a known refusal has durable evidence.
Action<string, string, string, Newtonsoft.Json.Linq.JObject> ioPrepareBatchChild = (
    operationId,
    batchId,
    itemId,
    intent
) =>
{
    var admission = ioPath("", "admission-" + operationId + ".json");
    var childDirectory = ioPath(operationId, "");
    if (Sandbox.IO.File.Exists(admission) || Sandbox.IO.Directory.Exists(childDirectory))
    {
        var retained = ioLoad(operationId);
        if (
            retained.Value<string>("batchId") != batchId
            || retained.Value<string>("batchItemId") != itemId
            || retained.Value<string>("requestDigest") != ioDigest(intent)
        )
            throw ferryError("CONFLICT", "Batch child identity belongs to different work.");
        return;
    }
    if (Sandbox.IO.File.Exists(ioPath("", "admissions-disabled")))
        throw ferryError("UNSUPPORTED_OPERATION", "New I/O admissions are disabled.");
    var reservation = new Newtonsoft.Json.Linq.JObject
    {
        ["company"] = Session.CompanyID,
        ["user"] = Session.UserID,
        ["tenant"] = ioTenant,
        ["hostScope"] = ioHostScope,
        ["requestId"] = operationId,
        ["requestDigest"] = ioDigest(intent),
    };
    ioWrite(admission, reservation);
    Sandbox.IO.Directory.CreateDirectory(childDirectory);
    using (var childWriter = ioAcquire(ioPath(operationId, "writer.lock"), false))
    {
        var initial = ioInitialState(operationId, intent, "admissionPending");
        initial["batchId"] = batchId;
        initial["batchItemId"] = itemId;
        ioWrite(ioPath(operationId, "reservation.json"), reservation);
        ioSave(operationId, initial);
    }
};
// Server-side copy within this host. Every provider runs in this native request.
// So when the source provider advertises read.acquire, the owned capture is copied
// straight into the reserved child upload stage. No bytes travel through the client.
// The destination needs nothing new; the child still publishes through the
// ordinary upload.publish path, with the same receipt checks, collision policy,
// recovery journal and reconcile-by-ID. Runs only after the parent durably records
// uploadIntent. Any failure leaves the child admissionPending, or in transfer with
// zero accepted bytes, both of which the client relay already resumes. Nothing is
// published or retried here, and read.acquire has no provider effect.
Action<
    Newtonsoft.Json.Linq.JObject,
    Newtonsoft.Json.Linq.JObject,
    Newtonsoft.Json.Linq.JObject,
    Guid
> ioServerStage = (parent, intent, source, stageId) =>
{
    try
    {
        var sourceDescriptor = getDescriptor(source.Value<string>("plugin"));
        if (
            !(
                (sourceDescriptor["operations"] as Newtonsoft.Json.Linq.JArray)
                ?? new Newtonsoft.Json.Linq.JArray()
            ).Any(v => (string)v == "read.acquire")
        )
            return;
        // The same admission facts upload.begin applies; a destination it would
        // refuse is left to that ordinary refusal instead of copying first.
        var stageCapabilities =
            getDescriptor(intent["destination"].Value<string>("plugin"))["capabilities"]
            as Newtonsoft.Json.Linq.JObject;
        var replacement = stageCapabilities?["replacement"] as Newtonsoft.Json.Linq.JArray;
        long stageLength = parent["capture"].Value<long>("byteLength");
        string stageHash = parent["capture"].Value<string>("contentSha256");
        long? stageLimit = stageCapabilities?.Value<long?>("maxObjectBytes");
        int stageChunk = Math.Min(
            intent.Value<int?>("requestedChunkBytes") ?? 0,
            stageCapabilities?.Value<int?>("maxChunkBytes") ?? int.MaxValue
        );
        if (
            replacement == null
            || !replacement.Any(v => (string)v == intent.Value<string>("onExists"))
            || stageChunk < 1
            || stageLimit.HasValue && stageLength > stageLimit.Value
        )
            return;
        using (
            var stageLock = Sandbox.IO.File.Open(
                path(stageId, "writer.lock"),
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.None
            )
        )
        {
            var child = load(stageId);
            var stagePath = path(stageId, "data.partial");
            if (
                child.Value<string>("ioParentId") != parent.Value<string>("requestId")
                || child.Value<string>("phase") != "admissionPending"
                || Sandbox.IO.File.Exists(stagePath)
            )
                return;
            // Acquire and check the capability before any child change. The carrier
            // must never become this request's response, so it is cleared at once.
            System.Data.DataSet carrier = null;
            try
            {
                var sourceAddress = parseAddress(source.Value<string>("plugin"));
                invoke(
                    sourceAddress.Item1,
                    sourceAddress.Item2,
                    "read.acquire",
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["location"] = source["location"].DeepClone(),
                        ["snapshotId"] = parent["snapshotId"].DeepClone(),
                    }.ToString(Newtonsoft.Json.Formatting.None)
                );
                carrier = takeNativeCapabilities();
            }
            finally
            {
                takeNativeCapabilities();
            }
            var copyTable =
                carrier == null || !carrier.Tables.Contains("SnapshotCopy")
                    ? null
                    : carrier.Tables["SnapshotCopy"];
            if (
                copyTable == null
                || copyTable.Rows.Count != 1
                || !copyTable.Columns.Contains("ContractVersion")
                || !copyTable.Columns.Contains("ByteLength")
                || !copyTable.Columns.Contains("Sha256")
                || !copyTable.Columns.Contains("Copy")
            )
                return;
            var copyRow = copyTable.Rows[0];
            var copy = copyRow["Copy"] as Func<System.IO.Stream, Action<long>, long>;
            if (
                !(copyRow["ContractVersion"] is int)
                || (int)copyRow["ContractVersion"] != 1
                || !(copyRow["ByteLength"] is long)
                || (long)copyRow["ByteLength"] != stageLength
                || copyRow["Sha256"] as string != stageHash
                || copy == null
            )
                return;
            // Same transition upload.begin makes for a reserved child. Then the
            // same stage-and-verify rule as upload.acquire: the stage becomes ready
            // only after an independent hash of the persisted bytes.
            using (
                var empty = Sandbox.IO.File.Open(
                    stagePath,
                    System.IO.FileMode.CreateNew,
                    System.IO.FileAccess.Write,
                    System.IO.FileShare.None
                )
            )
                empty.Flush();
            child["chunkBytes"] = stageChunk;
            child["phase"] = "transfer";
            save(stageId, child);
            using (
                var output = Sandbox.IO.File.Open(
                    stagePath,
                    System.IO.FileMode.Create,
                    System.IO.FileAccess.ReadWrite,
                    System.IO.FileShare.None
                )
            )
            {
                if (copy(output, null) != stageLength)
                    throw ferryError("INTEGRITY", "Server-side copy length differs from the capture.");
                output.Flush();
                if (output.Length != stageLength)
                    throw ferryError("INTEGRITY", "Server-side stage length differs from the capture.");
                output.Position = 0;
                using (var hash = System.Security.Cryptography.SHA256.Create())
                {
                    var actual = BitConverter
                        .ToString(hash.ComputeHash(output))
                        .Replace("-", "")
                        .ToLowerInvariant();
                    if (actual != stageHash)
                        throw ferryError("INTEGRITY", "Server-side stage hash differs from the capture.");
                    child["verifiedSha256"] = actual;
                }
            }
            child["acceptedBytes"] = stageLength;
            child["verifiedBytes"] = stageLength;
            child["phase"] = "ready";
            save(stageId, child);
        }
    }
    catch (Exception)
    {
        // Fall back to the client relay. The child's retained state, not this
        // attempt, decides what the relay does next; the relay re-verifies bytes.
    }
};
/*__IO_EXPORTS__*/
__IO_BATCHES__
if (op.StartsWith("io.", StringComparison.Ordinal))
{
    if (op == "io.plan")
    {
        respond(ioPlan((a["intent"] as Newtonsoft.Json.Linq.JObject) ?? a));
        return;
    }
    if (op == "io.list")
    {
        int pageSize = a.Value<int?>("pageSize") ?? 0;
        if (pageSize < 1)
            throw ferryError("INVALID_REQUEST", "Positive I/O inventory pageSize required.");
        var inventoryRoot = ioPath("", "");
        var inventoryMarker = ioStoreIdentityPath;
        if (!Sandbox.IO.Directory.Exists(inventoryRoot))
        {
            if (Sandbox.IO.File.Exists(inventoryMarker))
                throw ferryError("RECOVERY_REQUIRED", "Initialized I/O store disappeared.");
            respond(new { operations = new object[0], nextCursor = (string)null });
            return;
        }
        string cursor = a.Value<string>("cursor");
        var ids = Sandbox
            .IO.Directory.GetDirectories(inventoryRoot)
            .Select(folder => System.IO.Path.GetFileName(folder.Subpath.TrimEnd('/', '\\')))
            .Concat(
                Sandbox
                    .IO.Directory.GetFiles(inventoryRoot)
                    .Select(file => System.IO.Path.GetFileName(file.Subpath))
                    .Where(name =>
                        System.Text.RegularExpressions.Regex.IsMatch(name, "^admission-[a-f0-9]{32}\\.json$")
                    )
                    .Select(name => name.Substring(10, 32))
            )
            .Distinct(StringComparer.Ordinal)
            .Where(name =>
                System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-f0-9]{32}$")
                && (cursor == null || String.CompareOrdinal(name, cursor) > 0)
            )
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var output = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
        foreach (string selectedId in ids.Take(pageSize))
        {
            try
            {
                var current = ioLoad(selectedId);
                long bytes = 0;
                foreach (var file in Sandbox.IO.Directory.GetFiles(ioPath(selectedId, "")))
                    using (var input = Sandbox.IO.File.OpenRead(file))
                        bytes += input.Length;
                output.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["requestId"] = selectedId,
                        ["phase"] = current["phase"].DeepClone(),
                        ["outcome"] = current["outcome"]?.DeepClone(),
                        ["retainedBytes"] = bytes,
                    }
                );
            }
            catch (Exception inventoryError)
            {
                output.Add(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["requestId"] = selectedId,
                        ["phase"] = "unresolved",
                        ["error"] = inventoryError.Message,
                    }
                );
            }
        }
        respond(new { operations = output, nextCursor = ids.Length > pageSize ? ids[pageSize - 1] : null });
        return;
    }
    string id = requestGuid(a.Value<string>("requestId")).ToString("N");
    if (a["ioContractVersion"] != null && a.Value<int>("ioContractVersion") != 1)
        throw ferryError("INVALID_CONTRACT", "Unsupported I/O request version.");
    Newtonsoft.Json.Linq.JObject admissionPlan = null,
        admissionSource = null;
    if (
        op == "io.begin"
        && (a.Value<string>("mode") ?? "start") == "start"
        && !Sandbox.IO.Directory.Exists(ioPath(id, ""))
        && !Sandbox.IO.File.Exists(ioPath("", "admission-" + id + ".json"))
    )
    {
        var proposed = a["intent"] as Newtonsoft.Json.Linq.JObject;
        if (proposed == null)
            throw ferryError("INVALID_REQUEST", "Immutable intent required.");
        admissionPlan = ioPlan(proposed);
        admissionSource = ioSelectSource(proposed, admissionPlan);
    }
    var namespaceRoot = ioPath("", "");
    var storeIdentity = ioStoreIdentityPath;
    if (!Sandbox.IO.File.Exists(storeIdentity))
    {
        if (
            op != "io.begin"
            || (a.Value<string>("mode") ?? "start") != "start"
            || Sandbox.IO.Directory.Exists(namespaceRoot)
        )
            throw ferryError("RECOVERY_REQUIRED", "I/O store identity is missing.");
        var parent = userPath(new[] { "Ferry", Session.CompanyID });
        Sandbox.IO.Directory.CreateDirectory(parent);
        ioWrite(
            storeIdentity,
            new Newtonsoft.Json.Linq.JObject
            {
                ["ioContractVersion"] = 1,
                ["company"] = Session.CompanyID,
                ["user"] = Session.UserID,
                ["tenant"] = ioTenant,
                ["hostScope"] = ioHostScope,
            }
        );
        Sandbox.IO.Directory.CreateDirectory(namespaceRoot);
    }
    else
    {
        var identity = ioRead(storeIdentity);
        if (
            identity.Value<string>("company") != Session.CompanyID
            || identity.Value<string>("user") != Session.UserID
            || identity.Value<string>("tenant") != ioTenant
            || identity.Value<string>("hostScope") != ioHostScope
        )
            throw ferryError("ACCESS_DENIED", "I/O store owner mismatch.");
        if (!Sandbox.IO.Directory.Exists(namespaceRoot))
            throw ferryError("RECOVERY_REQUIRED", "Initialized I/O store disappeared.");
    }
    var operationDir = ioPath(id, "");
    bool ioFreshDirectory = false;
    if (op == "io.begin" && !Sandbox.IO.Directory.Exists(operationDir))
    {
        if ((a.Value<string>("mode") ?? "start") != "start")
            throw ferryError("RECOVERY_REQUIRED", "Resume cannot recreate missing operation state.");
        if (Sandbox.IO.File.Exists(ioPath("", "admissions-disabled")))
            throw ferryError("UNSUPPORTED_OPERATION", "New I/O admissions are disabled.");
        if (Sandbox.IO.File.Exists(ioPath("", "admission-" + id + ".json")))
            throw ferryError("RECOVERY_REQUIRED", "Previously admitted operation state disappeared.");
        var proposed = a["intent"] as Newtonsoft.Json.Linq.JObject;
        if (proposed == null)
            throw ferryError("INVALID_REQUEST", "Immutable intent required.");
        ioPlan(proposed);
        ioWrite(
            ioPath("", "admission-" + id + ".json"),
            new Newtonsoft.Json.Linq.JObject
            {
                ["company"] = Session.CompanyID,
                ["user"] = Session.UserID,
                ["tenant"] = ioTenant,
                ["hostScope"] = ioHostScope,
                ["requestId"] = id,
                ["requestDigest"] = ioDigest(proposed),
            }
        );
        // Admission survives loss of the entire operation directory.
        Sandbox.IO.Directory.CreateDirectory(operationDir);
        ioFreshDirectory = true;
    }
    if (!Sandbox.IO.Directory.Exists(operationDir))
        throw ferryError("RECOVERY_REQUIRED", "I/O operation is missing.");
    // io.status only reads, so it shares the lock with other readers.
    using (var ioLock = ioAcquire(ioPath(id, "writer.lock"), op == "io.status"))
    {
        Newtonsoft.Json.Linq.JObject state;
        if (op == "io.begin")
        {
            var intent = a["intent"] as Newtonsoft.Json.Linq.JObject;
            if (intent == null)
                throw ferryError("INVALID_REQUEST", "Immutable intent required.");
            string digest = ioDigest(intent);
            if (Sandbox.IO.File.Exists(ioPath(id, "reservation.json")))
            {
                state = ioLoad(id);
                if (state.Value<string>("requestDigest") != digest)
                    throw ferryError("CONFLICT", "Request identity has different intent.");
                respond(state);
                return;
            }
            if (
                !ioFreshDirectory
                || Sandbox
                    .IO.Directory.GetFiles(operationDir)
                    .Any(file => System.IO.Path.GetFileName(file.Subpath) != "writer.lock")
            )
                throw ferryError("RECOVERY_REQUIRED", "Interrupted operation admission.");
            var plan = admissionPlan ?? ioPlan(intent);
            var selected = admissionSource ?? ioSelectSource(intent, plan);
            state = ioInitialState(id, intent, "admitted");
            ioBindSource(state, plan, selected);
            ioWrite(
                ioPath(id, "reservation.json"),
                new Newtonsoft.Json.Linq.JObject
                {
                    ["company"] = Session.CompanyID,
                    ["user"] = Session.UserID,
                    ["tenant"] = ioTenant,
                    ["hostScope"] = ioHostScope,
                    ["requestId"] = id,
                    ["requestDigest"] = digest,
                }
            );
            ioSave(id, state);
            respond(state);
            return;
        }
        state = ioLoad(id);
        string phase = state.Value<string>("phase");
        if (op == "io.status")
        {
            respond(state);
            return;
        }
        if (
            state.Value<string>("kind") == "batch"
            && !(op == "io.cleanup" && state.Value<bool?>("compact") == true && phase == "closed")
        )
            throw ferryError(
                "CONFLICT",
                "Use the batch lifecycle for this request identity; generic cleanup accepts only its compact closed receipt."
            );
        var storedIntent = (Newtonsoft.Json.Linq.JObject)state["intent"];
        var storedSource = (Newtonsoft.Json.Linq.JObject)state["source"];
        if (op == "io.advance" || op == "io.reconcile")
        {
            if (new[] { "complete", "partial", "cancelled", "closed" }.Contains(phase))
            {
                respond(state);
                return;
            }
            if (phase == "admissionPending")
            {
                // These are descriptor/stat reads only. Persist an authoritative
                // refusal without fabricating a client-supplied execution result.
                try
                {
                    var pendingPlan = ioPlan(storedIntent);
                    ioBindSource(state, pendingPlan, ioSelectSource(storedIntent, pendingPlan));
                }
                catch (Exception admissionFailure)
                {
                    state["phase"] = "partial";
                    state["outcome"] = "notCommitted";
                    state["failureCode"] =
                        admissionFailure.Data["Ferry.v1.Code"] as string ?? "OPERATION_FAILED";
                    ioSave(id, state);
                    throw;
                }
                ioSave(id, state);
                respond(state);
                return;
            }
            if (
                phase == "metadataIntent"
                || phase == "mutationIntent"
                || phase == "removalIntent"
                || phase == "unknown"
            )
            {
                if (phase == "removalIntent")
                    state["sourceDisposition"] = "removalUnknown";
                state["outcome"] = "unknown";
                respond(state);
                return;
            }
            if (phase == "captureIntent" && op != "io.reconcile")
                throw ferryError("RECOVERY_REQUIRED", "Inspect the original capture before advancing.");
            var currentPlan = ioPlan(storedIntent);
            if (ioDigest(currentPlan) != ioDigest(state["plan"]))
            {
                if (op != "io.reconcile")
                    throw ferryError(
                        "CAPABILITY_UNKNOWN",
                        "Endpoint descriptor changed; reconcile must reevaluate the original intent."
                    );
                state["plan"] = currentPlan;
                ioSave(id, state);
                respond(state);
                return;
            }
            if (phase == "admitted" && state["plan"].Value<string>("providerOperation") != null)
            {
                var mutationArgs = new Newtonsoft.Json.Linq.JObject();
                foreach (
                    var fieldName in new[] { "newName", "namePolicy", "expectedRevision", "patch", "parents" }
                )
                    if (storedIntent[fieldName] != null)
                        mutationArgs[fieldName] = storedIntent[fieldName].DeepClone();
                if (
                    storedIntent.Value<string>("operation") == "remove"
                    && storedIntent["condition"]?.Value<string>("mode") == "ifUnchanged"
                )
                    foreach (
                        var guardField in new[] { "expectedRevision", "expectedByteLength", "expectedSha256" }
                    )
                    {
                        var guardValue = storedIntent["condition"][guardField];
                        if (guardValue != null && guardValue.Type != Newtonsoft.Json.Linq.JTokenType.Null)
                            mutationArgs[guardField] =
                                guardField == "expectedByteLength"
                                    ? new Newtonsoft.Json.Linq.JValue(ioWholeLength(guardValue))
                                : guardField == "expectedSha256"
                                    ? new Newtonsoft.Json.Linq.JValue(((string)guardValue).ToLowerInvariant())
                                : guardValue.DeepClone();
                    }
                state["phase"] = "mutationIntent";
                ioSave(id, state);
                markProviderMutation();
                try
                {
                    var mutationResult = ioProvider(
                        storedSource,
                        state["plan"].Value<string>("providerOperation"),
                        mutationArgs
                    );
                    string mutationOperation = storedIntent.Value<string>("operation");
                    if (
                        mutationOperation == "setMetadata"
                        && !(mutationResult["file"] is Newtonsoft.Json.Linq.JObject)
                    )
                        throw ferryError("OPERATION_UNCERTAIN", "Metadata mutation omitted its file receipt.");
                    if (
                        mutationOperation == "remove" && mutationResult.Value<bool?>("deleted") == null
                        || mutationOperation == "rename" && mutationResult.Value<bool?>("renamed") == null
                        || mutationOperation == "directory.ensure"
                            && mutationResult.Value<bool?>("ensured") != true
                        || mutationOperation == "directory.remove"
                            && mutationResult.Value<bool?>("removed") == null
                    )
                        throw ferryError(
                            "OPERATION_UNCERTAIN",
                            "Provider mutation omitted its outcome receipt."
                        );
                    if (mutationOperation == "remove")
                        state["sourceDisposition"] = mutationResult.Value<bool>("deleted")
                            ? "removed"
                            : "absentObserved";
                    if (mutationOperation == "directory.remove")
                        state["sourceDisposition"] = mutationResult.Value<bool>("removed")
                            ? "removed"
                            : "absentObserved";
                    state["mutationRequest"] = mutationArgs.DeepClone();
                    state["mutationResult"] = mutationResult;
                    state["phase"] = "complete";
                    state["outcome"] = "complete";
                    state["attribution"] = "operationReceipt";
                    ioSave(id, state);
                }
                catch (Exception ioFailure)
                {
                    if (ioKnownNoEffect(ioFailure))
                    {
                        state["phase"] = "partial";
                        state["outcome"] = "notCommitted";
                        state["failureCode"] = (string)ioFailure.Data["Ferry.v1.Code"];
                        ioSave(id, state);
                        throw;
                    }
                    state["phase"] = "unknown";
                    state["outcome"] = "unknown";
                    try
                    {
                        ioSave(id, state);
                    }
                    catch { }
                    ioFailure.Data["Ferry.v1.Uncertain"] = true;
                    ioFailure.Data["Ferry.v1.Code"] = "OPERATION_UNCERTAIN";
                    throw;
                }
                respond(state);
                return;
            }
            if (phase == "admitted" || phase == "captureIntent")
            {
                if (phase == "admitted")
                {
                    state["phase"] = "captureIntent";
                    ioSave(id, state);
                }
                var capture = ioProvider(
                    storedSource,
                    phase == "admitted" ? "read.begin" : "read.status",
                    new Newtonsoft.Json.Linq.JObject { ["snapshotId"] = state["snapshotId"].DeepClone() }
                );
                if (
                    capture.Value<long?>("byteLength") == null
                    || capture.Value<long>("byteLength") < 0
                    || !goodHash(capture.Value<string>("contentSha256"))
                )
                    throw ferryError("INTEGRITY", "Provider capture facts invalid.");
                var captureLocation = capture["location"] as Newtonsoft.Json.Linq.JObject;
                if (captureLocation == null && capture["sourceId"] != null)
                    captureLocation = new Newtonsoft.Json.Linq.JObject
                    {
                        ["id"] = capture["sourceId"].DeepClone(),
                    };
                if (captureLocation == null && capture["folder"] != null && capture["path"] != null)
                    captureLocation = new Newtonsoft.Json.Linq.JObject
                    {
                        ["folder"] = capture["folder"].DeepClone(),
                        ["path"] = capture["path"].DeepClone(),
                    };
                if (
                    captureLocation == null
                    || ioDigest(captureLocation) != ioDigest(storedSource["location"])
                    || requestGuid(capture.Value<string>("snapshotId")).ToString("N")
                        != state.Value<string>("snapshotId")
                )
                    throw ferryError("INTEGRITY", "Capture identity does not match the owned source.");
                if (
                    storedIntent["expectedRevision"] != null
                    && !Newtonsoft.Json.Linq.JToken.DeepEquals(
                        storedIntent["expectedRevision"],
                        capture["revision"]
                    )
                )
                    throw ferryError("CONFLICT", "Captured revision changed.");
                state["capture"] = capture;
                state["phase"] = "transfer";
                ioSave(id, state);
                respond(state);
                return;
            }
            if (phase == "transfer")
            {
                // Persist child ownership before exposing uploadIntent. A driver
                // can stop after this response without losing first admission.
                var reservedId = requestGuid(state.Value<string>("uploadId"));
                var reservedDir = userPath(new[] { "Ferry", Session.CompanyID, reservedId.ToString("N") });
                Sandbox.IO.Directory.CreateDirectory(reservedDir);
                using (
                    var reserveLock = Sandbox.IO.File.Open(
                        path(reservedId, "writer.lock"),
                        System.IO.FileMode.OpenOrCreate,
                        System.IO.FileAccess.ReadWrite,
                        System.IO.FileShare.None
                    )
                )
                {
                    var reservedSource = new Newtonsoft.Json.Linq.JObject
                    {
                        ["fileName"] = state.Value<string>("fileName") ?? "capture.bin",
                        ["byteLength"] = state["capture"]["byteLength"].DeepClone(),
                        ["sha256"] = state["capture"]["contentSha256"].DeepClone(),
                    };
                    if (
                        Sandbox.IO.File.Exists(path(reservedId, "state.0.json"))
                        || Sandbox.IO.File.Exists(path(reservedId, "state.1.json"))
                    )
                    {
                        var reserved = load(reservedId);
                        if (
                            reserved.Value<string>("ioParentId") != id
                            || reserved.Value<string>("phase") != "admissionPending"
                            || !Newtonsoft.Json.Linq.JToken.DeepEquals(reserved["source"], reservedSource)
                            || !Newtonsoft.Json.Linq.JToken.DeepEquals(
                                reserved["destination"],
                                storedIntent["destination"]
                            )
                        )
                            throw ferryError(
                                "RECOVERY_REQUIRED",
                                "Child reservation changed before upload admission."
                            );
                    }
                    else
                    {
                        if (
                            Sandbox.IO.Directory.GetDirectories(reservedDir).Any()
                            || Sandbox
                                .IO.Directory.GetFiles(reservedDir)
                                .Any(file =>
                                    System.IO.Path.GetFileName(file.Subpath.Replace('\\', '/')) != "writer.lock"
                                )
                        )
                            throw ferryError(
                                "RECOVERY_REQUIRED",
                                "Unowned child resources prevent reservation."
                            );
                        var reserved = new Newtonsoft.Json.Linq.JObject
                        {
                            ["protocol"] = "ferry/1",
                            ["requestId"] = reservedId.ToString("N"),
                            ["company"] = Session.CompanyID,
                            ["user"] = Session.UserID,
                            ["source"] = reservedSource,
                            ["destination"] = storedIntent["destination"].DeepClone(),
                            ["pluginContractMajor"] = 1,
                            ["onExists"] = storedIntent["onExists"].DeepClone(),
                            ["chunkBytes"] = storedIntent.Value<int?>("requestedChunkBytes") ?? 0,
                            ["acceptedBytes"] = 0,
                            ["phase"] = "admissionPending",
                            ["sequence"] = 0,
                            ["ioParentId"] = id,
                        };
                        save(reservedId, reserved);
                    }
                }
                state["phase"] = "uploadIntent";
                ioSave(id, state);
                ioServerStage(state, storedIntent, storedSource, reservedId);
                respond(state);
                return;
            }
            if (phase == "uploadIntent")
            {
                var child = load(requestGuid(state.Value<string>("uploadId")));
                var receipt = child["receipt"] as Newtonsoft.Json.Linq.JObject;
                if (child.Value<string>("phase") != "complete" || receipt == null)
                {
                    respond(state);
                    return;
                }
                if (
                    receipt.Value<string>("transferId") != state.Value<string>("uploadId")
                    || receipt.Value<long?>("byteLength") != state["capture"].Value<long>("byteLength")
                    || receipt.Value<string>("sha256") != state["capture"].Value<string>("contentSha256")
                    || receipt["destination"]?.Value<string>("plugin")
                        != storedIntent["destination"].Value<string>("plugin")
                    || !(receipt["destination"]?["location"] is Newtonsoft.Json.Linq.JObject)
                )
                    throw ferryError(
                        "INTEGRITY",
                        "Authoritative publication receipt omitted or changed its identity/content facts."
                    );
                if (
                    child.Value<string>("ioParentId") != id
                    || !Newtonsoft.Json.Linq.JToken.DeepEquals(
                        child["destination"],
                        storedIntent["destination"]
                    )
                    || child.Value<string>("onExists") != storedIntent.Value<string>("onExists")
                    || child["source"].Value<long>("byteLength") != state["capture"].Value<long>("byteLength")
                    || child["source"].Value<string>("sha256")
                        != state["capture"].Value<string>("contentSha256")
                    || receipt.Value<bool?>("destinationVerified") != true
                    || receipt.Value<string>("stagedSha256") != state["capture"].Value<string>("contentSha256")
                )
                    throw ferryError("INTEGRITY", "Authoritative upload receipt does not match its parent.");
                var destinationDescriptor = getDescriptor(storedIntent["destination"].Value<string>("plugin"));
                var expectedDestination = (Newtonsoft.Json.Linq.JObject)storedIntent["destination"].DeepClone();
                var identityRule = (
                    (destinationDescriptor["ioRelations"] as Newtonsoft.Json.Linq.JArray)
                    ?? new Newtonsoft.Json.Linq.JArray()
                )
                    .OfType<Newtonsoft.Json.Linq.JObject>()
                    .SingleOrDefault(row =>
                        row.Value<string>("relation") == "sameObject"
                        && row.Value<string>("evidenceKind") == "canonicalLocation"
                        && row.Value<string>("support") == "supported"
                    );
                string identityFields = identityRule?.Value<string>("identityFields");
                if (
                    String.IsNullOrEmpty(identityFields)
                    || !identityFields
                        .Split(',')
                        .All(field =>
                            ((Newtonsoft.Json.Linq.JObject)expectedDestination["location"]).Property(field)
                            != null
                        )
                )
                {
                    var selectedDestination = ioProvider(
                        expectedDestination,
                        "stat",
                        new Newtonsoft.Json.Linq.JObject()
                    );
                    if (
                        selectedDestination.Value<bool?>("exists") != true
                        || !(selectedDestination["file"]?["location"] is Newtonsoft.Json.Linq.JObject)
                    )
                        throw ferryError(
                            "INTEGRITY",
                            "Publication selection cannot be resolved to its canonical destination."
                        );
                    expectedDestination["location"] = selectedDestination["file"]["location"].DeepClone();
                }
                if (
                    ioEndpointIdentity(expectedDestination, destinationDescriptor)
                    != ioEndpointIdentity(
                        (Newtonsoft.Json.Linq.JObject)receipt["destination"],
                        destinationDescriptor
                    )
                )
                    throw ferryError(
                        "INTEGRITY",
                        "Published canonical identity differs from the requested destination."
                    );
                if (
                    ioEndpointIdentity(storedSource, getDescriptor(storedSource.Value<string>("plugin")))
                    == ioEndpointIdentity(
                        (Newtonsoft.Json.Linq.JObject)receipt["destination"],
                        destinationDescriptor
                    )
                )
                    throw ferryError(
                        "CONFLICT",
                        "Resolved publication aliases the source; source removal is prohibited."
                    );
                state["destination"] = receipt.DeepClone();
                state["phase"] = "metadataReady";
                state["outcome"] = "partial";
                state["attribution"] = receipt.Value<string>("attribution") ?? "operationReceipt";
                ioSave(id, state);
                respond(state);
                return;
            }
            if (phase == "metadataReady")
            {
                var actions =
                    state["plan"]["metadataActions"] as Newtonsoft.Json.Linq.JArray
                    ?? new Newtonsoft.Json.Linq.JArray();
                var outcomes = (Newtonsoft.Json.Linq.JArray)state["metadataOutcomes"];
                if (outcomes.Count < actions.Count)
                {
                    var action = (Newtonsoft.Json.Linq.JObject)actions[outcomes.Count];
                    string field = action.Value<string>("destinationField");
                    if (action.Value<bool?>("supported") != true)
                    {
                        outcomes.Add(
                            new Newtonsoft.Json.Linq.JObject { ["field"] = field, ["status"] = "unsupported" }
                        );
                        ioSave(id, state);
                        respond(state);
                        return;
                    }
                    Newtonsoft.Json.Linq.JToken value = Newtonsoft.Json.Linq.JValue.CreateNull();
                    if (action.Value<string>("action") == "copy")
                    {
                        var observed = state["sourceMetadata"]
                            ?.SelectToken(action.Value<string>("sourceField"));
                        var fieldInfo = (
                            (Newtonsoft.Json.Linq.JArray)
                                getDescriptor(storedIntent["destination"].Value<string>("plugin"))["ioMetadata"]
                        )
                            .OfType<Newtonsoft.Json.Linq.JObject>()
                            .Single(row => row.Value<string>("field") == field);
                        if (
                            observed == null
                            || observed.Type == Newtonsoft.Json.Linq.JTokenType.Null
                                && fieldInfo.Value<bool?>("clearable") != true
                        )
                        {
                            outcomes.Add(
                                new Newtonsoft.Json.Linq.JObject
                                {
                                    ["field"] = field,
                                    ["status"] = "sourceUnavailable",
                                }
                            );
                            ioSave(id, state);
                            respond(state);
                            return;
                        }
                        value = observed.DeepClone();
                    }
                    if (action.Value<string>("action") == "set")
                        value = action[
                            action.Value<string>("valueType") == "boolean" ? "booleanValue"
                            : action.Value<string>("valueType") == "number" ? "numberValue"
                            : "stringValue"
                        ]
                            .DeepClone();
                    var destinationEndpoint =
                        state["destination"]["destination"] as Newtonsoft.Json.Linq.JObject;
                    if (destinationEndpoint == null)
                        throw ferryError("INTEGRITY", "Publication omitted canonical destination.");
                    var metadataDescriptor = getDescriptor(destinationEndpoint.Value<string>("plugin"));
                    var metadataField = ((Newtonsoft.Json.Linq.JArray)metadataDescriptor["ioMetadata"])
                        .OfType<Newtonsoft.Json.Linq.JObject>()
                        .Single(row => row.Value<string>("field") == field);
                    string writePath = metadataField.Value<string>("writePath") ?? field;
                    var patch = new Newtonsoft.Json.Linq.JObject();
                    var pieces = writePath.Split('.');
                    var targetPatch = patch;
                    for (int fieldIndex = 0; fieldIndex < pieces.Length - 1; fieldIndex++)
                    {
                        targetPatch[pieces[fieldIndex]] = new Newtonsoft.Json.Linq.JObject();
                        targetPatch = (Newtonsoft.Json.Linq.JObject)targetPatch[pieces[fieldIndex]];
                    }
                    targetPatch[pieces[pieces.Length - 1]] = value;
                    var destinationStat = ioProvider(
                        destinationEndpoint,
                        "stat",
                        new Newtonsoft.Json.Linq.JObject()
                    );
                    var patchArgs = new Newtonsoft.Json.Linq.JObject { ["patch"] = patch };
                    if (
                        destinationStat["file"]?["revision"] != null
                        && destinationStat["file"]["revision"].Type != Newtonsoft.Json.Linq.JTokenType.Null
                    )
                        patchArgs["expectedRevision"] = destinationStat["file"]["revision"].DeepClone();
                    state["phase"] = "metadataIntent";
                    state["metadataField"] = field;
                    ioSave(id, state);
                    markProviderMutation();
                    try
                    {
                        var metadataReceipt = ioProvider(destinationEndpoint, "updateMetadata", patchArgs);
                        var observedValue = metadataReceipt["file"]?.SelectToken(field);
                        if (
                            observedValue == null
                            || !Newtonsoft.Json.Linq.JToken.DeepEquals(observedValue, value)
                                && !(
                                    value.Type == Newtonsoft.Json.Linq.JTokenType.Null
                                    && observedValue.Type == Newtonsoft.Json.Linq.JTokenType.String
                                    && (string)observedValue == ""
                                )
                        )
                            throw ferryError(
                                "OPERATION_UNCERTAIN",
                                "Metadata receipt does not confirm the requested field value."
                            );
                        outcomes.Add(
                            new Newtonsoft.Json.Linq.JObject
                            {
                                ["field"] = field,
                                ["status"] = "applied",
                                ["observedValue"] = observedValue.DeepClone(),
                            }
                        );
                        state["phase"] = "metadataReady";
                        ioSave(id, state);
                    }
                    catch (Exception ioFailure)
                    {
                        if (ioKnownNoEffect(ioFailure))
                        {
                            outcomes.Add(
                                new Newtonsoft.Json.Linq.JObject
                                {
                                    ["field"] = field,
                                    ["status"] = "failed",
                                    ["code"] = (string)ioFailure.Data["Ferry.v1.Code"],
                                }
                            );
                            state["phase"] =
                                storedIntent["metadata"].Value<string>("mode") == "bestEffort"
                                    ? "metadataReady"
                                    : "partial";
                            state["outcome"] = "partial";
                            ioSave(id, state);
                            respond(state);
                            return;
                        }
                        state["phase"] = "unknown";
                        state["outcome"] = "unknown";
                        try
                        {
                            ioSave(id, state);
                        }
                        catch { }
                        ioFailure.Data["Ferry.v1.Uncertain"] = true;
                        ioFailure.Data["Ferry.v1.Code"] = "OPERATION_UNCERTAIN";
                        throw;
                    }
                    respond(state);
                    return;
                }
                state["phase"] =
                    storedIntent.Value<string>("operation") == "move" ? "removalReady" : "complete";
                if (state.Value<string>("phase") == "complete")
                    state["outcome"] = "complete";
                ioSave(id, state);
                respond(state);
                return;
            }
            if (phase == "removalReady")
            {
                // ifUnchanged: the removal names what the host captured and copied, so the provider refuses a source
                // that changed since. Caller values never take part.
                var removalArgs = new Newtonsoft.Json.Linq.JObject();
                if (storedIntent["sourceRemoval"]?.Value<string>("mode") == "ifUnchanged")
                {
                    var removalDescriptor = getDescriptor(storedSource.Value<string>("plugin"));
                    var captured = (Newtonsoft.Json.Linq.JObject)state["capture"];
                    if (
                        ioDeleteGuard(removalDescriptor, "revision")
                        && captured["revision"] != null
                        && captured["revision"].Type == Newtonsoft.Json.Linq.JTokenType.String
                    )
                        removalArgs["expectedRevision"] = captured["revision"].DeepClone();
                    if (ioDeleteGuard(removalDescriptor, "content"))
                    {
                        removalArgs["expectedByteLength"] = new Newtonsoft.Json.Linq.JValue(
                            ioWholeLength(captured["byteLength"])
                        );
                        removalArgs["expectedSha256"] = captured["contentSha256"].DeepClone();
                    }
                    if (removalArgs.Count == 0)
                    {
                        state["sourceDisposition"] = "retained";
                        state["phase"] = "partial";
                        state["outcome"] = "partial";
                        state["failureCode"] = "UNSUPPORTED_CONDITION";
                        ioSave(id, state);
                        throw ferryError(
                            "UNSUPPORTED_CONDITION",
                            "No captured fact can guard the source removal; the source was kept."
                        );
                    }
                }
                state["phase"] = "removalIntent";
                ioSave(id, state);
                markProviderMutation();
                try
                {
                    var removed = ioProvider(storedSource, "delete", removalArgs);
                    if (removed.Value<bool?>("deleted") == null)
                        throw ferryError("OPERATION_UNCERTAIN", "Malformed removal receipt.");
                    state["removal"] = removed;
                    state["sourceDisposition"] = removed.Value<bool>("deleted") ? "removed" : "changed";
                    state["phase"] = removed.Value<bool>("deleted") ? "complete" : "partial";
                    state["outcome"] = state["phase"].DeepClone();
                    ioSave(id, state);
                }
                catch (Exception ioFailure)
                {
                    if (ioKnownNoEffect(ioFailure))
                    {
                        state["sourceDisposition"] =
                            (string)ioFailure.Data["Ferry.v1.Code"] == "CONFLICT" ? "changed" : "retained";
                        state["phase"] = "partial";
                        state["outcome"] = "partial";
                        state["failureCode"] = (string)ioFailure.Data["Ferry.v1.Code"];
                        ioSave(id, state);
                        throw;
                    }
                    state["sourceDisposition"] = "removalUnknown";
                    state["phase"] = "unknown";
                    state["outcome"] = "unknown";
                    try
                    {
                        ioSave(id, state);
                    }
                    catch { }
                    ioFailure.Data["Ferry.v1.Uncertain"] = true;
                    ioFailure.Data["Ferry.v1.Code"] = "OPERATION_UNCERTAIN";
                    throw;
                }
                respond(state);
                return;
            }
            throw ferryError("RECOVERY_REQUIRED", "Unknown I/O phase.");
        }
        if (op == "io.cancel")
        {
            if (new[] { "cancelled", "closed", "complete", "partial" }.Contains(phase))
            {
                respond(state);
                return;
            }
            if (
                phase == "uploadIntent"
                || (
                    phase == "transfer"
                    && Sandbox.IO.Directory.Exists(
                        userPath(new[] { "Ferry", Session.CompanyID, state.Value<string>("uploadId") })
                    )
                )
            )
            {
                var cancelChildId = requestGuid(state.Value<string>("uploadId"));
                using (
                    var cancelLock = Sandbox.IO.File.Open(
                        path(cancelChildId, "writer.lock"),
                        System.IO.FileMode.OpenOrCreate,
                        System.IO.FileAccess.ReadWrite,
                        System.IO.FileShare.None
                    )
                )
                {
                    var child = load(cancelChildId);
                    if (
                        child.Value<string>("ioParentId") != id
                        || !new[]
                        {
                            "admissionPending",
                            "transfer",
                            "verifying",
                            "ready",
                            "cancelled",
                        }.Contains(child.Value<string>("phase"))
                    )
                        throw ferryError(
                            "RECOVERY_REQUIRED",
                            "Original upload must be reconciled before cancellation."
                        );
                    child["phase"] = "cancelled";
                    save(cancelChildId, child);
                    state["uploadCancelled"] = true;
                }
            }
            if (
                !new[]
                {
                    "admissionPending",
                    "admitted",
                    "transfer",
                    "metadataReady",
                    "removalReady",
                    "uploadIntent",
                }.Contains(phase)
            )
                throw ferryError(
                    "RECOVERY_REQUIRED",
                    "Resolve the original child/effect before cancellation can settle."
                );
            state["phase"] = state["destination"] != null ? "partial" : "cancelled";
            state["outcome"] = state["destination"] != null ? "partial" : "notCommitted";
            state["cancelled"] = true;
            ioSave(id, state);
            respond(state);
            return;
        }
        if (op == "io.close" || op == "io.cleanup")
        {
            if (
                !new[] { "complete", "cancelled", "closed", "partial" }.Contains(phase)
                || phase == "partial" && a.Value<bool?>("acknowledgePartial") != true
            )
                throw ferryError(
                    "RECOVERY_REQUIRED",
                    "Unresolved operation cannot release evidence; known partial outcomes require acknowledgement."
                );
            if (op == "io.cleanup" && (a.Value<bool?>("dryRun") ?? true))
            {
                respond(
                    new
                    {
                        requestId = id,
                        dryRun = true,
                        eligible = true,
                    }
                );
                return;
            }
            if (state.Value<bool?>("compact") == true)
            {
                int removed = 0;
                if (op == "io.cleanup")
                    foreach (var file in Sandbox.IO.Directory.GetFiles(operationDir))
                    {
                        string name = System.IO.Path.GetFileName(file.Subpath);
                        if (
                            System.Text.RegularExpressions.Regex.IsMatch(
                                name,
                                "^(checkpoint|head)-[0-9]{20}\\.json$"
                            )
                        )
                        {
                            Sandbox.IO.File.Delete(file);
                            removed++;
                        }
                    }
                state["removedJournalFiles"] = removed;
                respond(state);
                return;
            }
            try
            {
                if (
                    (state["destination"] != null || state.Value<bool?>("uploadCancelled") == true)
                    && state.Value<bool?>("uploadClosed") != true
                )
                {
                    var childId = requestGuid(state.Value<string>("uploadId"));
                    var childDirectory = userPath(new[] { "Ferry", Session.CompanyID, childId.ToString("N") });
                    if (Sandbox.IO.Directory.Exists(childDirectory))
                    {
                        using (
                            var childLock = Sandbox.IO.File.Open(
                                path(childId, "writer.lock"),
                                System.IO.FileMode.OpenOrCreate,
                                System.IO.FileAccess.ReadWrite,
                                System.IO.FileShare.None
                            )
                        )
                        {
                            var child = load(childId);
                            if (
                                child.Value<string>("ioParentId") != id
                                || !new[] { "complete", "closed", "cancelled" }.Contains(
                                    child.Value<string>("phase")
                                )
                            )
                                throw ferryError("RECOVERY_REQUIRED", "Owned child is not settled.");
                            if (Sandbox.IO.File.Exists(path(childId, "data.partial")))
                                Sandbox.IO.File.Delete(path(childId, "data.partial"));
                            child["phase"] = "closed";
                            save(childId, child);
                        }
                    }
                    state["uploadClosed"] = true;
                    ioSave(id, state);
                }
                if (state["capture"] != null)
                {
                    var captureClose = ioProvider(
                        storedSource,
                        "read.close",
                        new Newtonsoft.Json.Linq.JObject { ["snapshotId"] = state["snapshotId"].DeepClone() }
                    );
                    if (captureClose.Value<bool?>("closed") != true)
                        throw ferryError("INTEGRITY", "Provider did not confirm owned capture closure.");
                }
                state["phase"] = "closed";
                state["cleanupPending"] = false;
                state.Remove("cleanupError");
            }
            catch (Exception cleanup)
            {
                state["cleanupPending"] = true;
                state["cleanupError"] = cleanup.Message;
            }
            ioSave(id, state);
            if (state.Value<string>("phase") == "closed" && state.Value<bool?>("cleanupPending") != true)
            {
                var compact = new Newtonsoft.Json.Linq.JObject { ["compact"] = true };
                foreach (
                    var field in new[]
                    {
                        "ioContractVersion",
                        "requestId",
                        "requestDigest",
                        "operation",
                        "phase",
                        "outcome",
                        "sourceDisposition",
                        "source",
                        "destination",
                        "capture",
                        "snapshotId",
                        "uploadId",
                        "mutationId",
                        "uploadClosed",
                        "cleanupPending",
                        "metadataOutcomes",
                        "mutationRequest",
                        "mutationResult",
                        "attribution",
                        "batchId",
                        "batchItemId",
                        "failureCode",
                    }
                )
                    if (state[field] != null)
                        compact[field] = state[field].DeepClone();
                compact["checksum"] = ioDigest(compact);
                ioWrite(ioPath(id, "tombstone.json"), compact);
            }
            respond(state);
            return;
        }
        throw ferryError("UNSUPPORTED_OPERATION", "Unknown I/O operation.");
    }
}
