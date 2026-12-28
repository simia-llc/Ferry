// Pure scanner shared by the two native adapters. No reflection or culture-sensitive matching.
__CONTENT_FOLD__
Func<string, string> contentFold = text =>
{
    var result = new System.Text.StringBuilder(text.Length);
    for (int index = 0; index < text.Length; index++)
    {
        int point = text[index];
        if (
            Char.IsHighSurrogate(text[index])
            && index + 1 < text.Length
            && Char.IsLowSurrogate(text[index + 1])
        )
            point = Char.ConvertToUtf32(text[index], text[++index]);
        int mapped;
        if (contentFoldMap.TryGetValue(point, out mapped))
            point = mapped;
        if (point > 65535)
            result.Append(Char.ConvertFromUtf32(point));
        else
            result.Append((char)point);
    }
    return result.ToString();
};
Action<Newtonsoft.Json.Linq.JObject, string, int> contentPosition = (result, text, offset) =>
{
    int line = 1,
        column = 1;
    for (int index = 0; index < offset; index++)
    {
        char c = text[index];
        if (c == '\r')
        {
            line++;
            column = 1;
            if (index + 1 < offset && text[index + 1] == '\n')
                index++;
        }
        else if (c == '\n')
        {
            line++;
            column = 1;
        }
        else
            column++;
    }
    result["offset"] = offset;
    result["line"] = line;
    result["column"] = column;
    result["coordinateUnits"] = "UTF-16 code units; offset zero-based; line/column one-based";
};
Func<string, Newtonsoft.Json.Linq.JArray> contentTokens = text =>
{
    var tokens = new Newtonsoft.Json.Linq.JArray();
    int index = 0;
    while (index < text.Length)
    {
        int start = index;
        char c = text[index];
        if (Char.IsWhiteSpace(c) || c == '\uFEFF')
        {
            index++;
            continue;
        }
        if (c == '#')
            throw ferryError(
                "UNSUPPORTED_REPRESENTATION",
                "Preprocessor directives require compilation context"
            );
        if (c == '/' && index + 1 < text.Length && text[index + 1] == '/')
        {
            index += 2;
            while (index < text.Length && text[index] != '\r' && text[index] != '\n')
                index++;
            continue;
        }
        if (c == '/' && index + 1 < text.Length && text[index + 1] == '*')
        {
            int end = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
            if (end < 0)
                throw ferryError("CONTENT_ERROR", "Unterminated source comment");
            index = end + 2;
            continue;
        }
        if (
            c == '$'
                && index + 1 < text.Length
                && (text[index + 1] == '$' || text[index + 1] == '"' || text[index + 1] == '@')
            || c == '@' && index + 1 < text.Length && text[index + 1] == '$'
            || c == '"' && index + 2 < text.Length && text[index + 1] == '"' && text[index + 2] == '"'
        )
            throw ferryError(
                "UNSUPPORTED_REPRESENTATION",
                "Interpolated/raw strings require a wider C# parser"
            );
        bool verbatim = c == '@' && index + 1 < text.Length && text[index + 1] == '"';
        if (verbatim || c == '"' || c == '\'')
        {
            char quote = verbatim ? '"' : c;
            index += verbatim ? 2 : 1;
            var value = new System.Text.StringBuilder();
            bool closed = false;
            while (index < text.Length)
            {
                char ch = text[index++];
                if (ch == quote)
                {
                    if (verbatim && index < text.Length && text[index] == '"')
                    {
                        value.Append('"');
                        index++;
                        continue;
                    }
                    closed = true;
                    break;
                }
                if (!verbatim && ch == '\\')
                {
                    if (index == text.Length)
                        throw ferryError("CONTENT_ERROR", "Unterminated source string");
                    ch = text[index++];
                    string escapes = "0abfnrtv'\"\\",
                        replacements = "\0\a\b\f\n\r\t\v'\"\\";
                    int escape = escapes.IndexOf(ch);
                    if (escape >= 0)
                        ch = replacements[escape];
                    else if (ch == 'u' || ch == 'U' || ch == 'x')
                    {
                        int wanted = ch == 'u' ? 4
                            : ch == 'U' ? 8
                            : 4,
                            digits = 0;
                        long codepoint = 0;
                        while (digits < wanted && index < text.Length && Uri.IsHexDigit(text[index]))
                        {
                            char digit = text[index++];
                            codepoint = checked(
                                codepoint * 16
                                + (digit <= '9' ? digit - '0' : Char.ToLowerInvariant(digit) - 'a' + 10)
                            );
                            digits++;
                        }
                        if (digits == 0 || ch != 'x' && digits != wanted || codepoint > 0x10ffff)
                            throw ferryError("CONTENT_ERROR", "Invalid C# string escape");
                        if (codepoint <= 65535)
                            value.Append((char)codepoint);
                        else
                            value.Append(Char.ConvertFromUtf32((int)codepoint));
                        continue;
                    }
                    else
                        throw ferryError("CONTENT_ERROR", "Unsupported C# string escape");
                }
                value.Append(ch);
            }
            if (!closed)
                throw ferryError("CONTENT_ERROR", "Unterminated source string");
            tokens.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["kind"] = quote == '"' ? "string" : "character",
                    ["value"] = value.ToString(),
                    ["offset"] = start,
                    ["length"] = index - start,
                }
            );
            continue;
        }
        int identifierStart = index;
        if (c == '@' && index + 1 < text.Length)
            identifierStart++;
        char head = text[identifierStart];
        bool identifier = head == '_' || head >= 'A' && head <= 'Z' || head >= 'a' && head <= 'z';
        if (identifier)
        {
            index = identifierStart + 1;
            while (
                index < text.Length
                && (
                    text[index] == '_'
                    || text[index] >= 'A' && text[index] <= 'Z'
                    || text[index] >= 'a' && text[index] <= 'z'
                    || text[index] >= '0' && text[index] <= '9'
                )
            )
                index++;
            tokens.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["kind"] = "identifier",
                    ["value"] = text.Substring(identifierStart, index - identifierStart),
                    ["offset"] = start,
                }
            );
        }
        else
        {
            tokens.Add(
                new Newtonsoft.Json.Linq.JObject
                {
                    ["kind"] = "punctuation",
                    ["value"] = c.ToString(),
                    ["offset"] = index,
                }
            );
            index++;
        }
    }
    return tokens;
};
Func<Newtonsoft.Json.Linq.JObject, int, Newtonsoft.Json.Linq.JObject> contentEdge = (document, index) =>
{
    var tokens = (Newtonsoft.Json.Linq.JArray)document["tokens"];
    if (index + 5 >= tokens.Count)
        return null;
    Func<int, string> value = at => at >= 0 && at < tokens.Count ? tokens[at].Value<string>("value") : null;
    Func<int, string> kind = at => at >= 0 && at < tokens.Count ? tokens[at].Value<string>("kind") : null;
    if (
        kind(index) != "identifier"
        || value(index) != "EfxLib"
        || value(index + 1) != "."
        || kind(index + 2) != "identifier"
        || value(index + 3) != "."
        || kind(index + 4) != "identifier"
        || value(index + 5) != "("
    )
        return null;
    if (value(index - 1) == "." && !(value(index - 2) == "this" && kind(index - 2) == "identifier"))
        return null;
    string library = value(index + 2),
        function = value(index + 4),
        edgeKind = "inferred-source-call",
        reason = null;
    Newtonsoft.Json.Linq.JObject target = new Newtonsoft.Json.Linq.JObject
    {
        ["libraryId"] = library,
        ["functionId"] = function,
    };
    if (library == "CallLib" && function == "Get")
    {
        target = null;
        edgeKind = "unresolved-source-call";
        reason = "Acquired Call delegates can invoke targets not resolved by this lexical helper";
    }
    if (library == "CallLib" && new[] { "Call", "Packed", "Rest", "RestNamed" }.Contains(function))
    {
        if (
            kind(index + 6) == "string"
            && value(index + 7) == ","
            && kind(index + 8) == "string"
            && (value(index + 9) == "," || value(index + 9) == ")")
        )
            target = new Newtonsoft.Json.Linq.JObject
            {
                ["libraryId"] = value(index + 6),
                ["functionId"] = value(index + 8),
            };
        else
        {
            target = null;
            edgeKind = "unresolved-source-call";
            reason = "Target arguments are not two standalone string literals";
        }
    }
    var edge = new Newtonsoft.Json.Linq.JObject
    {
        ["kind"] = edgeKind,
        ["from"] = document["identity"].DeepClone(),
        ["to"] = target,
        ["method"] = "csharp-lexical-efxlib/1",
        ["representation"] = document["representation"],
        ["provenance"] = document["provenance"]?.DeepClone(),
    };
    if (document.Value<string>("representation") == "code")
        edge.Remove("representation");
    if (reason != null)
        edge["reason"] = reason;
    if (document["path"] != null)
        edge["path"] = document["path"];
    contentPosition(edge, document.Value<string>("text"), tokens[index].Value<int>("offset"));
    return edge;
};
