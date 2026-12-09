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

/// <summary>Secure offline evaluator for connector XML connector parsers (*.xmlparser.properties / *.sdkxmlfilereader.properties).</summary>
public sealed class XmlParserEvaluator
{
    private readonly PropertiesDocument document;
    private readonly string triggerLocation;
    private readonly Dictionary<string, string> namespaces = new(StringComparer.Ordinal);
    private readonly StructuredTokenDefinition[] tokens;
    private readonly XmlNodePath?[] tokenPaths;
    private readonly XmlNodePath? eventPath;
    private readonly bool additionalDataEnabled;

    /// <summary>The configuration key that selects event elements with a node path (root.children(Event)).</summary>
    public const string UniqueElementPathKey = "unique.element.path";

    /// <summary>True when events are selected by unique.element.path and tokens use node paths rather than XPath.</summary>
    public bool UsesNodePaths => eventPath is not null;

    /// <summary>Configuration warnings, such as duplicate token names.</summary>
    public IReadOnlyList<string> Warnings
    {
        get;
    }

    public string Source
    {
        get;
    }
    public string TriggerLocation => triggerLocation;
    public IReadOnlyList<StructuredTokenDefinition> Tokens => tokens;

    public XmlParserEvaluator(string source)
    {
        Source = source;
        document = new PropertiesDocument(source);
        string configuredTrigger = ReadTrigger(document);
        if (XmlNodePath.LooksLikeNodePath(configuredTrigger))
        {
            eventPath = XmlNodePath.Parse(configuredTrigger);
            triggerLocation = eventPath.Text;
        }
        else
        {
            triggerLocation = NormalizeLocation(configuredTrigger);
        }
        int nsCount = EventPipeline.Count(document, "namespace.count", 200);
        for (int i = 0; i < nsCount; i++)
        {
            string prefix = document.Get($"namespace[{i}].prefix");
            string uri = document.Get($"namespace[{i}].uri");
            if (prefix.Length > 0 && uri.Length > 0)
                namespaces[prefix] = uri;
        }
        // Also collect any namespace[i].prefix without explicit namespace.count.
        if (nsCount == 0)
        {
            foreach (var kv in document.Values.Where(k => Regex.IsMatch(k.Key, @"\Anamespace\[[0-9]+\]\.prefix\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))))
            {
                string uri = document.Get(kv.Key[..^6] + "uri");
                if (kv.Value.Length > 0 && uri.Length > 0)
                    namespaces[kv.Value] = uri;
            }
        }
        int count = EventPipeline.Count(document, "token.count", 5000);
        var list = new List<StructuredTokenDefinition>(count);
        for (int i = 0; i < count; i++)
        {
            string prefix = $"token[{i}].";
            string name = document.Get(prefix + "name");
            string location = document.Get(prefix + "location");
            if (string.IsNullOrWhiteSpace(name))
                throw new FormatException($"token[{i}].name is required.");
            if (string.IsNullOrWhiteSpace(location))
                throw new FormatException($"token[{i}].location is required for XML parsers.");
            string type = document.Get(prefix + "type");
            string format = document.Get(prefix + "format");
            list.Add(new(i, name, location.Trim(), type.Length > 0 ? type : "String", format));
        }
        // Some production parsers repeat token names; like the JSON evaluator, warn and let
        // the last non-null value win in event mapping instead of rejecting the parser.
        Warnings = list.GroupBy(t => t.Name, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => $"Duplicate token name '{g.Key}' at {string.Join(", ", g.Select(t => $"token[{t.Index}]"))} (the last non-null match wins in event mapping).")
            .ToArray();
        tokens = list.ToArray();
        tokenPaths = tokens.Select(t => UsesNodePath(t.Selector, eventPath is not null) ? ParseTokenPath(t) : null).ToArray();
        additionalDataEnabled = document.Get("additionaldata.enabled").Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public StructuredEvaluationResult Evaluate(string input, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(input))
            return new(false, "XML input is empty.", [], "XML input is empty.");
        if (input.Length > StructuredParserHelpers.MaxInputLength)
            return new(false, "XML input exceeds the 4 MB preview limit.", [], "XML input exceeds the 4 MB preview limit.");

        try
        {
            var doc = ParseSecureXml(input);
            if (doc.Root is null)
                return new(false, "XML document has no root element.", [], "XML document has no root element.");
            int[] lineOffsets = BuildLineOffsets(input);
            var nsManager = BuildNamespaceManager(doc, namespaces);

            List<XElement> eventNodes = SelectEvents(doc, triggerLocation, nsManager).Take(StructuredParserHelpers.MaxEventsPerDocument).ToList();

            if (eventNodes.Count == 0)
                return new(false, $"XML trigger location '{triggerLocation}' matched no elements.", [],
                    $"XML trigger location '{triggerLocation}' matched no elements.");

            var results = new List<StructuredEventResult>(eventNodes.Count);
            for (int e = 0; e < eventNodes.Count; e++)
            {
                cancellation.ThrowIfCancellationRequested();
                var node = eventNodes[e];
                var extracted = new List<StructuredExtractedToken>(tokens.Length);
                var mappedKeys = new HashSet<string>(StringComparer.Ordinal);
                for (int t = 0; t < tokens.Length; t++)
                {
                    var token = tokens[t];
                    cancellation.ThrowIfCancellationRequested();
                    if (tokenPaths[t] is { } nodePath)
                    {
                        if (TrySelectNodePath(nodePath, node, input, lineOffsets, out string? pathValue, out int pathIndex, out int pathLength, out string? pathKey))
                        {
                            if (pathKey is not null)
                                mappedKeys.Add(pathKey);
                            extracted.Add(new(token.Index, token.Name, token.Selector, true, pathValue, pathIndex, pathLength));
                        }
                        else
                        {
                            extracted.Add(new(token.Index, token.Name, token.Selector, false, null, -1, 0));
                        }
                    }
                    else if (TrySelectValue(doc, node, triggerLocation, token.Selector, nsManager, input, lineOffsets,
                        out string? value, out int spanIndex, out int spanLength, out string? localKey))
                    {
                        if (localKey is not null)
                            mappedKeys.Add(localKey);
                        extracted.Add(new(token.Index, token.Name, token.Selector, true, value, spanIndex, spanLength));
                    }
                    else
                    {
                        extracted.Add(new(token.Index, token.Name, token.Selector, false, null, -1, 0));
                    }
                }
                var additional = new Dictionary<string, string?>(StringComparer.Ordinal);
                if (additionalDataEnabled)
                    CollectAdditional(node, "", mappedKeys, additional, cancellation);
                string route = eventNodes.Count == 1 ? triggerLocation : $"{triggerLocation}[{e + 1}]";
                results.Add(new(e, route, extracted, additional));
            }
            int matched = results[0].Tokens.Count(t => t.Found);
            string status = results.Count == 1
                ? $"XML matched · {matched}/{tokens.Length} tokens extracted at {triggerLocation}."
                : $"XML matched · {results.Count} triggered events at {triggerLocation}; event 1 extracted {matched}/{tokens.Length} tokens.";
            return new(true, status, results);
        }
        catch (Exception ex) when (ex is XmlException or XPathException)
        {
            return new(false, "Invalid XML or XPath.", [], ex.Message);
        }
    }

    /// <summary>The configured event selector: unique.element.path when present, otherwise trigger.node.location.</summary>
    public static string ReadTrigger(PropertiesDocument document) =>
        document.Get(TriggerKey(document)) is { Length: > 0 } value && value.Trim().Length > 0 ? value.Trim() : "/";

    /// <summary>The key that holds the event selector of <paramref name="document"/>.</summary>
    public static string TriggerKey(PropertiesDocument document) =>
        document.Get(UniqueElementPathKey).Trim().Length > 0 && document.Get("trigger.node.location").Trim().Length == 0
            ? UniqueElementPathKey
            : "trigger.node.location";

    /// <summary>Writes <paramref name="trigger"/> to the key its syntax belongs to and removes the other key.</summary>
    public static void WriteTrigger(PropertiesDocument document, string? trigger)
    {
        string value = string.IsNullOrWhiteSpace(trigger) ? "/" : trigger.Trim();
        if (XmlNodePath.LooksLikeNodePath(value))
        {
            document.Set(UniqueElementPathKey, value);
            document.Set("trigger.node.location", null);
        }
        else
        {
            document.Set("trigger.node.location", NormalizeLocation(value));
            document.Set(UniqueElementPathKey, null);
        }
    }

    private static bool UsesNodePath(string location, bool nodePathParser) =>
        XmlNodePath.LooksLikeNodePath(location) ||
        (nodePathParser && !location.TrimStart().StartsWith('/') && XmlNodePath.TryParse(location, out _, out _));

    private static XmlNodePath ParseTokenPath(StructuredTokenDefinition token)
    {
        try
        {
            return XmlNodePath.Parse(token.Selector);
        }
        catch (FormatException ex)
        {
            throw new FormatException($"token[{token.Index}].location: {ex.Message}");
        }
    }

    private static IEnumerable<XElement> SelectEvents(XDocument doc, string trigger, XmlNamespaceManager ns)
    {
        if (doc.Root is null)
            return [];
        if (XmlNodePath.LooksLikeNodePath(trigger))
            return XmlNodePath.Parse(trigger).SelectElements(doc);
        string location = NormalizeLocation(trigger);
        return location == "/" ? [doc.Root] : SelectElements(doc, location, ns);
    }

    private static bool TrySelectNodePath(XmlNodePath path, XElement node, string rawXml, int[] lineOffsets,
        out string? value, out int spanIndex, out int spanLength, out string? localKey)
    {
        value = null;
        spanIndex = -1;
        spanLength = 0;
        localKey = null;
        if (path.First(node, node) is not { } result)
            return false;
        value = result.Value;
        if (result.Node is IXmlLineInfo info)
            (spanIndex, spanLength) = FindNodeSpan(info, value, rawXml, lineOffsets);
        localKey = result.Node switch
        {
            XAttribute a => "@" + a.Name.LocalName,
            XElement e => e.Name.LocalName,
            _ => null
        };
        return true;
    }

    public static IReadOnlyList<StructuredLeaf> InspectLeaves(string xml, string triggerLocation = "/", CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > StructuredParserHelpers.MaxInputLength)
            return [];
        var doc = ParseSecureXml(xml);
        if (doc.Root is null)
            return [];
        int[] lineOffsets = BuildLineOffsets(xml);
        var nsManager = BuildNamespaceManager(doc, new Dictionary<string, string>());
        var target = SelectEvents(doc, triggerLocation, nsManager).FirstOrDefault();
        if (target is null)
            return [];
        var leaves = new List<StructuredLeaf>();
        CollectLeaves(target, "", xml, lineOffsets, leaves, cancellation);
        if (XmlNodePath.LooksLikeNodePath(triggerLocation))
            return leaves.Select(l => l with { Selector = XmlNodePath.FromRelativeXPath(l.Selector) }).ToArray();
        return leaves;
    }

    public static IReadOnlyList<LogEntry> SplitBatchEntries(string text, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
            return [];
        try
        {
            var doc = ParseSecureXml(trimmed);
            if (doc.Root is not null)
            {
                var children = doc.Root.Elements().ToArray();
                if (children.Length >= 2 && children.All(c => c.Name == children[0].Name))
                {
                    var wrapped = new List<LogEntry>(Math.Min(children.Length, 50000));
                    var rootAttrs = doc.Root.Attributes().ToArray();
                    for (int i = 0; i < children.Length; i++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (wrapped.Count >= 50000)
                            throw new FormatException("The preview limit is 50,000 entries.");
                        int line = ((IXmlLineInfo)children[i]).HasLineInfo() ? ((IXmlLineInfo)children[i]).LineNumber : i + 1;
                        var wrapper = new XElement(doc.Root.Name, rootAttrs, children[i]);
                        wrapped.Add(new(line, wrapper.ToString(SaveOptions.DisableFormatting)));
                    }
                    return wrapped;
                }
                return [new(1, trimmed)];
            }
        }
        catch (XmlException) { }
        var entries = new List<LogEntry>();
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (i == lines.Length - 1 && lines[i].Length == 0)
                continue;
            if (entries.Count >= 50000)
                throw new FormatException("The preview limit is 50,000 lines.");
            entries.Add(new(i + 1, lines[i]));
        }
        return entries;
    }

    public static string Apply(string source, string triggerLocation, IReadOnlyList<StructuredTokenDefinition> tokens)
    {
        if (tokens.Count > 5000)
            throw new FormatException("The generator limit is 5,000 tokens.");
        if (tokens.Any(t => string.IsNullOrWhiteSpace(t.Name) || string.IsNullOrWhiteSpace(t.Selector) || string.IsNullOrWhiteSpace(t.Type)))
            throw new FormatException("Every XML token requires a name, location and type.");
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
        WriteTrigger(doc, triggerLocation);
        doc.Set("token.count", tokens.Count.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            string prefix = $"token[{i}].";
            doc.Set(prefix + "name", token.Name.Trim());
            doc.Set(prefix + "location", token.Selector.Trim());
            doc.Set(prefix + "type", token.Type.Trim());
            doc.Set(prefix + "format", token.Format.Length == 0 ? null : token.Format);
        }
        return doc.Source;
    }

    public static ParserProposal SuggestParser(string xml, string triggerLocation = "/", CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > StructuredParserHelpers.MaxInputLength)
            throw new FormatException("Paste a valid XML document (up to 4 MB).");
        string trigger = XmlNodePath.LooksLikeNodePath(triggerLocation) ? triggerLocation.Trim() : NormalizeLocation(triggerLocation);
        var leaves = InspectLeaves(xml, trigger, cancellation);
        if (leaves.Count == 0)
            throw new FormatException($"No XML values were found under trigger location '{trigger}'.");

        var definitions = new List<StructuredTokenDefinition>();
        var hints = new List<(string Name, string Type, string Format, IReadOnlyList<string> Samples, string KeyHint)>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var seenLocations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var leaf in leaves)
        {
            if (!seenLocations.Add(leaf.Selector))
                continue;
            string type = leaf.SuggestedType;
            string format = "";
            if (type == "String")
            {
                string? ts = StructuredParserHelpers.DetectTimestampFormat([leaf.Value]);
                if (ts is not null)
                {
                    type = "TimeStamp";
                    format = ts;
                }
            }
            string baseName = StructuredParserHelpers.MakeTokenName(leaf.Selector);
            string name = baseName;
            int suffix = 2;
            while (!usedNames.Add(name))
                name = baseName + "_" + suffix++;
            definitions.Add(new(definitions.Count, name, leaf.Selector, type, format));
            string hint = leaf.Selector.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.TrimStart('@') ?? name;
            hints.Add((name, type, format, [leaf.Value], hint));
        }
        var doc = new PropertiesDocument("# Generated locally from XML sample. Review trigger.node.location, XPath locations and mappings before deployment.\n");
        doc = new(Apply(doc.Source, trigger, definitions));
        StructuredParserHelpers.BuildSuggestedMappings(hints, doc, "XML event");

        var evaluator = new XmlParserEvaluator(doc.Source);
        var evaluated = evaluator.Evaluate(xml, cancellation);
        if (!evaluated.Success)
            throw new FormatException(evaluated.Error ?? evaluated.Status);
        string report = $"{evaluated.Status}\n{definitions.Count} token(s) proposed. Save as *.xmlparser.properties or *.sdkxmlfilereader.properties.\n";
        return new(doc.Source, report, [xml]);
    }

    internal static string NormalizeLocation(string? location)
    {
        string raw = (location ?? "").Trim();
        if (raw.Length == 0 || raw == "/")
            return "/";
        return raw.StartsWith('/') ? raw : "/" + raw;
    }

    private static XDocument ParseSecureXml(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = StructuredParserHelpers.MaxInputLength,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true
        };
        using var sr = new StringReader(xml);
        using var reader = XmlReader.Create(sr, settings);
        return XDocument.Load(reader, LoadOptions.SetLineInfo);
    }

    private static XmlNamespaceManager BuildNamespaceManager(XDocument doc, Dictionary<string, string> configured)
    {
        var mgr = new XmlNamespaceManager(new NameTable());
        foreach (var (prefix, uri) in configured)
            mgr.AddNamespace(prefix, uri);
        if (doc.Root is not null)
        {
            foreach (var attr in doc.Root.Attributes().Where(a => a.IsNamespaceDeclaration))
            {
                string prefix = attr.Name.Namespace == XNamespace.None ? "" : attr.Name.LocalName;
                if (prefix.Length > 0 && !configured.ContainsKey(prefix))
                    mgr.AddNamespace(prefix, attr.Value);
            }
        }
        return mgr;
    }

    private static IEnumerable<XElement> SelectElements(XDocument doc, string xpath, XmlNamespaceManager ns)
    {
        var direct = doc.XPathSelectElements(xpath, ns).ToList();
        if (direct.Count > 0)
            return direct;
        // Fallback: ignore default namespace when users write plain /Events/Event against xmlns="..." XML.
        string[] segments = xpath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || doc.Root is null || !string.Equals(doc.Root.Name.LocalName, segments[0], StringComparison.Ordinal))
            return [];
        IEnumerable<XElement> current = [doc.Root];
        for (int i = 1; i < segments.Length; i++)
        {
            string seg = segments[i];
            current = current.SelectMany(el => el.Elements().Where(c => string.Equals(c.Name.LocalName, seg, StringComparison.Ordinal)));
        }
        return current;
    }

    private static bool TrySelectValue(XDocument doc, XElement node, string triggerLocation, string selector, XmlNamespaceManager ns,
        string rawXml, int[] lineOffsets, out string? value, out int spanIndex, out int spanLength, out string? localKey)
    {
        value = null;
        spanIndex = -1;
        spanLength = 0;
        localKey = null;

        string relative = selector;
        if (triggerLocation != "/" && selector.StartsWith(triggerLocation + "/", StringComparison.Ordinal))
            relative = selector[(triggerLocation.Length + 1)..];
        else if (relative.StartsWith('/') && !relative.StartsWith("//", StringComparison.Ordinal))
        {
            string trimmed = relative[1..];
            if (TryEvaluateNodeXPath(node, trimmed, ns, rawXml, lineOffsets, out value, out spanIndex, out spanLength, out localKey))
                return true;
        }
        if (TryEvaluateNodeXPath(node, relative, ns, rawXml, lineOffsets, out value, out spanIndex, out spanLength, out localKey))
            return true;
        if (triggerLocation != "/" && selector.StartsWith('/'))
            return TryEvaluateDocumentXPath(doc, selector, ns, rawXml, lineOffsets, out value, out spanIndex, out spanLength, out localKey);
        return false;
    }

    private static bool TryEvaluateNodeXPath(XElement node, string xpath, XmlNamespaceManager ns, string rawXml, int[] lineOffsets,
        out string? value, out int spanIndex, out int spanLength, out string? localKey)
    {
        value = null;
        spanIndex = -1;
        spanLength = 0;
        localKey = null;
        if (TryXPathObject(node.XPathEvaluate(xpath, ns), rawXml, lineOffsets, out value, out spanIndex, out spanLength, out localKey))
            return true;
        // Fallback for default-namespaced XML using simple local-name path segments (including @attr).
        return TryResolveLocalPath(node, xpath, rawXml, lineOffsets, out value, out spanIndex, out spanLength, out localKey);
    }

    private static bool TryEvaluateDocumentXPath(XDocument doc, string xpath, XmlNamespaceManager ns, string rawXml, int[] lineOffsets,
        out string? value, out int spanIndex, out int spanLength, out string? localKey)
    {
        value = null;
        spanIndex = -1;
        spanLength = 0;
        localKey = null;
        if (TryXPathObject(doc.XPathEvaluate(xpath, ns), rawXml, lineOffsets, out value, out spanIndex, out spanLength, out localKey))
            return true;
        if (doc.Root is null)
            return false;
        string[] segs = xpath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length > 1 && string.Equals(doc.Root.Name.LocalName, segs[0], StringComparison.Ordinal))
            return TryResolveLocalPath(doc.Root, string.Join("/", segs[1..]), rawXml, lineOffsets, out value, out spanIndex, out spanLength, out localKey);
        return false;
    }

    private static bool TryXPathObject(object? eval, string rawXml, int[] lineOffsets,
        out string? value, out int spanIndex, out int spanLength, out string? localKey)
    {
        value = null;
        spanIndex = -1;
        spanLength = 0;
        localKey = null;
        if (eval is IEnumerable<object> seq)
        {
            object? first = seq.FirstOrDefault();
            if (first is XElement el)
            {
                value = el.Value;
                (spanIndex, spanLength) = FindNodeSpan(el, value, rawXml, lineOffsets);
                localKey = el.Name.LocalName;
                return true;
            }
            if (first is XAttribute attr)
            {
                value = attr.Value;
                (spanIndex, spanLength) = FindNodeSpan(attr, value, rawXml, lineOffsets);
                localKey = "@" + attr.Name.LocalName;
                return true;
            }
            if (first is XText text)
            {
                value = text.Value;
                (spanIndex, spanLength) = FindNodeSpan(text, value, rawXml, lineOffsets);
                return true;
            }
            return false;
        }
        if (eval is string s)
        {
            value = s;
            return true;
        }
        return false;
    }

    private static bool TryResolveLocalPath(XElement node, string path, string rawXml, int[] lineOffsets,
        out string? value, out int spanIndex, out int spanLength, out string? localKey)
    {
        value = null;
        spanIndex = -1;
        spanLength = 0;
        localKey = null;
        string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;
        XElement current = node;
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg.StartsWith('@'))
            {
                if (i != segments.Length - 1)
                    return false;
                var attr = current.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, seg[1..], StringComparison.Ordinal));
                if (attr is null)
                    return false;
                value = attr.Value;
                (spanIndex, spanLength) = FindNodeSpan(attr, value, rawXml, lineOffsets);
                localKey = seg;
                return true;
            }
            var child = current.Elements().FirstOrDefault(c => string.Equals(c.Name.LocalName, seg, StringComparison.Ordinal));
            if (child is null)
                return false;
            current = child;
        }
        value = current.Value;
        (spanIndex, spanLength) = FindNodeSpan(current, value, rawXml, lineOffsets);
        localKey = current.Name.LocalName;
        return true;
    }

    private static void CollectLeaves(XElement element, string prefix, string rawXml, int[] lineOffsets, List<StructuredLeaf> leaves, CancellationToken cancellation)
    {
        if (leaves.Count >= StructuredParserHelpers.MaxLeaves)
            return;
        cancellation.ThrowIfCancellationRequested();
        foreach (var attr in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
        {
            if (leaves.Count >= StructuredParserHelpers.MaxLeaves)
                return;
            string path = (prefix.Length == 0 ? "/" : prefix + "/") + "@" + attr.Name.LocalName;
            var (idx, len) = FindNodeSpan(attr, attr.Value, rawXml, lineOffsets);
            leaves.Add(new(path, attr.Value, StructuredParserHelpers.InferType(attr.Value), idx, len));
        }
        var children = element.Elements().ToArray();
        if (children.Length == 0)
        {
            string text = element.Value;
            if (prefix.Length > 0 && text.Length > 0)
            {
                var (idx, len) = FindNodeSpan(element, text, rawXml, lineOffsets);
                leaves.Add(new(prefix, text, StructuredParserHelpers.InferType(text), idx, len));
            }
            return;
        }
        foreach (var child in children)
        {
            string next = prefix.Length == 0 ? "/" + child.Name.LocalName : prefix + "/" + child.Name.LocalName;
            CollectLeaves(child, next, rawXml, lineOffsets, leaves, cancellation);
        }
    }

    private static void CollectAdditional(XElement element, string keyPath, HashSet<string> mappedKeys,
        Dictionary<string, string?> additional, CancellationToken cancellation)
    {
        if (additional.Count >= 500)
            return;
        cancellation.ThrowIfCancellationRequested();
        foreach (var attr in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
        {
            if (mappedKeys.Contains("@" + attr.Name.LocalName))
                continue;
            string k = keyPath.Length == 0 ? attr.Name.LocalName : keyPath + "." + attr.Name.LocalName;
            string sanitized = StructuredParserHelpers.SanitizeAdditionalKey(k);
            if (sanitized.Length > 0 && sanitized != "enabled")
                additional["additionaldata." + sanitized] = attr.Value;
        }
        var children = element.Elements().ToArray();
        if (children.Length == 0)
        {
            if (keyPath.Length > 0 && !mappedKeys.Contains(element.Name.LocalName))
            {
                string sanitized = StructuredParserHelpers.SanitizeAdditionalKey(keyPath);
                if (sanitized.Length > 0 && sanitized != "enabled")
                    additional["additionaldata." + sanitized] = element.Value;
            }
            return;
        }
        foreach (var child in children)
        {
            string next = keyPath.Length == 0 ? child.Name.LocalName : keyPath + "." + child.Name.LocalName;
            CollectAdditional(child, next, mappedKeys, additional, cancellation);
        }
    }

    private static int[] BuildLineOffsets(string text)
    {
        var offsets = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n')
                offsets.Add(i + 1);
        return offsets.ToArray();
    }

    private static (int Index, int Length) FindNodeSpan(IXmlLineInfo info, string value, string rawXml, int[] lineOffsets)
    {
        if (!info.HasLineInfo() || info.LineNumber < 1 || info.LineNumber > lineOffsets.Length)
            return (-1, 0);
        int pos = Math.Clamp(lineOffsets[info.LineNumber - 1] + Math.Max(0, info.LinePosition - 1), 0, rawXml.Length);
        if (value.Length > 0)
        {
            int found = rawXml.IndexOf(value, pos, StringComparison.Ordinal);
            if (found >= 0 && found - pos <= 512)
                return (found, value.Length);
        }
        return (pos, Math.Min(value.Length, Math.Max(0, rawXml.Length - pos)));
    }
}
