using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ParserCore;

// Path normalization, resolution, leaf collection and type inference.
public sealed partial class JsonParserEvaluator
{
    public static string NormalizePath(string? path)
    {
        string raw = (path ?? "").Trim();
        if (raw.Length == 0 || raw == "/" || raw == "$")
            return "/";
        if (raw.StartsWith("$.", StringComparison.Ordinal))
            raw = "/" + raw[2..];
        else if (raw.StartsWith("$[", StringComparison.Ordinal))
            raw = "/" + raw[1..];
        else if (raw.StartsWith('$'))
            raw = "/" + raw[1..];
        if (!raw.Contains('/') && raw.Contains('.'))
            raw = "/" + raw.Replace('.', '/');
        if (!raw.StartsWith('/'))
            raw = "/" + raw;
        while (raw.Length > 1 && raw.EndsWith('/'))
            raw = raw[..^1];
        return raw;
    }

    internal static string[] ParseSegments(string normalizedPath)
    {
        if (normalizedPath == "/" || normalizedPath.Length == 0)
            return [];
        var segments = new List<string>();
        foreach (string part in normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            int bracket = part.IndexOf('[');
            if (bracket < 0)
            {
                segments.Add(part);
                continue;
            }
            if (bracket > 0)
                segments.Add(part[..bracket]);
            int pos = bracket;
            while (pos < part.Length && part[pos] == '[')
            {
                int close = part.IndexOf(']', pos + 1);
                if (close < 0)
                {
                    segments.Add(part[pos..]);
                    break;
                }
                segments.Add(part[(pos + 1)..close]);
                pos = close + 1;
            }
        }
        return segments.ToArray();
    }

    private static bool StartsWithSegments(string[] full, string[] prefix)
    {
        if (full.Length <= prefix.Length)
            return false;
        for (int i = 0; i < prefix.Length; i++)
            if (!string.Equals(full[i], prefix[i], StringComparison.Ordinal))
                return false;
        return true;
    }

    private static string CombinePath(string basePath, string relativePath)
    {
        if (relativePath.Length == 0)
            return basePath;
        string prefix = basePath == "/" ? "" : basePath;
        return prefix + "/" + relativePath;
    }

    private static bool TryResolvePath(JsonElement start, string path, out JsonElement result, out string matchedPath)
    {
        string remaining = path.Trim();
        if (remaining.StartsWith('/'))
            remaining = remaining[1..];
        if (remaining.Length == 0)
        {
            result = start;
            matchedPath = "";
            return true;
        }
        return TryResolvePathCore(start, remaining, out result, out matchedPath);
    }

    private static bool TryResolvePathCore(JsonElement current, string remaining, out JsonElement result, out string matchedPath)
    {
        result = default;
        matchedPath = "";
        if (remaining.Length == 0)
        {
            result = current;
            return true;
        }

        if (current.ValueKind == JsonValueKind.Object)
        {
            // Direct match first: supports literal keys containing '/' such as Azure URL claims.
            if (current.TryGetProperty(remaining, out var exact))
            {
                result = exact;
                matchedPath = remaining;
                return true;
            }
            string unescapedFull = remaining.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (unescapedFull != remaining && current.TryGetProperty(unescapedFull, out var exactUnescaped))
            {
                result = exactUnescaped;
                matchedPath = unescapedFull;
                return true;
            }

            int slash = remaining.IndexOf('/');
            string head = slash < 0 ? remaining : remaining[..slash];
            string tail = slash < 0 ? "" : remaining[(slash + 1)..];

            // Handle inline array subscript like items[0].
            int bracket = head.IndexOf('[');
            if (bracket > 0 && head.EndsWith(']'))
            {
                string propName = head[..bracket];
                string restHead = head[bracket..];
                if (current.TryGetProperty(propName, out var arrChild))
                {
                    string nextRemaining = restHead + (tail.Length > 0 ? "/" + tail : "");
                    if (TryResolvePathCore(arrChild, nextRemaining, out result, out string subMatched))
                    {
                        matchedPath = subMatched.Length == 0 ? propName : propName + "/" + subMatched;
                        return true;
                    }
                }
            }

            string unescapedHead = head.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (current.TryGetProperty(unescapedHead, out var child))
            {
                if (TryResolvePathCore(child, tail, out result, out string subMatched))
                {
                    matchedPath = subMatched.Length == 0 ? unescapedHead : unescapedHead + "/" + subMatched;
                    return true;
                }
            }

            // Fallback: match nested objects whose property key itself contains '/'.
            foreach (var prop in current.EnumerateObject())
            {
                if (prop.Name.Contains('/', StringComparison.Ordinal) &&
                    remaining.StartsWith(prop.Name + "/", StringComparison.Ordinal))
                {
                    string afterProp = remaining[(prop.Name.Length + 1)..];
                    if (TryResolvePathCore(prop.Value, afterProp, out result, out string subMatched))
                    {
                        matchedPath = subMatched.Length == 0 ? prop.Name : prop.Name + "/" + subMatched;
                        return true;
                    }
                }
            }
            return false;
        }

        if (current.ValueKind == JsonValueKind.Array)
        {
            string idxText;
            string tail;
            if (remaining.StartsWith('['))
            {
                int close = remaining.IndexOf(']');
                if (close <= 1)
                    return false;
                idxText = remaining[1..close];
                tail = remaining[(close + 1)..];
                if (tail.StartsWith('/'))
                    tail = tail[1..];
            }
            else
            {
                int slash = remaining.IndexOf('/');
                idxText = slash < 0 ? remaining : remaining[..slash];
                tail = slash < 0 ? "" : remaining[(slash + 1)..];
            }
            if (!int.TryParse(idxText, NumberStyles.None, CultureInfo.InvariantCulture, out int idx) ||
                idx < 0 || idx >= current.GetArrayLength())
                return false;
            if (TryResolvePathCore(current[idx], tail, out result, out string subMatched))
            {
                matchedPath = subMatched.Length == 0 ? idxText : idxText + "/" + subMatched;
                return true;
            }
            return false;
        }

        return false;
    }

    private static bool TryResolve(JsonElement start, string[] segments, out JsonElement result)
    {
        result = start;
        foreach (string segment in segments)
        {
            if (result.ValueKind == JsonValueKind.Object)
            {
                if (!result.TryGetProperty(segment, out result))
                    return false;
            }
            else if (result.ValueKind == JsonValueKind.Array)
            {
                if (!int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out int idx) ||
                    idx < 0 || idx >= result.GetArrayLength())
                    return false;
                result = result[idx];
            }
            else
                return false;
        }
        return true;
    }

    private static string? ExtractValue(JsonElement element, bool isArray) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.Array => isArray || element.EnumerateArray().All(e => e.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            ? string.Join(",", element.EnumerateArray().Select(e => ExtractValue(e, false) ?? ""))
            : element.GetRawText(),
        _ => element.GetRawText()
    };

    private static void CollectLeaves(JsonElement element, string relativePath, string absolutePath,
        Dictionary<string, (int Index, int Length)> spans, List<JsonLeaf> leaves, CancellationToken cancellation)
    {
        if (leaves.Count >= MaxLeaves)
            return;
        cancellation.ThrowIfCancellationRequested();
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    string nextRel = relativePath.Length == 0 ? "/" + property.Name : relativePath + "/" + property.Name;
                    string nextAbs = absolutePath == "/" ? "/" + property.Name : absolutePath + "/" + property.Name;
                    CollectLeaves(property.Value, nextRel, nextAbs, spans, leaves, cancellation);
                }
                break;
            case JsonValueKind.Array:
                if (element.GetArrayLength() == 0)
                    return;
                if (element.EnumerateArray().All(e => e.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
                {
                    string joined = ExtractValue(element, true) ?? "";
                    var span = spans.TryGetValue(absolutePath, out var loc) ? loc : (Index: -1, Length: 0);
                    leaves.Add(new(relativePath.Length == 0 ? "/" : relativePath, joined, "String", span.Index, span.Length));
                }
                else
                {
                    int idx = 0;
                    foreach (var item in element.EnumerateArray())
                    {
                        if (leaves.Count >= MaxLeaves)
                            break;
                        string nextRel = relativePath.Length == 0 ? "/" + idx : relativePath + "/" + idx;
                        string nextAbs = absolutePath == "/" ? "/" + idx : absolutePath + "/" + idx;
                        CollectLeaves(item, nextRel, nextAbs, spans, leaves, cancellation);
                        idx++;
                    }
                }
                break;
            default:
                string value = ExtractValue(element, false) ?? "";
                var leafSpan = spans.TryGetValue(absolutePath, out var pos) ? pos : (Index: -1, Length: 0);
                leaves.Add(new(relativePath.Length == 0 ? "/" : relativePath, value, InferType(element, value), leafSpan.Index, leafSpan.Length));
                break;
        }
    }

    private static void CollectAdditionalData(JsonElement element, string absolutePath, string keyPath,
        HashSet<string> mappedPaths, Dictionary<string, string?> additional, CancellationToken cancellation)
    {
        if (additional.Count >= 500)
            return;
        cancellation.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in element.EnumerateObject())
            {
                string nextAbs = absolutePath == "/" ? "/" + prop.Name : absolutePath + "/" + prop.Name;
                string nextKey = keyPath.Length == 0 ? prop.Name : keyPath + "." + prop.Name;
                CollectAdditionalData(prop.Value, nextAbs, nextKey, mappedPaths, additional, cancellation);
            }
            return;
        }
        if (mappedPaths.Contains(absolutePath) || keyPath.Length == 0)
            return;
        string sanitized = Regex.Replace(keyPath, @"[^A-Za-z0-9._-]", "_", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (sanitized.Length > 0 && sanitized != "enabled")
            additional["additionaldata." + sanitized] = ExtractValue(element, false);
    }

    internal static string InferType(JsonElement element, string value)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                return "Integer";
            if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                return "Long";
            return "String";
        }
        if (value.Length > 0 && value.Count(c => c == '.') == 3 &&
            IPAddress.TryParse(value, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            return "IPAddress";
        return "String";
    }
}
