// Epicor Function local helper. Add a Function-library reference to FerrySandbox.
// Invoke only after your server-produced file is closed. Persist operationId first.
// The caller owns the returned DataSet copy and must inspect receipt/cleanup/closed.
// Null clears that value. Omission-preserving patches require only the selected columns.
System.Data.DataSet SetFerrySandboxMetadata(string folder, string relativePath, string note, string source, string operationId)
{
    return CallFerrySandboxMetadata("updateMetadata", folder, relativePath, operationId, note, source);
}
System.Data.DataSet ObserveFerrySandboxMetadata(string operation, string folder, string relativePath, string operationId)
{
    if (operation != "metadata.status" && operation != "metadata.reconcile" && operation != "metadata.close")
        throw new ArgumentException("Choose a documented metadata recovery operation.");
    return CallFerrySandboxMetadata(operation, folder, relativePath, operationId, null, null);
}
System.Data.DataSet CallFerrySandboxMetadata(string operation, string folder, string relativePath, string operationId, string note, string source)
{
    using (var request = new System.Data.DataSet("FerryRequest"))
    {
        Guid retainedId;
        if (!Guid.TryParse(operationId, out retainedId) || retainedId == Guid.Empty)
            throw new ArgumentException("A retained nonempty metadata operation GUID is required.");
        var options = request.Tables.Add("Request");
        options.Columns.Add("OperationId", typeof(string));
        options.Rows.Add(retainedId.ToString("N"));
        var location = request.Tables.Add("Location");
        location.Columns.Add("Folder", typeof(string));
        location.Columns.Add("Path", typeof(string));
        location.Rows.Add(folder, relativePath);
        if (operation == "updateMetadata")
        {
            var patch = request.Tables.Add("Patch__Provider");
            patch.Columns.Add("Note", typeof(string));
            patch.Columns.Add("Source", typeof(string));
            patch.Rows.Add((object)note ?? DBNull.Value, (object)source ?? DBNull.Value);
        }
        var reply = EfxLib.FerrySandbox.FerryPlugin_SandboxFolder(operation, request, "");
        using (reply.oData)
        using (reply.oErrorData)
        {
            if (reply.oSuccess) return reply.oData.Copy();
            var error = new Ice.BLException(reply.oErrorMessage);
            error.Data["Ferry.v1.Code"] = reply.oErrorCode;
            error.Data["Ferry.v1.Retryable"] = reply.oRetryable;
            error.Data["Ferry.v1.Uncertain"] = reply.oUncertain;
            error.Data["Ferry.v1.EpicorMessage"] = reply.oEpicorMessage;
            if (reply.oErrorData != null)
                error.Data["Ferry.v1.ErrorData"] = reply.oErrorData.Copy();
            if (reply.oErrorData != null && reply.oErrorData.Tables.Contains("CleanupErrors"))
                error.Data["Ferry.v1.CleanupErrors"] = reply.oErrorData.Tables["CleanupErrors"].Copy();
            throw error;
        }
    }
}
