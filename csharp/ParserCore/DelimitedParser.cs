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

/// <summary>Offline evaluator for connector Delimited connector parsers (*.sdkfilereader.properties / extraprocessor type=delimited).</summary>
public sealed class DelimitedParserEvaluator
{
    private readonly PropertiesDocument document;
    private readonly string delimiter;
    private readonly char? quote;
    private readonly bool trimTokens;
    private readonly string commentPrefix;
    private readonly StructuredTokenDefinition[] tokens;

    public string Source
    {
        get;
    }
    public string Delimiter => delimiter;
    public IReadOnlyList<StructuredTokenDefinition> Tokens => tokens;

    public DelimitedParserEvaluator(string source)
    {
        Source = source;
        document = new PropertiesDocument(source);
        delimiter = document.Get("delimiter");
        if (delimiter.Length == 0)
            delimiter = document.Get("delimited.delimiter");
        if (delimiter.Length == 0)
            delimiter = ",";
        string quoteSetting = document.Get("quote");
        quote = quoteSetting.Equals("none", StringComparison.OrdinalIgnoreCase)
            ? null
            : quoteSetting.Length > 0 ? quoteSetting[0] : '"';
        trimTokens = document.Get("trim.tokens").Equals("true", StringComparison.OrdinalIgnoreCase);
        commentPrefix = document.Get("comments.start.with");
        int count = EventPipeline.Count(document, "token.count", 5000);
        var list = new List<StructuredTokenDefinition>(count);
        for (int i = 0; i < count; i++)
        {
            string prefix = $"token[{i}].";
            string name = document.Get(prefix + "name");
            if (string.IsNullOrWhiteSpace(name))
                throw new FormatException($"token[{i}].name is required.");
            string selector = document.Get(prefix + "location");
            if (selector.Length == 0)
                selector = i.ToString(CultureInfo.InvariantCulture);
            string type = document.Get(prefix + "type");
            string format = document.Get(prefix + "format");
            list.Add(new(i, name, selector, type.Length > 0 ? type : "String", format));
        }
        if (StructuredParserHelpers.DescribeDuplicateTokens(list.Select(t => (t.Index, t.Name))) is string dupError)
            throw new FormatException(dupError);
        tokens = list.ToArray();
    }

    public StructuredEvaluationResult Evaluate(string input, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (input.Length > StructuredParserHelpers.MaxInputLength)
            return new(false, "Input exceeds the 4 MB preview limit.", [], "Input exceeds the 4 MB preview limit.");
        if (string.IsNullOrEmpty(input))
            return new(false, "Input line is empty.", [], "Input line is empty.");
        if (commentPrefix.Length > 0 && input.StartsWith(commentPrefix, StringComparison.Ordinal))
            return new(false, $"Comment line starting with '{commentPrefix}' was skipped.", [], "Comment line.");

        var cells = SplitLine(input, delimiter, quote, trimTokens, cancellation);
        if (cells.Count < tokens.Length && tokens.All(t => int.TryParse(t.Selector, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            return new(false, $"Expected at least {tokens.Length} delimited columns, found {cells.Count}.", [],
                $"Column count mismatch: expected {tokens.Length}, found {cells.Count}.");

        var extracted = new List<StructuredExtractedToken>(tokens.Length);
        foreach (var token in tokens)
        {
            if (int.TryParse(token.Selector, NumberStyles.None, CultureInfo.InvariantCulture, out int col) && col >= 0 && col < cells.Count)
            {
                var cell = cells[col];
                extracted.Add(new(token.Index, token.Name, token.Selector, true, cell.Value, cell.Index, cell.Length));
            }
            else
            {
                extracted.Add(new(token.Index, token.Name, token.Selector, false, null, -1, 0));
            }
        }
        int foundCount = extracted.Count(t => t.Found);
        return new(true, $"Delimited matched · {foundCount}/{tokens.Length} columns extracted ({cells.Count} total columns).",
            [new(0, $"delimiter='{DisplayDelimiter(delimiter)}'", extracted, new Dictionary<string, string?>(StringComparer.Ordinal))]);
    }

    public static IReadOnlyList<StructuredLeaf> InspectLeaves(string input, string delimiter = ",", char? quote = '"', bool trim = false, CancellationToken cancellation = default)
    {
        if (string.IsNullOrEmpty(input) || input.Length > StructuredParserHelpers.MaxInputLength)
            return [];
        string delim = string.IsNullOrEmpty(delimiter) ? "," : delimiter;
        string firstLine = input.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').FirstOrDefault(l => l.Length > 0) ?? "";
        var cells = SplitLine(firstLine, delim, quote, trim, cancellation);
        return cells.Select((c, i) => new StructuredLeaf(i.ToString(CultureInfo.InvariantCulture), c.Value, StructuredParserHelpers.InferType(c.Value), c.Index, c.Length)).ToArray();
    }

    public static string Apply(string source, string delimiter, IReadOnlyList<StructuredTokenDefinition> tokens)
    {
        if (string.IsNullOrEmpty(delimiter))
            throw new FormatException("Delimiter cannot be empty.");
        if (tokens.Count > 5000)
            throw new FormatException("The generator limit is 5,000 tokens.");
        if (tokens.Any(t => string.IsNullOrWhiteSpace(t.Name) || string.IsNullOrWhiteSpace(t.Type)))
            throw new FormatException("Every delimited token requires a name and type.");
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
        doc.Set("delimiter", delimiter);
        doc.Set("token.count", tokens.Count.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            string prefix = $"token[{i}].";
            doc.Set(prefix + "name", token.Name.Trim());
            doc.Set(prefix + "type", token.Type.Trim());
            doc.Set(prefix + "format", token.Format.Length == 0 ? null : token.Format);
            doc.Set(prefix + "location", token.Selector != i.ToString(CultureInfo.InvariantCulture) && token.Selector.Length > 0 ? token.Selector : null);
        }
        return doc.Source;
    }

    public static ParserProposal SuggestParser(string input, string? delimiter = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(input) || input.Length > StructuredParserHelpers.MaxInputLength)
            throw new FormatException("Paste 1–200 delimited sample lines (up to 4 MB).");
        string[] lines = input.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).Take(200).ToArray();
        if (lines.Length == 0)
            throw new FormatException("Supply at least one nonempty delimited sample line.");
        string chosen = string.IsNullOrEmpty(delimiter) ? DetectDelimiter(lines[0]) : delimiter;
        var parsedRows = lines.Select(l => SplitLine(l, chosen, '"', false, cancellation)).ToArray();
        int columns = parsedRows.Max(r => r.Count);
        if (columns == 0)
            throw new FormatException("No delimited columns were found.");

        var definitions = new List<StructuredTokenDefinition>(columns);
        var mappingHints = new List<(string Name, string Type, string Format, IReadOnlyList<string> Samples, string KeyHint)>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        for (int c = 0; c < columns; c++)
        {
            string[] values = parsedRows.Where(r => c < r.Count).Select(r => r[c].Value).Where(v => v.Length > 0).ToArray();
            string type = values.Length == 0 ? "String" : values.Select(StructuredParserHelpers.InferType).Distinct().Count() == 1
                ? StructuredParserHelpers.InferType(values[0]) : "String";
            string format = "";
            if (type == "String")
            {
                string? ts = StructuredParserHelpers.DetectTimestampFormat(values);
                if (ts is not null)
                {
                    type = "TimeStamp";
                    format = ts;
                }
            }
            string name = "Column" + (c + 1);
            usedNames.Add(name);
            definitions.Add(new(c, name, c.ToString(CultureInfo.InvariantCulture), type, format));
            mappingHints.Add((name, type, format, values, type == "TimeStamp" ? "timestamp" : type == "IPAddress" ? "srcip" : name));
        }
        var doc = new PropertiesDocument("# Generated locally from delimited samples. Rename columns and review event mappings before deployment.\n");
        doc = new(Apply(doc.Source, chosen, definitions));
        StructuredParserHelpers.BuildSuggestedMappings(mappingHints, doc, "Delimited event");

        var evaluator = new DelimitedParserEvaluator(doc.Source);
        var report = new StringBuilder($"{lines.Length} sample(s) evaluated with delimiter '{DisplayDelimiter(chosen)}'; {columns} column(s).\n");
        int matched = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var r = evaluator.Evaluate(lines[i], cancellation);
            if (r.Success)
                matched++;
            report.AppendLine($"Line {i + 1}: {(r.Success ? "Matched" : r.Error ?? r.Status)}");
        }
        report.AppendLine($"Coverage: {matched}/{lines.Length}. Save as *.sdkfilereader.properties.");
        return new(doc.Source, report.ToString(), lines);
    }

    private static string DetectDelimiter(string line)
    {
        string[] candidates = ["\t", ",", "|", ";"];
        string best = ",";
        int bestCount = 0;
        foreach (string c in candidates)
        {
            int count = SplitLine(line, c, '"', false, default).Count;
            if (count > bestCount)
            {
                bestCount = count;
                best = c;
            }
        }
        return best;
    }

    internal static string DisplayDelimiter(string d) => d.Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");

    internal static IReadOnlyList<(string Value, int Index, int Length)> SplitLine(string line, string delimiter, char? quote, bool trim, CancellationToken cancellation)
    {
        var result = new List<(string Value, int Index, int Length)>();
        var current = new StringBuilder();
        bool inQuotes = false;
        int cellStart = 0;
        int i = 0;
        while (i < line.Length)
        {
            if (i % 4096 == 0)
                cancellation.ThrowIfCancellationRequested();
            if (quote.HasValue && line[i] == quote.Value)
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == quote.Value)
                {
                    current.Append(quote.Value);
                    i += 2;
                    continue;
                }
                inQuotes = !inQuotes;
                i++;
                continue;
            }
            if (!inQuotes && line.AsSpan(i).StartsWith(delimiter.AsSpan(), StringComparison.Ordinal))
            {
                AddCell(result, line, current, cellStart, i, trim);
                current.Clear();
                i += delimiter.Length;
                cellStart = i;
                continue;
            }
            current.Append(line[i]);
            i++;
        }
        AddCell(result, line, current, cellStart, line.Length, trim);
        return result;
    }

    private static void AddCell(List<(string Value, int Index, int Length)> result, string line, StringBuilder current, int start, int end, bool trim)
    {
        string value = current.ToString();
        int idx = start;
        int len = Math.Max(0, end - start);
        if (trim)
        {
            int lead = 0;
            while (lead < len && char.IsWhiteSpace(line[idx + lead]))
                lead++;
            int trail = len;
            while (trail > lead && char.IsWhiteSpace(line[idx + trail - 1]))
                trail--;
            idx += lead;
            len = trail - lead;
            value = value.Trim();
        }
        result.Add((value, idx, len));
    }
}
