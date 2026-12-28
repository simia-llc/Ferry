// Single-volume ZIP32/ZIP64 Stored/Deflate. Preflight before native allocation.
// APPNOTE 4.3.12/4.3.16: ZIP64 does not widen name/extra/comment fields.
const int nameBytesLimit = UInt16.MaxValue;
long budget(string name, long fallback)
{
    var value = a.Value<long?>(name);
    if (value.HasValue && (value.Value < 1 || value.Value > fallback)) throw fault("INVALID_REQUEST", "Invalid " + name + " budget.");
    return value ?? fallback;
}
// Stream addressing is Int64; JArray/List counts are Int32. These are numeric
// representations, not backend capacity. Omitted caller budgets add no ceiling.
long archiveBytesLimit = budget("maxArchiveBytes", long.MaxValue),
    entryBytesLimit = budget("maxEntryBytes", long.MaxValue),
    totalBytesLimit = budget("maxTotalBytes", long.MaxValue);
int entryCountLimit = (int)budget("maxEntries", Int32.MaxValue), sourceCountLimit = (int)budget("maxSources", Int32.MaxValue);
int transferChunkBytes = (int)budget("requestedChunkBytes", Int32.MaxValue);
if (a["requestedChunkBytes"] == null) transferChunkBytes = 1024 * 1024; // Transport default; caller may tune, not a ceiling.
string compression = a.Value<string>("compression") ?? "Optimal";
if (!new[] { "Optimal", "Fastest", "NoCompression" }.Contains(compression)) throw fault("INVALID_REQUEST", "Unsupported compression choice.");
var compressionLevel = (System.IO.Compression.CompressionLevel)Enum.Parse(typeof(System.IO.Compression.CompressionLevel), compression);
var crcTable = new uint[256];
for (uint i = 0; i < 256; i++)
{
    uint value = i;
    for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? (value >> 1) ^ 0xedb88320 : value >> 1;
    crcTable[i] = value;
}
// Unsafe names are refused, never skipped. The message names
// the entry, JSON-quoted so control characters stay visible, and the rule it broke.
string quoted(string name) => name == null ? "(none)" : Newtonsoft.Json.JsonConvert.ToString(name.Length > nameBytesLimit ? name.Substring(0, nameBytesLimit) + "…" : name);
string safeName(string name, bool directory)
{
    if (String.IsNullOrEmpty(name)) throw fault("INVALID_REQUEST", "Archive entry name is empty.");
    if (name.Length > nameBytesLimit || System.Text.Encoding.UTF8.GetByteCount(name) > nameBytesLimit) throw fault("INVALID_REQUEST", "Archive entry name " + quoted(name) + " exceeds the name budget.");
    if (name[0] == '/' || name.IndexOf('\\') >= 0 || name.IndexOf(':') >= 0 || name.Any(char.IsControl))
        throw fault("INVALID_REQUEST", "Unsafe archive entry name " + quoted(name) + ": names may not start with '/' or contain '\\', ':' or control characters.");
    if (directory != name.EndsWith("/", StringComparison.Ordinal)) throw fault("INVALID_REQUEST", "Archive entry " + quoted(name) + ": directory names must end in /; files must not.");
    var parts = (directory ? name.Substring(0, name.Length - 1) : name).Split('/');
    if (parts.Any(p => p.Length == 0 || p == "." || p == ".."))
        throw fault("INVALID_REQUEST", "Unsafe archive entry name " + quoted(name) + ": empty, '.' and '..' path segments are not allowed.");
    return name;
}
string namePolicy = a.Value<string>("namePolicy") ?? "exact";
if (namePolicy != "exact" && namePolicy != "portable") throw fault("INVALID_REQUEST", "namePolicy must be exact or portable.");
string collision(string name) => namePolicy == "portable" ? name.TrimEnd('/').Normalize(System.Text.NormalizationForm.FormC) : name.TrimEnd('/');
void names(Newtonsoft.Json.Linq.JArray rows, bool enforceEntryCount = true)
{
    if (enforceEntryCount && rows.Count > entryCountLimit) throw fault("ARCHIVE_LIMIT", "Too many entries.");
    var keys = new System.Collections.Generic.Dictionary<string, bool>(namePolicy == "portable" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    foreach (Newtonsoft.Json.Linq.JObject row in rows)
    {
        string name = safeName(row.Value<string>("name"), row.Value<bool>("directory"));
        string normalized = collision(name);
        if (keys.ContainsKey(normalized)) throw fault("CONFLICT", "Archive name collision.");
        keys.Add(normalized, row.Value<bool>("directory"));
    }
    foreach (var pair in keys)
    {
        var p = pair.Key;
        while (p.Contains('/'))
        {
            p = p.Substring(0, p.LastIndexOf('/'));
            if (keys.ContainsKey(p) && !keys[p]) throw fault("CONFLICT", "File conflicts with a directory prefix.");
        }
    }
}
// APPNOTE 4.3.14-16 and 4.5.3. All wire UInt64 values are checked before
// entering Stream's signed addressing domain; variable extras stay field-bounded.
long zipLong(ulong value)
{
    if (value > (ulong)long.MaxValue) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "ZIP value exceeds signed Int64 stream representation.");
    return (long)value;
}
void zipRange(long offset, long length, long end)
{
    if (offset < 0 || length < 0 || offset > end || length > end - offset) throw fault("INVALID_ARCHIVE", "ZIP record exceeds its containing range.");
}
byte[] zipRead(System.IO.Stream stream, int length, long end)
{
    zipRange(stream.Position, length, end);
    var bytes = new byte[length];
    for (int read = 0; read < length;)
    {
        int got = stream.Read(bytes, read, length - read);
        if (got == 0) throw fault("INVALID_ARCHIVE", "Truncated ZIP record.");
        read += got;
    }
    return bytes;
}
(long Length, long Compressed, long Offset, uint Disk) zipExtra(byte[] bytes, uint length, uint compressed, uint offset, ushort disk, bool local)
{
    long l = length, c = compressed, o = offset;
    uint d = disk;
    bool required = length == UInt32.MaxValue || compressed == UInt32.MaxValue || !local && (offset == UInt32.MaxValue || disk == UInt16.MaxValue), seen = false;
    for (int at = 0; at < bytes.Length;)
    {
        if (bytes.Length - at < 4) throw fault("INVALID_ARCHIVE", "Truncated extra header.");
        ushort tag = BitConverter.ToUInt16(bytes, at), extraFieldSize = BitConverter.ToUInt16(bytes, at + 2);
        at += 4;
        if (extraFieldSize > bytes.Length - at) throw fault("INVALID_ARCHIVE", "Truncated extra data.");
        int stop = at + extraFieldSize;
        if (tag == 1)
        {
            if (seen) throw fault("INVALID_ARCHIVE", "Duplicate ZIP64 extra field.");
            seen = true;
            int cursor = at;
            long next()
            {
                if (stop - cursor < 8) throw fault("INVALID_ARCHIVE", "Required ZIP64 field missing.");
                long v = zipLong(BitConverter.ToUInt64(bytes, cursor));
                cursor += 8;
                return v;
            }
            if (length == UInt32.MaxValue) l = next();
            if (compressed == UInt32.MaxValue) c = next();
            if (!local && offset == UInt32.MaxValue) o = next();
            if (!local && disk == UInt16.MaxValue)
            {
                if (stop - cursor < 4) throw fault("INVALID_ARCHIVE", "Required ZIP64 disk missing.");
                d = BitConverter.ToUInt32(bytes, cursor);
                cursor += 4;
            }
            if (required && cursor != stop) throw fault("INVALID_ARCHIVE", "Ambiguous ZIP64 extra field length.");
        }
        else if (tag == 0x9901 || tag == 0x0017) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Encrypted entry metadata is unsupported.");
        at = stop;
    }
    if (required && !seen) throw fault("INVALID_ARCHIVE", "Required ZIP64 extra field absent.");
    return (l, c, o, d);
}
// Info-ZIP Unicode path/comment extra fields: version 1, CRC32 of the original
// bytes, followed by UTF-8. Stale CRC or future versions are ignored per the format.
string unicodeExtra(byte[] extra, ushort wanted, byte[] original)
{
    string result = null;
    uint crc = 0xffffffff;
    foreach (byte b in original) crc = crcTable[(crc ^ b) & 255] ^ (crc >> 8);
    crc = ~crc;
    for (int at = 0; at < extra.Length;)
    {
        if (extra.Length - at < 4) throw fault("INVALID_ARCHIVE", "Truncated extra header.");
        ushort tag = BitConverter.ToUInt16(extra, at), length = BitConverter.ToUInt16(extra, at + 2);
        at += 4;
        if (length > extra.Length - at) throw fault("INVALID_ARCHIVE", "Truncated extra data.");
        if (tag == wanted)
        {
            if (length < 1) throw fault("INVALID_ARCHIVE", "Empty Unicode extra field.");
            if (extra[at] == 1)
            {
                if (length < 5) throw fault("INVALID_ARCHIVE", "Short Unicode extra field.");
                if (BitConverter.ToUInt32(extra, at + 1) == crc)
                {
                    string decoded;
                    try { decoded = new System.Text.UTF8Encoding(false, true).GetString(extra, at + 5, length - 5); }
                    catch (System.Text.DecoderFallbackException) { throw fault("INVALID_ARCHIVE", "Invalid Unicode extra field UTF-8."); }
                    if (result != null && result != decoded) throw fault("INVALID_ARCHIVE", "Conflicting Unicode extra fields.");
                    result = decoded;
                }
            }
        }
        at += length;
    }
    return result;
}
string entryName(byte[] bytes, byte[] extra, ushort flags)
{
    string alternate = unicodeExtra(extra, 0x7075, bytes), primary;
    if ((flags & 0x800) != 0)
    {
        try { primary = new System.Text.UTF8Encoding(false, true).GetString(bytes); }
        catch (System.Text.DecoderFallbackException) { throw fault("INVALID_ARCHIVE", "Invalid UTF-8 name."); }
        if (alternate != null && alternate != primary) throw fault("INVALID_ARCHIVE", "Unicode extra conflicts with the UTF-8 name.");
        return primary;
    }
    if (alternate != null) return alternate;
    const string high = "\u00c7\u00fc\u00e9\u00e2\u00e4\u00e0\u00e5\u00e7\u00ea\u00eb\u00e8\u00ef\u00ee\u00ec\u00c4\u00c5\u00c9\u00e6\u00c6\u00f4\u00f6\u00f2\u00fb\u00f9\u00ff\u00d6\u00dc\u00a2\u00a3\u00a5\u20a7\u0192\u00e1\u00ed\u00f3\u00fa\u00f1\u00d1\u00aa\u00ba\u00bf\u2310\u00ac\u00bd\u00bc\u00a1\u00ab\u00bb\u2591\u2592\u2593\u2502\u2524\u2561\u2562\u2556\u2555\u2563\u2551\u2557\u255d\u255c\u255b\u2510\u2514\u2534\u252c\u251c\u2500\u253c\u255e\u255f\u255a\u2554\u2569\u2566\u2560\u2550\u256c\u2567\u2568\u2564\u2565\u2559\u2558\u2552\u2553\u256b\u256a\u2518\u250c\u2588\u2584\u258c\u2590\u2580\u03b1\u00df\u0393\u03c0\u03a3\u03c3\u00b5\u03c4\u03a6\u0398\u03a9\u03b4\u221e\u03c6\u03b5\u2229\u2261\u00b1\u2265\u2264\u2320\u2321\u00f7\u2248\u00b0\u2219\u00b7\u221a\u207f\u00b2\u25a0\u00a0";
    return new string(bytes.Select(b => b < 128 ? (char)b : high[b - 128]).ToArray());
}
System.IO.Compression.ZipArchiveEntry indexedEntry(System.IO.Compression.ZipArchive zip, Newtonsoft.Json.Linq.JObject row)
{
    var position = row.Value<int?>("entryIndex");
    if (!position.HasValue) return zip.GetEntry(row.Value<string>("name"));
    if (position.Value < 0 || position.Value >= zip.Entries.Count) throw fault("INTEGRITY", "Archive entry index changed.");
    return zip.Entries[position.Value];
}
Newtonsoft.Json.Linq.JArray indexZipStream(System.IO.Stream s)
{
    var rows = new Newtonsoft.Json.Linq.JArray();
    if (s.Length > archiveBytesLimit) throw fault("ARCHIVE_LIMIT", "Archive exceeds caller budget.");
    if (s.Length < 22) throw fault("INVALID_ARCHIVE", "ZIP footer is missing.");
    // APPNOTE 4.3.16: classic footer + UInt16 comment search window.
    var footer = io.ReadRange(s, Math.Max(0, s.Length - 65557), (int)Math.Min(s.Length, 65557), 65557);
    int pos = -1;
    for (int i = footer.Length - 22; i >= 0; i--)
        if (BitConverter.ToUInt32(footer, i) == 0x06054b50 && i + 22 + BitConverter.ToUInt16(footer, i + 20) == footer.Length)
        {
            if (pos >= 0) throw fault("INVALID_ARCHIVE", "Ambiguous ZIP footer candidates.");
            pos = i;
        }
    if (pos < 0) throw fault("INVALID_ARCHIVE", "ZIP footer is missing.");
    long footerAt = s.Length - footer.Length + pos;
    ushort disk = BitConverter.ToUInt16(footer, pos + 4), cdDisk = BitConverter.ToUInt16(footer, pos + 6), diskCount = BitConverter.ToUInt16(footer, pos + 8), classicCount = BitConverter.ToUInt16(footer, pos + 10);
    uint classicLength = BitConverter.ToUInt32(footer, pos + 12), classicOffset = BitConverter.ToUInt32(footer, pos + 16);
    if (disk != 0 || cdDisk != 0) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Split archives are unsupported.");
    long count = classicCount, cdLength = classicLength, cdOffset = classicOffset, metadataAt = footerAt;
    // Python's zipfile module writes exactly 65535 entries without ZIP64. Accept the literal
    // count only when the independently parsed directory proves it; size/offset
    // sentinels still require ZIP64 resolution.
    byte[] locator = null;
    if (footerAt >= 20)
    {
        s.Position = footerAt - 20;
        var candidate = zipRead(s, 20, footerAt);
        if (BitConverter.ToUInt32(candidate, 0) == 0x07064b50) locator = candidate;
    }
    if ((classicLength == UInt32.MaxValue || classicOffset == UInt32.MaxValue) && locator == null) throw fault("INVALID_ARCHIVE", "ZIP64 locator missing.");
    if (locator != null)
    {
        if (BitConverter.ToUInt32(locator, 4) != 0 || BitConverter.ToUInt32(locator, 16) != 1) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Split ZIP64 archives are unsupported.");
        long endAt = zipLong(BitConverter.ToUInt64(locator, 8));
        zipRange(endAt, 56, footerAt - 20);
        s.Position = endAt;
        var end = zipRead(s, 56, footerAt - 20);
        if (BitConverter.ToUInt32(end, 0) != 0x06064b50) throw fault("INVALID_ARCHIVE", "ZIP64 end signature missing.");
        long endSize = zipLong(BitConverter.ToUInt64(end, 4));
        if (endSize < 44) throw fault("INVALID_ARCHIVE", "Short ZIP64 end record.");
        zipRange(endAt, 12, footerAt - 20);
        zipRange(endAt + 12, endSize, footerAt - 20);
        if (endSize != footerAt - 20 - endAt - 12) throw fault("INVALID_ARCHIVE", "ZIP64 end placement mismatch.");
        if (BitConverter.ToUInt32(end, 16) != 0 || BitConverter.ToUInt32(end, 20) != 0) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Split ZIP64 directory is unsupported.");
        count = zipLong(BitConverter.ToUInt64(end, 32));
        if (zipLong(BitConverter.ToUInt64(end, 24)) != count) throw fault("INVALID_ARCHIVE", "ZIP64 counts disagree.");
        cdLength = zipLong(BitConverter.ToUInt64(end, 40));
        cdOffset = zipLong(BitConverter.ToUInt64(end, 48));
        metadataAt = endAt;
        if (classicCount != UInt16.MaxValue && classicCount != count || diskCount != UInt16.MaxValue && diskCount != count
            || classicLength != UInt32.MaxValue && classicLength != cdLength || classicOffset != UInt32.MaxValue && classicOffset != cdOffset)
            throw fault("INVALID_ARCHIVE", "Classic and ZIP64 footer disagree.");
    }
    else if (diskCount != classicCount) throw fault("INVALID_ARCHIVE", "Directory counts disagree.");
    zipRange(cdOffset, cdLength, metadataAt);
    long cdEnd = cdOffset + cdLength;
    if (count > cdLength / 46) throw fault("INVALID_ARCHIVE", "Entry count cannot fit directory span.");
    if (count > Int32.MaxValue) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Entry count exceeds Int32 collection representation.");
    if (count > entryCountLimit) throw fault("ARCHIVE_LIMIT", "Entry count exceeds caller budget.");
    var ranges = new System.Collections.Generic.List<(long Start, long End)>();
    s.Position = cdOffset;
    long expanded = 0;
    var seenNames = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    for (int n = 0; n < count; n++)
    {
        var header = zipRead(s, 46, cdEnd);
        if (BitConverter.ToUInt32(header, 0) != 0x02014b50) throw fault("INVALID_ARCHIVE", "Invalid central entry.");
        ushort flags = BitConverter.ToUInt16(header, 8), method = BitConverter.ToUInt16(header, 10);
        uint crc = BitConverter.ToUInt32(header, 16), c32 = BitConverter.ToUInt32(header, 20), l32 = BitConverter.ToUInt32(header, 24), external = BitConverter.ToUInt32(header, 38), o32 = BitConverter.ToUInt32(header, 42);
        int nameLength = BitConverter.ToUInt16(header, 28), extra = BitConverter.ToUInt16(header, 30), comment = BitConverter.ToUInt16(header, 32);
        // APPNOTE 4.4.4: bits 1 and 2 describe Deflate compression choices.
        if ((flags & ~0x80e) != 0 || method != 0 && method != 8) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Encryption or unsupported entry compression.");
        if (nameLength < 1) throw fault("INVALID_ARCHIVE", "Empty entry name.");
        var nameBytes = zipRead(s, nameLength, cdEnd);
        var centralExtra = zipRead(s, extra, cdEnd);
        var values = zipExtra(centralExtra, l32, c32, o32, BitConverter.ToUInt16(header, 34), false);
        long length = values.Length, compressed = values.Compressed, offset = values.Offset;
        if (values.Disk != 0) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Split entry is unsupported.");
        var commentBytes = zipRead(s, comment, cdEnd);
        unicodeExtra(centralExtra, 0x6375, commentBytes);
        long nextCentral = s.Position;
        if (length > entryBytesLimit) throw fault("ARCHIVE_LIMIT", "Entry exceeds caller budget.");
        if (length > long.MaxValue - expanded) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Expanded total exceeds Int64 representation.");
        expanded += length;
        if (expanded > totalBytesLimit) throw fault("ARCHIVE_LIMIT", "Expanded total exceeds caller budget.");
        string name = entryName(nameBytes, centralExtra, flags);
        bool directory = name.EndsWith("/", StringComparison.Ordinal);
        int unixType = (int)((external >> 16) & 0xf000);
        if (unixType != 0 && unixType != 0x8000 && unixType != 0x4000 || directory && length != 0) throw fault("UNSUPPORTED_ARCHIVE_FEATURE", "Special file or nonempty directory.");
        ushort dosTime = BitConverter.ToUInt16(header, 12), dosDate = BitConverter.ToUInt16(header, 14);
        DateTime timestamp;
        try { timestamp = new DateTime(1980 + (dosDate >> 9), (dosDate >> 5) & 15, dosDate & 31, dosTime >> 11, (dosTime >> 5) & 63, (dosTime & 31) * 2, DateTimeKind.Unspecified); }
        catch (ArgumentOutOfRangeException) { throw fault("INVALID_ARCHIVE", "Invalid entry timestamp."); }
        try { safeName(name, directory); }
        catch (Exception e)
        {
            if (e.Data["Ferry.v1.Code"] as string == "INVALID_REQUEST") throw fault("INVALID_ARCHIVE", "The archive was refused because entry " + (n + 1) + " of " + count + " is unsafe. " + e.Message);
            throw;
        }
        // Exact duplicate names make entry identity ambiguous; refuse the archive, not the request.
        if (!seenNames.Add(name)) throw fault("INVALID_ARCHIVE", "The archive was refused because entry " + (n + 1) + " of " + count + " repeats the name " + quoted(name) + ".");
        zipRange(offset, 30, cdOffset);
        s.Position = offset;
        var local = zipRead(s, 30, cdOffset);
        if (BitConverter.ToUInt32(local, 0) != 0x04034b50 || BitConverter.ToUInt16(local, 6) != flags || BitConverter.ToUInt16(local, 8) != method || BitConverter.ToUInt16(local, 10) != dosTime || BitConverter.ToUInt16(local, 12) != dosDate)
            throw fault("INVALID_ARCHIVE", "Local header disagrees with directory.");
        var localName = zipRead(s, BitConverter.ToUInt16(local, 26), cdOffset);
        if (!localName.SequenceEqual(nameBytes)) throw fault("INVALID_ARCHIVE", "Local entry name disagrees.");
        uint lc = BitConverter.ToUInt32(local, 18), ll = BitConverter.ToUInt32(local, 22);
        var localExtra = zipRead(s, BitConverter.ToUInt16(local, 28), cdOffset);
        var lv = zipExtra(localExtra, ll, lc, 0, 0, true);
        var localUnicode = unicodeExtra(localExtra, 0x7075, localName);
        if (localUnicode != null && localUnicode != name) throw fault("INVALID_ARCHIVE", "Local Unicode name disagrees with directory.");
        if ((flags & 8) == 0 && (lv.Length != length || lv.Compressed != compressed || BitConverter.ToUInt32(local, 14) != crc)) throw fault("INTEGRITY", "Local entry sizes or CRC disagree.");
        if ((flags & 8) != 0 && (lv.Length != 0 && lv.Length != length || lv.Compressed != 0 && lv.Compressed != compressed || BitConverter.ToUInt32(local, 14) != 0 && BitConverter.ToUInt32(local, 14) != crc))
            throw fault("INTEGRITY", "Local descriptor placeholders conflict with central metadata.");
        zipRange(s.Position, compressed, cdOffset);
        s.Position += compressed;
        if ((flags & 8) != 0)
        {
            bool wide = ll == UInt32.MaxValue || lc == UInt32.MaxValue || l32 == UInt32.MaxValue || c32 == UInt32.MaxValue;
            long descriptorAt = s.Position;
            int body = wide ? 20 : 12;
            bool match(bool signature)
            {
                long at = descriptorAt + (signature ? 4 : 0);
                if (at > cdOffset || body > cdOffset - at) return false;
                s.Position = at;
                var dd = zipRead(s, body, cdOffset);
                return BitConverter.ToUInt32(dd, 0) == crc && (wide
                    ? BitConverter.ToUInt64(dd, 4) == (ulong)compressed && BitConverter.ToUInt64(dd, 12) == (ulong)length
                    : BitConverter.ToUInt32(dd, 4) == compressed && BitConverter.ToUInt32(dd, 8) == length);
            }
            bool unsigned = match(false), signed = false;
            if (cdOffset - descriptorAt >= 4)
            {
                s.Position = descriptorAt;
                var sig = zipRead(s, 4, cdOffset);
                if (BitConverter.ToUInt32(sig, 0) == 0x08074b50) signed = match(true);
            }
            if (unsigned == signed) throw fault("INVALID_ARCHIVE", "Missing or ambiguous data descriptor.");
            s.Position = descriptorAt + body + (signed ? 4 : 0);
        }
        ranges.Add((offset, s.Position));
        s.Position = nextCentral;
        rows.Add(new Newtonsoft.Json.Linq.JObject { ["entryIndex"] = n, ["name"] = name, ["directory"] = directory, ["byteLength"] = length, ["crc"] = (long)crc, ["compressedLength"] = compressed,
            ["timestamp"] = timestamp.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) });
    }
    if (s.Position != cdEnd) throw fault("INVALID_ARCHIVE", "Directory length mismatch.");
    long previous = 0;
    foreach (var entryExtent in ranges.OrderBy(x => x.Start))
    {
        if (entryExtent.Start < previous) throw fault("INVALID_ARCHIVE", "Entry ranges overlap.");
        previous = entryExtent.End;
    }
    names(tree(rows), false);
    return rows;
}
Newtonsoft.Json.Linq.JArray indexZip(Ice.Customization.Sandbox.FilePath path)
{
    Newtonsoft.Json.Linq.JArray result = null;
    owned(() => native.File.OpenRead(path), input => result = indexZipStream((System.IO.Stream)input));
    return result;
}

System.IO.Compression.ZipArchive zipReader(System.IO.Stream stream)
{
    // Some native runtimes search for the last footer signature even inside a
    // valid comment. Keep this reader limitation distinct from a bad
    // archive, and allow runtimes that can read the same bytes to proceed.
    bool footerLikeComment = false;
    long originalPosition = stream.Position;
    var readerFooter = io.ReadRange(stream, Math.Max(0, stream.Length - 65557), (int)Math.Min(stream.Length, 65557), 65557);
    for (int at = readerFooter.Length - 22; at >= 0; at--)
        if (BitConverter.ToUInt32(readerFooter, at) == 0x06054b50 && at + 22 + BitConverter.ToUInt16(readerFooter, at + 20) == readerFooter.Length)
        {
            for (int commentAt = at + 22; commentAt <= readerFooter.Length - 4; commentAt++)
                if (BitConverter.ToUInt32(readerFooter, commentAt) == 0x06054b50) { footerLikeComment = true; break; }
            break;
        }
    stream.Position = originalPosition;
    try { return new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read, false); }
    catch (System.IO.InvalidDataException e)
    {
        throw fault(footerLikeComment || e.Message.IndexOf("Split or spanned", StringComparison.OrdinalIgnoreCase) >= 0 ? "UNSUPPORTED_ARCHIVE_FEATURE" : "INVALID_ARCHIVE",
            "Native ZIP reader rejected validated metadata" + (footerLikeComment ? " with a footer-like comment" : "") + ": " + e.Message);
    }
}
(long Length, string Hash, uint Crc) copyEntry(System.IO.Stream input, System.IO.Stream output, long ceiling, Action entryProgress, Action<long> progress = null)
{
    var buffer = new byte[65536];
    long length = 0;
    uint crc = 0xffffffff;
    using (var h = System.Security.Cryptography.SHA256.Create())
    {
        for (;;)
        {
            entryProgress();
            int got = input.Read(buffer, 0, buffer.Length);
            if (got == 0) break;
            length = checked(length + got);
            if (length > ceiling) throw fault("ARCHIVE_LIMIT", "Decompressed entry exceeds limit.");
            for (int i = 0; i < got; i++) crc = crcTable[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
            h.TransformBlock(buffer, 0, got, null, 0);
            if (output != null) output.Write(buffer, 0, got);
            progress?.Invoke(length);
        }
        h.TransformFinalBlock(new byte[0], 0, 0);
        return (length, BitConverter.ToString(h.Hash).Replace("-", "").ToLowerInvariant(), ~crc);
    }
}
Newtonsoft.Json.Linq.JObject extractFromZip(System.IO.Compression.ZipArchive zip, Newtonsoft.Json.Linq.JObject expected, Ice.Customization.Sandbox.FilePath output, Action entryProgress)
{
    var entry = indexedEntry(zip, expected);
    if (entry == null || entry.Length != expected.Value<long>("byteLength")) throw fault("INTEGRITY", "Entry metadata mismatch.");
    Newtonsoft.Json.Linq.JObject result = null;
    owned(() => entry.Open(), input => owned(() => native.File.Open(output, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None), o =>
    {
        var facts = copyEntry((System.IO.Stream)input, (System.IO.Stream)o, Math.Min(entryBytesLimit, expected.Value<long>("byteLength")), entryProgress);
        if (facts.Length != expected.Value<long>("byteLength") || facts.Crc != (uint)expected.Value<long>("crc")) throw fault("INTEGRITY", "Entry CRC or length mismatch.");
        ((System.IO.Stream)o).Flush();
        result = new Newtonsoft.Json.Linq.JObject { ["byteLength"] = facts.Length, ["sha256"] = facts.Hash };
    }));
    return result;
}
Newtonsoft.Json.Linq.JObject extractEntry(Ice.Customization.Sandbox.FilePath archive, Newtonsoft.Json.Linq.JObject expected, Ice.Customization.Sandbox.FilePath output, Action entryProgress)
{
    Newtonsoft.Json.Linq.JObject result = null;
    owned(() => native.File.OpenRead(archive), r => owned(() => zipReader((System.IO.Stream)r), z => { result = extractFromZip((System.IO.Compression.ZipArchive)z, expected, output, entryProgress); }));
    return result;
}
Newtonsoft.Json.Linq.JArray buildZip(Ice.Customization.Sandbox.FilePath output, Newtonsoft.Json.Linq.JArray manifest, Func<string, Ice.Customization.Sandbox.FilePath> content, Action entryProgress)
{
    names(manifest);
    long total = 0;
    owned(() => native.File.Open(output, System.IO.FileMode.CreateNew, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None), s => owned(() => new System.IO.Compression.ZipArchive((System.IO.Stream)s, System.IO.Compression.ZipArchiveMode.Create, true), z =>
    {
        foreach (Newtonsoft.Json.Linq.JObject item in manifest.OrderBy(r => r.Value<string>("name"), StringComparer.Ordinal))
        {
            entryProgress();
            var e = ((System.IO.Compression.ZipArchive)z).CreateEntry(item.Value<string>("name"), compressionLevel);
            e.LastWriteTime = item["timestamp"] == null ? new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero) : DateTimeOffset.Parse(item.Value<string>("timestamp"), System.Globalization.CultureInfo.InvariantCulture);
            if (!item.Value<bool>("directory"))
                owned(() => native.File.OpenRead(content(item.Value<string>("content"))), input => owned(() => e.Open(), writer =>
                {
                    var result = copyEntry((System.IO.Stream)input, (System.IO.Stream)writer, entryBytesLimit, entryProgress);
                    if (result.Length != item.Value<long>("byteLength") || result.Hash != item.Value<string>("sha256")) throw fault("INTEGRITY", "Build input changed.");
                    total = checked(total + result.Length);
                    if (total > totalBytesLimit) throw fault("ARCHIVE_LIMIT", "Total output exceeds limits.");
                }));
            if (((System.IO.Stream)s).Length > archiveBytesLimit) throw fault("ARCHIVE_LIMIT", "Archive output exceeds limits.");
        }
    }));
    var expectedByName = manifest.Cast<Newtonsoft.Json.Linq.JObject>().ToDictionary(e => e.Value<string>("name"), StringComparer.Ordinal);
    var index = indexZip(output);
    if (index.Count != manifest.Count) throw fault("INTEGRITY", "Output manifest count mismatch.");
    owned(() => native.File.OpenRead(output), s => owned(() => zipReader((System.IO.Stream)s), z =>
    {
        foreach (Newtonsoft.Json.Linq.JObject row in index)
        {
            Newtonsoft.Json.Linq.JObject expected;
            expectedByName.TryGetValue(row.Value<string>("name"), out expected);
            if (expected == null || row.Value<bool>("directory") != expected.Value<bool>("directory") || row.Value<long>("byteLength") != (expected.Value<long?>("byteLength") ?? 0)) throw fault("INTEGRITY", "Output manifest mismatch.");
            var entry = indexedEntry((System.IO.Compression.ZipArchive)z, row);
            owned(() => entry.Open(), input =>
            {
                var verified = copyEntry((System.IO.Stream)input, null, Math.Min(entryBytesLimit, row.Value<long>("byteLength")), entryProgress);
                if (verified.Crc != (uint)row.Value<long>("crc") || verified.Length != row.Value<long>("byteLength") || !row.Value<bool>("directory") && verified.Hash != expected.Value<string>("sha256"))
                    throw fault("INTEGRITY", "Closed archive verification failed.");
                row["sha256"] = verified.Hash;
                row["timestamp"] = entry.LastWriteTime.ToString("o");
            });
        }
    }));
    return index;
}
Newtonsoft.Json.Linq.JArray tree(Newtonsoft.Json.Linq.JArray index)
{
    var values = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject>(StringComparer.Ordinal);
    foreach (Newtonsoft.Json.Linq.JObject entry in index) values.Add(entry.Value<string>("name"), (Newtonsoft.Json.Linq.JObject)entry.DeepClone());
    foreach (var entry in index)
    {
        string name = entry.Value<string>("name").TrimEnd('/');
        while (name.Contains('/'))
        {
            name = name.Substring(0, name.LastIndexOf('/'));
            string path = name + "/";
            if (!values.ContainsKey(path)) { values[path] = new Newtonsoft.Json.Linq.JObject { ["name"] = path, ["directory"] = true, ["implicit"] = true, ["byteLength"] = 0 }; }
        }
    }
    return new Newtonsoft.Json.Linq.JArray(values.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value));
}

void verifyEntries(Ice.Customization.Sandbox.FilePath archive, Newtonsoft.Json.Linq.JArray index, Action entryProgress)
{
    owned(() => native.File.OpenRead(archive), input => owned(() => zipReader((System.IO.Stream)input), zipResource =>
    {
        var zip = (System.IO.Compression.ZipArchive)zipResource;
        foreach (Newtonsoft.Json.Linq.JObject row in index)
        {
            var entry = indexedEntry(zip, row);
            if (entry == null) throw fault("INTEGRITY", "Missing archive entry.");
            owned(() => entry.Open(), stream =>
            {
                var verified = copyEntry((System.IO.Stream)stream, null, row.Value<long>("byteLength"), entryProgress);
                if (verified.Length != row.Value<long>("byteLength") || verified.Crc != (uint)row.Value<long>("crc")) throw fault("INTEGRITY", "Archive entry verification failed.");
                row["sha256"] = verified.Hash;
            });
        }
    }));
}
