namespace ParserCore;

/// <summary>One final event field: its value, the stage that last wrote it and the schema check.</summary>
/// <param name="Check">Schema findings joined by "; ", or "" when the value passes.</param>
/// <param name="Severity">"Error", "Warning" or "" for the worst finding.</param>
public sealed record EventFieldRow(string Field, string? Value, string SetBy, string Check, string Severity);

/// <summary>Builds and filters the structured field table shown by the event preview.</summary>
public static class EventFieldTable
{
    public static IReadOnlyList<EventFieldRow> Build(EventPreview preview, SchemaProfile? profile)
    {
        var issues = profile is null ? [] : SchemaValidator.Validate(preview.Fields, profile);
        var byField = issues.GroupBy(i => i.Field, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        return preview.Fields
            .OrderBy(f => f.Key.StartsWith("event.", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(f => f.Key, StringComparer.Ordinal)
            .Select(f =>
            {
                var writer = preview.Trace.LastOrDefault(t => t.Field == f.Key && string.Equals(t.After, f.Value, StringComparison.Ordinal));
                var found = byField.GetValueOrDefault(f.Key) ?? [];
                string severity = found.Any(i => i.Severity == "Error") ? "Error" : found.Length > 0 ? "Warning" : "";
                return new EventFieldRow(f.Key, f.Value, writer?.Stage ?? "", string.Join("; ", found.Select(i => i.Message)), severity);
            })
            .ToArray();
    }

    /// <summary>Rows whose field, value, stage or check contains every space-separated term (case-insensitive).</summary>
    public static IReadOnlyList<EventFieldRow> Filter(IReadOnlyList<EventFieldRow> rows, string? query)
    {
        string[] terms = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
            return rows;
        return rows.Where(r => terms.All(t =>
            r.Field.Contains(t, StringComparison.OrdinalIgnoreCase) ||
            (r.Value?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false) ||
            r.SetBy.Contains(t, StringComparison.OrdinalIgnoreCase) ||
            r.Check.Contains(t, StringComparison.OrdinalIgnoreCase) ||
            (t.Equals("error", StringComparison.OrdinalIgnoreCase) && r.Severity == "Error") ||
            (t.Equals("warning", StringComparison.OrdinalIgnoreCase) && r.Severity == "Warning"))).ToArray();
    }
}
