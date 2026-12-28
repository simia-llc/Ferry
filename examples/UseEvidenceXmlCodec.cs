// Native Function consumer: add the FerryLogs library reference. Acquire once in
// the request, borrow a caller reader, consume typed records, retain coverage.
(string Version, Func<System.IO.TextReader, Func<System.Data.DataSet, bool>, string, System.Data.DataSet> Scan) UseEvidenceXmlCodec()
{
    var request = new System.Data.DataSet("FerryRequest"); request.Tables.Add("Request").Rows.Add();
    var response = EfxLib.FerryLogs.FerryPlugin_Logs("codec.acquire", request, "");
    if (!response.oSuccess)
    {
        var failure = new InvalidOperationException(response.oErrorMessage);
        failure.Data["Ferry.v1.Code"] = response.oErrorCode; failure.Data["Ferry.v1.Retryable"] = response.oRetryable; failure.Data["Ferry.v1.Uncertain"] = response.oUncertain;
        if (response.oErrorData != null) failure.Data["Ferry.v1.ErrorData"] = response.oErrorData.Copy(); throw failure;
    }
    var table = response.oData?.Tables["XmlCodec"];
    if (table == null || table.Rows.Count != 1 || table.Columns.Count != 3 || !table.Columns.Contains("ContractVersion") || !table.Columns.Contains("CodecVersion") || !table.Columns.Contains("Scan")) throw new InvalidOperationException("Ferry XML codec carrier is unavailable.");
    var row = table.Rows[0];
    if (!(row["ContractVersion"] is int) || (int)row["ContractVersion"] != 1 || !(row["CodecVersion"] is string) || !(row["Scan"] is Func<System.IO.TextReader, Func<System.Data.DataSet, bool>, string, System.Data.DataSet>)) throw new InvalidOperationException("Ferry XML codec contract/delegate differs.");
    return ((string)row["CodecVersion"], (Func<System.IO.TextReader, Func<System.Data.DataSet, bool>, string, System.Data.DataSet>)row["Scan"]);
}
