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

/// <summary>Offline evaluator for connector Database connector parsers (query + column tokens tested against JSON/CSV/KV sample rows).</summary>
public sealed class DatabaseParserEvaluator
{
    private readonly PropertiesDocument document;
    private readonly string query;
    private readonly StructuredTokenDefinition[] tokens;
    private readonly bool additionalDataEnabled;

    public string Source
    {
        get;
    }
    public string Query => query;
    public IReadOnlyList<StructuredTokenDefinition> Tokens => tokens;

    public DatabaseParserEvaluator(string source)
    {
        Source = source;
        document = new PropertiesDocument(source);
        query = document.Get("query");
        if (string.IsNullOrWhiteSpace(query))
            throw new FormatException("Database parser requires a 'query' property.");
        int count = EventPipeline.Count(document, "token.count", 5000);
        var list = new List<StructuredTokenDefinition>(count);
        for (int i = 0; i < count; i++)
        {
            string prefix = $"token[{i}].";
            string name = document.Get(prefix + "name");
            if (string.IsNullOrWhiteSpace(name))
                throw new FormatException($"token[{i}].name is required.");
            string column = document.Get(prefix + "location");
            if (column.Length == 0)
                column = document.Get(prefix + "column");
            if (column.Length == 0)
                column = name;
            string type = document.Get(prefix + "type");
            string format = document.Get(prefix + "format");
            list.Add(new(i, name, column, type.Length > 0 ? type : "String", format));
        }
        if (StructuredParserHelpers.DescribeDuplicateTokens(list.Select(t => (t.Index, t.Name))) is string dupError)
            throw new FormatException(dupError);
        tokens = list.ToArray();
        additionalDataEnabled = document.Get("additionaldata.enabled").Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public StructuredEvaluationResult Evaluate(string input, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(input))
            return new(false, "Provide a sample database row as JSON object/array, CSV with headers, or key=value.", [], "Database sample input is empty.");
        if (input.Length > StructuredParserHelpers.MaxInputLength)
            return new(false, "Input exceeds the 4 MB preview limit.", [], "Input exceeds the 4 MB preview limit.");

        var rows = ParseSampleRows(input, cancellation);
        if (rows.Count == 0)
            return new(false, "Could not parse sample database row(s). Provide JSON object/array, CSV with header row, or key=value pairs.", [],
                "Unrecognized database row sample.");

        var results = new List<StructuredEventResult>(rows.Count);
        for (int r = 0; r < rows.Count; r++)
        {
            cancellation.ThrowIfCancellationRequested();
            var row = rows[r];
            var extracted = new List<StructuredExtractedToken>(tokens.Length);
            var mappedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in tokens)
            {
                if (row.TryGetValue(token.Selector, out var cell))
                {
                    mappedColumns.Add(token.Selector);
                    extracted.Add(new(token.Index, token.Name, token.Selector, true, cell.Value, cell.Index, cell.Length));
                }
                else
                {
                    extracted.Add(new(token.Index, token.Name, token.Selector, false, null, -1, 0));
                }
            }
            var additional = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (additionalDataEnabled)
            {
                foreach (var (col, cell) in row)
                {
                    if (mappedColumns.Contains(col))
                        continue;
                    string sanitized = StructuredParserHelpers.SanitizeAdditionalKey(col);
                    if (sanitized.Length > 0 && sanitized != "enabled")
                        additional["additionaldata." + sanitized] = cell.Value;
                }
            }
            results.Add(new(r, $"row[{r}]", extracted, additional));
        }

        int matched = results[0].Tokens.Count(t => t.Found);
        string status = results.Count == 1
            ? $"Database row preview · {matched}/{tokens.Length} columns extracted (offline simulation; SQL is not executed)."
            : $"Database row preview · {results.Count} sample rows; row 1 extracted {matched}/{tokens.Length} columns.";
        return new(true, status, results);
    }

    public static IReadOnlyList<StructuredLeaf> InspectLeaves(string sampleInput, string? query = null, CancellationToken cancellation = default)
    {
        var rows = string.IsNullOrWhiteSpace(sampleInput) ? [] : ParseSampleRows(sampleInput, cancellation);
        if (rows.Count > 0)
        {
            return rows[0].Select(kv => new StructuredLeaf(kv.Key, kv.Value.Value ?? "", StructuredParserHelpers.InferType(kv.Value.Value), kv.Value.Index, kv.Value.Length)).ToArray();
        }
        return ExtractQueryColumns(query ?? "").Select(c => new StructuredLeaf(c, "", "String", -1, 0)).ToArray();
    }

    public static IReadOnlyList<string> ExtractQueryColumns(string sql)
    {
        var match = Regex.Match(sql, @"\bSELECT\s+(?:DISTINCT\s+)?(.+?)\s+FROM\b",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!match.Success)
            return [];
        string selectList = match.Groups[1].Value;
        var columns = new List<string>();
        foreach (string item in EventExpressions.Split(selectList, ','))
        {
            string trimmed = item.Trim();
            if (trimmed.Length == 0 || trimmed == "*" || trimmed.EndsWith(".*", StringComparison.Ordinal))
                continue;
            var aliasMatch = Regex.Match(trimmed, @"\bAS\s+""?([A-Za-z_][A-Za-z0-9_]*)""?\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            if (aliasMatch.Success)
            {
                columns.Add(aliasMatch.Groups[1].Value);
                continue;
            }
            string lastToken = trimmed.Split([' ', '\t', '\r', '\n', '.'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim('"', '`', '[', ']') ?? "";
            if (lastToken.Length > 0 && Regex.IsMatch(lastToken, @"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                columns.Add(lastToken);
        }
        return columns;
    }

    public static string Apply(string source, string query, IReadOnlyList<StructuredTokenDefinition> tokens)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new FormatException("Database parser requires a SQL query.");
        if (tokens.Count > 5000)
            throw new FormatException("The generator limit is 5,000 tokens.");
        if (tokens.Any(t => string.IsNullOrWhiteSpace(t.Name) || string.IsNullOrWhiteSpace(t.Type)))
            throw new FormatException("Every database token requires a name and type.");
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
        doc.Set("query", query.Trim());
        doc.Set("token.count", tokens.Count.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            string prefix = $"token[{i}].";
            string name = token.Name.Trim();
            string column = token.Selector.Trim();
            doc.Set(prefix + "name", name);
            doc.Set(prefix + "type", token.Type.Trim());
            doc.Set(prefix + "format", token.Format.Length == 0 ? null : token.Format);
            doc.Set(prefix + "location", column.Length > 0 && column != name ? column : null);
        }
        return doc.Source;
    }

    public static ParserProposal SuggestParser(string sampleInput, string? query = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var rows = string.IsNullOrWhiteSpace(sampleInput) ? [] : ParseSampleRows(sampleInput, cancellation);
        if (rows.Count == 0)
            throw new FormatException("Paste sample database rows as JSON object/array, CSV with a header row, or key=value pairs.");

        var columns = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Take(200))
        {
            foreach (var (col, cell) in row)
            {
                if (!columns.TryGetValue(col, out var list))
                    columns[col] = list = [];
                if (cell.Value is not null)
                    list.Add(cell.Value);
            }
        }
        var definitions = new List<StructuredTokenDefinition>();
        var hints = new List<(string Name, string Type, string Format, IReadOnlyList<string> Samples, string KeyHint)>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (col, values) in columns)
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
            string name = Regex.IsMatch(col, @"\A[A-Za-z][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))
                ? col : StructuredParserHelpers.MakeTokenName(col);
            string baseName = name;
            int suffix = 2;
            while (!usedNames.Add(name))
                name = baseName + "_" + suffix++;
            definitions.Add(new(definitions.Count, name, col, type, format));
            hints.Add((name, type, format, nonempty, col));
        }

        string effectiveQuery = string.IsNullOrWhiteSpace(query)
            ? $"SELECT {string.Join(", ", columns.Keys)} FROM events"
            : query.Trim();
        var doc = new PropertiesDocument("# Generated locally from sample database rows. Configure JDBC driver, URL, and SQL query for connector deployment.\n");
        doc = new(Apply(doc.Source, effectiveQuery, definitions));
        StructuredParserHelpers.BuildSuggestedMappings(hints, doc, "Database event");

        var evaluator = new DatabaseParserEvaluator(doc.Source);
        var evaluated = evaluator.Evaluate(sampleInput, cancellation);
        if (!evaluated.Success)
            throw new FormatException(evaluated.Error ?? evaluated.Status);
        string report = $"{evaluated.Status}\n{definitions.Count} column token(s) proposed. Save as *.sdkdatabase.properties.\n";
        return new(doc.Source, report, [sampleInput]);
    }

    public static IReadOnlyList<LogEntry> SplitBatchEntries(string text, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
            return [];
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            return JsonParserEvaluator.SplitBatchEntries(text, cancellation);
        // CSV with header row: turn each data row into a 2-line "header\nrow" entry so each row evaluates individually in BatchWindow.
        var csvRows = TryParseCsvRows(text, cancellation);
        if (csvRows is { Count: >= 2 })
        {
            string headerLine = FormatCsvRow(csvRows[0]);
            var entries = new List<LogEntry>(csvRows.Count - 1);
            for (int i = 1; i < csvRows.Count; i++)
                entries.Add(new(i + 1, headerLine + "\n" + FormatCsvRow(csvRows[i])));
            return entries;
        }
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select((line, idx) => new LogEntry(idx + 1, line)).Where(e => !string.IsNullOrWhiteSpace(e.Text)).ToArray();
    }

    private static string FormatCsvRow(string[] row) =>
        string.Join(",", row.Select(cell => "\"" + cell.Replace("\"", "\"\"") + "\""));

    private static IReadOnlyList<string[]>? TryParseCsvRows(string text, CancellationToken cancellation)
    {
        try
        {
            var rows = MapFileProcessor.Csv(text, cancellation);
            if (rows.Count >= 2 && rows[0].Length >= 2 && rows.All(r => r.Length == rows[0].Length))
                return rows;
        }
        catch (FormatException) { }
        return null;
    }

    private static List<Dictionary<string, (string? Value, int Index, int Length)>> ParseSampleRows(string input, CancellationToken cancellation)
    {
        string trimmed = input.Trim();
        // 1. JSON object or array of objects.
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 64 });
                var list = new List<Dictionary<string, (string? Value, int Index, int Length)>>();
                IEnumerable<JsonElement> objects = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
                    : doc.RootElement.ValueKind == JsonValueKind.Object ? [doc.RootElement] : [];
                foreach (var obj in objects.Take(StructuredParserHelpers.MaxEventsPerDocument))
                {
                    cancellation.ThrowIfCancellationRequested();
                    var row = new Dictionary<string, (string? Value, int Index, int Length)>(StringComparer.OrdinalIgnoreCase);
                    foreach (var prop in obj.EnumerateObject())
                    {
                        string? val = prop.Value.ValueKind switch
                        {
                            JsonValueKind.String => prop.Value.GetString(),
                            JsonValueKind.Number => prop.Value.GetRawText(),
                            JsonValueKind.True => "true",
                            JsonValueKind.False => "false",
                            JsonValueKind.Null => null,
                            _ => prop.Value.GetRawText()
                        };
                        int idx = val is { Length: > 0 } ? input.IndexOf(val, StringComparison.Ordinal) : -1;
                        row[prop.Name] = (val, idx, idx >= 0 ? val!.Length : 0);
                    }
                    if (row.Count > 0)
                        list.Add(row);
                }
                if (list.Count > 0)
                    return list;
            }
            catch (JsonException) { }
        }
        // 2. CSV with header row.
        var csv = TryParseCsvRows(input, cancellation);
        if (csv is { Count: >= 2 })
        {
            string[] headers = csv[0].Select(h => h.Trim()).ToArray();
            var list = new List<Dictionary<string, (string? Value, int Index, int Length)>>(csv.Count - 1);
            for (int r = 1; r < csv.Count && list.Count < StructuredParserHelpers.MaxEventsPerDocument; r++)
            {
                var row = new Dictionary<string, (string? Value, int Index, int Length)>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < headers.Length; c++)
                {
                    if (headers[c].Length == 0)
                        continue;
                    string val = csv[r][c];
                    int idx = val.Length > 0 ? input.IndexOf(val, StringComparison.Ordinal) : -1;
                    row[headers[c]] = (val, idx, idx >= 0 ? val.Length : 0);
                }
                list.Add(row);
            }
            return list;
        }
        // 3. Key=value sample row.
        var pairs = KeyValueParserEvaluator.ParsePairs(trimmed, " ", "=", true, cancellation);
        if (pairs.Count > 0)
        {
            var row = new Dictionary<string, (string? Value, int Index, int Length)>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in pairs)
                row[p.Key] = (p.Value, p.ValueIndex, p.ValueLength);
            return [row];
        }
        return [];
    }
}
