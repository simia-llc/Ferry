// Optional configured execution-history source. No SQL connection is hosted in Epicor.
const string evidenceProviderName = "Ssrs";
bool evidenceSecurityManagerOnly = false;
const string evidenceSourceCost = "native report pages and exact task lookups; retained access revalidates every parent and task; one source page and one record allocate during capture";
var evidenceOperations = new[] { "describe", "sources.list", "query", "details", "capture.open", "capture.status", "capture.close", "stat", "list", "read.begin", "read.status", "read", "read.acquire", "read.close" };
__EVIDENCE_PRELUDE__
