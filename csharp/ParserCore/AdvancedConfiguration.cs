using System.Globalization;
using System.Text.RegularExpressions;

namespace ParserCore;

/// <summary>Validates severity rules and processor declarations; linked processors are never executed here.</summary>
public static class AdvancedConfiguration
{
    public static readonly string[] SeverityLevels = ["veryhigh", "high", "medium", "low"];
    public static readonly string[] ProcessorTypes = ["delimited", "json", "keyvalue", "map", "ntsubparser", "regex", "standardkeyvalue", "xml"];
    private static readonly string[] BooleanFields = ["flexagent", "clearfieldafterparsing", "overrideeventmappings",
        "casesensitive", "Casesensitive", "concatenatevalues", "allowoverwrite", "trimgettertokens", "trimsettertokens"];
    public static string SeverityKey(string level) => $"severity.map.{level}.if.deviceSeverity";
    private static bool Number(string s, out long value) => long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    public static void ValidateSeverity(string rule)
    {
        if (string.IsNullOrWhiteSpace(rule))
            return;
        foreach (string item in rule.Split(',').Select(s => s.Trim()))
        {
            if (item.Length == 0)
                throw new FormatException("Empty entry in severity mapping.");
            if (!item.Contains("..", StringComparison.Ordinal))
                continue;
            string[] range = item.Split("..", StringSplitOptions.None);
            if (range.Length != 2 || !Number(range[0].Trim(), out long a) || !Number(range[1].Trim(), out long b) || a > b)
                throw new FormatException("Invalid severity range: " + item);
        }
    }

    public static bool SeverityMatches(string rule, string value)
    {
        ValidateSeverity(rule);
        if (string.IsNullOrWhiteSpace(rule))
            return false;
        foreach (string item in rule.Split(',').Select(s => s.Trim()))
        {
            if (!item.Contains("..", StringComparison.Ordinal))
            {
                if (item == value)
                    return true;
                continue;
            }
            var range = item.Split("..", StringSplitOptions.None);
            if (Number(value, out long n) && n >= long.Parse(range[0].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
                && n <= long.Parse(range[1].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))
                return true;
        }
        return false;
    }

    public static (string? Normalized, bool Ambiguous, string Summary) EvaluateSeverity(PropertiesDocument doc, string value)
    {
        string[] levels = SeverityLevels.Where(l => SeverityMatches(doc.Get(SeverityKey(l)), value)).ToArray();
        return levels.Length switch
        {
            0 => (null, false, $"Severity: no rule for '{value}'."),
            1 => (levels[0] switch
            {
                "veryhigh" => "Very-High",
                "high" => "High",
                "medium" => "Medium",
                "low" => "Low",
                _ => levels[0]
            }, false, $"Severity: {levels[0]} (deviceSeverity={value})."),
            _ => (null, true, "Severity is ambiguous: " + string.Join(", ", levels))
        };
    }

    public static string PreviewSeverity(PropertiesDocument doc, string value) => EvaluateSeverity(doc, value).Summary;

    public static bool IsProcessorKey(string key) => key == "extraprocessor.count" || key.StartsWith("extraprocessor[", StringComparison.Ordinal);
    public static int ValidateProcessors(PropertiesDocument doc)
    {
        var indices = new HashSet<int>();
        foreach (string key in doc.Values.Keys)
        {
            if (key == "extraprocessor.count")
            {
                if (!int.TryParse(doc.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out int declared) || declared < 0 || declared > 9999)
                    throw new FormatException("extraprocessor.count must be a nonnegative integer.");
                continue;
            }
            var m = Regex.Match(key, @"\Aextraprocessor\[(0|[1-9][0-9]{0,3})\]\.(.+)\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            if (!m.Success)
                throw new FormatException("Invalid extra processor property: " + key);
            indices.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        }
        int count = indices.Count;
        if (indices.Any(i => i >= count))
            throw new FormatException("Processor indices must be consecutive: 0,1,2,... without gaps.");
        for (int i = 0; i < count; i++)
        {
            string p = $"extraprocessor[{i}].";
            if (!ProcessorTypes.Contains(doc.Get(p + "type")))
                throw new FormatException(p + "type is missing or unsupported.");
            if (doc.Get(p + "type") == "ntsubparser")
            {
                if (string.IsNullOrWhiteSpace(doc.Get(p + "eventsourcefield")))
                    throw new FormatException(p + "eventsourcefield is required for ntsubparser.");
            }
            else if (string.IsNullOrWhiteSpace(doc.Get(p + "filename")))
                throw new FormatException(p + "filename is required.");
            foreach (string field in BooleanFields)
                if (doc.Values.TryGetValue(p + field, out string? v) && !bool.TryParse(v, out _))
                    throw new FormatException(p + field + " must be true or false.");
        }
        return count;
    }

    public static string Apply(string source, string severityToken, IReadOnlyDictionary<string, string> rules, string processors)
    {
        foreach (string rule in rules.Values)
            ValidateSeverity(rule);
        var extra = new PropertiesDocument(processors);
        int count = ValidateProcessors(extra);
        var doc = new PropertiesDocument(source);
        doc.Set("event.deviceSeverity", severityToken.Length == 0 ? null : severityToken);
        foreach (string level in SeverityLevels)
        {
            string rule = rules.GetValueOrDefault(level, "");
            doc.Set(SeverityKey(level), string.IsNullOrWhiteSpace(rule) ? null : rule);
        }
        // Keep comments and custom options entered in the processor editor as well.
        extra.Set("extraprocessor.count", count.ToString(CultureInfo.InvariantCulture));
        doc.RemoveWhere(key => IsProcessorKey(key) && !extra.Values.ContainsKey(key));
        doc.MergeFrom(extra);
        return doc.Source;
    }

    public static string ProcessorTemplate(string type, int index)
    {
        if (!ProcessorTypes.Contains(type))
            throw new ArgumentException("Unknown processor type.");
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), "Processor index must be nonnegative.");
        string p = $"extraprocessor[{index}].";
        if (type == "ntsubparser")
            return $"\r\n{p}type=ntsubparser\r\n{p}eventsourcefield=event.deviceCustomString6\r\n{p}eventnamefield=event.deviceCustomString6\r\n" +
                $"{p}clearfieldafterparsing=true\r\n{p}overrideeventmappings=false\r\n";
        string defaultFile = type switch
        {
            "map" => "custom/mapping.csv",
            "json" => "custom/payload.jsonparser.properties",
            "delimited" => "custom/fields.sdkfilereader.properties",
            "keyvalue" or "standardkeyvalue" => "custom/kv.keyvalueparser.properties",
            "xml" => "custom/payload.xmlparser.properties",
            "regex" => "custom/detail.sdkrfilereader.properties",
            _ => "custom/parser"
        };
        string result = $"\r\n{p}type={type}\r\n{p}filename={defaultFile}\r\n";
        if (type != "map")
            result += $"{p}field=event.message\r\n{p}flexagent=true\r\n{p}clearfieldafterparsing=false\r\n{p}overrideeventmappings=true\r\n";
        return result;
    }
}
