using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace ParserCore;

public sealed record StructuredTokenDefinition(int Index, string Name, string Selector, string Type, string Format, bool IsArray = false);
public sealed record StructuredLeaf(string Selector, string Value, string SuggestedType, int ValueIndex, int ValueLength);
public sealed record StructuredExtractedToken(int Index, string Name, string Selector, bool Found, string? Value, int ValueIndex, int ValueLength);
public sealed record StructuredEventResult(int EventIndex, string Route, IReadOnlyList<StructuredExtractedToken> Tokens,
    IReadOnlyDictionary<string, string?> AdditionalData);
public sealed record StructuredEvaluationResult(bool Success, string Status, IReadOnlyList<StructuredEventResult> Events, string? Error = null);

/// <summary>Shared helpers for non-regex connector parser parser families.</summary>
public static class StructuredParserHelpers
{
    public const int MaxInputLength = 4 * 1024 * 1024;
    public const int MaxEventsPerDocument = 5000;
    public const int MaxLeaves = 2000;

    internal static string? DescribeDuplicateTokens(IEnumerable<(int Index, string Name)> tokens)
    {
        var groups = tokens
            .Where(t => !string.IsNullOrWhiteSpace(t.Name))
            .GroupBy(t => t.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();
        if (groups.Count == 0)
            return null;
        string details = string.Join("; ", groups.Take(5).Select(g =>
            $"'{g.Key}' ({string.Join(", ", g.Select(x => $"token[{x.Index}]"))})"));
        if (groups.Count > 5)
            details += $"; +{groups.Count - 5} more";
        return $"Duplicate token name{(groups.Count == 1 ? "" : "s")}: {details}. Token names must be nonempty and unique.";
    }

    internal static readonly Dictionary<string, string> KnownFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src"] = "sourceAddress",
        ["srcip"] = "sourceAddress",
        ["sourceip"] = "sourceAddress",
        ["sourceaddress"] = "sourceAddress",
        ["clientip"] = "sourceAddress",
        ["ipaddress"] = "sourceAddress",
        ["dst"] = "destinationAddress",
        ["dstip"] = "destinationAddress",
        ["destinationip"] = "destinationAddress",
        ["destinationaddress"] = "destinationAddress",
        ["sport"] = "sourcePort",
        ["srcport"] = "sourcePort",
        ["sourceport"] = "sourcePort",
        ["dport"] = "destinationPort",
        ["dstport"] = "destinationPort",
        ["destinationport"] = "destinationPort",
        ["user"] = "sourceUserName",
        ["username"] = "sourceUserName",
        ["actor"] = "sourceUserName",
        ["account"] = "sourceUserName",
        ["action"] = "deviceAction",
        ["outcome"] = "deviceAction",
        ["result"] = "deviceAction",
        ["severity"] = "deviceSeverity",
        ["level"] = "deviceSeverity",
        ["host"] = "deviceHostName",
        ["hostname"] = "deviceHostName",
        ["computer"] = "deviceHostName",
        ["msg"] = "message",
        ["message"] = "message",
        ["name"] = "name",
        ["eventname"] = "name",
        ["id"] = "deviceEventClassId",
        ["eventid"] = "deviceEventClassId",
        ["eventtype"] = "deviceEventClassId",
        ["proto"] = "transportProtocol",
        ["protocol"] = "transportProtocol",
        ["vendor"] = "deviceVendor",
        ["product"] = "deviceProduct",
        ["timestamp"] = "deviceReceiptTime",
        ["time"] = "deviceReceiptTime",
        ["eventtime"] = "deviceReceiptTime",
        ["process"] = "sourceProcessName",
        ["processname"] = "sourceProcessName",
        ["image"] = "sourceProcessName",
        ["file"] = "fileName",
        ["filename"] = "fileName"
    };

    public static string InferType(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "String";
        if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            return "Integer";
        if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            return "Long";
        if (value.Count(c => c == '.') == 3 && IPAddress.TryParse(value, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            return "IPAddress";
        return "String";
    }

    public static string MakeTokenName(string raw, string fallback = "Field")
    {
        var parts = raw.Split(['/', '.', '@', '[', ']', '-', '_', ' ', ':', '='], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => new string(s.Where(char.IsAsciiLetterOrDigit).ToArray()))
            .Where(s => s.Length > 0)
            .Select(s => char.ToUpperInvariant(s[0]) + s[1..])
            .ToArray();
        string combined = string.Concat(parts);
        if (combined.Length == 0 || !char.IsAsciiLetter(combined[0]))
            combined = fallback + combined;
        return combined;
    }

    internal static string? DetectTimestampFormat(IReadOnlyList<string> samples)
    {
        if (samples.Count == 0)
            return null;
        string[] candidates =
        [
            "yyyy-MM-dd'T'HH:mm:ss.SSSXXX",
            "yyyy-MM-dd'T'HH:mm:ssXXX",
            "yyyy-MM-dd HH:mm:ss.SSS",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy/MM/dd HH:mm:ss",
            "MM/dd/yyyy HH:mm:ss.SSS",
            "dd/MMM/yyyy:HH:mm:ss Z"
        ];
        foreach (string format in candidates)
        {
            bool allMatch = true;
            foreach (string value in samples)
            {
                try
                {
                    _ = EventExpressions.Convert(value, "TimeStamp", format);
                }
                catch (FormatException)
                {
                    allMatch = false;
                    break;
                }
            }
            if (allMatch)
                return format;
        }
        return null;
    }

    internal static string SanitizeAdditionalKey(string key) =>
        Regex.Replace(key, @"[^A-Za-z0-9._-]", "_", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static void BuildSuggestedMappings(IReadOnlyList<(string Name, string Type, string Format, IReadOnlyList<string> Samples, string KeyHint)> items,
        PropertiesDocument doc, string defaultEventName)
    {
        var usedFields = new HashSet<string>(StringComparer.Ordinal);
        int custom = 0;
        var mappings = new List<(string Field, string Token)>();
        foreach (var item in items)
        {
            string key = new string(item.KeyHint.Where(char.IsAsciiLetterOrDigit).ToArray());
            string field = KnownFields.TryGetValue(key, out var known) ? "event." + known : "";
            if (field == "event.deviceReceiptTime" && item.Type != "TimeStamp")
                field = "";
            if (field.Length > 0 && EventMapping.Fields.TryGetValue(field, out var expected))
            {
                if (expected == "Integer" && item.Type != "Integer")
                    field = "";
                else if (expected == "IPAddress" && item.Type != "IPAddress")
                    field = "";
            }
            if (field.Length == 0 || !usedFields.Add(field))
            {
                if (++custom <= 6)
                {
                    field = "event.deviceCustomString" + custom;
                    usedFields.Add(field);
                }
                else
                    field = "";
            }
            if (field.Length > 0)
                mappings.Add((field, item.Name));
        }
        if (!mappings.Any(m => m.Field == "event.name"))
            doc.Set("event.name", EventMapping.Constant(defaultEventName));
        foreach (var (field, token) in mappings)
            doc.Set(field, token);
    }
}
