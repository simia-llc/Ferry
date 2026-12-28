var boExportSelection = a["selection"] as Newtonsoft.Json.Linq.JObject ?? throw fault("INVALID_REQUEST", "An explicit named profile selection is required.");
if (op == "query") { respond(evidenceBOPage(boExportSelection, evidenceInt(boExportSelection, "page", 1), evidenceInt(boExportSelection, "pageSize", 1))); return; }
if (op == "details") { respond(evidenceBODetails(boExportSelection)); return; }
if (op == "capture.open") { evidenceAuthorizeSelection(boExportSelection); respond(evidenceCapturePages(a.Value<string>("captureId"), boExportSelection, evidenceBORead)); return; }
