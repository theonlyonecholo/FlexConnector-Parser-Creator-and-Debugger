namespace ParserCore;

/// <summary>
/// Aggregates event previews from a batch run into parser quality hints: declared tokens that never
/// receive a value, and how many unmapped additional-data fields each event carries.
/// Not thread-safe: call <see cref="Add"/> from one thread.
/// </summary>
public sealed class ParserCoverage
{
    private readonly string[] declared;
    private readonly HashSet<string> filled = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> additionalKeys = new(StringComparer.Ordinal);
    private long additionalFields;

    public ParserCoverage(IEnumerable<string> declaredTokens) => declared = declaredTokens.Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>Events whose tokens were extracted (the parser matched).</summary>
    public int ParsedEvents
    {
        get; private set;
    }

    public IReadOnlyList<string> DeclaredTokens => declared;

    /// <summary>Declared tokens that stayed empty in every parsed event, in declaration order.</summary>
    public IReadOnlyList<string> UnfilledTokens => declared.Where(t => !filled.Contains(t)).ToArray();

    /// <summary>Average number of additional-data fields per parsed event.</summary>
    public double AverageAdditionalData => ParsedEvents == 0 ? 0 : (double)additionalFields / ParsedEvents;

    /// <summary>Additional-data keys ordered by how many events carried them.</summary>
    public IReadOnlyList<(string Key, int Events)> AdditionalDataKeys =>
        additionalKeys.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value)).ToArray();

    public void Add(EventPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        bool parsed = false;
        foreach (var write in preview.Trace)
        {
            if (write.Stage == "Token conversion")
            {
                parsed = true;
                if (!string.IsNullOrEmpty(write.Before))
                    filled.Add(write.Field);
            }
            else if (write.Stage.EndsWith("additional data", StringComparison.Ordinal))
            {
                parsed = true;
                additionalFields++;
                additionalKeys[write.Field] = additionalKeys.GetValueOrDefault(write.Field) + 1;
            }
        }
        if (parsed)
            ParsedEvents++;
    }

    /// <summary>Short, human-readable hints; empty when nothing stands out.</summary>
    public IReadOnlyList<string> Hints(int maxNames = 8)
    {
        var hints = new List<string>();
        if (ParsedEvents == 0)
            return hints;
        var unfilled = UnfilledTokens;
        if (unfilled.Count > 0)
            hints.Add($"{unfilled.Count} of {declared.Length} tokens never received a value in {ParsedEvents:N0} parsed events: {List(unfilled, maxNames)}");
        if (additionalFields > 0)
        {
            hints.Add($"additionaldata.enabled adds {AverageAdditionalData:0.#} unmapped fields per event ({additionalKeys.Count} distinct keys, e.g. " +
                $"{List(AdditionalDataKeys.Select(k => k.Key).ToArray(), Math.Min(maxNames, 5))}). Map the useful ones to tokens or set additionaldata.enabled=false.");
        }
        return hints;
    }

    private static string List(IReadOnlyList<string> names, int max) =>
        string.Join(", ", names.Take(max)) + (names.Count > max ? $", … (+{names.Count - max} more)" : "");
}
