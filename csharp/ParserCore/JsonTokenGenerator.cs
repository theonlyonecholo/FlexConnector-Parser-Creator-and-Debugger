using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ParserCore;

/// <summary>Drafts and applies JSON token declarations (trigger.node.location + token[n].location) and JSON parser proposals.</summary>
public static class JsonTokenGenerator
{
    private static readonly Dictionary<string, string> KnownFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src"] = "sourceAddress",
        ["srcip"] = "sourceAddress",
        ["sourceip"] = "sourceAddress",
        ["sourceaddress"] = "sourceAddress",
        ["clientip"] = "sourceAddress",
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
        ["action"] = "deviceAction",
        ["outcome"] = "deviceAction",
        ["result"] = "deviceAction",
        ["severity"] = "deviceSeverity",
        ["level"] = "deviceSeverity",
        ["host"] = "deviceHostName",
        ["hostname"] = "deviceHostName",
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
        ["time"] = "deviceReceiptTime"
    };

    public static IReadOnlyList<JsonTokenDefinition> Draft(string source, string sampleJson, string? triggerLocation = null)
    {
        var doc = new PropertiesDocument(source);
        string trigger = JsonParserEvaluator.NormalizePath(triggerLocation ?? doc.Get("trigger.node.location"));
        int existingCount = EventPipeline.Count(doc, "token.count", 5000);
        var result = new List<JsonTokenDefinition>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var usedLocations = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < existingCount; i++)
        {
            string prefix = $"token[{i}].";
            string name = doc.Get(prefix + "name");
            string location = doc.Get(prefix + "location");
            if (name.Length == 0 && location.Length == 0)
                continue;
            string normalizedLoc = JsonParserEvaluator.NormalizePath(location);
            string type = doc.Get(prefix + "type") is { Length: > 0 } t ? t : "String";
            string format = doc.Get(prefix + "format");
            bool isArray = doc.Get(prefix + "isarray").Equals("true", StringComparison.OrdinalIgnoreCase);
            if (name.Length > 0)
                usedNames.Add(name);
            if (location.Length > 0)
                usedLocations.Add(normalizedLoc);
            result.Add(new(result.Count, name, normalizedLoc, type, format, isArray));
        }

        if (!string.IsNullOrWhiteSpace(sampleJson))
        {
            var leaves = JsonParserEvaluator.InspectLeaves(sampleJson, trigger);
            foreach (var leaf in leaves)
            {
                if (result.Count >= 5000)
                    break;
                if (usedLocations.Contains(leaf.Path))
                    continue;
                string baseName = MakeTokenName(leaf.Path);
                string name = baseName;
                int suffix = 2;
                while (!usedNames.Add(name))
                    name = baseName + "_" + suffix++;
                usedLocations.Add(leaf.Path);
                result.Add(new(result.Count, name, leaf.Path, leaf.SuggestedType, ""));
            }
        }
        return result;
    }

    public static string Apply(string source, string triggerLocation, IReadOnlyList<JsonTokenDefinition> tokens)
    {
        if (tokens.Count > 5000)
            throw new FormatException("The generator limit is 5,000 tokens.");
        if (!tokens.Select(t => t.Index).SequenceEqual(Enumerable.Range(0, tokens.Count)))
            throw new FormatException("Token indices must start at zero and be consecutive.");
        if (tokens.Any(t => string.IsNullOrWhiteSpace(t.Name) || string.IsNullOrWhiteSpace(t.Location) || string.IsNullOrWhiteSpace(t.Type)))
            throw new FormatException("Every JSON token requires a name, location and type.");
        if (StructuredParserHelpers.DescribeDuplicateTokens(tokens.Select(t => (t.Index, t.Name.Trim()))) is string dupError)
            throw new FormatException(dupError);

        var doc = new PropertiesDocument(source);
        doc.RemoveWhere(key =>
        {
            if (!key.StartsWith("token[", StringComparison.Ordinal))
                return false;
            int end = key.IndexOf(']');
            return end > 6 && int.TryParse(key.AsSpan(6, end - 6), NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index >= tokens.Count;
        });
        doc.Set("trigger.node.location", JsonParserEvaluator.NormalizePath(triggerLocation));
        doc.Set("token.count", tokens.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var token in tokens)
        {
            string prefix = $"token[{token.Index}].";
            doc.Set(prefix + "name", token.Name.Trim());
            doc.Set(prefix + "location", JsonParserEvaluator.NormalizePath(token.Location));
            doc.Set(prefix + "type", token.Type.Trim());
            doc.Set(prefix + "format", token.Format.Length == 0 ? null : token.Format);
            doc.Set(prefix + "isarray", token.IsArray ? "true" : null);
        }
        return doc.Source;
    }

    public static ParserProposal SuggestParser(string sampleJson, string triggerLocation = "/", CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(sampleJson))
            throw new FormatException("Paste a valid JSON object, JSON array, or NDJSON sample.");
        if (sampleJson.Length > JsonParserEvaluator.MaxInputLength)
            throw new FormatException("Paste at most 4 MB of JSON.");

        var entries = JsonParserEvaluator.SplitBatchEntries(sampleJson, cancellation);
        if (entries.Count == 0)
            throw new FormatException("No JSON samples found.");
        string normalizedTrigger = JsonParserEvaluator.NormalizePath(triggerLocation);
        var discovered = new Dictionary<string, (string Type, List<string> Values)>(StringComparer.Ordinal);
        foreach (var entry in entries.Take(200))
        {
            cancellation.ThrowIfCancellationRequested();
            var leaves = JsonParserEvaluator.InspectLeaves(entry.Text, normalizedTrigger, cancellation);
            foreach (var leaf in leaves)
            {
                if (!discovered.TryGetValue(leaf.Path, out var existing))
                {
                    discovered[leaf.Path] = (leaf.SuggestedType, [leaf.Value]);
                }
                else
                {
                    string mergedType = existing.Type == leaf.SuggestedType ? existing.Type : "String";
                    existing.Values.Add(leaf.Value);
                    discovered[leaf.Path] = (mergedType, existing.Values);
                }
            }
        }
        if (discovered.Count == 0)
            throw new FormatException($"No JSON fields were found under trigger location '{normalizedTrigger}'.");

        var tokens = new List<JsonTokenDefinition>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var usedFields = new HashSet<string>(StringComparer.Ordinal);
        var mappings = new List<(string Field, string Token)>();
        int custom = 0;

        foreach (var (path, info) in discovered)
        {
            string baseName = MakeTokenName(path);
            string name = baseName;
            int suffix = 2;
            while (!usedNames.Add(name))
                name = baseName + "_" + suffix++;

            string leafSegment = JsonParserEvaluator.ParseSegments(path).LastOrDefault() ?? "";
            string leafKey = new string(leafSegment.Where(char.IsAsciiLetterOrDigit).ToArray());
            string field = KnownFields.TryGetValue(leafKey, out var known) ? "event." + known : "";
            string tokenType = info.Type;
            string tokenFormat = "";

            if (field == "event.deviceReceiptTime")
            {
                string? detectedFormat = DetectTimestampFormat(info.Values);
                if (detectedFormat is not null)
                {
                    tokenType = "TimeStamp";
                    tokenFormat = detectedFormat;
                }
                else
                {
                    field = "";
                    tokenType = "String";
                }
            }
            if (field.Length > 0 && EventMapping.Fields.TryGetValue(field, out var expectedType))
            {
                if (expectedType == "Integer" && tokenType != "Integer")
                    field = "";
                else if (expectedType == "IPAddress" && tokenType != "IPAddress")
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
            tokens.Add(new(tokens.Count, name, path, tokenType, tokenFormat));
            if (field.Length > 0)
                mappings.Add((field, name));
        }

        var doc = new PropertiesDocument("# Generated locally from JSON sample(s). Review trigger.node.location, token locations and mappings before deployment.\n");
        doc = new(Apply(doc.Source, normalizedTrigger, tokens));
        if (!mappings.Any(m => m.Field == "event.name"))
            doc.Set("event.name", EventMapping.Constant("JSON event"));
        foreach (var (field, token) in mappings)
            doc.Set(field, token);

        var evaluator = new JsonParserEvaluator(doc.Source);
        int matchedEvents = 0;
        var report = new StringBuilder();
        for (int i = 0; i < Math.Min(entries.Count, 200); i++)
        {
            var eval = evaluator.Evaluate(entries[i].Text, cancellation);
            if (!eval.Success)
                throw new FormatException($"Generated JSON parser failed on sample {i + 1}: {eval.Error ?? eval.Status}");
            matchedEvents += eval.Events.Count;
            report.AppendLine($"Sample {i + 1}: {eval.Events.Count} event(s) — {eval.Status}");
        }
        report.Insert(0, $"{Math.Min(entries.Count, 200)} sample(s) parsed; {matchedEvents} event(s) extracted; {tokens.Count} token(s).\n");
        report.AppendLine("Save as *.jsonparser.properties or *.sdkjsonfilereader.properties.");
        return new(doc.Source, report.ToString(), entries.Take(200).Select(e => e.Text).ToArray());
    }

    private static string? DetectTimestampFormat(IReadOnlyList<string> samples)
    {
        if (samples.Count == 0)
            return null;
        string[] candidates =
        [
            "yyyy-MM-dd'T'HH:mm:ss.SSSXXX",
            "yyyy-MM-dd'T'HH:mm:ssXXX",
            "yyyy-MM-dd HH:mm:ss.SSS",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy/MM/dd HH:mm:ss"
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

    public static string MakeTokenName(string path)
    {
        var parts = JsonParserEvaluator.ParseSegments(path)
            .Select(s => new string(s.Where(char.IsAsciiLetterOrDigit).ToArray()))
            .Where(s => s.Length > 0)
            .Select(s => char.ToUpperInvariant(s[0]) + s[1..])
            .ToArray();
        string combined = string.Concat(parts);
        if (combined.Length == 0 || !char.IsAsciiLetter(combined[0]))
            combined = "Field" + combined;
        return combined;
    }
}
