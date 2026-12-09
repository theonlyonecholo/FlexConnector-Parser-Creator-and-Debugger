using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ParserCore;

/// <summary>
/// The dotted node-path language of connector XML connector parsers, used by
/// <c>unique.element.path</c> and by token locations such as
/// <c>parent.child(signature).attribute(id)</c> or
/// <c>child(FieldList).child(Field){child(Name).text="Port"}.child(Value).text</c>.
/// </summary>
/// <remarks>
/// Steps: <c>root</c>, <c>self</c>, <c>parent</c>, <c>child(name)</c>, <c>children(name)</c>
/// (both with an optional <c>[index]</c> and any number of <c>{filter}</c>s),
/// <c>attribute(name)</c>, <c>text</c>, <c>cdata</c> and <c>element</c>. A filter compares a path
/// (relative to the candidate element) with <c>=</c> or <c>!=</c> against a quoted literal or another
/// path (<c>self.</c> refers to the event element), or tests it with <c>.In."a,b"</c> or
/// <c>.Matches."regex"</c>. Names may carry a namespace prefix (<c>cid:locality</c>) or quotes.
/// Element names without a prefix match any namespace.
/// </remarks>
public sealed class XmlNodePath
{
    private const int MaxLength = 4096;
    private const int MaxDepth = 16;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly Regex NodePathStart = new(
        @"\A\s*(?:(?:root|parent|self)(?:\.|\s*\z)|(?:child|children|attribute)\s*\()",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private readonly Step[] steps;

    public string Text
    {
        get;
    }

    private XmlNodePath(string text, Step[] steps)
    {
        Text = text;
        this.steps = steps;
    }

    /// <summary>True when <paramref name="location"/> is written in the node-path language rather than XPath.</summary>
    public static bool LooksLikeNodePath(string? location) =>
        !string.IsNullOrWhiteSpace(location) && !location.TrimStart().StartsWith('/') && NodePathStart.IsMatch(location);

    public static XmlNodePath Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
            throw new FormatException("An XML node path is empty.");
        if (trimmed.Length > MaxLength)
            throw new FormatException("An XML node path exceeds 4,096 characters.");
        var reader = new Reader(trimmed);
        var parsed = reader.ParsePath(0, stopAtOperator: false);
        reader.SkipSpace();
        if (!reader.End)
            throw reader.Error("Unexpected text");
        return new(trimmed, parsed);
    }

    public static bool TryParse(string text, out XmlNodePath? path, out string? error)
    {
        try
        {
            path = Parse(text);
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            path = null;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Elements the path selects, as for <c>unique.element.path</c>.</summary>
    public IEnumerable<XElement> SelectElements(XObject context, XElement? self = null) =>
        Evaluate(context, self ?? context as XElement).Select(r => r.Node).OfType<XElement>().Distinct();

    /// <summary>All selected nodes with their string values.</summary>
    public IReadOnlyList<XmlNodePathResult> Evaluate(XObject context, XElement? self = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Run(steps, [new(context, null)], self ?? context as XElement);
    }

    /// <summary>The first selected value, or null when nothing is selected.</summary>
    public XmlNodePathResult? First(XObject context, XElement? self = null)
    {
        var results = Evaluate(context, self);
        return results.Count == 0 ? null : results[0];
    }

    /// <summary>
    /// Converts an XPath-style leaf selector relative to the event element (/System/EventID,
    /// /System/@Name) into the equivalent node path (child(System).child(EventID).text).
    /// </summary>
    public static string FromRelativeXPath(string selector)
    {
        string[] parts = selector.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return "text";
        var sb = new StringBuilder();
        for (int i = 0; i < parts.Length; i++)
        {
            if (sb.Length > 0)
                sb.Append('.');
            if (parts[i].StartsWith('@'))
                sb.Append("attribute(").Append(parts[i][1..]).Append(')');
            else
                sb.Append("child(").Append(parts[i]).Append(')');
        }
        if (!parts[^1].StartsWith('@'))
            sb.Append(".text");
        return sb.ToString();
    }

    /// <summary>Converts an absolute XPath trigger (/Events/Event) into a unique.element.path (root.children(Event)).</summary>
    public static string FromAbsoluteXPath(string xpath)
    {
        string[] parts = xpath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder("root");
        for (int i = 1; i < parts.Length; i++)
            sb.Append(".children(").Append(parts[i]).Append(')');
        return sb.ToString();
    }

    private static List<XmlNodePathResult> Run(IReadOnlyList<Step> path, List<XmlNodePathResult> start, XElement? self)
    {
        var current = start;
        foreach (var step in path)
        {
            var next = new List<XmlNodePathResult>();
            foreach (var item in current)
                step.Apply(item, self, next);
            current = next;
            if (current.Count == 0)
                break;
        }
        return current;
    }

    private static bool NameMatches(XName actual, XElement scope, string wanted)
    {
        if (wanted == "*")
            return true;
        int colon = wanted.IndexOf(':');
        if (colon < 0)
            return actual.LocalName == wanted;
        string prefix = wanted[..colon];
        string local = wanted[(colon + 1)..];
        if (actual.LocalName != local)
            return false;
        if (actual.Namespace == XNamespace.None)
            return false;
        string? actualPrefix = scope.GetPrefixOfNamespace(actual.Namespace);
        return actualPrefix == prefix || (actualPrefix is null && actual.Namespace == scope.GetNamespaceOfPrefix(prefix));
    }

    private static string DirectText(XElement element)
    {
        var texts = element.Nodes().OfType<XText>().ToArray();
        if (texts.Length == 0)
            return element.HasElements ? "" : element.Value;
        return string.Concat(texts.Select(t => t.Value));
    }

    private abstract class Step
    {
        public abstract void Apply(XmlNodePathResult item, XElement? self, List<XmlNodePathResult> output);
    }

    private sealed class RootStep : Step
    {
        public override void Apply(XmlNodePathResult item, XElement? self, List<XmlNodePathResult> output)
        {
            var root = item.Node is XDocument doc ? doc.Root : item.Node.Document?.Root ?? Top(item.Node);
            if (root is not null)
                output.Add(new(root, null));
        }

        private static XElement? Top(XObject node)
        {
            var element = node as XElement ?? node.Parent;
            while (element?.Parent is not null)
                element = element.Parent;
            return element;
        }
    }

    private sealed class SelfStep : Step
    {
        public override void Apply(XmlNodePathResult item, XElement? self, List<XmlNodePathResult> output)
        {
            if (self is not null)
                output.Add(new(self, null));
        }
    }

    private sealed class ParentStep : Step
    {
        public override void Apply(XmlNodePathResult item, XElement? self, List<XmlNodePathResult> output)
        {
            var parent = item.Node switch
            {
                XAttribute a => a.Parent,
                XElement e => e.Parent,
                _ => null
            };
            if (parent is not null)
                output.Add(new(parent, null));
        }
    }

    private sealed class ChildStep(string name, bool all, int? index, Filter[] filters) : Step
    {
        public override void Apply(XmlNodePathResult item, XElement? self, List<XmlNodePathResult> output)
        {
            IEnumerable<XElement> source = item.Node switch
            {
                XDocument d when d.Root is not null => [d.Root],
                XElement e => e.Elements(),
                _ => []
            };
            var matches = source.Where(c => NameMatches(c.Name, c, name));
            foreach (var filter in filters)
            {
                var f = filter;
                matches = matches.Where(c => f.Test(c, self));
            }
            if (index is int i)
            {
                var chosen = matches.Skip(i).FirstOrDefault();
                if (chosen is not null)
                    output.Add(new(chosen, null));
            }
            else if (all)
            {
                output.AddRange(matches.Select(c => new XmlNodePathResult(c, null)));
            }
            else if (matches.FirstOrDefault() is { } first)
            {
                output.Add(new(first, null));
            }
        }
    }

    private sealed class AttributeStep(string name) : Step
    {
        public override void Apply(XmlNodePathResult item, XElement? self, List<XmlNodePathResult> output)
        {
            if (item.Node is not XElement element)
                return;
            var attributes = element.Attributes().Where(a => !a.IsNamespaceDeclaration);
            XAttribute? found = name.Contains(':')
                ? attributes.FirstOrDefault(a => NameMatches(a.Name, element, name))
                : attributes.FirstOrDefault(a => a.Name.Namespace == XNamespace.None && a.Name.LocalName == name)
                    ?? attributes.FirstOrDefault(a => a.Name.LocalName == name);
            if (found is not null)
                output.Add(new(found, found.Value));
        }
    }

    private enum ValueKind
    {
        Text,
        CData,
        Element
    }

    private sealed class ValueStep(ValueKind kind) : Step
    {
        public override void Apply(XmlNodePathResult item, XElement? self, List<XmlNodePathResult> output)
        {
            if (item.Node is XAttribute attribute)
            {
                output.Add(new(attribute, attribute.Value));
                return;
            }
            if (item.Node is not XElement element)
                return;
            string value = kind switch
            {
                ValueKind.Element => element.ToString(SaveOptions.DisableFormatting),
                ValueKind.CData => element.Nodes().OfType<XCData>().Any()
                    ? string.Concat(element.Nodes().OfType<XCData>().Select(c => c.Value))
                    : DirectText(element),
                _ => DirectText(element)
            };
            output.Add(new(element, value));
        }
    }

    private enum FilterKind
    {
        Exists,
        Equal,
        NotEqual,
        In,
        Matches
    }

    private sealed class Filter(Step[] left, FilterKind kind, string? literal, Step[]? right, string[]? set, Regex? regex)
    {
        public bool Test(XElement candidate, XElement? self)
        {
            var values = Run(left, [new(candidate, null)], self).Select(r => r.Value).ToArray();
            switch (kind)
            {
                case FilterKind.Exists:
                    return values.Length > 0;
                case FilterKind.In:
                    return values.Any(v => set!.Contains(v, StringComparer.Ordinal));
                case FilterKind.Matches:
                    try
                    {
                        return values.Any(v => regex!.IsMatch(v));
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        return false;
                    }
            }
            string?[] expected = right is null
                ? [literal]
                : Run(right, [new(candidate, null)], self).Select(r => r.Value).Cast<string?>().ToArray();
            if (kind == FilterKind.Equal)
                return values.Any(v => expected.Contains(v, StringComparer.Ordinal));
            // != holds when no selected value equals the expected value, including when nothing is selected.
            return !values.Any(v => expected.Contains(v, StringComparer.Ordinal));
        }
    }

    private sealed class Reader(string text)
    {
        private int pos;

        public bool End => pos >= text.Length;

        public FormatException Error(string message) =>
            new($"{message} at position {pos + 1} of XML node path '{text}'.");

        public void SkipSpace()
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;
        }

        private bool Peek(string token) => string.CompareOrdinal(text, pos, token, 0, token.Length) == 0;

        public Step[] ParsePath(int depth, bool stopAtOperator)
        {
            if (depth > MaxDepth)
                throw Error("Filters are nested too deeply");
            var result = new List<Step>();
            while (true)
            {
                SkipSpace();
                result.Add(ParseStep(depth));
                SkipSpace();
                if (End || text[pos] != '.')
                    break;
                if (stopAtOperator && (Peek(".In.") || Peek(".Matches.")))
                    break;
                pos++;
            }
            return result.ToArray();
        }

        private Step ParseStep(int depth)
        {
            int start = pos;
            while (pos < text.Length && char.IsAsciiLetter(text[pos]))
                pos++;
            string word = text[start..pos];
            switch (word)
            {
                case "root":
                    return new RootStep();
                case "self":
                    return new SelfStep();
                case "parent":
                    return new ParentStep();
                case "text":
                    return new ValueStep(ValueKind.Text);
                case "cdata":
                    return new ValueStep(ValueKind.CData);
                case "element":
                    return new ValueStep(ValueKind.Element);
                case "attribute":
                    return new AttributeStep(ParseName());
                case "child":
                case "children":
                    string name = ParseName();
                    int? index = ParseIndex();
                    var filters = new List<Filter>();
                    SkipSpace();
                    while (!End && text[pos] == '{')
                    {
                        filters.Add(ParseFilter(depth + 1));
                        SkipSpace();
                    }
                    if (index is null)
                        index = ParseIndex();
                    return new ChildStep(name, word == "children", index, filters.ToArray());
                default:
                    pos = start;
                    throw Error(word.Length == 0 ? "Expected a step" : $"Unknown step '{word}'");
            }
        }

        private string ParseName()
        {
            SkipSpace();
            if (End || text[pos] != '(')
                throw Error("Expected '('");
            int close = text.IndexOf(')', pos + 1);
            if (close < 0)
                throw Error("Missing ')'");
            string name = text[(pos + 1)..close].Trim();
            if (name.Length >= 2 && name[0] == '"' && name[^1] == '"')
                name = name[1..^1];
            if (name.Length == 0)
                throw Error("Empty name");
            pos = close + 1;
            return name;
        }

        private int? ParseIndex()
        {
            SkipSpace();
            if (End || text[pos] != '[')
                return null;
            int close = text.IndexOf(']', pos + 1);
            if (close < 0 || !int.TryParse(text.AsSpan(pos + 1, close - pos - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                throw Error("Expected [index]");
            pos = close + 1;
            return index;
        }

        private Filter ParseFilter(int depth)
        {
            pos++; // '{'
            var left = ParsePath(depth, stopAtOperator: true);
            SkipSpace();
            Filter filter;
            if (Peek(".In."))
            {
                pos += 4;
                string list = ParseQuoted();
                filter = new(left, FilterKind.In, null, null,
                    list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), null);
            }
            else if (Peek(".Matches."))
            {
                pos += 9;
                string pattern = ParseQuoted();
                Regex regex;
                try
                {
                    regex = new Regex(@"\A(?:" + pattern + @")\z", RegexOptions.CultureInvariant, RegexTimeout);
                }
                catch (ArgumentException ex)
                {
                    throw Error("Invalid Matches regex: " + ex.Message);
                }
                filter = new(left, FilterKind.Matches, null, null, null, regex);
            }
            else if (Peek("!=") || Peek("="))
            {
                var kind = Peek("!=") ? FilterKind.NotEqual : FilterKind.Equal;
                pos += kind == FilterKind.NotEqual ? 2 : 1;
                SkipSpace();
                if (!End && text[pos] == '"')
                    filter = new(left, kind, ParseQuoted(), null, null, null);
                else
                    filter = new(left, kind, null, ParsePath(depth, stopAtOperator: true), null, null);
            }
            else
            {
                filter = new(left, FilterKind.Exists, null, null, null, null);
            }
            SkipSpace();
            if (End || text[pos] != '}')
                throw Error("Expected '}'");
            pos++;
            return filter;
        }

        private string ParseQuoted()
        {
            SkipSpace();
            if (End || text[pos] != '"')
                throw Error("Expected a quoted value");
            var sb = new StringBuilder();
            pos++;
            while (pos < text.Length && text[pos] != '"')
            {
                if (text[pos] == '\\' && pos + 1 < text.Length && text[pos + 1] == '"')
                    pos++;
                sb.Append(text[pos++]);
            }
            if (End)
                throw Error("Missing closing quote");
            pos++;
            return sb.ToString();
        }
    }
}

/// <summary>A node selected by an <see cref="XmlNodePath"/>: its value is the text for value steps and the element text otherwise.</summary>
public sealed record XmlNodePathResult(XObject Node, string? ExplicitValue)
{
    public string Value => ExplicitValue ?? Node switch
    {
        XElement e => e.Value,
        XAttribute a => a.Value,
        XText t => t.Value,
        _ => ""
    };
}
