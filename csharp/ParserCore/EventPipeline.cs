using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ParserCore;

public sealed record EventWrite(string Stage, string Field, string? Before, string? After, string Status);
public sealed record EventPreview(string Family, string ParseState, string Route, bool Complete,
    IReadOnlyDictionary<string, string?> Fields, IReadOnlyList<EventWrite> Trace, IReadOnlyList<string> Diagnostics,
    IReadOnlyList<MapDependency> Dependencies);

/// <summary>Compiled event pipeline snapshot that parses configuration and loads dependencies once across multiple events.</summary>
public sealed class EventPipelineSession
{
    private const int MaxProcessorDepth = 8;

    private readonly PropertiesDocument doc;
    private readonly ParserInspection inspection;
    private readonly IReadOnlyList<MapDependency> dependencies;
    private readonly ParserEvaluator? evaluator;
    private readonly JsonParserEvaluator? jsonEvaluator;
    private readonly DelimitedParserEvaluator? delimitedEvaluator;
    private readonly KeyValueParserEvaluator? keyValueEvaluator;
    private readonly XmlParserEvaluator? xmlEvaluator;
    private readonly DatabaseParserEvaluator? databaseEvaluator;
    private readonly string? evaluatorError;
    private readonly string? dependencyRoot;
    private readonly string? categorizerRoot;
    private readonly bool hasCategorizer;
    private readonly bool hasSeverityMap;
    private readonly Regex? ignoreRegex;
    private readonly Regex? lineFilterRegex;
    private readonly string? lineRuleError;
    private readonly bool hasMultilineRule;
    private readonly TimeZoneInfo? resolvedTimeZone;
    private readonly string configuredTimeZone;
    private readonly (string Name, string Type, string Format)[] tokenDefs;
    private readonly int depth;
    private readonly ConcurrentDictionary<string, int[]> submessageGroups = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (MapFileProcessor.CompiledMap? Map, string? Error)> mapCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (EventPipelineSession? Session, string? Error)> processorCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (MapFileProcessor.CompiledMap? Map, string? Error)> nativeCache = new(StringComparer.Ordinal);

    public string Family => inspection.Family;

    /// <summary>Declared token names (token[n].name) in declaration order, without duplicates.</summary>
    public IReadOnlyList<string> TokenNames => tokenDefs.Select(t => t.Name).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

    public EventPipelineSession(string source, string? dependencyRoot = null, string? fileName = null, ParserEvaluator? evaluator = null)
        : this(source, dependencyRoot, fileName, evaluator, depth: 0, defaultKeyDelimiter: null, forcedFamily: null)
    {
    }

    private EventPipelineSession(string source, string? dependencyRoot, string? fileName, ParserEvaluator? evaluator,
        int depth, string? defaultKeyDelimiter, string? forcedFamily)
    {
        this.dependencyRoot = dependencyRoot;
        this.depth = depth;
        var includeProblems = new List<string>();
        source = PropertiesIncludes.Expand(source, dependencyRoot, includeProblems);
        doc = new PropertiesDocument(source);
        var inspected = ParserInspection.Inspect(doc, fileName);
        if (forcedFamily is not null && inspected.Family == "Unknown")
            inspected = new ParserInspection(forcedFamily, true, inspected.Diagnostics.Where(d => !d.StartsWith("Parser family:", StringComparison.Ordinal)).ToArray());
        if (includeProblems.Count > 0)
            inspected = inspected with
            {
                Diagnostics = inspected.Diagnostics.Concat(includeProblems).ToArray()
            };
        inspection = inspected;
        dependencies = MapFileProcessor.Inspect(doc, dependencyRoot);
        if (inspection.Supported)
        {
            try
            {
                switch (inspection.Family)
                {
                    case "Regex":
                        this.evaluator = evaluator ?? new ParserEvaluator(source);
                        break;
                    case "JSON":
                        jsonEvaluator = new JsonParserEvaluator(source);
                        break;
                    case "Delimited":
                        delimitedEvaluator = new DelimitedParserEvaluator(source);
                        break;
                    case "Key-value":
                        keyValueEvaluator = new KeyValueParserEvaluator(source, defaultKeyDelimiter ?? " ");
                        break;
                    case "XML":
                        xmlEvaluator = new XmlParserEvaluator(source);
                        break;
                    case "Database":
                        databaseEvaluator = new DatabaseParserEvaluator(source);
                        break;
                }
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                evaluatorError = ex.Message;
            }
        }
        bool hasEvaluator = this.evaluator is not null || jsonEvaluator is not null || delimitedEvaluator is not null ||
            keyValueEvaluator is not null || xmlEvaluator is not null || databaseEvaluator is not null;
        int tokenCount = hasEvaluator ? EventPipeline.Count(doc, "token.count", 5000) : 0;
        tokenDefs = Enumerable.Range(0, tokenCount).Select(i =>
        {
            string prefix = $"token[{i}].";
            return (doc.Get(prefix + "name"), doc.Get(prefix + "type"), doc.Get(prefix + "format"));
        }).ToArray();
        hasSeverityMap = doc.Values.Keys.Any(k => k.StartsWith("severity.map.", StringComparison.Ordinal));
        hasMultilineRule = doc.Values.ContainsKey("multiline.starts.regex") || doc.Values.ContainsKey("multiline.ends.regex");
        configuredTimeZone = doc.Get("event.deviceTimeZone");
        if (EventExpressions.TryResolveTimeZone(configuredTimeZone, out var tz))
            resolvedTimeZone = tz;
        try
        {
            string ignore = doc.Get("ignore.regex");
            if (ignore.Length > 0)
                ignoreRegex = new Regex(ignore, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
            string filter = doc.Get("line.filter.regex");
            if (filter.Length > 0)
                lineFilterRegex = new Regex(filter, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
        }
        catch (ArgumentException ex)
        {
            lineRuleError = "Invalid line filter regex: " + ex.Message;
        }
        categorizerRoot = dependencyRoot is null ? null : Path.Combine(dependencyRoot, "categorizer");
        hasCategorizer = categorizerRoot is not null && Directory.Exists(categorizerRoot);
    }

    public EventPreview Evaluate(string input, CancellationToken cancellation = default) =>
        EvaluateInternal(input, cancellation).Preview;

    public (ParserResult ParseSummary, EventPreview Preview) EvaluateWithSummary(string input, CancellationToken cancellation = default) =>
        EvaluateInternal(input, cancellation);

    /// <summary>Evaluates all triggered events in multi-event documents (JSON, XML, Database) or the single event for line-oriented parsers.</summary>
    public IReadOnlyList<EventPreview> EvaluateAll(string input, CancellationToken cancellation = default)
    {
        if (TryFilterEvent(input, out var filtered))
            return [filtered.Preview];
        if (inspection.Family == "JSON" && jsonEvaluator is not null)
        {
            var evaluated = jsonEvaluator.Evaluate(input, cancellation);
            if (!evaluated.Success || evaluated.Events.Count == 0)
                return [EvaluateJsonEvent(evaluated, null, cancellation).Preview];
            var results = new List<EventPreview>(evaluated.Events.Count);
            foreach (var ev in evaluated.Events)
            {
                cancellation.ThrowIfCancellationRequested();
                results.Add(EvaluateJsonEvent(evaluated, ev, cancellation).Preview);
            }
            return results;
        }
        if (inspection.Family == "XML" && xmlEvaluator is not null)
        {
            var evaluated = xmlEvaluator.Evaluate(input, cancellation);
            if (!evaluated.Success || evaluated.Events.Count == 0)
                return [EvaluateStructuredEvent(evaluated, null, xmlEvaluator.TriggerLocation, cancellation).Preview];
            var results = new List<EventPreview>(evaluated.Events.Count);
            foreach (var ev in evaluated.Events)
            {
                cancellation.ThrowIfCancellationRequested();
                results.Add(EvaluateStructuredEvent(evaluated, ev, xmlEvaluator.TriggerLocation, cancellation).Preview);
            }
            return results;
        }
        if (inspection.Family == "Database" && databaseEvaluator is not null)
        {
            var evaluated = databaseEvaluator.Evaluate(input, cancellation);
            if (!evaluated.Success || evaluated.Events.Count == 0)
                return [EvaluateStructuredEvent(evaluated, null, "query", cancellation).Preview];
            var results = new List<EventPreview>(evaluated.Events.Count);
            foreach (var ev in evaluated.Events)
            {
                cancellation.ThrowIfCancellationRequested();
                results.Add(EvaluateStructuredEvent(evaluated, ev, "query", cancellation).Preview);
            }
            return results;
        }
        return [Evaluate(input, cancellation)];
    }

    private bool TryFilterEvent(string input, out (ParserResult ParseSummary, EventPreview Preview) result)
    {
        result = default;
        if (lineRuleError is not null)
        {
            var diags = inspection.Diagnostics.Append(lineRuleError).ToList();
            var summary = new ParserResult(ParseState.Error, false, "", "—", lineRuleError, [], []);
            result = (summary, new(inspection.Family, "Configuration error", "—", false, new Dictionary<string, string?>(StringComparer.Ordinal), [], diags, dependencies));
            return true;
        }
        if (ignoreRegex is not null && ignoreRegex.IsMatch(input))
        {
            const string msg = "Event ignored by ignore.regex.";
            var diags = inspection.Diagnostics.Append(msg).ToList();
            var trace = new List<EventWrite> { new("Line filter", "ignore.regex", null, null, msg) };
            var summary = new ParserResult(ParseState.MainMismatch, false, "", "filtered", msg, [], []);
            result = (summary, new(inspection.Family, "Filtered", "filtered", true, new Dictionary<string, string?>(StringComparer.Ordinal), trace, diags, dependencies));
            return true;
        }
        if (lineFilterRegex is not null && !lineFilterRegex.IsMatch(input))
        {
            const string msg = "Event excluded by line.filter.regex.";
            var diags = inspection.Diagnostics.Append(msg).ToList();
            var trace = new List<EventWrite> { new("Line filter", "line.filter.regex", null, null, msg) };
            var summary = new ParserResult(ParseState.MainMismatch, false, "", "filtered", msg, [], []);
            result = (summary, new(inspection.Family, "Filtered", "filtered", true, new Dictionary<string, string?>(StringComparer.Ordinal), trace, diags, dependencies));
            return true;
        }
        return false;
    }

    private (ParserResult ParseSummary, EventPreview Preview) EvaluateInternal(string input, CancellationToken cancellation)
    {
        if (!inspection.Supported)
        {
            var diagnostics = inspection.Diagnostics.ToList();
            var summary = new ParserResult(ParseState.Error, false, "", "—", diagnostics.FirstOrDefault() ?? "Unsupported parser family.", [], []);
            return (summary, new(inspection.Family, "Not evaluated", "—", false, new Dictionary<string, string?>(StringComparer.Ordinal), [], diagnostics, dependencies));
        }
        if (TryFilterEvent(input, out var filtered))
            return filtered;
        if (inspection.Family == "Regex")
            return EvaluateRegex(input, cancellation);
        if (inspection.Family == "JSON")
        {
            if (jsonEvaluator is null)
                return ConfigError();
            var jsonResult = jsonEvaluator.Evaluate(input, cancellation);
            return EvaluateJsonEvent(jsonResult, jsonResult.Events.FirstOrDefault(), cancellation);
        }
        if (inspection.Family == "Delimited")
        {
            if (delimitedEvaluator is null)
                return ConfigError();
            var result = delimitedEvaluator.Evaluate(input, cancellation);
            return EvaluateStructuredEvent(result, result.Events.FirstOrDefault(), $"delimiter={DelimitedParserEvaluator.DisplayDelimiter(delimitedEvaluator.Delimiter)}", cancellation);
        }
        if (inspection.Family == "Key-value")
        {
            if (keyValueEvaluator is null)
                return ConfigError();
            var result = keyValueEvaluator.Evaluate(input, cancellation);
            return EvaluateStructuredEvent(result, result.Events.FirstOrDefault(), $"kv({DelimitedParserEvaluator.DisplayDelimiter(keyValueEvaluator.KeyDelimiter)})", cancellation);
        }
        if (inspection.Family == "XML")
        {
            if (xmlEvaluator is null)
                return ConfigError();
            var result = xmlEvaluator.Evaluate(input, cancellation);
            return EvaluateStructuredEvent(result, result.Events.FirstOrDefault(), xmlEvaluator.TriggerLocation, cancellation);
        }
        if (inspection.Family == "Database")
        {
            if (databaseEvaluator is null)
                return ConfigError();
            var result = databaseEvaluator.Evaluate(input, cancellation);
            return EvaluateStructuredEvent(result, result.Events.FirstOrDefault(), "query", cancellation);
        }
        return ConfigError();
    }

    private (ParserResult ParseSummary, EventPreview Preview) ConfigError()
    {
        string message = evaluatorError ?? "Configuration error";
        var diagnostics = inspection.Diagnostics.Append(message).ToList();
        var summary = new ParserResult(ParseState.Error, false, "", "—", message, [], []);
        return (summary, new(inspection.Family, "Configuration error", "—", false, new Dictionary<string, string?>(StringComparer.Ordinal), [], diagnostics, dependencies));
    }

    private (ParserResult ParseSummary, EventPreview Preview) EvaluateStructuredEvent(
        StructuredEvaluationResult evaluated, StructuredEventResult? ev, string defaultRoute, CancellationToken cancellation)
    {
        var diagnostics = inspection.Diagnostics.ToList();
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        var trace = new List<EventWrite>();
        bool complete = inspection.Diagnostics.Count == 0;
        void Issue(string message)
        {
            complete = false;
            diagnostics.Add(message);
        }
        if (!evaluated.Success || ev is null)
        {
            string description = evaluated.Error ?? evaluated.Status;
            Issue(description);
            var failedSummary = new ParserResult(ParseState.MainMismatch, false, "", defaultRoute, description, [], []);
            return (failedSummary, new(inspection.Family, ParseState.MainMismatch.ToString(), defaultRoute, false, fields, trace, diagnostics, dependencies));
        }
        if (inspection.Family == "Database")
            diagnostics.Add("Database query is simulated offline against sample rows; no JDBC connection is executed.");
        if (evaluated.Events.Count > 1 && ev.EventIndex == 0)
            diagnostics.Add($"{inspection.Family} matched {evaluated.Events.Count} events; showing event 1 ({ev.Route}).");

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        var context = new Dictionary<string, string?>(StringComparer.Ordinal);
        CheckTimeZone(diagnostics, Issue);

        if (xmlEvaluator is not null)
            diagnostics.AddRange(xmlEvaluator.Warnings);
        var rawByName = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var extracted in ev.Tokens)
        {
            if (extracted.Found && extracted.Value is not null)
                rawByName[extracted.Name] = extracted.Value;
            else
                rawByName.TryAdd(extracted.Name, null);
        }

        ConvertTokens(rawByName, tokens, context, trace, diagnostics, Issue, cancellation);

        foreach (var (key, value) in ev.AdditionalData)
        {
            fields[key] = value;
            context[key] = value;
            trace.Add(new($"{inspection.Family} additional data", key, null, value, "Extracted"));
        }

        RunPostExtractionStages(tokens, fields, context, trace, diagnostics, Issue, parsed: null, input: "", cancellation);

        var summary = new ParserResult(ParseState.Matched, true, "", ev.Route, evaluated.Status, [], []);
        return (summary, new(inspection.Family, ParseState.Matched.ToString(), ev.Route, complete, fields, trace, diagnostics, dependencies));
    }

    private (ParserResult ParseSummary, EventPreview Preview) EvaluateJsonEvent(
        JsonEvaluationResult evaluated, JsonEventResult? ev, CancellationToken cancellation)
    {
        var diagnostics = inspection.Diagnostics.ToList();
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        var trace = new List<EventWrite>();
        bool complete = inspection.Diagnostics.Count == 0;
        void Issue(string message)
        {
            complete = false;
            diagnostics.Add(message);
        }
        if (!evaluated.Success || ev is null)
        {
            string description = evaluated.Error ?? evaluated.Status;
            Issue(description);
            var failedSummary = new ParserResult(ParseState.MainMismatch, false, "", jsonEvaluator?.TriggerLocation ?? "/", description, [], []);
            return (failedSummary, new(inspection.Family, ParseState.MainMismatch.ToString(), jsonEvaluator?.TriggerLocation ?? "/", false, fields, trace, diagnostics, dependencies));
        }
        if (evaluated.Events.Count > 1 && ev.EventIndex == 0)
            diagnostics.Add($"JSON trigger matched {evaluated.Events.Count} events; showing event 1 ({ev.TriggerPath}).");
        if (jsonEvaluator is not null)
            diagnostics.AddRange(jsonEvaluator.Warnings);

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        var context = new Dictionary<string, string?>(StringComparer.Ordinal);
        CheckTimeZone(diagnostics, Issue);

        var rawByName = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var extracted in ev.Tokens)
        {
            if (extracted.Found && extracted.Value is not null)
                rawByName[extracted.Name] = extracted.Value;
            else
                rawByName.TryAdd(extracted.Name, null);
        }

        ConvertTokens(rawByName, tokens, context, trace, diagnostics, Issue, cancellation);

        foreach (var (key, value) in ev.AdditionalData)
        {
            fields[key] = value;
            context[key] = value;
            trace.Add(new("JSON additional data", key, null, value, "Extracted"));
        }

        RunPostExtractionStages(tokens, fields, context, trace, diagnostics, Issue, parsed: null, input: "", cancellation);

        var summary = new ParserResult(ParseState.Matched, true, "", ev.TriggerPath, evaluated.Status, [], []);
        return (summary, new(inspection.Family, ParseState.Matched.ToString(), ev.TriggerPath, complete, fields, trace, diagnostics, dependencies));
    }

    private (ParserResult ParseSummary, EventPreview Preview) EvaluateRegex(string input, CancellationToken cancellation)
    {
        var diagnostics = inspection.Diagnostics.ToList();
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        var trace = new List<EventWrite>();
        bool complete = inspection.Diagnostics.Count == 0;
        string state = "Not evaluated", route = "—";
        ParserResult summary = new(ParseState.Error, false, "", "—", "Not evaluated", [], []);
        EventPreview Result() => new(inspection.Family, state, route, complete, fields, trace, diagnostics, dependencies);
        void Issue(string message)
        {
            complete = false;
            diagnostics.Add(message);
        }
        if (evaluator is null)
        {
            string message = evaluatorError ?? "Configuration error";
            Issue(message);
            state = "Configuration error";
            summary = new(ParseState.Error, false, "", "—", message, [], []);
            return (summary, Result());
        }
        ParserResult parsed = evaluator.Evaluate(input, true, cancellation);
        summary = parsed with
        {
            Captures = [],
            Attempts = []
        };
        state = parsed.State.ToString();
        route = parsed.Route;
        if (!parsed.Success)
        {
            Issue(parsed.Description);
            return (summary, Result());
        }
        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        var context = new Dictionary<string, string?>(StringComparer.Ordinal);
        CheckTimeZone(diagnostics, Issue);
        var rawByName = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var capture in parsed.Captures)
            if (capture.Stage == "Token" && !rawByName.ContainsKey(capture.Name))
                rawByName[capture.Name] = input.Substring(capture.Index, capture.Length);

        ConvertTokens(rawByName, tokens, context, trace, diagnostics, Issue, cancellation);
        RunPostExtractionStages(tokens, fields, context, trace, diagnostics, Issue, parsed, input, cancellation);
        return (summary, Result());
    }

    private void CheckTimeZone(List<string> diagnostics, Action<string> issue)
    {
        if (configuredTimeZone.Length == 0)
            return;
        if (resolvedTimeZone is null)
            issue($"Configured deviceTimeZone '{configuredTimeZone}' could not be resolved by the local preview.");
        else if (resolvedTimeZone != TimeZoneInfo.Utc)
            diagnostics.Add($"Applying configured deviceTimeZone '{resolvedTimeZone.Id}' to timestamps without explicit offsets.");
    }

    private void ConvertTokens(Dictionary<string, string?> rawByName, Dictionary<string, string?> tokens,
        Dictionary<string, string?> context, List<EventWrite> trace, List<string> diagnostics,
        Action<string> issue, CancellationToken cancellation)
    {
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, type, format) in tokenDefs)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!seenNames.Add(name))
                continue;
            string? raw = rawByName.GetValueOrDefault(name);
            try
            {
                string? converted = EventExpressions.Convert(raw, type, format, resolvedTimeZone);
                tokens[name] = converted;
                context[name] = converted;
                trace.Add(new("Token conversion", name, raw, converted, "Converted"));
                if (type == "TimeStamp" && (resolvedTimeZone is null || resolvedTimeZone == TimeZoneInfo.Utc))
                    diagnostics.Add(name + ": timestamps without offsets are interpreted in UTC by this local preview.");
            }
            catch (Exception ex) when (ex is FormatException or NotSupportedException)
            {
                issue(name + ": " + ex.Message);
            }
        }
    }

    private void RunPostExtractionStages(Dictionary<string, string?> tokens, Dictionary<string, string?> fields,
        Dictionary<string, string?> context, List<EventWrite> trace, List<string> diagnostics,
        Action<string> issue, ParserResult? parsed, string input, CancellationToken cancellation)
    {
        bool complete = true;
        void LocalIssue(string message)
        {
            complete = false;
            issue(message);
        }
        void Assign(string field, string expression, string stage, string type = "", string format = "")
        {
            cancellation.ThrowIfCancellationRequested();
            string? before = fields.GetValueOrDefault(field);
            try
            {
                if (!EventPipeline.IsAssignment(field))
                    throw new NotSupportedException("Unsupported target field: " + field);
                string? value = EventExpressions.Evaluate(expression, context, 0, resolvedTimeZone);
                if (type.Length > 0 && type != "null")
                    value = EventExpressions.Convert(value, type, format == "null" ? "" : format, resolvedTimeZone);
                if (value is not null && EventFieldCatalog.BuiltIn.TryGetValue(field, out var definition))
                {
                    if (definition.Type is "Integer" or "Long" or "IPAddress")
                        value = EventExpressions.Convert(value, definition.Type, "", resolvedTimeZone);
                    if (definition.Type == "TimeStamp")
                        value = EventExpressions.Convert(value, "Long", "", resolvedTimeZone);
                }
                fields[field] = value;
                context[field] = value;
                trace.Add(new(stage, field, before, value, "Assigned"));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or NotSupportedException)
            {
                fields.Remove(field);
                if (tokens.TryGetValue(field, out var tokenVal))
                    context[field] = tokenVal;
                else
                    context.Remove(field);
                trace.Add(new(stage, field, before, null, "Unresolved: " + ex.Message));
                LocalIssue(stage + " / " + field + ": " + ex.Message);
            }
        }
        void Mappings(string prefix, string stage)
        {
            foreach (var item in doc.Values.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal) && EventPipeline.IsAssignment(p.Key[prefix.Length..])))
                Assign(item.Key[prefix.Length..], item.Value, stage);
        }
        void Conditions(string prefix)
        {
            for (int i = 0; i < EventPipeline.Count(doc, prefix + "conditionalmap.count", 1000); i++)
            {
                cancellation.ThrowIfCancellationRequested();
                string key = prefix + $"conditionalmap[{i}].";
                string reference = doc.Get(key + "token");
                bool byToken = reference.Length > 0;
                if (!byToken)
                    reference = doc.Get(key + "field");
                if (byToken && doc.Get(key + "field").Length > 0)
                {
                    LocalIssue(key + "Configure either token or field, not both.");
                    continue;
                }
                var values = byToken ? tokens : fields;
                if (!values.TryGetValue(reference, out var value))
                {
                    LocalIssue(key + "Unresolved condition reference: " + reference);
                    continue;
                }
                int branches = EventPipeline.Count(doc, key + "mappings.count", 1000);
                for (int j = 0; j < branches; j++)
                {
                    string branch = key + $"mappings[{j}].";
                    string delimiter = doc.Get(branch + "delimiter");
                    if (delimiter.Length == 0)
                        delimiter = ",";
                    if (!doc.Values.ContainsKey(branch + "values") ||
                        value is not null && doc.Get(branch + "values").Split(delimiter, StringSplitOptions.None).Contains(value))
                    {
                        trace.Add(new(branch, reference, value, value, "Selected conditional branch"));
                        Mappings(branch, branch);
                        break;
                    }
                }
            }
        }

        try
        {
            Mappings("", "Main mapping");
            Conditions("");
            if (parsed is not null && parsed.UsedSubmessage is int message && parsed.UsedPattern is int pattern)
            {
                string prefix = $"submessage[{message}].pattern[{pattern}].";
                var bodyCaptures = parsed.Captures.Where(c => c.Stage == "Submessage" && c.Group > 0).ToArray();
                string[] names = doc.Get(prefix + "fields").Split(',');
                string[] types = doc.Get(prefix + "types").Split(',');
                string[] formats = SplitFormats(doc.Get(prefix + "formats"));
                string delimiter = doc.Get(prefix + "mappings.delimiter");
                if (delimiter.Length == 0)
                    delimiter = "|";
                if (delimiter.Length != 1)
                    throw new NotSupportedException("Only single-character submessage mapping delimiters are supported.");
                var mappings = doc.Values.ContainsKey(prefix + "mappings")
                    ? EventExpressions.Split(doc.Get(prefix + "mappings"), delimiter[0]) : [];
                int[] groupNumbers = submessageGroups.GetOrAdd(prefix, _ =>
                {
                    var bodyRegex = new Regex(JavaRegexCompat.RewritePossessiveQuantifiers(doc.Get(prefix + "regex")), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
                    return bodyRegex.GetGroupNumbers().Where(n => n > 0).ToArray();
                });
                foreach (int number in groupNumbers)
                {
                    string key = "$" + number;
                    tokens[key] = null;
                    context[key] = null;
                }
                foreach (var c in bodyCaptures)
                {
                    string key = "$" + c.Group;
                    string captured = input.Substring(c.Index, c.Length);
                    tokens[key] = captured;
                    context[key] = captured;
                }
                for (int i = 0; i < names.Length; i++)
                {
                    if (names[i].Trim().Length == 0)
                        continue;
                    string expression = mappings.Count == 0 ? "$" + (i + 1) :
                        i < mappings.Count ? mappings[i] : throw new FormatException("Submessage mapping/field count mismatch.");
                    Assign(names[i].Trim(), expression, prefix, i < types.Length ? types[i].Trim() : "", i < formats.Length ? formats[i].Trim() : "");
                }
                if (mappings.Count != 0 && mappings.Count != names.Length)
                    LocalIssue(prefix + "Mapping count does not match fields.");
                string extra = doc.Get(prefix + "extramappings");
                string extraDelimiter = doc.Get(prefix + "extramappings.delimiter");
                if (extraDelimiter.Length == 0)
                    extraDelimiter = "|";
                if (extra.Length > 0)
                {
                    if (extraDelimiter.Length != 1)
                        throw new NotSupportedException("Only single-character extra mapping delimiters are supported.");
                    foreach (var assignment in EventExpressions.Split(extra, extraDelimiter[0]))
                    {
                        int equal = assignment.IndexOf('=');
                        if (equal < 1)
                            throw new FormatException("Malformed extra mapping.");
                        Assign(assignment[..equal].Trim(), assignment[(equal + 1)..], prefix + "extramappings");
                    }
                }
                Conditions(prefix);
            }
            if (dependencies.Count > 0)
                diagnostics.Add("Dependency paths are relative to the selected root. Map files without charencoding use strict UTF-8 in this preview.");
            foreach (var dependency in dependencies)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!CheckProcessorCondition(dependency, tokens, fields, trace, LocalIssue, out bool conditionError))
                {
                    if (conditionError)
                        break;
                    continue;
                }
                if (dependency.Status != "Ready")
                {
                    LocalIssue(dependency.Stage + ": " + dependency.Status);
                    break;
                }
                if (dependency.Type == "map")
                {
                    var loaded = mapCache.GetOrAdd(dependency.Stage, _ =>
                    {
                        try
                        {
                            return (MapFileProcessor.Load(doc, dependency, cancellation), null);
                        }
                        catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
                        {
                            return (null, ex.Message);
                        }
                    });
                    if (loaded.Error is not null)
                    {
                        LocalIssue(dependency.Stage + ": " + loaded.Error);
                        break;
                    }
                    try
                    {
                        loaded.Map!.Apply(fields, trace, cancellation);
                        foreach (var kv in fields)
                            context[kv.Key] = kv.Value;
                    }
                    catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException)
                    {
                        LocalIssue(dependency.Stage + ": " + ex.Message);
                        break;
                    }
                }
                else if (dependency.Type is "json" or "regex" or "delimited" or "keyvalue" or "standardkeyvalue" or "xml")
                {
                    if (!ApplyParserExtraProcessor(dependency, fields, context, trace, diagnostics, LocalIssue, cancellation))
                        break;
                }
                else if (dependency.Type == "ntsubparser")
                {
                    if (!ApplyNtSubparser(dependency, fields, context, trace, diagnostics, LocalIssue, cancellation))
                        break;
                }
                else
                {
                    LocalIssue(dependency.Stage + ": unsupported processor type " + dependency.Type);
                    break;
                }
            }
            if (hasSeverityMap)
            {
                string? deviceSeverity = fields.GetValueOrDefault("event.deviceSeverity");
                if (deviceSeverity is not null)
                {
                    var (normalized, ambiguous, summaryText) = AdvancedConfiguration.EvaluateSeverity(doc, deviceSeverity);
                    string? before = fields.GetValueOrDefault("event.agentSeverity");
                    if (ambiguous)
                    {
                        trace.Add(new("Severity map", "event.agentSeverity", before, null, summaryText));
                        LocalIssue(summaryText);
                    }
                    else if (normalized is not null)
                    {
                        fields["event.agentSeverity"] = normalized;
                        context["event.agentSeverity"] = normalized;
                        trace.Add(new("Severity map", "event.agentSeverity", before, normalized, summaryText));
                    }
                    else
                    {
                        trace.Add(new("Severity map", "event.agentSeverity", before, before, summaryText));
                    }
                }
                else
                {
                    trace.Add(new("Severity map", "event.agentSeverity", null, null, "Skipped: event.deviceSeverity is unset"));
                }
            }
            if (hasMultilineRule)
                diagnostics.Add("Multiline assembly rules apply when opening files in Test log file…; single-event preview evaluates the pasted event as-is.");
            if (depth == 0 && hasCategorizer)
            {
                if (!complete || inspection.Diagnostics.Count > 0)
                    diagnostics.Add("Native categorizer skipped because earlier processing is incomplete.");
                else
                {
                    var categoryTrace = new List<EventWrite>();
                    try
                    {
                        CategoryMap.ApplyNative(categorizerRoot!, fields, categoryTrace, cancellation, nativeCache);
                    }
                    catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
                    {
                        LocalIssue(ex.Message);
                    }
                    trace.AddRange(categoryTrace.Select(t => t with { Stage = "Categorizer" }));
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException)
        {
            LocalIssue(ex.Message);
        }
    }

    private bool CheckProcessorCondition(MapDependency dependency, Dictionary<string, string?> tokens,
        Dictionary<string, string?> fields, List<EventWrite> trace, Action<string> issue, out bool error)
    {
        error = false;
        string prefix = dependency.Stage + ".";
        string fieldName = doc.Get(prefix + "conditionfield");
        if (fieldName.Length == 0)
            return true;
        string condType = doc.Get(prefix + "conditiontype");
        if (condType.Length == 0)
            condType = "equals";
        string rawValues = doc.Get(prefix + "conditionvalues");
        string delim = doc.Get(prefix + "conditionvalues.delimiter");
        if (delim.Length == 0)
            delim = ",";
        string[] candidates = rawValues.Length == 0 ? [] : rawValues.Split(delim, StringSplitOptions.None).Select(s => s.Trim()).ToArray();
        string? actual = fields.TryGetValue(fieldName, out var fv) ? fv : tokens.GetValueOrDefault(fieldName);

        bool matched;
        try
        {
            matched = condType.ToLowerInvariant() switch
            {
                "equals" or "equal" or "in" => actual is not null && candidates.Any(c => string.Equals(actual, c, StringComparison.Ordinal)),
                "equalsignorecase" or "equalignorecase" or "inignorecase" => actual is not null && candidates.Any(c => string.Equals(actual, c, StringComparison.OrdinalIgnoreCase)),
                "notequals" or "notequal" or "notin" => actual is null || candidates.All(c => !string.Equals(actual, c, StringComparison.Ordinal)),
                "notequalsignorecase" or "notequalignorecase" => actual is null || candidates.All(c => !string.Equals(actual, c, StringComparison.OrdinalIgnoreCase)),
                "contains" => actual is not null && candidates.Any(c => actual.Contains(c, StringComparison.Ordinal)),
                "containsignorecase" => actual is not null && candidates.Any(c => actual.Contains(c, StringComparison.OrdinalIgnoreCase)),
                "notcontains" => actual is null || candidates.All(c => !actual.Contains(c, StringComparison.Ordinal)),
                "startswith" => actual is not null && candidates.Any(c => actual.StartsWith(c, StringComparison.Ordinal)),
                "endswith" => actual is not null && candidates.Any(c => actual.EndsWith(c, StringComparison.Ordinal)),
                "regex" or "matches" => actual is not null && candidates.Any(c => Regex.IsMatch(actual, c, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250))),
                "isnull" => actual is null,
                "isnotnull" => actual is not null,
                "isempty" => string.IsNullOrEmpty(actual),
                "isnotempty" => !string.IsNullOrEmpty(actual),
                _ => throw new NotSupportedException($"Unsupported conditiontype '{condType}' on {dependency.Stage}.")
            };
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            error = true;
            issue(dependency.Stage + ": " + ex.Message);
            return false;
        }

        if (!matched)
        {
            trace.Add(new(dependency.Stage, fieldName, actual, actual, $"Skipped: condition {condType}({rawValues}) not met"));
            return false;
        }
        trace.Add(new(dependency.Stage, fieldName, actual, actual, $"Condition {condType}({rawValues}) matched"));
        return true;
    }

    private bool ApplyParserExtraProcessor(MapDependency dependency, Dictionary<string, string?> fields,
        Dictionary<string, string?> context, List<EventWrite> trace, List<string> diagnostics,
        Action<string> issue, CancellationToken cancellation)
    {
        if (depth >= MaxProcessorDepth)
        {
            issue(dependency.Stage + ": maximum nested extra-processor depth exceeded.");
            return false;
        }
        string expectedFamily = dependency.Type switch
        {
            "json" => "JSON",
            "regex" => "Regex",
            "delimited" => "Delimited",
            "keyvalue" or "standardkeyvalue" => "Key-value",
            "xml" => "XML",
            _ => ""
        };
        string? defaultKeyDelimiter = dependency.Type == "standardkeyvalue" ? "," : null;
        string prefix = dependency.Stage + ".";
        string sourceField = doc.Get(prefix + "field");
        if (sourceField.Length == 0)
            sourceField = "event.message";
        bool overrideMappings = !doc.Values.ContainsKey(prefix + "overrideeventmappings") ||
            bool.Parse(doc.Get(prefix + "overrideeventmappings"));
        bool clearAfter = doc.Values.ContainsKey(prefix + "clearfieldafterparsing") &&
            bool.Parse(doc.Get(prefix + "clearfieldafterparsing"));

        string? payload = fields.GetValueOrDefault(sourceField);
        if (string.IsNullOrWhiteSpace(payload))
        {
            trace.Add(new(dependency.Stage, sourceField, payload, payload, "Skipped: source field is empty"));
            return true;
        }

        var loaded = processorCache.GetOrAdd(dependency.Stage, _ =>
        {
            try
            {
                var subDoc = PropertiesDocument.Load(dependency.ResolvedPath!);
                var subSession = new EventPipelineSession(subDoc.Source, dependencyRoot, dependency.ResolvedPath, null,
                    depth + 1, defaultKeyDelimiter, forcedFamily: expectedFamily);
                if (subSession.Family != expectedFamily)
                    return (null, $"Referenced file is '{subSession.Family}', expected {expectedFamily}.");
                return (subSession, null);
            }
            catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
            {
                return (null, ex.Message);
            }
        });
        if (loaded.Error is not null)
        {
            issue(dependency.Stage + ": " + loaded.Error);
            return false;
        }

        var subPreview = loaded.Session!.Evaluate(payload, cancellation);
        if (!MergeProcessorResult(dependency.Stage, expectedFamily, subPreview, overrideMappings, fields, context, trace, diagnostics, issue))
            return false;
        if (clearAfter)
            ClearProcessedField(dependency.Stage, sourceField, fields, context, trace);
        return true;
    }

    /// <summary>
    /// Windows NT event subparser (extraprocessor[n].type=ntsubparser). The event source read from
    /// eventsourcefield (the part before "=" when the field holds "Source=Message") selects
    /// nt/nt_eventlog.&lt;source&gt;.sdkrfilereader.properties, lower-cased without spaces or punctuation, with
    /// nt/nt_eventlog.common.sdkrfilereader.properties as the fallback. The subparser parses
    /// "Source=Message", built from eventnamefield, and routes submessages by source.
    /// </summary>
    private bool ApplyNtSubparser(MapDependency dependency, Dictionary<string, string?> fields,
        Dictionary<string, string?> context, List<EventWrite> trace, List<string> diagnostics,
        Action<string> issue, CancellationToken cancellation)
    {
        if (depth >= MaxProcessorDepth)
        {
            issue(dependency.Stage + ": maximum nested extra-processor depth exceeded.");
            return false;
        }
        string prefix = dependency.Stage + ".";
        string sourceField = doc.Get(prefix + "eventsourcefield");
        if (sourceField.Length == 0)
        {
            issue(dependency.Stage + ": ntsubparser requires eventsourcefield.");
            return false;
        }
        string nameField = doc.Get(prefix + "eventnamefield") is { Length: > 0 } n ? n : sourceField;
        bool overrideMappings = !doc.Values.ContainsKey(prefix + "overrideeventmappings") ||
            bool.Parse(doc.Get(prefix + "overrideeventmappings"));
        bool clearAfter = doc.Values.ContainsKey(prefix + "clearfieldafterparsing") &&
            bool.Parse(doc.Get(prefix + "clearfieldafterparsing"));

        string? sourceValue = fields.GetValueOrDefault(sourceField);
        if (string.IsNullOrWhiteSpace(sourceValue))
        {
            trace.Add(new(dependency.Stage, sourceField, sourceValue, sourceValue, "Skipped: event source field is empty"));
            return true;
        }
        int equal = sourceValue.IndexOf('=');
        string eventSource = (equal > 0 ? sourceValue[..equal] : sourceValue).Trim();
        string? nameValue = fields.GetValueOrDefault(nameField);
        string payload = nameValue is not null && nameValue.IndexOf('=') is var e && e > 0 &&
            string.Equals(nameValue[..e].Trim(), eventSource, StringComparison.OrdinalIgnoreCase)
            ? nameValue
            : eventSource + "=" + (nameValue == sourceValue ? "" : nameValue ?? "");

        string normalized = new string(eventSource.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        string? path = normalized.Length == 0 ? null
            : PropertiesIncludes.Resolve(dependencyRoot!, $"nt/nt_eventlog.{normalized}.sdkrfilereader.properties");
        path ??= PropertiesIncludes.Resolve(dependencyRoot!, "nt/nt_eventlog.common.sdkrfilereader.properties");
        if (path is null)
        {
            trace.Add(new(dependency.Stage, sourceField, sourceValue, sourceValue,
                $"Skipped: no nt/nt_eventlog.{normalized}.sdkrfilereader.properties or nt_eventlog.common fallback"));
            diagnostics.Add($"{dependency.Stage}: no NT subparser for event source '{eventSource}'.");
            return true;
        }
        trace.Add(new(dependency.Stage, sourceField, sourceValue, sourceValue,
            $"Event source '{eventSource}' → {Path.GetFileName(path)}"));

        var loaded = processorCache.GetOrAdd(dependency.Stage + "|" + path, _ =>
        {
            try
            {
                var subDoc = PropertiesDocument.Load(path);
                return (new EventPipelineSession(subDoc.Source, dependencyRoot, path, null, depth + 1, null, forcedFamily: "Regex"), null);
            }
            catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
            {
                return (null, ex.Message);
            }
        });
        if (loaded.Error is not null)
        {
            issue(dependency.Stage + ": " + loaded.Error);
            return false;
        }
        var subPreview = loaded.Session!.Evaluate(payload, cancellation);
        if (!MergeProcessorResult(dependency.Stage, "NT subparser", subPreview, overrideMappings, fields, context, trace, diagnostics, issue))
            return false;
        if (clearAfter)
            ClearProcessedField(dependency.Stage, nameField, fields, context, trace);
        return true;
    }

    private static bool MergeProcessorResult(string stage, string label, EventPreview subPreview, bool overrideMappings,
        Dictionary<string, string?> fields, Dictionary<string, string?> context, List<EventWrite> trace,
        List<string> diagnostics, Action<string> issue)
    {
        foreach (var entry in subPreview.Trace)
            trace.Add(entry with
            {
                Stage = stage + " / " + entry.Stage
            });
        foreach (string d in subPreview.Diagnostics)
            diagnostics.Add(stage + ": " + d);
        if (!subPreview.Complete)
        {
            issue($"{stage}: {label} processor incomplete ({subPreview.ParseState}).");
            return false;
        }
        foreach (var (field, value) in subPreview.Fields)
        {
            string? before = fields.GetValueOrDefault(field);
            if (before is not null && !overrideMappings)
                trace.Add(new(stage, field, before, before, "Retained (overrideeventmappings=false)"));
            else
            {
                fields[field] = value;
                context[field] = value;
                trace.Add(new(stage, field, before, value, $"Assigned from {label} processor"));
            }
        }
        return true;
    }

    private static void ClearProcessedField(string stage, string field, Dictionary<string, string?> fields,
        Dictionary<string, string?> context, List<EventWrite> trace)
    {
        if (!fields.TryGetValue(field, out string? before))
            return;
        fields.Remove(field);
        context.Remove(field);
        trace.Add(new(stage, field, before, null, "Cleared after parsing"));
    }

    private static string[] SplitFormats(string formats)
    {
        if (formats.Length == 0)
            return [""];
        var parts = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < formats.Length; i++)
        {
            char c = formats[i];
            if (c == '\'')
            {
                inQuotes = !inQuotes;
                current.Append(c);
            }
            else if (c == ',' && !inQuotes)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
                current.Append(c);
        }
        parts.Add(current.ToString());
        return parts.ToArray();
    }
}

/// <summary>Deterministic local preview of supported event-processing stages, with explicit incompleteness.</summary>
public static class EventPipeline
{
    public static bool IsAssignment(string key) => EventMapping.IsMappingTarget(key);

    public static EventPreview Evaluate(string source, string input, string? dependencyRoot = null,
        string? fileName = null, CancellationToken cancellation = default) =>
        new EventPipelineSession(source, dependencyRoot, fileName).Evaluate(input, cancellation);

    internal static int Count(PropertiesDocument doc, string key, int max)
    {
        if (!doc.Values.ContainsKey(key))
            return 0;
        if (!int.TryParse(doc.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count < 0 || count > max)
            throw new FormatException($"{key} must be between 0 and {max}.");
        return count;
    }
}
