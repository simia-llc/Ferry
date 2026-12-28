// Attachments: Epicor attachment listing and file retrieval. Composed by typed_contract.py.
// Every service runs as the authenticated caller. No elevated identity, SQL, Db access or reflection.
// Bytes come only from AttachmentSvc.DownloadFileFromDocumentStorage, which resolves the document
// type's storage (SharePoint, file system, ECM, cloud) with the Epicor server-held settings. Ferry
// never reads storage credentials, never calls the credential methods and never follows a locator.
oResult = ""; oBase64 = "";
Func<string, string, Exception> ferryError = (code, message) =>
{
    var failure = new Ice.BLException(message);
    failure.Data["Ferry.v1.Code"] = code;
    failure.Data["Ferry.v1.Retryable"] = false;
    failure.Data["Ferry.v1.Uncertain"] = false;
    return failure;
};
// Arguments keep their declared scalar types, including ISO-looking text.
Func<string, Newtonsoft.Json.Linq.JObject> parseObject = text => { using (var reader = new System.IO.StringReader(text)) using (var json = new Newtonsoft.Json.JsonTextReader(reader) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None }) return Newtonsoft.Json.Linq.JObject.Load(json); };
var a = parseObject(iArguments ?? "{}");
var op = iOperation ?? "";
Func<byte[], string> sha = bytes =>
{
    using (var hash = System.Security.Cryptography.SHA256.Create())
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
};
Func<System.IO.Stream, string> shaStream = stream =>
{
    using (var hash = System.Security.Cryptography.SHA256.Create())
        return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
};
Func<Newtonsoft.Json.Linq.JToken, string> digest = value => sha(System.Text.Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None)));
Action<object> respond = value =>
{
    var publicValue = Newtonsoft.Json.Linq.JToken.FromObject(value);
    Action<Newtonsoft.Json.Linq.JToken, bool> inspectShape = null;
    inspectShape = (token, insideRecord) => {
        if (token is Newtonsoft.Json.Linq.JArray) { if (insideRecord) throw ferryError("UNQUALIFIED_NATIVE_SHAPE", "A nested native record collection needs an explicit Attachments projection."); foreach (var item in (Newtonsoft.Json.Linq.JArray)token) inspectShape(item, true); }
        else if (token is Newtonsoft.Json.Linq.JObject) foreach (var member in ((Newtonsoft.Json.Linq.JObject)token).Properties()) inspectShape(member.Value, insideRecord);
    };
    inspectShape(publicValue, false); oResult = publicValue.ToString(Newtonsoft.Json.Formatting.None);
};
__ATTACHMENTS_CONTRACT__
if (op == "describe")
{
    respond(new { contractVersion = 1, name = "Attachments", contentType = "epicor.attachment",
        operations = new[] { __ATTACHMENTS_OPERATIONS__ }, operationEffects = attachmentsOperationEffects,
        locationFields = new[] {
            new { name = "xFileRefNum", type = "integer", required = false },
            new { name = "captureId", type = "string", required = false },
            new { name = "relatedToFile", type = "string", required = false } },
        metadataFields = new[] { new { name = "nativeSourceView", type = "string", editable = false, filterable = false } },
        capabilities = new { publication = "unavailable", replacement = new string[0],
            readSnapshot = true, snapshotRequired = true, rangeRead = true, wholeObjectBuffering = true,
            qualification = "see schema.describe", nativeSourceView = "AttachmentSvc, XFileRefSvc and DocTypeSvc",
            storage = "AttachmentSvc.DownloadFileFromDocumentStorage resolves each document type's storage; link-only types are never fetched",
            // A browse section is in schema.describe as JSON text; consumers that don't know version 2 ignore this.
            browse = 2 } });
    return;
}
if (op == "schema.describe") { respond(attachmentsSchema); return; }
if (!attachmentsOperationEffects.Any(row => row.Value<string>("operation") == op))
    throw ferryError("INVALID_REQUEST", "Unknown Attachments operation.");
Func<string, string> required = name =>
{
    var value = a.Value<string>(name);
    if (String.IsNullOrEmpty(value)) throw ferryError("INVALID_REQUEST", "Required Attachments value: " + name);
    return value;
};
// Native where clauses are built only from equality facts; text is quoted with doubled single quotes.
Func<string, string> quoted = value => "'" + (value ?? "").Replace("'", "''") + "'";
// The ferry/2 request boundary carries numbers as Int64 or Double cells. A REST caller's JSON number can
// arrive as Double, so a whole-valued Float is the same reference number. Text is refused.
Func<Newtonsoft.Json.Linq.JToken, int> refNumber = token =>
{
    decimal number;
    bool numeric = token != null && (token.Type == Newtonsoft.Json.Linq.JTokenType.Integer || token.Type == Newtonsoft.Json.Linq.JTokenType.Float);
    if (!numeric || !Decimal.TryParse(Convert.ToString(((Newtonsoft.Json.Linq.JValue)token).Value, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number) ||
        number != Decimal.Truncate(number) || number < 1 || number > Int32.MaxValue)
        throw ferryError("INVALID_REQUEST", "xFileRefNum is a positive whole number within Int32.");
    return (int)number;
};
// An Int32 request value such as pageSize or length, as Table reads it. A whole-valued Double is accepted.
// Text and fractions are refused, never rounded.
Func<string, int?> integralValue = name =>
{
    var token = a[name];
    if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null) return null;
    decimal number;
    if (token.Type == Newtonsoft.Json.Linq.JTokenType.Integer) number = (decimal)(long)token;
    else if (token.Type == Newtonsoft.Json.Linq.JTokenType.Float) { double d = (double)token; if (Double.IsNaN(d) || Double.IsInfinity(d) || Math.Abs(d) > 2147483648.0) throw ferryError("INVALID_REQUEST", name + " must be a whole number."); number = (decimal)d; }
    else throw ferryError("INVALID_REQUEST", name + " must be a whole number.");
    if (number != Math.Truncate(number) || number < Int32.MinValue || number > Int32.MaxValue) throw ferryError("INVALID_REQUEST", name + " must be a whole number.");
    return (int)number;
};

// ---- Owned state: one folder per caller-chosen UUID under the caller's own UserData sandbox. ----
Func<string, Guid> ownedId = value =>
{
    Guid id;
    if (!Guid.TryParse(value, out id) || id == Guid.Empty) throw ferryError("INVALID_REQUEST", "A nonempty UUID is required.");
    return id;
};
Func<string, string, Ice.Customization.Sandbox.FilePath> ownedPath = (id, leaf) =>
    new Ice.Customization.Sandbox.FilePath(Ice.Customization.Sandbox.ServerFolder.UserData,
        String.Join("/", "FerryAttachments", Session.CompanyID, ownedId(id).ToString("N"), leaf));
Func<string, string, bool> exists = (id, leaf) => Sandbox.IO.File.Exists(ownedPath(id, leaf));
// A sharing or lock violation on writer.lock, as the host's I/O journal lock detects it.
Func<Exception, bool> lockBusy = lockFailure =>
{
    for (var lockCause = lockFailure; lockCause != null; lockCause = lockCause.InnerException)
    {
        if (!(lockCause is System.IO.IOException) || lockCause is System.IO.FileNotFoundException || lockCause is System.IO.DirectoryNotFoundException) continue;
        int lockCode = lockCause.HResult;
        if (System.Environment.OSVersion.Platform == PlatformID.Win32NT && (lockCode == -2147024864 || lockCode == -2147024863)) return true;
        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux) && lockCode == 11) return true;
    }
    return false;
};
Action<string, bool, Action> withOwned = (id, create, action) =>
{
    var directory = ownedPath(id, "");
    if (create) Sandbox.IO.Directory.CreateDirectory(directory);
    if (!Sandbox.IO.Directory.Exists(directory)) throw ferryError("NOT_FOUND", "Owned Attachments state does not exist.");
    System.IO.Stream writer;
    try { writer = Sandbox.IO.File.Open(ownedPath(id, "writer.lock"), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
    catch (Exception openFailure) when (lockBusy(openFailure))
    {
        // Another call holds this ID. Nothing ran, so the same request can be sent again.
        var busy = ferryError("CONFLICT", "Another call is using this Attachments capture or snapshot ID; nothing was changed. Retry the same request.");
        busy.Data["Ferry.v1.Retryable"] = true; throw busy;
    }
    using (writer) action();
};
// A missing state file. An intent alone is an interrupted capture or snapshot; nothing at all is NOT_FOUND.
Func<string, string, Newtonsoft.Json.Linq.JObject> loadOwned = (id, leaf) =>
{
    if (!Sandbox.IO.File.Exists(ownedPath(id, leaf)))
        throw exists(id, "intent.json") ? ferryError("CAPTURE_INCOMPLETE", "This Attachments capture or snapshot was interrupted and holds no content. Close it and use a new ID.")
            : ferryError("NOT_FOUND", "Owned Attachments state does not exist.");
    var saved = parseObject(Sandbox.IO.File.ReadAllText(ownedPath(id, leaf)));
    string checksum = saved.Value<string>("stateHash"); saved.Remove("stateHash");
    if (checksum != digest(saved) || saved.Value<string>("id") != ownedId(id).ToString("N") ||
        saved.Value<string>("company") != Session.CompanyID || saved.Value<string>("user") != Session.UserID)
        throw ferryError("INTEGRITY", "Attachments state is corrupt or belongs to another caller.");
    return saved;
};
Action<string, string, Newtonsoft.Json.Linq.JObject> saveOwned = (id, leaf, value) =>
{
    var saved = (Newtonsoft.Json.Linq.JObject)value.DeepClone();
    saved["id"] = ownedId(id).ToString("N"); saved["company"] = Session.CompanyID; saved["user"] = Session.UserID;
    saved["stateHash"] = digest(saved);
    Sandbox.IO.File.WriteAllText(ownedPath(id, leaf), saved.ToString(Newtonsoft.Json.Formatting.None));
};
// CreateNew is admission. Even an incomplete marker prevents automatic re-download under the same ID.
Action<string, Newtonsoft.Json.Linq.JObject> createIntent = (id, facts) =>
{
    var intent = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts.DeepClone(), ["phase"] = "prepared",
        ["id"] = ownedId(id).ToString("N"), ["company"] = Session.CompanyID, ["user"] = Session.UserID };
    intent["stateHash"] = digest(intent);
    var intentBytes = System.Text.Encoding.UTF8.GetBytes(intent.ToString(Newtonsoft.Json.Formatting.None));
    using (var stream = Sandbox.IO.File.Open(ownedPath(id, "intent.json"), System.IO.FileMode.CreateNew,
        System.IO.FileAccess.Write, System.IO.FileShare.None)) { stream.Write(intentBytes, 0, intentBytes.Length); stream.Flush(); }
};
Func<string, string, System.IO.Stream> createFile = (id, leaf) => Sandbox.IO.File.Open(ownedPath(id, leaf), System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None);
Action<string, string, byte[]> writeBytes = (id, leaf, content) =>
{
    using (var stream = createFile(id, leaf)) { stream.Write(content, 0, content.Length); stream.Flush(); }
};

// ---- Native reads ----
// Storage kinds from the Epicor data dictionary (ZDataField DocType.StorageType on 12.2).
Func<int, string> storageName = kind =>
    kind == 1 ? "sharePoint" : kind == 2 ? "fileSystem" : kind == 3 ? "attachmentLink" : kind == 4 ? "collaborationLink" :
    kind == 5 ? "ecm" : kind == 6 ? "dropbox" : kind == 7 ? "googleDrive" : "unknown";
Func<int, bool> linkOnlyStorage = kind => kind == 3 || kind == 4;
// Document types, projected to non-credential fields only. DocTypeListRow also carries ApplicationID,
// AuthType, BaseURL, CertificateThumbPrint, DirectoryID and SharePointID; those never leave this lambda.
System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject> docTypeCache = null;
string docTypeFailure = null;
Func<System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>> docTypes = () =>
{
    if (docTypeCache != null || docTypeFailure != null) return docTypeCache;
    try
    {
        Ice.Tablesets.DocTypeListTableset listed = null; bool moreTypes = false;
        this.CallService<Ice.Contracts.DocTypeSvcContract>(svc => listed = svc.GetList("", 0, 1, out moreTypes));
        var types = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var typeRow in listed.DocTypeList)
            types[typeRow.DocTypeID] = new Newtonsoft.Json.Linq.JObject {
                ["docTypeId"] = typeRow.DocTypeID, ["description"] = typeRow.Description, ["storageType"] = typeRow.StorageType,
                ["storage"] = storageName(typeRow.StorageType), ["linkOnly"] = linkOnlyStorage(typeRow.StorageType),
                ["fileTransferMode"] = typeRow.FileTransferMode, ["maxAllowedSize"] = typeRow.MaxAllowedSize,
                ["allowedFileExtensions"] = typeRow.AllowedFileExtensions, ["globalDocType"] = typeRow.GlobalDocType };
        docTypeCache = types;
    }
    catch (Exception failure) { docTypeFailure = failure.Message; }
    return docTypeCache;
};
// The storage facts for one document type. Blank means the company default; an unreadable catalog means unknown.
Func<string, Newtonsoft.Json.Linq.JObject> storageOf = docTypeId =>
{
    if (String.IsNullOrEmpty(docTypeId)) return new Newtonsoft.Json.Linq.JObject { ["storageType"] = null, ["storage"] = "companyDefault", ["linkOnly"] = false };
    var known = docTypes();
    Newtonsoft.Json.Linq.JObject found;
    if (known != null && known.TryGetValue(docTypeId, out found))
        return new Newtonsoft.Json.Linq.JObject { ["storageType"] = found["storageType"], ["storage"] = found["storage"], ["linkOnly"] = found["linkOnly"] };
    return new Newtonsoft.Json.Linq.JObject { ["storageType"] = null, ["storage"] = known == null ? "unknown" : "undefinedDocType", ["linkOnly"] = false };
};
// The file name shown to callers: the last segment of the native locator, percent-decoded.
Func<string, string> fileNameOf = locator =>
{
    string text = (locator ?? "").TrimEnd('/', '\\');
    int cut = Math.Max(text.LastIndexOf('/'), text.LastIndexOf('\\'));
    string leaf = cut >= 0 ? text.Substring(cut + 1) : text;
    int query = leaf.IndexOfAny(new[] { '?', '#' });
    if (query >= 0) leaf = leaf.Substring(0, query);
    try { leaf = Uri.UnescapeDataString(leaf); } catch (UriFormatException) { }
    return leaf;
};
Func<string, string> contentTypeOf = name =>
{
    string extension = System.IO.Path.GetExtension(name ?? "").ToLowerInvariant();
    switch (extension)
    {
        case ".pdf": return "application/pdf";
        case ".txt": return "text/plain";
        case ".csv": return "text/csv";
        case ".json": return "application/json";
        case ".xml": return "application/xml";
        case ".htm": case ".html": return "text/html";
        case ".png": return "image/png";
        case ".jpg": case ".jpeg": return "image/jpeg";
        case ".gif": return "image/gif";
        case ".bmp": return "image/bmp";
        case ".tif": case ".tiff": return "image/tiff";
        case ".zip": return "application/zip";
        case ".doc": return "application/msword";
        case ".docx": return "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        case ".xls": return "application/vnd.ms-excel";
        case ".xlsx": return "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        case ".msg": return "application/vnd.ms-outlook";
        case ".dwg": return "image/vnd.dwg";
        default: return null;
    }
};
// One XFileRef by exact number. GetList returns an empty list for a missing reference instead of throwing.
Func<int, Ice.Tablesets.XFileRefListRow> reference = number =>
{
    Ice.Tablesets.XFileRefListTableset found = null; bool moreRefs = false;
    this.CallService<Ice.Contracts.XFileRefSvcContract>(svc => found = svc.GetList("XFileRefNum = " + number.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, 1, out moreRefs));
    var rows = found.XFileRefList.Where(row => row.XFileRefNum == number).ToArray();
    if (rows.Length == 0) throw ferryError("NOT_FOUND", "Attachment reference " + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + " does not exist or is not readable by this caller.");
    return rows[0];
};
// Epicor reports storage outcomes only as exception text; the native message is always kept beside the code.
Func<Exception, string> nativeCode = failure =>
{
    string known = failure.Data["Ferry.v1.Code"] as string;
    if (known != null) return known;
    string message = failure.Message ?? "";
    if (message.IndexOf("Default attachment type is not defined", StringComparison.OrdinalIgnoreCase) >= 0) return "STORAGE_NOT_CONFIGURED";
    if (message.IndexOf("does not exist", StringComparison.OrdinalIgnoreCase) >= 0 || message.IndexOf("Not Found", StringComparison.OrdinalIgnoreCase) >= 0) return "MISSING_AT_SOURCE";
    if (message.IndexOf("no rights", StringComparison.OrdinalIgnoreCase) >= 0 || message.IndexOf("Access denied", StringComparison.OrdinalIgnoreCase) >= 0 || message.IndexOf("not authorized", StringComparison.OrdinalIgnoreCase) >= 0) return "ACCESS_DENIED";
    return "DOWNLOAD_FAILED";
};
Func<Exception, Exception> nativeFailure = failure =>
    failure.Data["Ferry.v1.Code"] is string ? failure : ferryError(nativeCode(failure), failure.Message);
// The whole file through the Epicor storage dispatcher. Link-only types are refused before any native call.
Func<Ice.Tablesets.XFileRefListRow, byte[]> download = row =>
{
    if (storageOf(row.DocTypeID).Value<bool>("linkOnly")) throw ferryError("LINK_ONLY", "Document type " + row.DocTypeID + " stores a link, not a file: " + row.XFileName);
    byte[] content = null;
    try
    {
        this.CallService<Ice.Contracts.AttachmentSvcContract>(svc => { var metadata = new System.Collections.Generic.Dictionary<string, string>(); content = svc.DownloadFileFromDocumentStorage(row.XFileRefNum, ref metadata); });
    }
    catch (Exception failure) { throw nativeFailure(failure); }
    if (content == null) throw ferryError("MISSING_AT_SOURCE", "Epicor returned no content for attachment reference " + row.XFileRefNum.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
    return content;
};
Func<Ice.Tablesets.XFileRefListRow, Newtonsoft.Json.Linq.JObject> referenceFacts = row =>
{
    var facts = new Newtonsoft.Json.Linq.JObject { ["xFileRefNum"] = row.XFileRefNum, ["docTypeId"] = row.DocTypeID, ["fileName"] = fileNameOf(row.XFileName),
        ["description"] = row.XFileDesc, ["locator"] = row.XFileName, ["referenceRevision"] = row.SysRevID.ToString(System.Globalization.CultureInfo.InvariantCulture) };
    foreach (var storageFact in storageOf(row.DocTypeID).Properties()) facts[storageFact.Name] = storageFact.Value;
    return facts;
};

if (op == "docTypes.list")
{
    var known = docTypes();
    if (known == null) throw ferryError("ACCESS_DENIED", "DocTypeSvc.GetList failed for this caller: " + docTypeFailure);
    respond(new { items = known.Values.OrderBy(row => row.Value<string>("docTypeId"), StringComparer.Ordinal).ToArray(),
        nativeSourceView = "DocTypeSvc.GetList", excludedFields = "ApplicationID, AuthType, BaseURL, CertificateThumbPrint, DirectoryID, SharePointID" });
    return;
}

// ---- Attachment rows: AttachmentSvc.GetRows with an equality-only where clause. ----
var selectionFields = new[] { "relatedToSchemaName", "relatedToFile", "foreignSysRowId", "key1", "key2", "key3", "key4", "key5", "key6", "xFileRefNum" };
Func<Newtonsoft.Json.Linq.JObject, string> selectionWhere = selection =>
{
    var clauses = new System.Collections.Generic.List<string>();
    foreach (var name in new[] { "relatedToSchemaName", "relatedToFile", "key1", "key2", "key3", "key4", "key5", "key6" })
    {
        var cell = selection[name];
        if (cell == null || cell.Type == Newtonsoft.Json.Linq.JTokenType.Null) continue;
        if (cell.Type != Newtonsoft.Json.Linq.JTokenType.String) throw ferryError("INVALID_REQUEST", name + " is text.");
        clauses.Add(Char.ToUpperInvariant(name[0]) + name.Substring(1) + " = " + quoted((string)cell));
    }
    var foreign = selection["foreignSysRowId"];
    if (foreign != null && foreign.Type != Newtonsoft.Json.Linq.JTokenType.Null)
    {
        Guid row;
        if (foreign.Type != Newtonsoft.Json.Linq.JTokenType.String || !Guid.TryParse((string)foreign, out row)) throw ferryError("INVALID_REQUEST", "foreignSysRowId is a GUID.");
        clauses.Add("ForeignSysRowID = " + quoted(row.ToString("D")));
    }
    var refCell = selection["xFileRefNum"];
    if (refCell != null && refCell.Type != Newtonsoft.Json.Linq.JTokenType.Null) clauses.Add("XFileRefNum = " + refNumber(refCell).ToString(System.Globalization.CultureInfo.InvariantCulture));
    return String.Join(" AND ", clauses);
};
// One native page. The credentials table GetRows also fills is discarded here and never serialized.
Func<string, int, int, Tuple<Ice.Tablesets.XFileAttchRow[], bool>> attachmentPage = (where, pageSize, page) =>
{
    Ice.Tablesets.AttachmentTableset rows = null; bool morePages = false;
    this.CallService<Ice.Contracts.AttachmentSvcContract>(svc => rows = svc.GetRows(where, "", pageSize, page, out morePages));
    var attached = rows.XFileAttch.ToArray();
    rows.AttachmentCredentials.Clear();
    return Tuple.Create(attached, morePages);
};
Func<Ice.Tablesets.XFileAttchRow, Newtonsoft.Json.Linq.JObject> attachmentItem = row =>
{
    // GetRows fills the XFileRef columns from the joined reference; all blank means the reference row is gone.
    bool present = !String.IsNullOrEmpty(row.XFileRefXFileName) || !String.IsNullOrEmpty(row.XFileRefDocTypeID) || !String.IsNullOrEmpty(row.XFileRefXFileDesc);
    var item = new Newtonsoft.Json.Linq.JObject {
        ["relatedToSchemaName"] = row.RelatedToSchemaName, ["relatedToFile"] = row.RelatedToFile, ["foreignSysRowId"] = row.ForeignSysRowID.ToString("D"),
        ["key1"] = row.Key1, ["key2"] = row.Key2, ["key3"] = row.Key3, ["key4"] = row.Key4, ["key5"] = row.Key5, ["key6"] = row.Key6,
        ["attachNum"] = row.AttachNum, ["xFileRefNum"] = row.XFileRefNum, ["docTypeId"] = row.XFileRefDocTypeID,
        ["fileName"] = fileNameOf(row.XFileRefXFileName), ["description"] = row.XFileRefXFileDesc, ["locator"] = row.XFileRefXFileName,
        ["reference"] = present ? "present" : "missing", ["attachmentRevision"] = row.SysRevID.ToString(System.Globalization.CultureInfo.InvariantCulture) };
    // A link without its reference row has no document type, so no storage applies (not the company default).
    var storage = present ? storageOf(row.XFileRefDocTypeID) : new Newtonsoft.Json.Linq.JObject { ["storageType"] = null, ["storage"] = "noReference", ["linkOnly"] = false };
    foreach (var storageFact in storage.Properties()) item[storageFact.Name] = storageFact.Value;
    return item;
};
// Cursor "p:<n>:<digest>" holds the next native page n >= 2 for the same selection (1-based pages, as in Baq).
Func<string, string, int> pageFromCursor = (cursorText, selectionDigest) =>
{
    int page = 1;
    if (String.IsNullOrEmpty(cursorText)) return page;
    var cursorParts = cursorText.Split(':');
    if (cursorParts.Length != 3 || cursorParts[0] != "p" || cursorParts[2] != selectionDigest || !Int32.TryParse(cursorParts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out page) || page < 2)
        throw ferryError("INVALID_REQUEST", "The cursor belongs to another selection; start a new listing.");
    return page;
};
Func<bool, int, int, string, string> nextPageCursor = (morePages, pageSize, page, selectionDigest) =>
{
    if (!morePages || pageSize == 0) return null;
    if (page == Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "Native GetRows continuation exceeds its Int32 page representation.");
    return "p:" + (page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + selectionDigest;
};
if (op == "attachments.list")
{
    int pageSize = integralValue("pageSize") ?? throw ferryError("INVALID_REQUEST", "An explicit pageSize is required; 0 requests the native complete list.");
    if (pageSize < 0) throw ferryError("INVALID_REQUEST", "pageSize cannot be negative.");
    var selection = new Newtonsoft.Json.Linq.JObject();
    foreach (var name in selectionFields) if (a[name] != null) selection[name] = a[name].DeepClone();
    string where = selectionWhere(selection);
    string selectionDigest = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = pageSize }).Substring(0, 16);
    int page = pageFromCursor(a.Value<string>("cursor"), selectionDigest);
    var fetched = attachmentPage(where, pageSize, page);
    respond(new { items = fetched.Item1.Select(attachmentItem).ToArray(), morePages = fetched.Item2, selectionDigest,
        nextCursor = nextPageCursor(fetched.Item2, pageSize, page, selectionDigest),
        consistency = "native page; attachments can move between pages when they change" });
    return;
}
// ---- Browsing: tables, then a table's records. Business-object reads only (AttachmentSvc.GetRows). ----
// No BO groups or counts attachments (Attachment, XFileRef, AttachmentTransfer and XAttachMetaData
// contracts, 12.2.100). GetRows accepts a "BY" ordering in its where clause. So distinct tables are
// found by stepping one row past the last table seen, and records by reading a table in key order.
if (op == "attachments.tables")
{
    var tables = new Newtonsoft.Json.Linq.JArray(); string lastTable = ""; int nativeCalls = 0;
    while (true)
    {
        var next = attachmentPage("RelatedToFile > " + quoted(lastTable) + " BY RelatedToFile", 1, 1); nativeCalls++;
        var first = next.Item1.FirstOrDefault();
        if (first == null) break;
        // SQL's collation orders the tables; only a repeat (which would loop forever) is checked here.
        if (lastTable != "" && String.Equals(first.RelatedToFile, lastTable, StringComparison.OrdinalIgnoreCase))
            throw ferryError("INTEGRITY", "Native table ordering did not advance past " + lastTable + ".");
        tables.Add(new Newtonsoft.Json.Linq.JObject { ["relatedToFile"] = first.RelatedToFile, ["relatedToSchemaName"] = first.RelatedToSchemaName });
        lastTable = first.RelatedToFile;
    }
    respond(new { tables, nativeCalls, nativeSourceView = "AttachmentSvc.GetRows, one row past each table in RelatedToFile order",
        consistency = "separate native reads in one request; a table attached or emptied meanwhile can appear or disappear" });
    return;
}
// Records of one table: distinct key tuples (schema, Key1..Key6) with their attachment counts, in key
// order. Native pages are read inside this one request until pageSize records are complete, so a
// record never splits across pages. The cursor "r:<row offset>:<digest>" resumes at the next record.
// 500 rows per native read keeps each GetRows page quick, even deep into a large table.
// It is an operating choice, not a limit.
if (op == "attachments.records")
{
    const int nativeRows = 500;
    int recordLimit = integralValue("pageSize") ?? throw ferryError("INVALID_REQUEST", "An explicit positive pageSize (records) is required.");
    if (recordLimit < 1) throw ferryError("INVALID_REQUEST", "pageSize (records) must be positive.");
    var scope = new Newtonsoft.Json.Linq.JObject { ["relatedToFile"] = required("relatedToFile") };
    if (a["relatedToSchemaName"] != null && a["relatedToSchemaName"].Type != Newtonsoft.Json.Linq.JTokenType.Null) scope["relatedToSchemaName"] = a["relatedToSchemaName"].DeepClone();
    string where = selectionWhere(scope) + " BY RelatedToSchemaName, Key1, Key2, Key3, Key4, Key5, Key6";
    string recordsDigest = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = where, ["pageSize"] = recordLimit }).Substring(0, 16);
    long offset = 0;
    var cursorText = a.Value<string>("cursor");
    if (!String.IsNullOrEmpty(cursorText))
    {
        var parts = cursorText.Split(':');
        if (parts.Length != 3 || parts[0] != "r" || parts[2] != recordsDigest || !Int64.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out offset) || offset < 1)
            throw ferryError("INVALID_REQUEST", "The cursor belongs to another selection; start a new listing.");
    }
    if (offset / nativeRows + 1 > Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "Native GetRows continuation exceeds its Int32 page representation.");
    var records = new System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>();
    Newtonsoft.Json.Linq.JObject currentRecord = null; string currentKey = null;
    long rowIndex = offset, resumeAt = -1; int nativePage = (int)(offset / nativeRows) + 1, skipRows = (int)(offset % nativeRows), recordReads = 0;
    while (true)
    {
        var fetched = attachmentPage(where, nativeRows, nativePage); recordReads++;
        var rows = fetched.Item1;
        for (int i = skipRows; i < rows.Length; i++, rowIndex++)
        {
            var row = rows[i];
            string key = String.Join("\u0001", row.RelatedToSchemaName, row.Key1, row.Key2, row.Key3, row.Key4, row.Key5, row.Key6);
            if (key != currentKey)
            {
                if (records.Count == recordLimit) { resumeAt = rowIndex; break; }
                currentRecord = new Newtonsoft.Json.Linq.JObject {
                    ["relatedToSchemaName"] = row.RelatedToSchemaName, ["relatedToFile"] = row.RelatedToFile,
                    ["key1"] = row.Key1, ["key2"] = row.Key2, ["key3"] = row.Key3, ["key4"] = row.Key4, ["key5"] = row.Key5, ["key6"] = row.Key6,
                    ["foreignSysRowId"] = row.ForeignSysRowID.ToString("D"), ["attachments"] = 0 };
                records.Add(currentRecord); currentKey = key;
            }
            currentRecord["attachments"] = (int)currentRecord["attachments"] + 1;
        }
        if (resumeAt >= 0 || !fetched.Item2 || rows.Length == 0) break;
        if (nativePage == Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "Native GetRows continuation exceeds its Int32 page representation.");
        nativePage++; skipRows = 0;
    }
    respond(new { records = records.ToArray(), nextCursor = resumeAt >= 0 ? "r:" + resumeAt.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + recordsDigest : null,
        nativeReads = recordReads, ordering = "RelatedToSchemaName, Key1..Key6 ascending",
        consistency = "native pages read in one request; records can shift between requests when attachments change" });
    return;
}

// ---- Per-reference outcomes (files.check and files.capture share these). ----
Func<Newtonsoft.Json.Linq.JArray, int[]> selectedReferences = selected =>
{
    if (selected == null || selected.Count == 0) throw ferryError("INVALID_REQUEST", "Select at least one xFileRefNum.");
    var numbers = new System.Collections.Generic.List<int>(); var seenRefs = new System.Collections.Generic.HashSet<int>();
    foreach (var item in selected)
    {
        var cell = item is Newtonsoft.Json.Linq.JObject ? ((Newtonsoft.Json.Linq.JObject)item)["value"] : item;
        int number = refNumber(cell);
        if (!seenRefs.Add(number)) throw ferryError("INVALID_REQUEST", "Select exact, unique xFileRefNums.");
        numbers.Add(number);
    }
    return numbers.ToArray();
};
if (op == "files.check")
{
    var outcomes = new Newtonsoft.Json.Linq.JArray();
    foreach (int number in selectedReferences(a["xFileRefNums"] as Newtonsoft.Json.Linq.JArray))
    {
        var outcome = new Newtonsoft.Json.Linq.JObject { ["xFileRefNum"] = number };
        try
        {
            var row = reference(number);
            foreach (var fact in referenceFacts(row).Properties()) outcome[fact.Name] = fact.Value;
            if (outcome.Value<bool>("linkOnly")) { outcome["status"] = "linkOnly"; outcomes.Add(outcome); continue; }
            bool stored = false;
            try { this.CallService<Ice.Contracts.AttachmentSvcContract>(svc => stored = svc.FileExistsOnDocumentStorage(number)); }
            catch (Exception failure) { throw nativeFailure(failure); }
            outcome["nativeExists"] = stored;
            if (stored) { outcome["status"] = "exists"; outcome["confirmedBy"] = "FileExistsOnDocumentStorage"; }
            else
            {
                // On 12.2, FileExistsOnDocumentStorage can return false for SharePoint files whose names contain "&",
                // although DownloadFileFromDocumentStorage returns them. So a false answer is confirmed by one
                // download whose bytes are measured and discarded.
                outcome["confirmedBy"] = "DownloadFileFromDocumentStorage";
                var confirmed = download(row);
                outcome["status"] = "exists"; outcome["byteLength"] = confirmed.LongLength; outcome["sha256"] = sha(confirmed);
            }
        }
        catch (Exception failure)
        {
            string code = nativeCode(failure);
            outcome["status"] = code == "NOT_FOUND" ? "notFound" : code == "STORAGE_NOT_CONFIGURED" ? "storageNotConfigured" : code == "ACCESS_DENIED" ? "accessDenied" : code == "MISSING_AT_SOURCE" ? "missingAtSource" : "error";
            outcome["errorCode"] = code; outcome["message"] = failure.Message;
        }
        outcomes.Add(outcome);
    }
    respond(new { outcomes, nativeSourceView = "XFileRefSvc.GetList and AttachmentSvc.FileExistsOnDocumentStorage",
        consistency = "one native check per reference; storage can change afterward" });
    return;
}

// ---- Captures ----
Func<Newtonsoft.Json.Linq.JObject, object> captureReceipt = captured => new
{
    captureId = ownedId(captured.Value<string>("id")).ToString("D"), facts = captured["facts"], representation = captured.Value<string>("representation"),
    fileName = captured.Value<string>("fileName"), contentType = captured.Value<string>("contentType"),
    byteLength = captured.Value<long?>("byteLength"), sha256 = captured.Value<string>("sha256"), consistency = captured.Value<string>("consistency"),
    outcomes = captured["outcomes"] ?? new Newtonsoft.Json.Linq.JArray(), closed = captured.Value<bool?>("closed") == true
};
// A repeated call with the same captureId and facts returns the retained receipt; it never downloads again.
Func<string, Newtonsoft.Json.Linq.JObject, bool> retainedCapture = (captureId, facts) =>
{
    if (exists(captureId, "capture.json"))
    {
        var prior = loadOwned(captureId, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(prior["facts"], facts)) throw ferryError("CONFLICT", "Capture identity has different facts.");
        if (prior.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "This capture identity is closed.");
        prior["id"] = captureId; respond(captureReceipt(prior)); return true;
    }
    if (exists(captureId, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted capture cannot be downloaded again under its original ID. Close it and use a new captureId.");
    return false;
};
// A ZIP entry name: "<xFileRefNum>-<file name>" with characters outside [A-Za-z0-9._ -] replaced. The
// reference number keeps names unique; the manifest keeps the exact native facts for every entry.
Func<int, string, string> entryName = (number, name) =>
{
    string stem = System.Text.RegularExpressions.Regex.Replace(name ?? "", "[^A-Za-z0-9._ -]", "_").Trim();
    return number.ToString(System.Globalization.CultureInfo.InvariantCulture) + (stem.Length == 0 ? "" : "-" + stem);
};
if (op == "files.capture")
{
    string captureId = required("captureId");
    var numbers = selectedReferences(a["xFileRefNums"] as Newtonsoft.Json.Linq.JArray);
    var facts = new Newtonsoft.Json.Linq.JObject { ["operation"] = op, ["xFileRefNums"] = new Newtonsoft.Json.Linq.JArray(numbers) };
    withOwned(captureId, true, () =>
    {
        if (retainedCapture(captureId, facts)) return;
        var captured = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts };
        if (numbers.Length == 1)
        {
            // One reference: refusals (missing, link-only, unconfigured storage) happen before admission.
            var row = reference(numbers[0]);
            var content = download(row);
            createIntent(captureId, facts);
            writeBytes(captureId, "payload.bin", content);
            var outcome = referenceFacts(row); outcome["status"] = "captured"; outcome["byteLength"] = content.LongLength; outcome["sha256"] = sha(content);
            captured["representation"] = "file"; captured["fileName"] = outcome.Value<string>("fileName"); captured["contentType"] = contentTypeOf(outcome.Value<string>("fileName"));
            captured["byteLength"] = content.LongLength; captured["sha256"] = sha(content);
            captured["outcomes"] = new Newtonsoft.Json.Linq.JArray(outcome); captured["consistency"] = "one-native-download";
        }
        else
        {
            // One ZIP: each file as an entry plus manifest.json. A failed reference is recorded and the rest continue.
            createIntent(captureId, facts);
            var outcomes = new Newtonsoft.Json.Linq.JArray(); int capturedCount = 0;
            using (var stream = createFile(captureId, "payload.bin"))
            {
                using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    foreach (int number in numbers)
                    {
                        var outcome = new Newtonsoft.Json.Linq.JObject { ["xFileRefNum"] = number };
                        try
                        {
                            var row = reference(number);
                            foreach (var fact in referenceFacts(row).Properties()) outcome[fact.Name] = fact.Value;
                            var content = download(row);
                            string name = entryName(number, outcome.Value<string>("fileName"));
                            // Stored entries: most attachments (PDF, images, Office) are already compressed.
                            var entry = archive.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression);
                            using (var entryStream = entry.Open()) entryStream.Write(content, 0, content.Length);
                            outcome["status"] = "captured"; outcome["entry"] = name; outcome["byteLength"] = content.LongLength; outcome["sha256"] = sha(content); capturedCount++;
                        }
                        catch (Exception failure)
                        {
                            string code = nativeCode(failure);
                            outcome["status"] = "failed"; outcome["errorCode"] = code; outcome["message"] = failure.Message;
                        }
                        outcomes.Add(outcome);
                    }
                    var manifest = new Newtonsoft.Json.Linq.JObject { ["schema"] = "attachments-manifest/1", ["company"] = Session.CompanyID,
                        ["capturedBy"] = Session.UserID, ["capturedAt"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture), ["files"] = outcomes.DeepClone() };
                    var manifestEntry = archive.CreateEntry("manifest.json", System.IO.Compression.CompressionLevel.Optimal);
                    var manifestBytes = System.Text.Encoding.UTF8.GetBytes(manifest.ToString(Newtonsoft.Json.Formatting.Indented));
                    using (var entryStream = manifestEntry.Open()) entryStream.Write(manifestBytes, 0, manifestBytes.Length);
                }
                stream.Flush();
            }
            if (capturedCount == 0) throw ferryError("CAPTURE_FAILED", "No selected attachment could be captured: " + String.Join("; ", outcomes.Select(o => o.Value<string>("xFileRefNum") + ": " + o.Value<string>("errorCode") + " " + o.Value<string>("message"))));
            using (var written = Sandbox.IO.File.OpenRead(ownedPath(captureId, "payload.bin"))) { captured["byteLength"] = written.Length; captured["sha256"] = shaStream(written); }
            captured["representation"] = "files.zip"; captured["fileName"] = "attachments.zip"; captured["contentType"] = "application/zip";
            captured["outcomes"] = outcomes; captured["consistency"] = "one-native-download-per-file; storage can change between downloads";
        }
        saveOwned(captureId, "capture.json", captured);
        captured["id"] = captureId; respond(captureReceipt(captured));
    });
    return;
}
if (op == "capture.status")
{
    string statusId = required("captureId");
    withOwned(statusId, false, () =>
    {
        if (!exists(statusId, "capture.json")) { var intent = loadOwned(statusId, "intent.json"); respond(new { captureId = ownedId(statusId).ToString("D"), phase = "incomplete", facts = intent["facts"] }); return; }
        var state = loadOwned(statusId, "capture.json"); state["id"] = statusId; respond(captureReceipt(state));
    });
    return;
}
if (op == "capture.close")
{
    string closeId = required("captureId");
    if (!Sandbox.IO.Directory.Exists(ownedPath(closeId, ""))) { respond(new { captureId = ownedId(closeId).ToString("D"), closed = true }); return; }
    withOwned(closeId, false, () =>
    {
        // A refused request takes the lock but admits nothing; there is no capture to close.
        if (!exists(closeId, "capture.json") && !exists(closeId, "intent.json")) { respond(new { captureId = ownedId(closeId).ToString("D"), closed = true }); return; }
        var state = exists(closeId, "capture.json") ? loadOwned(closeId, "capture.json") : loadOwned(closeId, "intent.json");
        // A snapshot ID shares this folder layout, so its view.bin is released here too.
        if (exists(closeId, "payload.bin")) Sandbox.IO.File.Delete(ownedPath(closeId, "payload.bin"));
        if (exists(closeId, "view.bin")) Sandbox.IO.File.Delete(ownedPath(closeId, "view.bin"));
        state["closed"] = true; saveOwned(closeId, "capture.json", state);
        respond(new { captureId = ownedId(closeId).ToString("D"), closed = true });
    });
    return;
}

// ---- File views: one live attachment file, a retained capture, or the attachments of one record. ----
if (new[] { "list", "stat", "read.begin", "read.status", "read", "read.close", "read.acquire" }.Contains(op))
{
    var viewLocation = a["location"] as Newtonsoft.Json.Linq.JObject;
    if (viewLocation == null || viewLocation.Properties().Any(p => p.Name != "captureId" && !selectionFields.Contains(p.Name)))
        throw ferryError("INVALID_REQUEST", "Use the complete structured Attachments location.");
    string viewCapture = viewLocation.Value<string>("captureId");
    bool recordView = viewLocation["relatedToFile"] != null;
    bool fileView = !recordView && viewLocation["xFileRefNum"] != null;
    if ((viewCapture != null ? 1 : 0) + (recordView ? 1 : 0) + (fileView ? 1 : 0) != 1 || (fileView && viewLocation.Properties().Count() != 1))
        throw ferryError("INVALID_REQUEST", "An Attachments location is exactly one of {xFileRefNum}, {captureId} or a record {relatedToFile, keys...}.");
    // Record views list the record's attachments as files; they have no content of their own.
    if (recordView)
    {
        if (op != "list" && op != "stat") throw ferryError("INVALID_REQUEST", "A record location is a folder; read one attachment by its xFileRefNum.");
        string recordWhere = selectionWhere(viewLocation);
        if (op == "stat") { respond(new { exists = true, file = new { location = viewLocation, kind = "directory", fileName = viewLocation.Value<string>("relatedToFile") } }); return; }
        int listPageSize = integralValue("pageSize") ?? 0;
        if (listPageSize < 0) throw ferryError("INVALID_REQUEST", "pageSize cannot be negative.");
        string listDigest = digest(new Newtonsoft.Json.Linq.JObject { ["where"] = recordWhere, ["pageSize"] = listPageSize }).Substring(0, 16);
        int listPage = pageFromCursor(a.Value<string>("cursor"), listDigest);
        var listed = attachmentPage(recordWhere, listPageSize, listPage);
        respond(new { files = listed.Item1.Select(row => { var item = attachmentItem(row); return new {
                location = new { xFileRefNum = row.XFileRefNum }, kind = "file", fileName = item.Value<string>("fileName"), contentType = contentTypeOf(item.Value<string>("fileName")),
                byteLength = (long?)null, revision = (string)null, provider = item }; }).ToArray(),
            nextCursor = nextPageCursor(listed.Item2, listPageSize, listPage, listDigest) });
        return;
    }
    Func<string, Newtonsoft.Json.Linq.JToken> factOf = text => text == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : new Newtonsoft.Json.Linq.JValue(text);
    int viewRef = fileView ? refNumber(viewLocation["xFileRefNum"]) : 0;
    var viewFacts = new Newtonsoft.Json.Linq.JObject { ["xFileRefNum"] = fileView ? (Newtonsoft.Json.Linq.JToken)viewRef : Newtonsoft.Json.Linq.JValue.CreateNull(), ["captureId"] = factOf(viewCapture) };
    if (op == "read.close")
    {
        string closeSnapshot = required("snapshotId");
        if (!Sandbox.IO.Directory.Exists(ownedPath(closeSnapshot, ""))) { respond(new { closed = true }); return; }
        withOwned(closeSnapshot, false, () => {
            // An interrupted snapshot holds only its intent. It closes the same way, so a partial view.bin is released.
            var closing = exists(closeSnapshot, "capture.json") ? loadOwned(closeSnapshot, "capture.json") : loadOwned(closeSnapshot, "intent.json");
            if (!Newtonsoft.Json.Linq.JToken.DeepEquals(closing["facts"], viewFacts)) throw ferryError("CONFLICT", "Snapshot location changed.");
            if (exists(closeSnapshot, "view.bin")) Sandbox.IO.File.Delete(ownedPath(closeSnapshot, "view.bin"));
            closing["closed"] = true; saveOwned(closeSnapshot, "capture.json", closing); respond(new { closed = true });
        });
        return;
    }
    Newtonsoft.Json.Linq.JObject retained = null;
    if (viewCapture != null)
    {
        withOwned(viewCapture, false, () => retained = loadOwned(viewCapture, "capture.json"));
        if (retained.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "The source capture was closed.");
    }
    // A live view rechecks the reference each call; content is fetched once, at read.begin.
    Ice.Tablesets.XFileRefListRow liveRow = fileView ? reference(viewRef) : null;
    var liveFacts = liveRow != null ? referenceFacts(liveRow) : null;
    string viewRevision = retained != null ? retained.Value<string>("sha256") : "ref:" + liveFacts.Value<string>("referenceRevision");
    string viewName = retained != null ? retained.Value<string>("fileName") : liveFacts.Value<string>("fileName");
    Func<object> fileInfo = () => new {
        location = fileView ? (object)new { xFileRefNum = viewRef } : new { captureId = viewCapture },
        kind = "file", fileName = viewName, contentType = retained != null ? retained.Value<string>("contentType") : contentTypeOf(viewName),
        byteLength = retained != null ? retained.Value<long?>("byteLength") : (long?)null, revision = viewRevision,
        provider = (object)liveFacts ?? new { nativeSourceView = "AttachmentSvc.DownloadFileFromDocumentStorage", representation = retained.Value<string>("representation") } };
    if (op == "list") { respond(new { files = new[] { fileInfo() }, nextCursor = (string)null }); return; }
    if (op == "stat") { respond(new { exists = true, file = fileInfo() }); return; }
    string snapshot = required("snapshotId");
    if (viewCapture != null && ownedId(snapshot) == ownedId(viewCapture)) throw ferryError("CONFLICT", "Snapshot and source capture need distinct identities.");
    withOwned(snapshot, op == "read.begin", () =>
    {
        if (op == "read.begin" && !exists(snapshot, "capture.json"))
        {
            if (exists(snapshot, "intent.json")) throw ferryError("CAPTURE_INCOMPLETE", "An interrupted snapshot cannot be recreated under the same ID.");
            byte[] snapshotBytes;
            if (retained != null)
            {
                snapshotBytes = Sandbox.IO.File.ReadAllBytes(ownedPath(viewCapture, "payload.bin"));
                if (snapshotBytes.LongLength != retained.Value<long>("byteLength") || sha(snapshotBytes) != retained.Value<string>("sha256")) throw ferryError("INTEGRITY", "Captured bytes changed.");
            }
            else snapshotBytes = download(liveRow);
            createIntent(snapshot, viewFacts);
            writeBytes(snapshot, "view.bin", snapshotBytes);
            saveOwned(snapshot, "capture.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = viewFacts, ["byteLength"] = snapshotBytes.LongLength,
                ["sha256"] = sha(snapshotBytes), ["revision"] = viewRevision, ["consistency"] = retained != null ? "retained-capture" : "one-native-download" });
        }
        var saved = loadOwned(snapshot, "capture.json");
        if (!Newtonsoft.Json.Linq.JToken.DeepEquals(saved["facts"], viewFacts)) throw ferryError("CONFLICT", "The snapshot belongs to another location.");
        if (op == "read.begin" || op == "read.status")
        {
            if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot identity is closed; it cannot be regenerated.");
            using (var retainedView = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
                if (retainedView.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot length changed.");
            respond(new { snapshotId = snapshot, location = viewLocation, byteLength = saved.Value<long>("byteLength"),
                contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), consistency = saved.Value<string>("consistency") }); return;
        }
        if (saved.Value<bool?>("closed") == true) throw ferryError("CAPTURE_CLOSED", "Snapshot content has been released.");
        if (op == "read.acquire")
        {
            nativeCapabilities = snapshotCopy(() => Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")), saved.Value<long>("byteLength"), saved.Value<string>("sha256")); return;
        }
        long offset = a.Value<long?>("offset") ?? -1; int length = integralValue("length") ?? -1;
        if (offset < 0 || length < 1) throw ferryError("INVALID_REQUEST", "Read needs a nonnegative offset and positive length.");
        byte[] part;
        using (var stream = Sandbox.IO.File.OpenRead(ownedPath(snapshot, "view.bin")))
        {
            if (stream.Length != saved.Value<long>("byteLength")) throw ferryError("INTEGRITY", "Snapshot content length changed.");
            int count = (int)Math.Min((long)length, stream.Length - Math.Min(offset, stream.Length)); part = new byte[count]; stream.Position = Math.Min(offset, stream.Length);
            for (int received = 0; received < count;)
            { int n = stream.Read(part, received, count - received); if (n == 0) throw ferryError("INTEGRITY", "Short snapshot read."); received += n; }
        }
        oBase64 = Convert.ToBase64String(part); respond(new { offset, bytesRead = part.Length, byteLength = saved.Value<long>("byteLength"), sha256 = sha(part),
            contentSha256 = saved.Value<string>("sha256"), revision = saved.Value<string>("revision"), location = viewLocation });
    });
    return;
}
throw ferryError("UNQUALIFIED_OPERATION", "This Attachments operation is declared but not implemented.");
