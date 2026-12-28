// Posting trees have native node identity, lazy descendants and two search continuations.
const string evidenceProviderName = "PostingLogs";
bool evidenceSecurityManagerOnly = false;
const string evidenceSourceCost = "native node response can allocate a whole returned subtree; full capture explicitly expands lazy nodes";
var evidenceOperations = new[] { "describe", "sources.list", "query", "details", "capture.open", "capture.status", "capture.close", "stat", "list", "read.begin", "read.status", "read", "read.acquire", "read.close" };
__EVIDENCE_PRELUDE__
