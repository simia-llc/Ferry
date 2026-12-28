// Only the native filename grammar of the maintained lanes is admitted.
// The normalized identity is a full GUID; possession is never an authorization grant.
string ssrsFilenameGuid(string filename)
{
    var match = System.Text.RegularExpressions.Regex.Match(filename ?? "", "\\AREPORT DATABASE: ([0-9a-fA-F]{32})\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    Guid value;
    return match.Success && Guid.TryParseExact(match.Groups[1].Value, "N", out value) && value != Guid.Empty ? value.ToString("D") : null;
}
