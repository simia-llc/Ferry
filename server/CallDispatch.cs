// Call's methods are request-scoped. Acquire only when a provider is invoked,
// then reuse the same Run delegate for discovery and dispatch in this request.
Func<string,string,object[],(bool Success,object[] Outputs,System.Data.DataSet Details)> callRun = null;
Func<string,string,object[],object[]> callProvider = (library,function,arguments) =>
{
    if (callRun == null) callRun = UseCall(() => EfxLib.CallLib.Get("Return")).Run;
    var result = callRun(library,function,arguments);
    if (result.Success) return result.Outputs;
    var details = result.Details;
    var row = details != null && details.Tables.Contains("Call") && details.Tables["Call"].Rows.Count == 1
        ? details.Tables["Call"].Rows[0] : null;
    Func<string,string> field = name => row != null && row.Table.Columns.Contains(name) ? Convert.ToString(row[name]) : "";
    string status = field("Status"), message = field("Message");
    bool unknown = status != "Failed" && status != "NotStarted";
    // Call reports a Function permission refusal only through this native message text; there is no error code for it.
    string code = unknown ? "PUBLICATION_UNCERTAIN" :
        message.Trim() == "You have no rights to call this method" ? "ACCESS_DENIED" :
        field("ErrorCode") == "InvalidRequest" ? "INVALID_REQUEST" : "EPICOR_FAILURE";
    var error = ferryError(code,String.IsNullOrEmpty(message) ? "Call did not return a successful provider response." : message);
    error.Data["Ferry.v1.Uncertain"] = unknown;
    error.Data["Ferry.v1.EpicorMessage"] = message;
    if (row != null) error.Data["Ferry.v1.CallDetails"] = details.Tables["Call"].Copy();
    throw error;
};
