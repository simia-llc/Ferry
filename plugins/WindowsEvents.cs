// Live local-host events. Imported XML is a codec input, not a Windows namespace.
const string evidenceProviderName = "WindowsEvents";
// Event logs are read as the server's process identity, not the caller, so only security managers may call.
bool evidenceSecurityManagerOnly = true;
const string evidenceSourceCost = "local Windows event query and per-event message formatting; one event at a time; no EVTX file capture";
var evidenceOperations = new[] { "describe", "sources.list", "query", "details", "capture.open", "capture.status", "capture.close", "stat", "list", "read.begin", "read.status", "read", "read.acquire", "read.close" };
__EVIDENCE_PRELUDE__
