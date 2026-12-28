        // The builder inserts this fragment into evidenceDbDetails in DbExportSource.cs on targets that have
        // SysActivityReportRender. Older targets get a refusal in its place (scripts/native_api.py).
        if (type != 6) throw fault("INVALID_REQUEST", "The admitted rendering profile is native report ActivityType 6.");
        var owners = Db.SysActivity.Where(row => row.ActivitySeq == sequence).Select(row => new { row.Company, row.ActivityType, row.ActivityID }).Take(2).ToList();
        if (owners.Count != 1 || owners[0].Company != Session.CompanyID || owners[0].ActivityType != type || owners[0].ActivityID != id) throw fault("ACCESS_DENIED", "Rendering ActivitySeq does not resolve to this one authorized parent.");
        data["ReportRendering"] = Newtonsoft.Json.Linq.JArray.FromObject(Db.SysActivityReportRender.Where(row => row.ActivitySeq == sequence).Select(row => new { row.ActivitySeq, row.AvgRenderingTime, row.MinRenderingTime, row.MaxRenderingTime, row.AvgReportSize, row.MinReportSize, row.MaxReportSize, row.SysRowID }).ToList());
