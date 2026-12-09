using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ParserCore;

/// <summary>One field's limits in a target schema. Null limits are not checked.</summary>
public sealed record SchemaFieldRule(string Field, string Type, int? MaxLength = null, long? Min = null, long? Max = null,
    IReadOnlyList<string>? AllowedValues = null);

/// <summary>
/// The event schema of one connector or destination version: which fields exist and their limits.
/// Resolved event values are validated against an explicit profile instead of one universal table.
/// </summary>
public sealed record SchemaProfile(string Name, string Description, IReadOnlyList<SchemaFieldRule> Fields, bool BuiltIn = false)
{
    public SchemaFieldRule? Rule(string field) => Fields.LastOrDefault(f => string.Equals(f.Field, field, StringComparison.Ordinal));
}

/// <param name="Severity">"Error" (the destination rejects, truncates or nulls the value) or "Warning".</param>
public sealed record SchemaIssue(string Field, string Severity, string Message);

public static class SchemaValidator
{
    private static readonly Regex Mac = new(@"\A[0-9A-Fa-f]{2}([:-])(?:[0-9A-Fa-f]{2}\1){4}[0-9A-Fa-f]{2}\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Checks resolved event fields against <paramref name="profile"/>. additionaldata.* is not part of the schema.</summary>
    public static IReadOnlyList<SchemaIssue> Validate(IReadOnlyDictionary<string, string?> fields, SchemaProfile profile)
    {
        var issues = new List<SchemaIssue>();
        foreach (var (field, value) in fields.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!field.StartsWith("event.", StringComparison.Ordinal))
                continue;
            var rule = profile.Rule(field);
            if (rule is null)
            {
                issues.Add(new(field, "Warning", $"Not defined in profile '{profile.Name}'; the destination may drop it."));
                continue;
            }
            if (EventMapping.IsConsumerOnly(field))
                issues.Add(new(field, "Warning", "Reserved for event consumers by the event format reference (connector and downstream consumers); event producers must not set it."));
            if (value is null)
                continue;
            issues.AddRange(Check(rule, value));
        }
        return issues;
    }

    public static IEnumerable<SchemaIssue> Check(SchemaFieldRule rule, string value)
    {
        string field = rule.Field;
        if (rule.MaxLength is int max && value.Length > max)
            yield return new(field, "Error", $"{value.Length} characters; the limit is {max}, so the value would be truncated.");
        switch (rule.Type)
        {
            case "Integer" or "Long":
                if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number))
                    yield return new(field, "Error", $"'{Short(value)}' is not a whole number ({rule.Type}).");
                else if ((rule.Min is long lo && number < lo) || (rule.Max is long hi && number > hi))
                    yield return new(field, "Error", $"{number} is outside {rule.Min?.ToString(CultureInfo.InvariantCulture) ?? "…"} .. {rule.Max?.ToString(CultureInfo.InvariantCulture) ?? "…"}.");
                break;
            case "Double":
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double real) || !double.IsFinite(real))
                    yield return new(field, "Error", $"'{Short(value)}' is not a floating-point number (Double).");
                break;
            case "IPAddress":
                if (!IPAddress.TryParse(value, out _))
                    yield return new(field, "Error", $"'{Short(value)}' is not an IPv4 or IPv6 address.");
                break;
            case "MacAddress":
                if (!Mac.IsMatch(value))
                    yield return new(field, "Error", $"'{Short(value)}' is not six hexadecimal octets separated by : or -.");
                break;
            case "TimeStamp":
                if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                    yield return new(field, "Error", $"'{Short(value)}' is not a timestamp in milliseconds; check the token type and format.");
                break;
        }
        if (rule.AllowedValues is { Count: > 0 } allowed && !allowed.Contains(value, StringComparer.OrdinalIgnoreCase))
            yield return new(field, "Warning", $"'{Short(value)}' is not one of {string.Join(", ", allowed)}.");
    }

    private static string Short(string value) => value.Length > 60 ? value[..60] + "…" : value;
}

/// <summary>Built-in profiles plus local profiles saved as JSON (schema-profiles.json).</summary>
public sealed class SchemaProfileStore(string path)
{
    public const string DocumentedProfileName = "connector parser 24.3 (documented)";
    private const int MaxProfiles = 100;
    private sealed record SavedProfiles(int Version, List<SchemaProfile> Profiles);

    public string Path { get; } = System.IO.Path.GetFullPath(path);

    /// <summary>
    /// The documented field table of the connector parser CE 24.3 guide, as in <see cref="EventFieldCatalog.BuiltIn"/>:
    /// lengths, numeric ranges and the documented transportProtocol values.
    /// </summary>
    public static SchemaProfile Documented { get; } = BuildDocumented();

    /// <summary>Built-in profiles first, then saved local profiles.</summary>
    public IReadOnlyList<SchemaProfile> Load() => [Documented, .. LoadLocal()];

    public IReadOnlyList<SchemaProfile> LoadLocal()
    {
        if (!File.Exists(Path))
            return [];
        if (new FileInfo(Path).Length > 4 * 1024 * 1024)
            throw new FormatException("The schema profile file exceeds 4 MB.");
        var saved = JsonSerializer.Deserialize<SavedProfiles>(File.ReadAllText(Path));
        if (saved is null || saved.Version != 1 || saved.Profiles is null)
            throw new FormatException("Unsupported schema profile file format.");
        Validate(saved.Profiles);
        return saved.Profiles.Select(p => p with { BuiltIn = false }).ToArray();
    }

    public void Save(IReadOnlyList<SchemaProfile> profiles)
    {
        var local = profiles.Where(p => !p.BuiltIn).Select(p => p with { BuiltIn = false }).ToList();
        Validate(local);
        string json = JsonSerializer.Serialize(new SavedProfiles(1, local), new JsonSerializerOptions { WriteIndented = true });
        string? directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        string temporary = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, Path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>Parses one profile from JSON (as shown in the profile editor) and validates it.</summary>
    public static SchemaProfile Parse(string json)
    {
        SchemaProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<SchemaProfile>(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException("Invalid profile JSON: " + ex.Message, ex);
        }
        if (profile is null)
            throw new FormatException("Invalid profile JSON.");
        profile = profile with
        {
            BuiltIn = false
        };
        Validate([profile]);
        return profile;
    }

    public static string ToJson(SchemaProfile profile) =>
        JsonSerializer.Serialize(profile with
        {
            BuiltIn = false
        }, new JsonSerializerOptions { WriteIndented = true });

    private static void Validate(IReadOnlyList<SchemaProfile> profiles)
    {
        if (profiles.Count > MaxProfiles)
            throw new FormatException($"At most {MaxProfiles} local profiles.");
        if (profiles.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != profiles.Count ||
            profiles.Any(p => p.Name.Equals(DocumentedProfileName, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("Profile names must be unique and differ from the built-in profile.");
        foreach (var profile in profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 200 || profile.Description is null || profile.Fields is null)
                throw new FormatException("A profile needs a name (at most 200 characters), a description and a field list.");
            if (profile.Fields.Count > 2000)
                throw new FormatException($"Profile '{profile.Name}': at most 2,000 fields.");
            foreach (var rule in profile.Fields)
            {
                if (rule is null || !EventMapping.IsDirectField(rule.Field) || string.IsNullOrWhiteSpace(rule.Type))
                    throw new FormatException($"Profile '{profile.Name}': every rule needs an event.field key and a type.");
                if (rule.MaxLength is < 0 || (rule.Min is long lo && rule.Max is long hi && lo > hi))
                    throw new FormatException($"Profile '{profile.Name}', {rule.Field}: invalid length or range.");
            }
            if (profile.Fields.Select(f => f.Field).Distinct(StringComparer.Ordinal).Count() != profile.Fields.Count)
                throw new FormatException($"Profile '{profile.Name}': each field may appear once.");
        }
    }

    private static SchemaProfile BuildDocumented()
    {
        var rules = new List<SchemaFieldRule>();
        var range = new Regex(@"\A\s*(-?\d+)\s*\.\.\s*(-?\d+)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        foreach (var definition in EventFieldCatalog.BuiltIn.Values.OrderBy(d => d.Field, StringComparer.Ordinal))
        {
            int? maxLength = int.TryParse(definition.Length, NumberStyles.None, CultureInfo.InvariantCulture, out int length) ? length : null;
            long? min = null, max = null;
            if (range.Match(definition.Restrictions) is { Success: true } m &&
                long.TryParse(m.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long lo) &&
                long.TryParse(m.Groups[2].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long hi))
                (min, max) = (lo, hi);
            IReadOnlyList<string>? allowed = definition.Field switch
            {
                "event.transportProtocol" => ["TCP", "UDP", "ICMP", "IGMP", "ARP"],
                "event.agentSeverity" => ["Unknown", "Low", "Medium", "High", "Very-High", .. Enumerable.Range(0, 11).Select(i => i.ToString(CultureInfo.InvariantCulture))],
                _ => null
            };
            rules.Add(new(definition.Field, definition.Type, maxLength, min, max, allowed));
        }
        return new(DocumentedProfileName,
            "Field types, lengths and ranges from the connector CE 24.3 guide (pp. 184–189), with the producer " +
            "fields and interface lengths of the event format reference (Version 27). " +
            "Copy it to describe another connector or destination version.", rules, BuiltIn: true);
    }
}
