using System.Text.RegularExpressions;

namespace ParserCore;

public sealed record ParserInspection(string Family, bool Supported, IReadOnlyList<string> Diagnostics)
{
    public static ParserInspection Inspect(string source, string? fileName = null)
    {
        return Inspect(new PropertiesDocument(source), fileName);
    }

    /// <summary>
    /// Resolves the one case the configuration cannot decide: a parser without a family file name whose
    /// token locations are plain absolute paths (such as /Event/System/EventID) fits both JSON and XML,
    /// and inspection picks JSON. When the sample is an XML document, returns a file name that pins the
    /// XML family (same folder and stem, .xmlparser.properties) to use for inspection and evaluation;
    /// otherwise returns null and <paramref name="fileName"/> stays in effect.
    /// </summary>
    public static string? SampleFamilyHint(string source, string? fileName, string? sample)
    {
        if (!LooksLikeXmlDocument(sample))
            return null;
        string name = string.IsNullOrWhiteSpace(fileName) ? "" : Path.GetFileName(fileName).ToLowerInvariant();
        // An explicit JSON file name or a name containing "json" is a deliberate choice, not an ambiguity.
        if (name.Contains("json", StringComparison.Ordinal))
            return null;
        PropertiesDocument doc;
        try
        {
            doc = new PropertiesDocument(source);
        }
        catch (FormatException)
        {
            return null;
        }
        if (Inspect(doc, fileName).Family != "JSON")
            return null;
        string stem = name.Length == 0 ? "pasted" : Path.GetFileNameWithoutExtension(fileName!);
        string hinted = stem + ".xmlparser.properties";
        string? directory = string.IsNullOrWhiteSpace(fileName) ? null : Path.GetDirectoryName(fileName);
        hinted = string.IsNullOrEmpty(directory) ? hinted : Path.Combine(directory, hinted);
        return Inspect(doc, hinted).Family == "XML" ? hinted : null;
    }

    /// <summary>True for text that starts like an XML document or element ("&lt;?xml", "&lt;!--", "&lt;Event"), not a syslog priority such as "&lt;134&gt;".</summary>
    private static bool LooksLikeXmlDocument(string? sample)
    {
        if (string.IsNullOrEmpty(sample))
            return false;
        var text = sample.AsSpan().TrimStart().TrimStart('﻿').TrimStart();
        return text.Length >= 2 && text[0] == '<' && (char.IsLetter(text[1]) || text[1] is '?' or '!' or '_');
    }

    internal static ParserInspection Inspect(PropertiesDocument doc, string? fileName = null)
    {
        string name = string.IsNullOrWhiteSpace(fileName) ? "" : Path.GetFileName(fileName).ToLowerInvariant();
        bool regexFile = name.EndsWith(".sdkrfilereader.properties", StringComparison.Ordinal);
        bool jsonFile = name.EndsWith(".jsonparser.properties", StringComparison.Ordinal) ||
            name.EndsWith(".sdkjsonfilereader.properties", StringComparison.Ordinal);
        bool xmlFile = name.EndsWith(".xmlparser.properties", StringComparison.Ordinal) ||
            name.EndsWith(".sdkxmlfilereader.properties", StringComparison.Ordinal);
        bool xqueryFile = name.EndsWith(".xqueryparser.properties", StringComparison.Ordinal);
        bool kvFile = name.EndsWith(".sdkkeyvaluefilereader.properties", StringComparison.Ordinal) ||
            name.EndsWith(".keyvalueparser.properties", StringComparison.Ordinal);
        bool delimitedFile = name.EndsWith(".sdkfilereader.properties", StringComparison.Ordinal);
        bool dbFile = name.EndsWith(".sdkdatabase.properties", StringComparison.Ordinal) ||
            name.EndsWith(".sdkibdatabase.properties", StringComparison.Ordinal) ||
            name.EndsWith(".sdktbdatabase.properties", StringComparison.Ordinal);
        bool explicitFile = regexFile || jsonFile || xmlFile || xqueryFile || kvFile || delimitedFile || dbFile;

        bool hasRegex = doc.Values.ContainsKey("regex");
        bool hasKvKeys = doc.Values.ContainsKey("key.delimiter") || doc.Values.ContainsKey("key.value.delimiter");
        bool hasXmlKeys = doc.Values.Keys.Any(k => k.StartsWith("namespace[", StringComparison.Ordinal)) ||
            doc.Values.ContainsKey(XmlParserEvaluator.UniqueElementPathKey);
        bool hasDbKeys = doc.Values.ContainsKey("query");
        bool hasDelimitedKeys = doc.Values.ContainsKey("delimiter") || doc.Values.ContainsKey("delimited.delimiter");
        var locationValues = doc.Values
            .Where(kv => kv.Key == "trigger.node.location" ||
                Regex.IsMatch(kv.Key, @"\Atoken\[[0-9]+\]\.location\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            .Select(kv => kv.Value)
            .ToArray();
        bool hasJsonPathLocation = doc.Values.ContainsKey("trigger.node.location") ||
            locationValues.Any(v => v.StartsWith('/'));
        // "//" is XPath descendant syntax, but "://" belongs to URL-style JSON keys such as
        // identity/claims/http://schemas.microsoft.com/identity/claims/objectidentifier.
        // A location that merely starts with "@" is not evidence either: JSON keys such as @odata.type
        // (Microsoft Graph / Defender) and @timestamp (Elastic) are common. For a pasted parser whose
        // locations fit both families, SampleFamilyHint lets an XML sample decide.
        bool hasXPathSyntax = locationValues.Any(v =>
            XmlNodePath.LooksLikeNodePath(v) ||
            v.Contains("/@", StringComparison.Ordinal) ||
            v.Contains("[@", StringComparison.Ordinal) ||
            Regex.IsMatch(v, "(?<!:)//", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)));

        bool nameSuggestsKv = !explicitFile && name.Contains("keyvalue", StringComparison.Ordinal);
        bool nameSuggestsJson = !explicitFile && name.Contains("json", StringComparison.Ordinal);
        bool nameSuggestsXQuery = !explicitFile && name.Contains("xquery", StringComparison.Ordinal);
        bool nameSuggestsXml = !explicitFile && !nameSuggestsXQuery && name.Contains("xml", StringComparison.Ordinal);
        bool nameSuggestsDb = !explicitFile && name.Contains("database", StringComparison.Ordinal);

        bool isXQuery = xqueryFile || nameSuggestsXQuery;
        bool isKv = kvFile || hasKvKeys || nameSuggestsKv;
        bool isXml = !isXQuery && (xmlFile || hasXmlKeys || nameSuggestsXml || (!jsonFile && !isKv && !delimitedFile && !hasDelimitedKeys && !dbFile && !hasDbKeys && hasXPathSyntax));
        bool isDb = dbFile || hasDbKeys || nameSuggestsDb;
        bool isDelimited = delimitedFile || hasDelimitedKeys;
        bool isJson = !isXQuery && (jsonFile || nameSuggestsJson ||
            (hasJsonPathLocation && !isXml && !isKv && !isDelimited && !isDb));

        var families = new List<string>();
        if (isXQuery)
            families.Add("XQuery");
        if (isKv)
            families.Add("Key-value");
        if (isJson)
            families.Add("JSON");
        if (isXml)
            families.Add("XML");
        if (isDb)
            families.Add("Database");
        if (isDelimited)
            families.Add("Delimited");
        if (hasRegex)
            families.Add("Regex");

        string family = families.Count == 0 ? "Unknown" : string.Join(" / ", families.Distinct());
        bool supported = families.Count == 1 &&
            families[0] is "Regex" or "JSON" or "Delimited" or "Key-value" or "XML" or "Database";
        var diagnostics = new List<string>();
        if (!supported)
            diagnostics.Add($"Parser family: {family}. Event evaluation requires a single supported parser family (Regex, JSON, Delimited, Key-value, XML, or Database); configuration inspection remains available.");
        foreach (var group in doc.Declarations().GroupBy(p => p.Key).Where(g => g.Count() > 1))
            diagnostics.Add($"Duplicate key '{group.Key}': lines {string.Join(", ", group.Select(p => p.Line))}. Effective value from line {group.Last().Line}: {group.Last().Value}\nFix: keep the intended declaration and remove or comment out the others.");
        return new(family, supported, diagnostics);
    }
}
