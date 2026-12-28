// Bounded page selection over native inventories. No private listing cache or
// continuation resource: one walk, at most pageSize retained candidates.
(Action<string,Func<object>> Consider,Func<object[]> Files,Func<string> Cursor) listingPage(string binding,int pageSize,string cursor)
{
    string after=null;
    if(!String.IsNullOrEmpty(cursor))
    {
        try
        {
            var value=Newtonsoft.Json.Linq.JObject.Parse(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursor)));
            if(value.Value<string>("binding")!=binding)throw ferryError("CONFLICT","Listing cursor arguments changed.");
            after=value.Value<string>("after");if(after==null)throw ferryError("INVALID_REQUEST","Invalid listing cursor.");
        }
        catch(FormatException){throw ferryError("INVALID_REQUEST","Invalid listing cursor; restart the listing.");}
        catch(Newtonsoft.Json.JsonException){throw ferryError("INVALID_REQUEST","Invalid listing cursor; restart the listing.");}
    }
    var comparer=System.Collections.Generic.Comparer<string>.Create((left,right)=>
    {
        var leftParts=left.Split('/');var rightParts=right.Split('/');
        for(int i=0;i<Math.Min(leftParts.Length,rightParts.Length);i++){int order=StringComparer.Ordinal.Compare(leftParts[i],rightParts[i]);if(order!=0)return order;}
        return leftParts.Length.CompareTo(rightParts.Length);
    });
    var keys=new System.Collections.Generic.SortedSet<string>(comparer);
    var values=new System.Collections.Generic.Dictionary<string,Func<object>>(StringComparer.Ordinal);long eligible=0;
    Action<string,Func<object>> consider=(key,value)=>
    {
        if(after!=null&&comparer.Compare(key,after)<=0)return;
        eligible=checked(eligible+1);
        if(keys.Count==pageSize&&comparer.Compare(key,keys.Max)>=0)return;
        if(!keys.Add(key))throw ferryError("INTEGRITY","Duplicate native listing identity.");
        values.Add(key,value);
        if(keys.Count>pageSize){string last=keys.Max;keys.Remove(last);values.Remove(last);}
    };
    Func<object[]> files=()=>keys.Select(key=>values[key]()).ToArray();
    Func<string> next=()=>eligible>keys.Count?Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(new Newtonsoft.Json.Linq.JObject{["binding"]=binding,["after"]=keys.Max}.ToString(Newtonsoft.Json.Formatting.None))):null;
    return(consider,files,next);
}
