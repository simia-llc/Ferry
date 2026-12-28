// Optional file-content adapter. Existing file providers own namespace and source access.
const string evidenceProviderName = "Logs";
bool evidenceSecurityManagerOnly = false;
const string evidenceSourceCost = "selected provider snapshot cost; one complete XML record at a time; query scans captured records";
var evidenceOperations = new[] { "describe", "sources.list", "capture.open", "capture.status", "capture.close", "stat", "list", "read.begin", "read.status", "read", "read.acquire", "read.close", "query", "details", "nearby", "statistics", "observe", "codec.acquire" };
__EVIDENCE_PRELUDE__
