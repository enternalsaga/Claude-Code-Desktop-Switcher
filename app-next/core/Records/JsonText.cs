using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// Edits of a record's top-level keys that leave every other byte alone (Set-JsonTopLevelString, Remove-JsonTopLevelKeys): a
/// record is never serialized again. Key names are compared with case.
/// </summary>
public static class JsonText
{
    private static readonly Regex Tokens = new("\"[^\"\\\\]*(?:\\\\.[^\"\\\\]*)*\"|[{}\\[\\],:]", RegexOptions.CultureInvariant);

    /// <summary>The text with that top-level string replaced, or null when the key is not there or its value is no string.</summary>
    public static string? SetTopLevelString(string json, string key, string value)
    {
        int depth = 0, i = 0, n = json.Length;
        while (i < n)
        {
            var c = json[i];
            if (c == '"')
            {
                var start = i++;
                while (i < n && json[i] != '"') { if (json[i] == '\\') i++; i++; }
                if (i >= n) return null;
                var name = json[(start + 1)..i];
                i++;
                if (depth != 1 || name != key) continue;
                var j = i;
                while (j < n && char.IsWhiteSpace(json[j])) j++;
                if (j >= n || json[j] != ':') continue;
                j++;
                while (j < n && char.IsWhiteSpace(json[j])) j++;
                if (j >= n || json[j] != '"') return null;
                var k = j + 1;
                while (k < n && json[k] != '"') { if (json[k] == '\\') k++; k++; }
                return k >= n ? null : json[..j] + Quote(value) + json[(k + 1)..];
            }
            if (c is '{' or '[') depth++;
            else if (c is '}' or ']') depth--;
            i++;
        }
        return null;
    }

    /// <summary>The text without those top-level keys, their values and one comma each.</summary>
    public static string RemoveTopLevelKeys(string json, params string[] keys)
    {
        if (!keys.Any(k => json.Contains('"' + k + '"', StringComparison.Ordinal))) return json;
        var tokens = Tokens.Matches(json);
        var depth = 0;
        var found = new Stack<(int Start, int End)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i].Value;
            if (t is "{" or "[") depth++;
            else if (t is "}" or "]") depth--;
            else if (depth == 1 && t[0] == '"' && i + 1 < tokens.Count && tokens[i + 1].Value == ":" && keys.Contains(t[1..^1], StringComparer.Ordinal))
            {
                var nest = 0;
                int j;
                for (j = i + 2; j < tokens.Count; j++)
                {
                    var v = tokens[j].Value;
                    if (v is "{" or "[") nest++;
                    else if (v is "}" or "]") { if (nest == 0) break; nest--; }
                    else if (v == "," && nest == 0) break;
                }
                if (j >= tokens.Count) return json; // cut off: nothing is touched
                var end = tokens[j].Index;
                while (char.IsWhiteSpace(json[end - 1])) end--;
                found.Push((tokens[i].Index, end));
                i = j - 1;
            }
        }
        // last first, so the places found before stay where they are
        while (found.Count > 0)
        {
            var (start, end) = found.Pop();
            var next = end;
            while (char.IsWhiteSpace(json[next])) next++;
            if (json[next] == ',')
            {
                end = next + 1;
                while (char.IsWhiteSpace(json[end])) end++;
            }
            else
            {
                var previous = start - 1;
                while (char.IsWhiteSpace(json[previous])) previous--;
                if (json[previous] == ',') start = previous;
            }
            json = json.Remove(start, end - start);
        }
        return json;
    }

    /// <summary>A JSON string written as Windows PowerShell's ConvertTo-Json writes it, so both apps produce the same bytes.</summary>
    public static string Quote(string value)
    {
        var text = new StringBuilder("\"", value.Length + 2);
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default:
                    if (c < ' ' || c is '\'' or '<' or '>' or '&' or (char)0x85 or (char)0x2028 or (char)0x2029)
                        text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else text.Append(c);
                    break;
            }
        }
        return text.Append('"').ToString();
    }
}
