var dbExportSelection = a["selection"] as Newtonsoft.Json.Linq.JObject ?? throw fault("INVALID_REQUEST", "An explicit Db profile selection is required.");
if (op == "query") { respond(evidenceDbPage(dbExportSelection, evidenceInt(dbExportSelection, "page", 1), evidenceInt(dbExportSelection, "pageSize", 1))); return; }
if (op == "details") { respond(evidenceDbDetails(dbExportSelection, evidenceInt(dbExportSelection, "page", 1), evidenceInt(dbExportSelection, "pageSize", 1))); return; }
if (op == "capture.open") { evidenceAuthorizeSelection(dbExportSelection); respond(evidenceCapturePages(a.Value<string>("captureId"), dbExportSelection, evidenceDbRead)); return; }
