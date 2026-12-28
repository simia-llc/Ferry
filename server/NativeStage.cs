// Read-only status acquisition for repeated receipt maintenance. Ownership is checked
// by load on every ID; no Db/service instance is retained.
if(op=="upload.status.acquire")
{
    Func<Guid,string> phase=id=>load(id).Value<string>("phase");
    nativeCapabilities=new System.Data.DataSet("FerryNativeStatus");
    var table=nativeCapabilities.Tables.Add("TransferStatus");table.Columns.Add("ContractVersion",typeof(int));table.Columns.Add("ReadPhase",typeof(object));table.Rows.Add(1,phase);return;
}
// Acquire once and invoke inside the current native request. The delegate accepts bytes
// through a stream, not through repeated Function calls or durable delegate handles.
if(op=="upload.acquire")
{
    var transferId=requestGuid(a.Value<string>("requestId"));
    var admitted=load(transferId);
    var immutableSource=admitted["source"].DeepClone();
    Func<System.IO.Stream,Action<long>,long> stage=(input,progress)=>
    {
        if(input==null||!input.CanRead)throw ferryError("INVALID_REQUEST","Readable source required.");
        using(var writer=Sandbox.IO.File.Open(path(transferId,"writer.lock"),System.IO.FileMode.OpenOrCreate,System.IO.FileAccess.ReadWrite,System.IO.FileShare.None))
        {
            var current=load(transferId);
            if(!Newtonsoft.Json.Linq.JToken.DeepEquals(current["source"],immutableSource))throw ferryError("CONFLICT","Transfer facts changed.");
            if(current.Value<string>("phase")!="transfer")throw ferryError("CONFLICT","Native staging requires a transfer phase.");
            // The caller provides the complete immutable source. A failed attempt retains
            // no accepted prefix; normal upload.write remains resumable from offset zero.
            // hashWords and hashTail are fields an older build wrote; removing them keeps retained states clean.
            current["acceptedBytes"]=0;current["verifiedBytes"]=0;current.Remove("hashWords");current.Remove("hashTail");save(transferId,current);
            long expected=current["source"].Value<long>("byteLength"),copied=0;
            using(var output=Sandbox.IO.File.Open(path(transferId,"data.partial"),System.IO.FileMode.Create,System.IO.FileAccess.ReadWrite,System.IO.FileShare.None))
            {
                var buffer=new byte[65536];
                while(copied<expected)
                {
                    progress?.Invoke(copied);
                    int count=input.Read(buffer,0,(int)Math.Min(buffer.Length,expected-copied));
                    if(count==0)throw ferryError("INTEGRITY","Short native staging source.");
                    output.Write(buffer,0,count);copied+=count;
                }
                if(input.ReadByte()!=-1)throw ferryError("INTEGRITY","Native staging source exceeded admitted size.");
                output.Flush();output.Position=0;
                using(var hash=System.Security.Cryptography.SHA256.Create())
                {
                    var actual=BitConverter.ToString(hash.ComputeHash(output)).Replace("-","").ToLowerInvariant();
                    if(actual!=current["source"].Value<string>("sha256"))throw ferryError("INTEGRITY","Native staging readback hash mismatch.");
                    current["verifiedSha256"]=actual;
                }
            }
            current["acceptedBytes"]=copied;current["verifiedBytes"]=copied;current["phase"]="ready";save(transferId,current);
            progress?.Invoke(copied);return copied;
        }
    };
    nativeCapabilities=new System.Data.DataSet("FerryNativeStage");
    var capability=nativeCapabilities.Tables.Add("StageCopy");
    capability.Columns.Add("ContractVersion",typeof(int));capability.Columns.Add("Copy",typeof(object));
    capability.Rows.Add(1,stage);return;
}
