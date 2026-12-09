using System.Globalization;
using System.Text.RegularExpressions;

namespace ParserCore;

public sealed record EventAssignment(string Field, string Expression);

/// <summary>Edits direct event assignments and diagnoses simple references without executing connector expressions.</summary>
public static class EventMapping
{
    // Appendix E, FlexConn_DevGuide.pdf, pp. 198–203. Custom fields remain editable.
    public static IReadOnlyDictionary<string, string> Fields { get; } = BuildFields();
    private static Dictionary<string, string> BuildFields()
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string type, string names)
        {
            foreach (string name in names.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                fields["event." + name] = type;
        }
        Add("String", "applicationProtocol categoryBehavior categoryDeviceGroup categoryObject categoryOutcome categorySignificance categoryTechnique cryptoSignature customerURI deviceAction deviceDnsDomain deviceDomain deviceEventCategory deviceEventClassId deviceExternalId deviceFacility deviceHostName deviceInboundInterface deviceNtDomain deviceOutboundInterface devicePayloadId deviceProcessName deviceProduct deviceSeverity deviceTimeZone deviceTranslatedZoneURI deviceVendor deviceVersion deviceZoneURI externalId fileHash fileId fileName filePath filePermission fileType message name oldFileHash oldFileId oldFileName oldFilePath oldFilePermission oldFileType rawEvent requestClientApplication requestContext requestCookies requestMethod requestProtocol requestUrl requestUrlAuthority requestUrlFileName requestUrlHost requestUrlQuery transportProtocol");
        Add("Integer", "baseEventCount requestUrlPort");
        Add("Long", "bytesIn bytesOut fileSize flexNumber1 flexNumber2 oldFileSize");
        Add("IPAddress", "deviceAddress deviceTranslatedAddress");
        Add("MacAddress", "deviceMacAddress");
        Add("TimeStamp", "deviceReceiptTime startTime endTime fileCreateTime fileModificationTime oldFileCreateTime oldFileModificationTime flexDate1");
        Add("String", "flexDate1Label flexNumber1Label flexNumber2Label flexString1 flexString1Label flexString2 flexString2Label");
        foreach (string prefix in new[] { "source", "destination" })
        {
            foreach (string suffix in new[] { "DnsDomain", "HostName", "NtDomain", "ProcessName", "ServiceName", "TranslatedZoneURI", "UserId", "UserName", "UserPrivileges", "ZoneURI" })
                Add("String", prefix + suffix);
            Add("IPAddress", prefix + "Address " + prefix + "TranslatedAddress");
            Add("Integer", prefix + "Port " + prefix + "TranslatedPort");
            Add("MacAddress", prefix + "MacAddress");
        }
        // Producer fields of the event format reference (the public event format reference, Version 27) not listed in the connector parser table.
        Add("String", "agentSeverity eventOutcome reason");
        Add("Integer", "deviceDirection deviceProcessId sourceProcessId destinationProcessId");
        foreach (var (family, type, count) in new[] { ("String", "String", 6), ("Number", "Long", 3), ("Date", "TimeStamp", 2), ("IPv6Address", "IPAddress", 3), ("FloatingPoint", "Double", 4) })
            for (int i = 1; i <= count; i++)
            {
                Add(type, "deviceCustom" + family + i);
                Add("String", "deviceCustom" + family + i + "Label");
            }
        return fields;
    }
    /// <summary>
    /// Fields the event format reference reserves for event consumers (the connector or another event consumer): agent*, customer*,
    /// zone references, geo-location, eventId and parser identification. Event producers must not set them.
    /// rawEvent is also listed there, but the connector parser guide lets a parser assign it when PreserveRawEvent=No.
    /// </summary>
    public static bool IsConsumerOnly(string field)
    {
        if (!field.StartsWith("event.", StringComparison.Ordinal))
            return false;
        string name = field[6..];
        if (name == "agentSeverity")
            return false;
        return name.StartsWith("agent", StringComparison.Ordinal) || name.StartsWith("customer", StringComparison.Ordinal) ||
            name.EndsWith("ZoneURI", StringComparison.Ordinal) || name.EndsWith("ZoneExternalID", StringComparison.Ordinal) ||
            name.EndsWith("ZoneKey", StringComparison.Ordinal) || name.Contains("GeoLatitude", StringComparison.Ordinal) ||
            name.Contains("GeoLongitude", StringComparison.Ordinal) || name is "eventId" or "parserVersion" or "parserIdentifier";
    }

    // Event field key names (short forms) from the event extension dictionary, Version 27.
    private static readonly HashSet<string> CefKeyNames = new(
        ("act app c6a1 c6a1Label c6a2 c6a2Label c6a3 c6a3Label c6a4 c6a4Label cat cfp1 cfp1Label cfp2 cfp2Label cfp3 cfp3Label " +
        "cfp4 cfp4Label cn1 cn1Label cn2 cn2Label cn3 cn3Label cnt cs1 cs1Label cs2 cs2Label cs3 cs3Label cs4 cs4Label cs5 " +
        "cs5Label cs6 cs6Label dhost dmac dntdom dpid dpriv dproc dpt dst dtz duid duser dvc dvchost dvcmac dvcpid end fname " +
        "fsize in msg out outcome proto request rt shost smac sntdom spid spriv sproc spt src start suid suser type agt ahost " +
        "aid amac art at atz av dlat dlong slat slong").Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Advisory checks of an additionaldata name against the event format custom extension guidelines: one alphanumeric word,
    /// preferably VendorProductKeyName, and not a name from the event extension dictionary.
    /// </summary>
    public static IReadOnlyList<string> AdditionalDataNameWarnings(string field, IReadOnlyDictionary<string, string>? fieldTypes = null)
    {
        var warnings = new List<string>();
        if (!IsAdditionalDataField(field))
            return warnings;
        string name = field[AdditionalDataPrefix.Length..];
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9]+\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            warnings.Add($"{field}: event format custom extension names are one alphanumeric word (VendorProductKeyName); '{name}' contains other characters.");
        bool dictionaryName = CefKeyNames.Contains(name) ||
            (fieldTypes ?? Fields).Keys.Any(k => string.Equals(k[6..], name, StringComparison.OrdinalIgnoreCase));
        if (dictionaryName)
            warnings.Add($"{field}: '{name}' is an event extension dictionary name; map it to that field, or use a distinct VendorProductKeyName.");
        return warnings;
    }

    public static bool IsDirectField(string key) => Regex.IsMatch(key, @"\Aevent\.[A-Za-z][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    /// <summary>additionaldata.name keys carry vendor-specific values; enabled and duplicate.keys.allowed are settings.</summary>
    public static bool IsAdditionalDataField(string key) => key.StartsWith(AdditionalDataPrefix, StringComparison.Ordinal) &&
        key.Length > AdditionalDataPrefix.Length && key is not ("additionaldata.enabled" or "additionaldata.duplicate.keys.allowed") &&
        !key.Any(char.IsWhiteSpace) && !key.Contains('=') && !key.Contains(':');
    public const string AdditionalDataPrefix = "additionaldata.";
    /// <summary>A key the mapping editor manages: a direct event field or an additionaldata entry.</summary>
    public static bool IsMappingTarget(string key) => IsDirectField(key) || IsAdditionalDataField(key);
    public static IReadOnlyList<EventAssignment> Load(string source) => new PropertiesDocument(source).Values
        .Where(kv => IsMappingTarget(kv.Key)).Select(kv => new EventAssignment(kv.Key, kv.Value)).ToArray();
    public static IReadOnlyDictionary<string, string> Tokens(string source) => Tokens(new PropertiesDocument(source));
    internal static IReadOnlyDictionary<string, string> Tokens(PropertiesDocument doc)
    {
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        if (doc.Values.ContainsKey("token.count") &&
            int.TryParse(doc.Get("token.count"), NumberStyles.None, CultureInfo.InvariantCulture, out int count) &&
            count >= 0 && count <= 5000)
        {
            for (int i = 0; i < count; i++)
            {
                string name = doc.Get($"token[{i}].name");
                if (name.Length > 0)
                    tokens[name] = doc.Get($"token[{i}].type");
            }
            return tokens;
        }
        foreach (var item in doc.Values.Where(kv => Regex.IsMatch(kv.Key, @"\Atoken\[[0-9]+\]\.name\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))))
            if (item.Value.Length > 0)
                tokens[item.Value] = doc.Get(item.Key[..^4] + "type");
        return tokens;
    }
    public static string Constant(string text) => "__stringConstant(\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\")";
    /// <summary>Replaces direct event fields only; leaves conditional keys, submessages and unrelated blocks intact.</summary>
    public static string Apply(string source, IReadOnlyList<EventAssignment> assignments)
    {
        if (assignments.Any(a => !IsMappingTarget(a.Field)))
            throw new FormatException("The target field must use event.fieldName or additionaldata.name syntax without spaces.");
        if (assignments.Any(a => string.IsNullOrWhiteSpace(a.Expression)))
            throw new FormatException("Each mapping requires a token or expression. Remove unused rows.");
        if (assignments.Select(a => a.Field).Distinct(StringComparer.Ordinal).Count() != assignments.Count)
            throw new FormatException("Duplicate target field. Keep one mapping per field.");
        var doc = new PropertiesDocument(source);
        var retained = assignments.Select(a => a.Field).ToHashSet(StringComparer.Ordinal);
        doc.RemoveWhere(key => IsMappingTarget(key) && !retained.Contains(key));
        foreach (var assignment in assignments)
            doc.Set(assignment.Field, assignment.Expression);
        return doc.Source;
    }
    /// <summary>Returns advisory diagnostics, not a verdict on the complete event produced by a connector.</summary>
    public static IReadOnlyList<string> Warnings(string source, IReadOnlyList<EventAssignment> assignments, IReadOnlyDictionary<string, string>? fieldTypes = null)
    {
        var warnings = new List<string>();
        var tokens = Tokens(source);
        foreach (var a in assignments)
        {
            bool additional = IsAdditionalDataField(a.Field);
            string? expected = null;
            if (!additional && !(fieldTypes ?? Fields).TryGetValue(a.Field, out expected))
                warnings.Add(a.Field + ": custom or unknown field; verify it in the target connector.");
            if (IsConsumerOnly(a.Field))
                warnings.Add(a.Field + ": the event format reference reserves this field for event consumers (connector and downstream consumers); event producers must not set it.");
            warnings.AddRange(AdditionalDataNameWarnings(a.Field, fieldTypes));
            if (tokens.TryGetValue(a.Expression, out string? actual))
            {
                string effectiveActual = actual.Length == 0 ? "String" : actual;
                if (expected is not null && effectiveActual != expected)
                    warnings.Add($"{a.Field}: token {a.Expression} has type {effectiveActual}; the target field expects {expected}.");
            }
            else if (Regex.IsMatch(a.Expression, @"\A[A-Za-z][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                warnings.Add($"{a.Field}: reference {a.Expression} is not among the declared tokens.");
        }
        if (!assignments.Any(a => a.Field == "event.name"))
            warnings.Add("event.name is missing; the guide marks it as required. A submessage or downstream parser may supply it.");
        if (assignments.Any(a => a.Field == "event.requestUrl") && assignments.Any(a => a.Field is "event.requestProtocol" or "event.requestUrlAuthority" or "event.requestUrlHost" or "event.requestUrlPort" or "event.requestUrlFileName" or "event.requestUrlQuery"))
            warnings.Add("requestUrl and URI components are both assigned; the guide warns of a conflict.");
        var additionalFields = assignments.Where(a => IsAdditionalDataField(a.Field)).ToArray();
        if (additionalFields.Length > 0 && new PropertiesDocument(source).Get("additionaldata.enabled").Trim().Equals("false", StringComparison.OrdinalIgnoreCase))
            warnings.Add("additionaldata.enabled=false; the connector drops the additionaldata.* values.");
        else if (additionalFields.Length > 0)
            warnings.Add($"{additionalFields.Length} additionaldata entr{(additionalFields.Length == 1 ? "y arrives" : "ies arrive")} in downstream event consumers as Additional Data: visible in the event and in supported text searches, but not available for reports or correlation rules. Prefer a dictionary field (for example a deviceCustom* field) when one fits.");
        return warnings;
    }
}
