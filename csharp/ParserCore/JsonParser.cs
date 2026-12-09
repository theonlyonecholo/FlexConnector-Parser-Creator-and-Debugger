using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ParserCore;

public sealed record JsonTokenDefinition(int Index, string Name, string Location, string Type, string Format, bool IsArray = false);
public sealed record JsonLeaf(string Path, string Value, string SuggestedType, int ValueIndex, int ValueLength);
public sealed record JsonExtractedToken(int Index, string Name, string Location, bool Found, string? Value, int ValueIndex, int ValueLength);
public sealed record JsonEventResult(int EventIndex, string TriggerPath, IReadOnlyList<JsonExtractedToken> Tokens,
    IReadOnlyDictionary<string, string?> AdditionalData);
public sealed record JsonEvaluationResult(bool Success, string Status, IReadOnlyList<JsonEventResult> Events, string? Error = null);

/// <summary>Bounded offline evaluator for connector JSON parsers (trigger.node.location + token[n].location).</summary>
public sealed partial class JsonParserEvaluator
{
    public const int MaxInputLength = 4 * 1024 * 1024;
    public const int MaxEventsPerDocument = 5000;
    public const int MaxLeaves = 2000;

    private readonly PropertiesDocument document;
    private readonly string triggerLocation;
    private readonly string[] triggerSegments;
    private readonly JsonTokenDefinition[] tokens;
    private readonly bool additionalDataEnabled;

    public string Source
    {
        get;
    }
    public string TriggerLocation => triggerLocation;
    public IReadOnlyList<JsonTokenDefinition> Tokens => tokens;
    public IReadOnlyList<string> Warnings
    {
        get;
    }

    public JsonParserEvaluator(string source)
    {
        Source = source;
        document = new PropertiesDocument(source);
        triggerLocation = NormalizePath(document.Get("trigger.node.location"));
        triggerSegments = ParseSegments(triggerLocation);
        int count = EventPipeline.Count(document, "token.count", 5000);
        var list = new List<JsonTokenDefinition>(count);
        for (int i = 0; i < count; i++)
        {
            string prefix = $"token[{i}].";
            string name = document.Get(prefix + "name");
            string location = document.Get(prefix + "location");
            string type = document.Get(prefix + "type");
            string format = document.Get(prefix + "format");
            bool isArray = document.Get(prefix + "isarray").Equals("true", StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(name))
                throw new FormatException($"token[{i}].name is required.");
            if (string.IsNullOrWhiteSpace(location))
                throw new FormatException($"token[{i}].location is required for JSON parsers.");
            list.Add(new(i, name, NormalizePath(location), type.Length > 0 ? type : "String", format, isArray));
        }
        var warnings = new List<string>();
        foreach (var group in list.GroupBy(t => t.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            string indices = string.Join(", ", group.Select(t => $"token[{t.Index}]"));
            warnings.Add($"Duplicate token name '{group.Key}' at {indices} (the last non-null match wins in event mapping).");
        }
        Warnings = warnings;
        tokens = list.ToArray();
        additionalDataEnabled = document.Get("additionaldata.enabled").Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public JsonEvaluationResult Evaluate(string input, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(input))
            return new(false, "JSON input is empty.", [], "JSON input is empty.");
        if (input.Length > MaxInputLength)
            return new(false, "The JSON input exceeds the 4 MB preview limit.", [], "The JSON input exceeds the 4 MB preview limit.");

        try
        {
            var results = EvaluateSingleDocument(input, 0, 0, cancellation, out string? triggerError);
            if (triggerError is not null)
                return new(false, triggerError, [], triggerError);
            return BuildEvaluationResult(results);
        }
        catch (JsonException singleEx)
        {
            // Fall back to line-delimited JSON (NDJSON) when multiple JSON events are pasted or loaded into Message.
            var lines = SplitNonEmptyLinesWithOffsets(input);
            if (lines.Count <= 1)
                return new(false, "Invalid JSON.", [], singleEx.Message);

            var allResults = new List<JsonEventResult>();
            for (int i = 0; i < lines.Count && allResults.Count < MaxEventsPerDocument; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var (lineNo, offset, lineText) = lines[i];
                try
                {
                    var part = EvaluateSingleDocument(lineText, offset, allResults.Count, cancellation, out string? triggerError);
                    if (triggerError is not null)
                        return new(false, $"Line {lineNo}: {triggerError}", [], $"Line {lineNo}: {triggerError}");
                    foreach (var ev in part)
                    {
                        if (allResults.Count >= MaxEventsPerDocument)
                            break;
                        allResults.Add(ev);
                    }
                }
                catch (JsonException lineEx)
                {
                    if (allResults.Count == 0 && i == 0)
                        return new(false, "Invalid JSON.", [], singleEx.Message);
                    return new(false, $"Invalid JSON on line {lineNo}.", allResults, $"Line {lineNo}: {lineEx.Message}");
                }
            }
            return allResults.Count == 0
                ? new(false, "Invalid JSON.", [], singleEx.Message)
                : BuildEvaluationResult(allResults);
        }
    }

    private JsonEvaluationResult BuildEvaluationResult(IReadOnlyList<JsonEventResult> results)
    {
        int matchedTokens = results[0].Tokens.Count(t => t.Found);
        string warningNote = Warnings.Count == 0
            ? ""
            : $" · {Warnings.Count} duplicate token warning{(Warnings.Count == 1 ? "" : "s")} (see Diagnostics)";
        string status = results.Count == 1
            ? $"JSON matched · {matchedTokens}/{tokens.Length} tokens extracted at {triggerLocation}{warningNote}."
            : $"JSON matched · {results.Count} events at {triggerLocation}; event 1 extracted {matchedTokens}/{tokens.Length} tokens{warningNote}.";
        return new(true, status, results);
    }

    private List<JsonEventResult> EvaluateSingleDocument(string input, int baseOffset, int baseEventIndex,
        CancellationToken cancellation, out string? triggerError)
    {
        triggerError = null;
        using var doc = JsonDocument.Parse(input, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
            MaxDepth = 64
        });
        var spans = IndexValueSpans(input, cancellation);
        var root = doc.RootElement;
        if (!TryResolve(root, triggerSegments, out var triggerNode))
        {
            triggerError = $"Trigger location '{triggerLocation}' was not found in the JSON input.";
            return [];
        }

        var eventNodes = new List<(JsonElement Element, string Path)>();
        if (triggerNode.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (var item in triggerNode.EnumerateArray())
            {
                cancellation.ThrowIfCancellationRequested();
                if (eventNodes.Count >= MaxEventsPerDocument)
                    break;
                string itemPath = triggerLocation == "/" ? $"/{index}" : $"{triggerLocation}/{index}";
                eventNodes.Add((item, itemPath));
                index++;
            }
            if (eventNodes.Count == 0)
            {
                triggerError = $"Trigger array '{triggerLocation}' is empty.";
                return [];
            }
        }
        else
        {
            eventNodes.Add((triggerNode, triggerLocation));
        }

        var results = new List<JsonEventResult>(eventNodes.Count);
        for (int e = 0; e < eventNodes.Count; e++)
        {
            cancellation.ThrowIfCancellationRequested();
            var (node, nodePath) = eventNodes[e];
            var extracted = new List<JsonExtractedToken>(tokens.Length);
            var mappedPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in tokens)
            {
                cancellation.ThrowIfCancellationRequested();
                bool found = false;
                JsonElement target = default;
                string resolvedSpanPath = "";

                // 1. Absolute path under trigger.node.location (common in connector JSON parsers).
                if (triggerLocation != "/" && token.Location.StartsWith(triggerLocation + "/", StringComparison.Ordinal))
                {
                    string relPath = token.Location[(triggerLocation.Length + 1)..];
                    if (TryResolvePath(node, relPath, out target, out string matchedRel))
                    {
                        found = true;
                        resolvedSpanPath = CombinePath(nodePath, matchedRel);
                    }
                }
                // 2. Relative path under the triggered event node.
                if (!found && TryResolvePath(node, token.Location, out target, out string matchedDirect))
                {
                    found = true;
                    resolvedSpanPath = CombinePath(nodePath, matchedDirect);
                }
                // 3. Fallback to root-level envelope fields outside the trigger node.
                if (!found && triggerSegments.Length > 0 && TryResolvePath(root, token.Location, out target, out string matchedRoot))
                {
                    found = true;
                    resolvedSpanPath = CombinePath("/", matchedRoot);
                }

                if (found)
                {
                    mappedPaths.Add(resolvedSpanPath);
                    string? value = ExtractValue(target, token.IsArray);
                    var span = spans.TryGetValue(resolvedSpanPath, out var loc) ? loc : (Index: -1, Length: 0);
                    int shiftedIndex = span.Index >= 0 ? baseOffset + span.Index : -1;
                    extracted.Add(new(token.Index, token.Name, token.Location, true, value, shiftedIndex, span.Length));
                }
                else
                {
                    extracted.Add(new(token.Index, token.Name, token.Location, false, null, -1, 0));
                }
            }

            var additional = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (additionalDataEnabled)
                CollectAdditionalData(node, nodePath, "", mappedPaths, additional, cancellation);

            results.Add(new(baseEventIndex + e, nodePath, extracted, additional));
        }
        return results;
    }

    private static List<(int LineNumber, int Offset, string Text)> SplitNonEmptyLinesWithOffsets(string input)
    {
        var lines = new List<(int, int, string)>();
        int pos = 0;
        int lineNo = 1;
        while (pos < input.Length)
        {
            int start = pos;
            while (pos < input.Length && input[pos] != '\n' && input[pos] != '\r')
                pos++;
            string slice = input[start..pos];
            if (!string.IsNullOrWhiteSpace(slice))
                lines.Add((lineNo, start, slice));
            if (pos < input.Length && input[pos] == '\r')
                pos++;
            if (pos < input.Length && input[pos] == '\n')
                pos++;
            lineNo++;
        }
        return lines;
    }
}
