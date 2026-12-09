using System.Text;
using System.Text.RegularExpressions;

namespace ParserCore;

public sealed record MapDependency(string Stage, string Type, string FileName, string? ResolvedPath, string Status);

/// <summary>Bounded local CSV maps with exact getters, ordered setters and explicit overwrite controls.</summary>
public static class MapFileProcessor
{
    public static IReadOnlyList<MapDependency> Inspect(PropertiesDocument doc, string? root)
    {
        var result = new List<MapDependency>();
        for (int i = 0; i < EventPipeline.Count(doc, "extraprocessor.count", 100); i++)
        {
            string stage = $"extraprocessor[{i}]", prefix = stage + ".";
            string file = doc.Get(prefix + "filename"), type = doc.Get(prefix + "type");
            string? path = null;
            string status = "Ready";
            try
            {
                if (string.IsNullOrWhiteSpace(root))
                    status = "Choose a dependency root directory.";
                else if (type == "ntsubparser")
                {
                    // No filename: the Windows event source selects nt/nt_eventlog.<source>.sdkrfilereader.properties.
                    path = Path.Combine(Path.GetFullPath(root), "nt");
                    if (!Directory.Exists(path))
                        status = "nt/ directory with nt_eventlog.*.sdkrfilereader.properties not found under the dependency root.";
                    file = "nt/nt_eventlog.<source>.sdkrfilereader.properties";
                }
                else if (file.Length == 0)
                    status = "Missing filename.";
                else
                {
                    string fullRoot = Path.GetFullPath(root);
                    string basePath = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
                    string relative = file.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                    path = Path.GetFullPath(Path.Combine(basePath, relative));
                    var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    if (!path.StartsWith(basePath, pathComparison))
                        status = "Reference is outside the selected dependency root.";
                    else
                    {
                        if (!File.Exists(path))
                        {
                            string[] suffixes = type switch
                            {
                                "json" => [".jsonparser.properties", ".sdkjsonfilereader.properties", ".properties"],
                                "regex" => [".sdkrfilereader.properties", ".subagent.sdkrfilereader.properties", ".properties"],
                                "delimited" => [".sdkfilereader.properties", ".properties"],
                                "keyvalue" or "standardkeyvalue" => [".sdkkeyvaluefilereader.properties", ".keyvalueparser.properties", ".properties"],
                                "xml" => [".xmlparser.properties", ".sdkxmlfilereader.properties", ".properties"],
                                _ => []
                            };
                            foreach (string suffix in suffixes)
                            {
                                string candidate = Path.GetFullPath(path + suffix);
                                if (candidate.StartsWith(basePath, pathComparison) && File.Exists(candidate))
                                {
                                    path = candidate;
                                    break;
                                }
                            }
                        }
                        if (!File.Exists(path))
                            status = "File not found.";
                        else if (new FileInfo(path).Length > 4 * 1024 * 1024)
                            status = "Map exceeds 4 MB.";
                    }
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { status = ex.Message; }
            result.Add(new(stage, type, file, path, status));
        }
        return result;
    }

    internal enum GetterKind
    {
        Exact,
        Regex,
        Range
    }

    internal sealed record Getter(int Column, GetterKind Kind, string Field);

    internal sealed record Setter(int Column, string Field, string[]? ExpressionVariables);

    internal sealed class CompiledMap
    {
        private readonly string stage;
        private readonly Getter[] getters;
        private readonly Setter[] setters;
        private readonly bool overwrite;
        private readonly bool caseSensitive;
        private readonly bool trimGetters;
        private readonly bool trimSetters;
        private readonly (string[] Values, int Row)[] rows;
        private readonly Regex?[][] patterns;
        private readonly Dictionary<string, (string[] Values, int Row, int[] Duplicates)>? rowsByKey;

        internal CompiledMap(string stage, Getter[] getters, Setter[] setters, bool overwrite, bool caseSensitive,
            bool trimGetters, bool trimSetters, (string[] Values, int Row)[] rows, Regex?[][] patterns,
            Dictionary<string, (string[] Values, int Row, int[] Duplicates)>? rowsByKey)
        {
            this.stage = stage;
            this.getters = getters;
            this.setters = setters;
            this.overwrite = overwrite;
            this.caseSensitive = caseSensitive;
            this.trimGetters = trimGetters;
            this.trimSetters = trimSetters;
            this.rows = rows;
            this.patterns = patterns;
            this.rowsByKey = rowsByKey;
        }

        private string Get(string value) => trimGetters ? value.Trim(' ', '\t') : value;

        public void Apply(Dictionary<string, string?> fields, List<EventWrite> trace, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var actual = new string[getters.Length];
            for (int g = 0; g < getters.Length; g++)
            {
                if (!fields.TryGetValue(getters[g].Field, out var v) || v is null)
                {
                    trace.Add(new(stage, "", null, null, $"No map row matched ({getters[g].Field} is unset)"));
                    return;
                }
                actual[g] = Get(v);
            }

            (string[] Values, int Row) match = default;
            string note = "";
            if (rowsByKey is not null)
            {
                if (!rowsByKey.TryGetValue(Key(actual), out var hit))
                {
                    trace.Add(new(stage, "", null, null, "No map row matched"));
                    return;
                }
                match = (hit.Values, hit.Row);
                if (hit.Duplicates.Length > 0)
                    note = $" (first of duplicate getter rows {hit.Row}, {string.Join(", ", hit.Duplicates)})";
            }
            else
            {
                bool found = false;
                for (int r = 0; r < rows.Length && !found; r++)
                {
                    if (r % 256 == 0)
                        cancellation.ThrowIfCancellationRequested();
                    if (RowMatches(r, actual))
                    {
                        match = rows[r];
                        found = true;
                    }
                }
                if (!found)
                {
                    trace.Add(new(stage, "", null, null, "No map row matched"));
                    return;
                }
            }

            // Expression setters read the field values as they were before this row assigned anything.
            var variables = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (key, value) in fields)
            {
                variables[key] = value;
                if (key.StartsWith("event.", StringComparison.Ordinal))
                    variables[key[6..]] = value;
            }
            // Variables declared in set.expr(a|b) but unset in this event evaluate as null.
            foreach (var setter in setters)
                foreach (string name in setter.ExpressionVariables ?? [])
                    variables.TryAdd(name, null);
            foreach (var setter in setters)
            {
                string raw = match.Values![setter.Column];
                string cell = trimSetters ? raw.Trim(' ', '\t') : raw;
                string? value = cell;
                string how = "assigned";
                if (setter.ExpressionVariables is not null)
                {
                    if (cell.Trim().Length == 0)
                    {
                        trace.Add(new(stage, setter.Field, fields.GetValueOrDefault(setter.Field), fields.GetValueOrDefault(setter.Field),
                            $"CSV row {match.Row}: empty expression, unchanged{note}"));
                        continue;
                    }
                    value = EventExpressions.Evaluate(cell, variables);
                    how = "expression " + cell.Trim();
                }
                string? before = fields.GetValueOrDefault(setter.Field);
                if (before is not null && !overwrite)
                {
                    trace.Add(new(stage, setter.Field, before, before, $"CSV row {match.Row}: retained (overwrite disabled){note}"));
                    continue;
                }
                if (value is not null && setter.ExpressionVariables is null &&
                    EventFieldCatalog.BuiltIn.TryGetValue(setter.Field, out var definition) &&
                    definition.Type is "Integer" or "Long" or "IPAddress")
                    value = EventExpressions.Convert(value, definition.Type, "")!;
                fields[setter.Field] = value;
                trace.Add(new(stage, setter.Field, before, value, $"CSV row {match.Row}: {how}{note}"));
            }
        }

        private bool RowMatches(int r, string[] actual)
        {
            var values = rows[r].Values;
            for (int g = 0; g < getters.Length; g++)
            {
                string cell = Get(values[getters[g].Column]);
                bool ok = getters[g].Kind switch
                {
                    GetterKind.Regex => patterns[r][g]!.IsMatch(actual[g]),
                    GetterKind.Range => InRange(cell, actual[g]),
                    _ => string.Equals(cell, actual[g], caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                };
                if (!ok)
                    return false;
            }
            return true;
        }

        // Length-prefixed keys prevent collisions when a cell contains a delimiter.
        internal static string Key(IEnumerable<string> values) =>
            string.Concat(values.Select(v => v.Length + ":" + v));
    }

    /// <summary>
    /// True when <paramref name="value"/> lies in the inclusive range "low-high" (numbers or IP addresses of
    /// the same family), or equals a single value. IPv6 ranges may use "low..high" to avoid ambiguity.
    /// </summary>
    public static bool InRange(string range, string value)
    {
        string text = range.Trim();
        string low, high;
        int dots = text.IndexOf("..", StringComparison.Ordinal);
        if (dots > 0)
        {
            low = text[..dots];
            high = text[(dots + 2)..];
        }
        else
        {
            int dash = text.IndexOf('-', 1);
            if (dash < 0)
            {
                low = high = text;
            }
            else
            {
                low = text[..dash];
                high = text[(dash + 1)..];
            }
        }
        low = low.Trim();
        high = high.Trim();
        value = value.Trim();
        if (decimal.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out decimal number) &&
            decimal.TryParse(low, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out decimal min) &&
            decimal.TryParse(high, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out decimal max))
            return number >= min && number <= max;
        if (System.Net.IPAddress.TryParse(value, out var ip) && System.Net.IPAddress.TryParse(low, out var ipLow) &&
            System.Net.IPAddress.TryParse(high, out var ipHigh) &&
            ip.AddressFamily == ipLow.AddressFamily && ip.AddressFamily == ipHigh.AddressFamily)
        {
            var n = new System.Numerics.BigInteger(ip.GetAddressBytes(), isUnsigned: true, isBigEndian: true);
            var a = new System.Numerics.BigInteger(ipLow.GetAddressBytes(), isUnsigned: true, isBigEndian: true);
            var b = new System.Numerics.BigInteger(ipHigh.GetAddressBytes(), isUnsigned: true, isBigEndian: true);
            return n >= a && n <= b;
        }
        return false;
    }

    private static readonly Regex ExpressionSetter = new(@"\Aset\.expr\((?<vars>[^)]*)\)\.(?<field>.+)\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static bool IsTarget(string field) =>
        EventMapping.IsDirectField(field) ||
        (field.StartsWith("additionaldata.", StringComparison.Ordinal) && field.Length > "additionaldata.".Length);

    internal static CompiledMap Load(PropertiesDocument doc, MapDependency dependency, CancellationToken cancellation)
    {
        string prefix = dependency.Stage + ".";
        string[] options =
        [
            "type", "filename", "allowoverwrite", "casesensitive", "Casesensitive",
            "charencoding", "trimgettertokens", "trimsettertokens",
            "conditionfield", "conditiontype", "conditionvalues", "conditionvalues.delimiter"
        ];
        var unsupported = doc.Values.Keys.FirstOrDefault(k => k.StartsWith(prefix, StringComparison.Ordinal) && !options.Contains(k[prefix.Length..]));
        if (unsupported is not null)
            throw new NotSupportedException("Unsupported map option: " + unsupported);
        bool Option(string key) => !doc.Values.ContainsKey(prefix + key) || bool.Parse(doc.Get(prefix + key));
        bool overwrite = Option("allowoverwrite");
        bool caseSensitive = doc.Values.ContainsKey(prefix + "casesensitive")
            ? bool.Parse(doc.Get(prefix + "casesensitive"))
            : Option("Casesensitive");
        bool trimGetters = Option("trimgettertokens"), trimSetters = Option("trimsettertokens");
        bool enforceUnique = false;
        string encodingName = doc.Get(prefix + "charencoding").ToUpperInvariant();
        Encoding encoding = encodingName switch
        {
            "" or "UTF-8" or "UTF8" => new UTF8Encoding(false, true),
            "US-ASCII" or "ASCII" => Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            "ISO-8859-1" or "LATIN-1" => Encoding.Latin1,
            _ => throw new NotSupportedException("Unsupported map encoding: " + encodingName)
        };
        bool detectBom = encodingName is "" or "UTF-8" or "UTF8";
        using var reader = new StreamReader(dependency.ResolvedPath!, encoding, detectEncodingFromByteOrderMarks: detectBom);
        var buffer = new char[4096];
        var text = new StringBuilder();
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            if (text.Length + read > 4 * 1024 * 1024)
                throw new FormatException("Map exceeds the preview length limit.");
            text.Append(buffer, 0, read);
        }
        var csvRows = Csv(text.ToString(), cancellation).ToList();
        int rowOffset = 1;
        if (csvRows.Count > 0 && csvRows[0].Length > 0 && csvRows[0][0] == "!Flags")
        {
            foreach (string flag in csvRows[0].Skip(1).Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                bool value = !flag.EndsWith('-');
                switch (flag.TrimEnd('-'))
                {
                    case "Overwrite":
                        overwrite = value;
                        break;
                    case "CaseSens":
                        caseSensitive = value;
                        break;
                    case "TrimGetters":
                        trimGetters = value;
                        break;
                    case "TrimSetters":
                        trimSetters = value;
                        break;
                    case "EnfrcUniqID":
                        enforceUnique = value;
                        break;
                    default:
                        throw new NotSupportedException("Unsupported map flag: " + flag);
                }
            }
            csvRows.RemoveAt(0);
            rowOffset = 2;
        }
        if (csvRows.Count < 1)
            throw new FormatException("Map requires a header row.");
        string[] headers = csvRows[0].Select(s => s.Trim()).ToArray();
        if (headers.Distinct(StringComparer.Ordinal).Count() != headers.Length)
            throw new FormatException("Map headers must be unique.");

        var getterList = new List<Getter>();
        var setterList = new List<Setter>();
        for (int i = 0; i < headers.Length; i++)
        {
            string h = headers[i];
            if (ExpressionSetter.Match(h) is { Success: true } expr && IsTarget(expr.Groups["field"].Value))
            {
                string[] vars = expr.Groups["vars"].Value.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                setterList.Add(new(i, expr.Groups["field"].Value, vars));
            }
            else if (h.StartsWith("set.", StringComparison.Ordinal) && IsTarget(h[4..]))
                setterList.Add(new(i, h[4..], null));
            else if (h.StartsWith("regex.", StringComparison.Ordinal) && IsTarget(h[6..]))
                getterList.Add(new(i, GetterKind.Regex, h[6..]));
            else if (h.StartsWith("range.", StringComparison.Ordinal) && IsTarget(h[6..]))
                getterList.Add(new(i, GetterKind.Range, h[6..]));
            else if (IsTarget(h))
                getterList.Add(new(i, GetterKind.Exact, h));
            else
                throw new NotSupportedException($"Unsupported map header '{h}'. Use event.field, regex.event.field or range.event.field getters and set.event.field, set.additionaldata.name or set.expr(field|field).event.field setters.");
        }
        if (setterList.Count == 0)
            throw new FormatException("Map has no setters.");

        string Get(string value) => trimGetters ? value.Trim(' ', '\t') : value;
        var dataRows = new (string[] Values, int Row)[csvRows.Count - 1];
        var patterns = new Regex?[csvRows.Count - 1][];
        bool exactOnly = getterList.All(g => g.Kind == GetterKind.Exact);
        var rowsByKey = exactOnly
            ? new Dictionary<string, (string[] Values, int Row, int[] Duplicates)>(caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)
            : null;
        var seenKeys = new Dictionary<string, int>(caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        for (int r = 1; r < csvRows.Count; r++)
        {
            cancellation.ThrowIfCancellationRequested();
            string[] row = csvRows[r];
            int rowNumber = r + rowOffset;
            if (row.Length != headers.Length)
                throw new FormatException($"CSV row {rowNumber}: column count mismatch.");
            dataRows[r - 1] = (row, rowNumber);
            patterns[r - 1] = new Regex?[getterList.Count];
            for (int g = 0; g < getterList.Count; g++)
            {
                if (getterList[g].Kind != GetterKind.Regex)
                    continue;
                try
                {
                    var options2 = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                    patterns[r - 1][g] = new Regex(@"\A(?:" + JavaRegexCompat.RewritePossessiveQuantifiers(Get(row[getterList[g].Column])) + @")\z", options2, TimeSpan.FromMilliseconds(250));
                }
                catch (ArgumentException ex)
                {
                    throw new FormatException($"CSV row {rowNumber}: invalid regex getter: {ex.Message}");
                }
            }
            string key = CompiledMap.Key(getterList.Select(g => Get(row[g.Column])));
            if (seenKeys.TryGetValue(key, out int firstRow))
            {
                if (enforceUnique)
                    throw new FormatException($"Duplicate map getters in rows {firstRow} and {rowNumber} (EnfrcUniqID).");
                if (rowsByKey is not null)
                {
                    var existing = rowsByKey[key];
                    rowsByKey[key] = existing with
                    {
                        Duplicates = [.. existing.Duplicates, rowNumber]
                    };
                }
            }
            else
            {
                seenKeys[key] = rowNumber;
                rowsByKey?.Add(key, (row, rowNumber, []));
            }
        }
        return new(dependency.Stage, getterList.ToArray(), setterList.ToArray(), overwrite, caseSensitive,
            trimGetters, trimSetters, dataRows, patterns, rowsByKey);
    }

    public static void Apply(PropertiesDocument doc, MapDependency dependency, Dictionary<string, string?> fields,
        List<EventWrite> trace, CancellationToken cancellation) =>
        Load(doc, dependency, cancellation).Apply(fields, trace, cancellation);

    internal static IReadOnlyList<string[]> Csv(string text, CancellationToken cancellation)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var value = new StringBuilder();
        bool quoted = false, closedQuote = false;
        void Cell()
        {
            row.Add(value.ToString());
            value.Clear();
            closedQuote = false;
            if (row.Count > 128)
                throw new FormatException("CSV column limit exceeded.");
        }
        void Row()
        {
            bool content = row.Count > 0 || value.Length > 0 || closedQuote;
            Cell();
            if (content)
                rows.Add(row.ToArray());
            row.Clear();
            if (rows.Count > 100000)
                throw new FormatException("CSV row limit exceeded.");
        }
        for (int i = 0; i < text.Length; i++)
        {
            if (i % 4096 == 0)
                cancellation.ThrowIfCancellationRequested();
            char c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    value.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                    closedQuote = true;
                }
                else
                    value.Append(c);
            }
            else if (c == ',')
                Cell();
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                Row();
            }
            else if (c == '"' && value.Length == 0 && !closedQuote)
                quoted = true;
            else if (closedQuote || c == '"')
                value.Append(c); // Lenient like the connector's CSV reader: stray quotes are literal text.
            else
                value.Append(c);
        }
        if (quoted)
            throw new FormatException("Unclosed CSV quote.");
        if (value.Length > 0 || row.Count > 0 || closedQuote)
            Row();
        return rows;
    }
}
