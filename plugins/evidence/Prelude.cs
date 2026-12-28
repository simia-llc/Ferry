// Source adapters share the existing Ferry boundary; the host knows no evidence taxonomy.
oResult = "";
oBase64 = "";
var a = Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
    iArguments ?? "{}",
    new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }
) ?? new Newtonsoft.Json.Linq.JObject();
// Preserve recorded strings; automatic ISO date coercion loses explicit-offset text on Value<string>().
Newtonsoft.Json.Linq.JObject evidenceReadRecord(string json) =>
    Newtonsoft.Json.JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
        json,
        new Newtonsoft.Json.JsonSerializerSettings
        {
            DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
        }
    );
string op = iOperation ?? "";
Action<object> respond = value => oResult = Newtonsoft.Json.JsonConvert.SerializeObject(value);
void evidenceDescribe()
{
    respond(
        new
        {
            contractVersion = 1,
            name = evidenceProviderName,
            operations = evidenceOperations,
            operationEffects = evidenceOperations
                .Select(operation => new
                {
                    operation,
                    effect = operation.StartsWith("capture.", StringComparison.Ordinal)
                        && operation != "capture.status"
                    || operation == "read.begin"
                    || operation == "read.close"
                        ? "ownedState"
                        : "read",
                })
                .ToArray(),
            locationFields = new[]
            {
                new
                {
                    name = "captureId",
                    type = "string",
                    required = true,
                },
                new
                {
                    name = "representation",
                    type = "string",
                    required = false,
                },
            },
            metadataFields = new object[0],
            enums = new { },
            capabilities = new
            {
                evidenceContractVersion = 1,
                readSnapshot = true,
                snapshotRequired = true,
                rangeRead = true,
                recursiveListing = true,
                wholeObjectBuffering = false,
                sourceAcquisition = evidenceSourceCost,
                consistency = "independent source observations; immutable completed captures",
                retention = "explicit close; ownership receipts retained",
                revisionScheme = "captured representation SHA-256",
                maxReadBytes = Int32.MaxValue,
                maxCaptureBytes = (long?)null,
                authorization = (evidenceSecurityManagerOnly ? "security managers only (the source is read outside the caller's own rights); " : "")
                    + "authenticated company/user owner and supplied tenant within deployment storage, plus current source access; source catalog is not a grant",
            },
        }
    );
}
if (op == "describe" && a.Count == 0 && String.IsNullOrEmpty(iBase64))
{
    evidenceDescribe();
    return;
}
__EVIDENCE_CODECS__
__EVIDENCE_EARLY__
__OWNED_IO__
// No-op progress callback for capture(). Evidence captures report no progress and cannot cancel an in-flight native call.
void evidenceCopyProgress() { }
if (!evidenceOperations.Contains(op))
    throw fault("INVALID_REQUEST", "Unsupported evidence operation.");
if (!String.IsNullOrEmpty(iBase64))
    throw fault("INVALID_REQUEST", "Evidence source operations take exact selections, not inline bytes.");
if (op == "describe")
{
    evidenceDescribe();
    return;
}
// A provider that reads outside the caller's own Kinetic rights admits security managers only.
// The check runs inside the provider, so a direct call that bypasses the host is refused too.
// Describe stays open so discovery lists the provider for every caller.
if (evidenceSecurityManagerOnly && !Session.SecurityManager)
    throw fault("ACCESS_DENIED", evidenceProviderName + " is available to Epicor security managers only.");
__EVIDENCE_DATASET__
__EVIDENCE_SOURCE__
__EVIDENCE_CAPTURE__
if (op == "sources.list")
{
    evidenceSources();
    return;
}
if (evidenceHandleStorage())
    return;
__EVIDENCE_OPERATIONS__
throw fault("INVALID_REQUEST", "Unsupported selection for this evidence operation.");
