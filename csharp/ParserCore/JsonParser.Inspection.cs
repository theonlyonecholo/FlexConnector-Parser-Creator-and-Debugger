using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ParserCore;

// Leaf inspection and batch splitting for JSON samples.
public sealed partial class JsonParserEvaluator
{
    public static IReadOnlyList<JsonLeaf> InspectLeaves(string json, string triggerLocation = "/", CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxInputLength)
            return [];
        try
        {
            return InspectLeavesSingle(json, 0, triggerLocation, cancellation);
        }
        catch (JsonException)
        {
            var lines = SplitNonEmptyLinesWithOffsets(json);
            if (lines.Count <= 1)
                throw;
            return InspectLeavesSingle(lines[0].Text, lines[0].Offset, triggerLocation, cancellation);
        }
    }

    /// <summary>Leaf paths for the zero-based triggered event, across single documents, trigger arrays and NDJSON lines.</summary>
    public static IReadOnlyList<JsonLeaf> InspectLeavesForEvent(string json, string triggerLocation, int eventIndex, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (eventIndex <= 0)
            return InspectLeaves(json, triggerLocation, cancellation);
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxInputLength)
            return [];
        try
        {
            return InspectLeavesSingle(json, 0, triggerLocation, cancellation, eventIndex, out _);
        }
        catch (JsonException)
        {
            int remaining = eventIndex;
            foreach (var (_, offset, text) in SplitNonEmptyLinesWithOffsets(json))
            {
                cancellation.ThrowIfCancellationRequested();
                IReadOnlyList<JsonLeaf> leaves;
                int count;
                try
                {
                    leaves = InspectLeavesSingle(text, offset, triggerLocation, cancellation, remaining, out count);
                }
                catch (JsonException) { return []; }
                if (remaining < count)
                    return leaves;
                remaining -= count;
            }
            return [];
        }
    }

    private static IReadOnlyList<JsonLeaf> InspectLeavesSingle(string json, int baseOffset, string triggerLocation, CancellationToken cancellation) =>
        InspectLeavesSingle(json, baseOffset, triggerLocation, cancellation, 0, out _);

    private static IReadOnlyList<JsonLeaf> InspectLeavesSingle(string json, int baseOffset, string triggerLocation,
        CancellationToken cancellation, int itemIndex, out int eventCount)
    {
        eventCount = 0;
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
            MaxDepth = 64
        });
        var spans = IndexValueSpans(json, cancellation);
        string normalizedTrigger = NormalizePath(triggerLocation);
        string[] segments = ParseSegments(normalizedTrigger);
        if (!TryResolve(doc.RootElement, segments, out var target))
            return [];
        string basePath = normalizedTrigger;
        if (target.ValueKind == JsonValueKind.Array)
        {
            eventCount = target.GetArrayLength();
            if (itemIndex < 0 || itemIndex >= eventCount)
                return [];
            target = target[itemIndex];
            basePath = normalizedTrigger == "/" ? $"/{itemIndex}" : $"{normalizedTrigger}/{itemIndex}";
        }
        else
        {
            eventCount = 1;
            if (itemIndex != 0)
                return [];
        }
        var leaves = new List<JsonLeaf>();
        CollectLeaves(target, "", basePath, spans, leaves, cancellation);
        if (baseOffset > 0)
            for (int i = 0; i < leaves.Count; i++)
                if (leaves[i].ValueIndex >= 0)
                    leaves[i] = leaves[i] with
                    {
                        ValueIndex = leaves[i].ValueIndex + baseOffset
                    };
        return leaves;
    }

    /// <summary>Splits a JSON or NDJSON file into individual log entries for batch testing.</summary>
    public static IReadOnlyList<LogEntry> SplitBatchEntries(string text, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
            return [];
        // Try parsing the entire file as one JSON document first (supports pretty-printed objects or root arrays).
        try
        {
            using var doc = JsonDocument.Parse(trimmed, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
                MaxDepth = 64
            });
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var items = new List<LogEntry>();
                int index = 0;
                foreach (var element in doc.RootElement.EnumerateArray())
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (++index > 50000)
                        throw new FormatException("The preview limit is 50,000 events.");
                    items.Add(new(index, element.GetRawText()));
                }
                // An empty root array ("[]", e.g. an export with no records) holds no events.
                return items;
            }
            return [new(1, trimmed)];
        }
        catch (JsonException)
        {
            // Fall back to line-delimited JSON (NDJSON). Blank and whitespace-only lines separate
            // records but are not events; entries keep their original line numbers.
            var entries = new List<LogEntry>();
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(lines[i]))
                    continue;
                if (entries.Count >= 50000)
                    throw new FormatException("The preview limit is 50,000 lines.");
                entries.Add(new(i + 1, lines[i]));
            }
            return entries;
        }
    }
}
