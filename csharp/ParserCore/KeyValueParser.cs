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

/// <summary>Offline evaluator for connector Key-Value connector parsers (*.sdkkeyvaluefilereader.properties / extraprocessor type=keyvalue|standardkeyvalue).</summary>
public sealed class KeyValueParserEvaluator
{
    private readonly PropertiesDocument document;
    private readonly string keyDelimiter;
    private readonly string kvDelimiter;
    private readonly bool trimTokens;
    private readonly bool caseSensitive;
    private readonly bool concatenateValues;
    private readonly bool additionalDataEnabled;
    private readonly StructuredTokenDefinition[] tokens;

    public string Source
    {
        get;
    }
    public string KeyDelimiter => keyDelimiter;
    public string KeyValueDelimiter => kvDelimiter;
    public IReadOnlyList<StructuredTokenDefinition> Tokens => tokens;

    public KeyValueParserEvaluator(string source, string defaultKeyDelimiter = " ")
    {
        Source = source;
        document = new PropertiesDocument(source);
        keyDelimiter = document.Get("key.delimiter");
        if (keyDelimiter.Length == 0)
            keyDelimiter = defaultKeyDelimiter;
        kvDelimiter = document.Get("key.value.delimiter");
        if (kvDelimiter.Length == 0)
            kvDelimiter = "=";
        trimTokens = !document.Values.ContainsKey("trim.tokens") || document.Get("trim.tokens").Equals("true", StringComparison.OrdinalIgnoreCase);
        caseSensitive = document.Get("keyvalue.casesensitive").Equals("true", StringComparison.OrdinalIgnoreCase)
            || document.Get("casesensitive").Equals("true", StringComparison.OrdinalIgnoreCase)
            || document.Get("Casesensitive").Equals("true", StringComparison.OrdinalIgnoreCase);
        concatenateValues = document.Get("concatenatevalues").Equals("true", StringComparison.OrdinalIgnoreCase);
        additionalDataEnabled = document.Get("additionaldata.enabled").Equals("true", StringComparison.OrdinalIgnoreCase);

        int count = EventPipeline.Count(document, "token.count", 5000);
        var list = new List<StructuredTokenDefinition>(count);
        for (int i = 0; i < count; i++)
        {
            string prefix = $"token[{i}].";
            string name = document.Get(prefix + "name");
            if (string.IsNullOrWhiteSpace(name))
                throw new FormatException($"token[{i}].name is required.");
            string key = document.Get(prefix + "location");
            if (key.Length == 0)
                key = document.Get(prefix + "key");
            if (key.Length == 0)
                key = name;
            string type = document.Get(prefix + "type");
            string format = document.Get(prefix + "format");
            list.Add(new(i, name, key, type.Length > 0 ? type : "String", format));
        }
        if (StructuredParserHelpers.DescribeDuplicateTokens(list.Select(t => (t.Index, t.Name))) is string dupError)
            throw new FormatException(dupError);
        tokens = list.ToArray();
    }

    public StructuredEvaluationResult Evaluate(string input, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(input))
            return new(false, "Key-value input is empty.", [], "Key-value input is empty.");
        if (input.Length > StructuredParserHelpers.MaxInputLength)
            return new(false, "Input exceeds the 4 MB preview limit.", [], "Input exceeds the 4 MB preview limit.");

        var pairs = ParsePairs(input, keyDelimiter, kvDelimiter, trimTokens, cancellation);
        if (pairs.Count == 0)
            return new(false, $"No key{kvDelimiter}value pairs were found using key delimiter '{DelimitedParserEvaluator.DisplayDelimiter(keyDelimiter)}'.", [],
                "No key-value pairs found.");

        var comparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var map = new Dictionary<string, (string Value, int Index, int Length)>(comparer);
        foreach (var pair in pairs)
        {
            if (concatenateValues && map.TryGetValue(pair.Key, out var existing))
                map[pair.Key] = (existing.Value + "," + pair.Value, pair.ValueIndex, pair.ValueLength);
            else
                map[pair.Key] = (pair.Value, pair.ValueIndex, pair.ValueLength);
        }

        var extracted = new List<StructuredExtractedToken>(tokens.Length);
        var mappedKeys = new HashSet<string>(comparer);
        foreach (var token in tokens)
        {
            if (map.TryGetValue(token.Selector, out var found))
            {
                mappedKeys.Add(token.Selector);
                extracted.Add(new(token.Index, token.Name, token.Selector, true, found.Value, found.Index, found.Length));
            }
            else
            {
                extracted.Add(new(token.Index, token.Name, token.Selector, false, null, -1, 0));
            }
        }

        var additional = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (additionalDataEnabled)
        {
            foreach (var (k, v) in map)
            {
                if (mappedKeys.Contains(k))
                    continue;
                string sanitized = StructuredParserHelpers.SanitizeAdditionalKey(k);
                if (sanitized.Length > 0 && sanitized != "enabled")
                    additional["additionaldata." + sanitized] = v.Value;
            }
        }

        int matchedCount = extracted.Count(t => t.Found);
        return new(true, $"Key-value matched · {matchedCount}/{tokens.Length} tokens extracted ({map.Count} pairs parsed).",
            [new(0, $"kv({DelimitedParserEvaluator.DisplayDelimiter(keyDelimiter)}, {kvDelimiter})", extracted, additional)]);
    }

    public static IReadOnlyList<StructuredLeaf> InspectLeaves(string input, string keyDelimiter = " ", string kvDelimiter = "=", CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > StructuredParserHelpers.MaxInputLength)
            return [];
        string firstLine = input.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "";
        var pairs = ParsePairs(firstLine, string.IsNullOrEmpty(keyDelimiter) ? " " : keyDelimiter, string.IsNullOrEmpty(kvDelimiter) ? "=" : kvDelimiter, true, cancellation);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var leaves = new List<StructuredLeaf>();
        foreach (var p in pairs)
            if (seen.Add(p.Key))
                leaves.Add(new(p.Key, p.Value, StructuredParserHelpers.InferType(p.Value), p.ValueIndex, p.ValueLength));
        return leaves;
    }

    public static string Apply(string source, string keyDelimiter, string kvDelimiter, IReadOnlyList<StructuredTokenDefinition> tokens)
    {
        if (string.IsNullOrEmpty(keyDelimiter) || string.IsNullOrEmpty(kvDelimiter))
            throw new FormatException("key.delimiter and key.value.delimiter are required.");
        if (tokens.Count > 5000)
            throw new FormatException("The generator limit is 5,000 tokens.");
        if (tokens.Any(t => string.IsNullOrWhiteSpace(t.Name) || string.IsNullOrWhiteSpace(t.Type)))
            throw new FormatException("Every key-value token requires a name and type.");
        if (tokens.Select(t => t.Name).Distinct(StringComparer.Ordinal).Count() != tokens.Count)
            throw new FormatException("Token names must be unique.");

        var doc = new PropertiesDocument(source);
        doc.RemoveWhere(key =>
        {
            if (!key.StartsWith("token[", StringComparison.Ordinal))
                return false;
            int end = key.IndexOf(']');
            return end > 6 && int.TryParse(key.AsSpan(6, end - 6), NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index >= tokens.Count;
        });
        doc.Set("key.delimiter", keyDelimiter);
        doc.Set("key.value.delimiter", kvDelimiter);
        doc.Set("token.count", tokens.Count.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            string prefix = $"token[{i}].";
            string name = token.Name.Trim();
            string selector = token.Selector.Trim();
            doc.Set(prefix + "name", name);
            doc.Set(prefix + "type", token.Type.Trim());
            doc.Set(prefix + "format", token.Format.Length == 0 ? null : token.Format);
            doc.Set(prefix + "location", selector.Length > 0 && selector != name ? selector : null);
        }
        return doc.Source;
    }

    public static ParserProposal SuggestParser(string input, string? keyDelimiter = null, string? kvDelimiter = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(input) || input.Length > StructuredParserHelpers.MaxInputLength)
            throw new FormatException("Paste 1–200 key-value sample lines (up to 4 MB).");
        string[] lines = input.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).Take(200).ToArray();
        if (lines.Length == 0)
            throw new FormatException("Supply at least one nonempty key-value sample line.");
        string chosenKv = string.IsNullOrEmpty(kvDelimiter) ? "=" : kvDelimiter;
        string chosenDelim = string.IsNullOrEmpty(keyDelimiter) ? DetectKeyDelimiter(lines[0], chosenKv) : keyDelimiter;

        var discovered = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines)
        {
            foreach (var p in ParsePairs(line, chosenDelim, chosenKv, true, cancellation))
            {
                if (!discovered.TryGetValue(p.Key, out var values))
                    discovered[p.Key] = values = [];
                values.Add(p.Value);
            }
        }
        if (discovered.Count == 0)
            throw new FormatException($"No key{chosenKv}value pairs were detected.");

        var definitions = new List<StructuredTokenDefinition>();
        var hints = new List<(string Name, string Type, string Format, IReadOnlyList<string> Samples, string KeyHint)>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, values) in discovered)
        {
            string[] nonempty = values.Where(v => v.Length > 0).ToArray();
            string type = nonempty.Length == 0 ? "String" : nonempty.Select(StructuredParserHelpers.InferType).Distinct().Count() == 1
                ? StructuredParserHelpers.InferType(nonempty[0]) : "String";
            string format = "";
            if (type == "String")
            {
                string? ts = StructuredParserHelpers.DetectTimestampFormat(nonempty);
                if (ts is not null)
                {
                    type = "TimeStamp";
                    format = ts;
                }
            }
            // Prefer exact key as token name when it is a clean identifier, so connector native KV matching works out of the box.
            string name = Regex.IsMatch(key, @"\A[A-Za-z][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))
                ? key : StructuredParserHelpers.MakeTokenName(key);
            string baseName = name;
            int suffix = 2;
            while (!usedNames.Add(name))
                name = baseName + "_" + suffix++;
            definitions.Add(new(definitions.Count, name, key, type, format));
            hints.Add((name, type, format, nonempty, key));
        }

        var doc = new PropertiesDocument("# Generated locally from key-value samples. Review delimiters, token types and mappings before deployment.\n");
        doc = new(Apply(doc.Source, chosenDelim, chosenKv, definitions));
        doc.Set("additionaldata.enabled", "true");
        StructuredParserHelpers.BuildSuggestedMappings(hints, doc, "Key-value event");

        var evaluator = new KeyValueParserEvaluator(doc.Source);
        var report = new StringBuilder($"{lines.Length} sample(s) evaluated with key.delimiter='{DelimitedParserEvaluator.DisplayDelimiter(chosenDelim)}', key.value.delimiter='{chosenKv}'; {definitions.Count} key(s).\n");
        int matched = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var r = evaluator.Evaluate(lines[i], cancellation);
            if (r.Success)
                matched++;
            report.AppendLine($"Line {i + 1}: {(r.Success ? r.Status : r.Error ?? r.Status)}");
        }
        report.AppendLine($"Coverage: {matched}/{lines.Length}. Save as *.sdkkeyvaluefilereader.properties or *.keyvalueparser.properties.");
        return new(doc.Source, report.ToString(), lines);
    }

    private static string DetectKeyDelimiter(string line, string kvDelimiter)
    {
        if (line.Contains("&&", StringComparison.Ordinal))
            return "&&";
        string[] candidates = ["\t", ";", ",", " "];
        string best = " ";
        int bestCount = 0;
        foreach (string c in candidates)
        {
            int count = ParsePairs(line, c, kvDelimiter, true, default).Count;
            if (count > bestCount)
            {
                bestCount = count;
                best = c;
            }
        }
        return best;
    }

    internal static IReadOnlyList<(string Key, string Value, int ValueIndex, int ValueLength)> ParsePairs(
        string input, string keyDelimiter, string kvDelimiter, bool trim, CancellationToken cancellation)
    {
        var segments = new List<(int Start, int End)>();
        bool inDouble = false, inSingle = false;
        int start = 0;
        int i = 0;
        while (i < input.Length)
        {
            if (i % 4096 == 0)
                cancellation.ThrowIfCancellationRequested();
            char c = input[i];
            if (c == '\\' && (inDouble || inSingle) && i + 1 < input.Length)
            {
                i += 2;
                continue;
            }
            if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
                i++;
                continue;
            }
            if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                i++;
                continue;
            }
            if (!inDouble && !inSingle && input.AsSpan(i).StartsWith(keyDelimiter.AsSpan(), StringComparison.Ordinal))
            {
                segments.Add((start, i));
                i += keyDelimiter.Length;
                if (keyDelimiter == " ")
                    while (i < input.Length && input[i] == ' ')
                        i++;
                start = i;
                continue;
            }
            i++;
        }
        segments.Add((start, input.Length));

        var result = new List<(string Key, string Value, int ValueIndex, int ValueLength)>();
        foreach (var (segStart, segEnd) in segments)
        {
            if (segEnd <= segStart)
                continue;
            string slice = input[segStart..segEnd];
            int sep = slice.IndexOf(kvDelimiter, StringComparison.Ordinal);
            if (sep <= 0)
                continue;
            string key = trim ? slice[..sep].Trim() : slice[..sep];
            if (key.Length == 0)
                continue;
            int valOffset = segStart + sep + kvDelimiter.Length;
            int valEnd = segEnd;
            if (trim)
            {
                while (valOffset < valEnd && char.IsWhiteSpace(input[valOffset]))
                    valOffset++;
                while (valEnd > valOffset && char.IsWhiteSpace(input[valEnd - 1]))
                    valEnd--;
            }
            string rawVal = input[valOffset..valEnd];
            int highlightIdx = valOffset;
            int highlightLen = valEnd - valOffset;
            if (rawVal.Length >= 2 && (rawVal[0] == '"' && rawVal[^1] == '"' || rawVal[0] == '\'' && rawVal[^1] == '\''))
            {
                rawVal = rawVal[1..^1].Replace("\\\"", "\"").Replace("\\'", "'");
                highlightIdx++;
                highlightLen -= 2;
            }
            result.Add((key, rawVal, highlightIdx, Math.Max(0, highlightLen)));
        }
        return result;
    }
}
