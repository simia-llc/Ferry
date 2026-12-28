// Named read/export profiles over declared native services; no caller-supplied method execution.
const string evidenceProviderName = "BOExport";
bool evidenceSecurityManagerOnly = false;
const string evidenceSourceCost = "native service pages or complete GetByID tablesets may allocate before export; captures write one selected page at a time";
var evidenceOperations = new[] { "describe", "sources.list", "query", "details", "capture.open", "capture.status", "capture.close", "stat", "list", "read.begin", "read.status", "read", "read.acquire", "read.close" };
__EVIDENCE_PRELUDE__
