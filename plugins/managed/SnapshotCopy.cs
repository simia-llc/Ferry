// Native-only acquisition. The closure retains immutable snapshot facts and a file opener,
// never a Db context or a service callback. Each use owns and closes its stream.
System.Data.DataSet snapshotCopy(Func<System.IO.Stream> open,long snapshotExpectedLength,string snapshotExpectedHash)
{
    Func<System.IO.Stream,Action<long>,long> copy=(destination,progress)=>
    {
        if(destination==null||!destination.CanWrite)throw bridgeError("INVALID_REQUEST","Writable destination required.");
        System.IO.Stream input=null;Exception primary=null;
        try
        {
            input=open();
            using(var hash=System.Security.Cryptography.SHA256.Create())
            {
                if(input.Length!=snapshotExpectedLength)throw bridgeError("INTEGRITY","Snapshot length changed.");
                var buffer=new byte[65536];long copied=0;
                while(copied<snapshotExpectedLength)
                {
                    progress?.Invoke(copied);
                    int count=input.Read(buffer,0,(int)Math.Min(buffer.Length,snapshotExpectedLength-copied));
                    if(count==0)throw bridgeError("INTEGRITY","Short snapshot read.");
                    hash.TransformBlock(buffer,0,count,null,0);
                    destination.Write(buffer,0,count);copied+=count;
                }
                if(input.ReadByte()!=-1)throw bridgeError("INTEGRITY","Snapshot grew during copy.");
                hash.TransformFinalBlock(new byte[0],0,0);
                string actual=BitConverter.ToString(hash.Hash).Replace("-","").ToLowerInvariant();
                if(actual!=snapshotExpectedHash)throw bridgeError("INTEGRITY","Snapshot content changed.");
                progress?.Invoke(copied);return copied;
            }
        }
        catch(Exception failure){primary=failure;throw;}
        finally
        {
            if(input!=null)try{input.Dispose();}catch(Exception cleanup)
            {
                if(primary==null)throw;
                var errors=primary.Data["Ferry.v1.CleanupErrors"] as System.Data.DataTable;
                if(errors==null){errors=new System.Data.DataTable("CleanupErrors");foreach(var column in new[]{"Action","Resource","Code","Message"})errors.Columns.Add(column,typeof(string));primary.Data["Ferry.v1.CleanupErrors"]=errors;}
                errors.Rows.Add("dispose","native snapshot stream","IO_ERROR",cleanup.Message);
            }
        }
    };
    var data=new System.Data.DataSet("FerryNativeSnapshot");
    var table=data.Tables.Add("SnapshotCopy");
    table.Columns.Add("ContractVersion",typeof(int));
    table.Columns.Add("ByteLength",typeof(long));
    table.Columns.Add("Sha256",typeof(string));
    table.Columns.Add("Copy",typeof(object));
    table.Rows.Add(1,snapshotExpectedLength,snapshotExpectedHash,copy);
    return data;
}
