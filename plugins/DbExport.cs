// Explicit mapped-entity projections. Native service security for the matching service and the
// company/parent predicates are this route's authority; they never substitute for a denied native BO call.
const string evidenceProviderName = "DbExport";
// Each source follows the native security of the service that reads the same table (evidenceDbServiceAccess).
// Direct table reads skip the checks Epicor makes on its own service calls.
bool evidenceSecurityManagerOnly = false;
const string evidenceSourceCost = "declared database projection; live ordered pages; source may change between pages";
var evidenceOperations = new[] { "describe", "sources.list", "query", "details", "capture.open", "capture.status", "capture.close", "stat", "list", "read.begin", "read.status", "read", "read.acquire", "read.close" };
__EVIDENCE_PRELUDE__
