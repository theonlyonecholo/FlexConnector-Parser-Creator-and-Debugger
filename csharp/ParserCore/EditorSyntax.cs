namespace ParserCore;

public enum SyntaxKind
{
    Comment, Escape, CharacterClass, Quantifier, Operator, Group
}
public sealed record SyntaxSpan(int Start, int Length, SyntaxKind Kind, int Color = 0);

/// <summary>Lexical highlighting that also works on unfinished expressions.</summary>
public static class EditorSyntax
{
    public const string RegexLegend = "Group delimiters · Classes · Escapes · Quantifiers · Operators";
    public static bool IsRegexKey(string key) => key == "regex" || key.EndsWith(".regex", StringComparison.Ordinal);

    public static IReadOnlyList<SyntaxSpan> Properties(string source)
    {
        var spans = new List<SyntaxSpan>();
        foreach (var block in PropertiesDocument.ReadBlocks(source, trackPositions: true))
        {
            if (block.Comment)
            {
                spans.Add(new(block.Offset, block.Length, SyntaxKind.Comment));
                continue;
            }
            if (block.Logical.Length == 0)
                continue;
            var (keyEnd, valueStart) = PropertiesDocument.SplitProperty(block.Logical);
            try
            {
                if (!IsRegexKey(PropertiesDocument.Decode(block.Logical[..keyEnd])) ||
                    block.Logical.Length - valueStart > RegexDebugger.MaxPatternLength * 6)
                    continue;
                var boundaries = new List<int>();
                string decoded = PropertiesDocument.Decode(block.Logical[valueStart..], boundaries);
                var positions = block.Positions!;
                foreach (var span in Regex(decoded))
                {
                    int from = valueStart + boundaries[span.Start], to = valueStart + boundaries[span.Start + span.Length];
                    for (int i = from; i < to;)
                    {
                        int first = i++;
                        while (i < to && positions[i] == positions[i - 1] + 1)
                            i++;
                        spans.Add(span with
                        {
                            Start = positions[first],
                            Length = i - first
                        });
                    }
                }
            }
            catch (FormatException) { /* Leave malformed values editable. The diagnostics explain the error. */ }
        }
        return spans;
    }

    public static IReadOnlyList<SyntaxSpan> Regex(string pattern)
    {
        var spans = new List<SyntaxSpan>();
        if (pattern.Length > RegexDebugger.MaxPatternLength)
            return spans;
        var groups = new Stack<(int Color, bool IgnoreWhitespace)>();
        var classes = new Stack<int>();
        int nextColor = 0;
        bool ignoreWhitespace = false, canQuantify = false;
        for (int i = 0; i < pattern.Length;)
        {
            int start = i;
            char c = pattern[i++];
            void Add(SyntaxKind kind, int color = 0) => spans.Add(new(start, i - start, kind, color));
            if (c == '\\')
            {
                i = EscapeEnd(pattern, i);
                Add(SyntaxKind.Escape);
                canQuantify = true;
                continue;
            }
            if (classes.TryPeek(out int classStart))
            {
                if (c == ']' && start > classStart)
                {
                    classes.Pop();
                    canQuantify = true;
                }
                else if (c == '[' && start > 0 && pattern[start - 1] == '-' &&
                    (spans.Count == 0 || spans[^1].Kind != SyntaxKind.Escape || spans[^1].Start + spans[^1].Length != start))
                    classes.Push(FirstClassItem(pattern, i));
                Add(SyntaxKind.CharacterClass);
                continue;
            }
            if (c == '[')
            {
                classes.Push(FirstClassItem(pattern, i));
                Add(SyntaxKind.CharacterClass);
                continue;
            }
            if (ignoreWhitespace && c == '#')
            {
                while (i < pattern.Length && pattern[i] is not ('\r' or '\n'))
                    i++;
                Add(SyntaxKind.Comment);
                continue;
            }
            if (c == '(' && pattern.AsSpan(i).StartsWith("?#"))
            {
                int close = pattern.IndexOf(')', i + 2);
                i = close < 0 ? pattern.Length : close + 1;
                Add(SyntaxKind.Comment);
                continue;
            }
            if (c == '(')
            {
                bool oldIgnore = ignoreWhitespace;
                bool optionsOnly = false;
                if (i < pattern.Length && pattern[i] == '?')
                    i = GroupPrefixEnd(pattern, i + 1, ref ignoreWhitespace, out optionsOnly);
                int color = nextColor++;
                if (!optionsOnly)
                    groups.Push((color, oldIgnore));
                Add(SyntaxKind.Group, color);
                canQuantify = false;
            }
            else if (c == ')')
            {
                if (groups.TryPop(out var group))
                {
                    ignoreWhitespace = group.IgnoreWhitespace;
                    Add(SyntaxKind.Group, group.Color);
                }
                else
                    Add(SyntaxKind.Operator);
                canQuantify = true;
            }
            else if (c is '*' or '+' or '?' || c == '{' && canQuantify && TryReadRange(pattern, ref i))
            {
                if (i < pattern.Length && pattern[i] is '?' or '+')
                    i++;
                Add(SyntaxKind.Quantifier);
                canQuantify = false;
            }
            else if (c is '|' or '.' or '^' or '$')
            {
                Add(SyntaxKind.Operator);
                canQuantify = c == '.';
            }
            else if (!ignoreWhitespace || !char.IsWhiteSpace(c))
                canQuantify = true;
        }
        return spans;
    }

    private static int FirstClassItem(string pattern, int start) =>
        start < pattern.Length && pattern[start] == '^' ? start + 1 : start;

    private static int EscapeEnd(string pattern, int start)
    {
        if (start >= pattern.Length)
            return start;
        char kind = pattern[start];
        int end = start + 1;
        if (kind is 'p' or 'P' && end < pattern.Length && pattern[end] == '{')
            return DelimitedEnd(pattern, end + 1, '}');
        if (kind == 'k' && end < pattern.Length && pattern[end] is '<' or '\'')
            return DelimitedEnd(pattern, end + 1, pattern[end] == '<' ? '>' : '\'');
        if (kind == 'c')
            return Math.Min(end + 1, pattern.Length);
        int limit = kind == 'u' ? 4 : kind == 'x' ? 2 : 0;
        while (limit-- > 0 && end < pattern.Length && char.IsAsciiHexDigit(pattern[end]))
            end++;
        if (char.IsAsciiDigit(kind))
            while (end < pattern.Length && char.IsAsciiDigit(pattern[end]))
                end++;
        return end;
    }

    private static int DelimitedEnd(string pattern, int start, char closer)
    {
        int end = pattern.IndexOf(closer, start);
        return end < 0 ? start : end + 1;
    }

    private static int GroupPrefixEnd(string pattern, int start, ref bool ignoreWhitespace, out bool optionsOnly)
    {
        optionsOnly = false;
        if (start >= pattern.Length)
            return start;
        char kind = pattern[start];
        if (kind == '<' && start + 1 < pattern.Length && pattern[start + 1] is '=' or '!')
            return start + 2;
        if (kind is '<' or '\'')
            return DelimitedEnd(pattern, start + 1, kind == '<' ? '>' : '\'');
        if (kind is ':' or '=' or '!' or '>')
            return start + 1;
        int end = start;
        bool enabled = true, whitespace = ignoreWhitespace;
        while (end < pattern.Length && pattern[end] is 'i' or 'm' or 'n' or 's' or 'x' or '-')
        {
            char flag = pattern[end++];
            if (flag == '-')
                enabled = false;
            if (flag == 'x')
                whitespace = enabled;
        }
        if (end > start && end < pattern.Length && pattern[end] is ':' or ')')
        {
            ignoreWhitespace = whitespace;
            optionsOnly = pattern[end] == ')';
            return end + 1;
        }
        return start;
    }

    private static bool TryReadRange(string pattern, ref int i)
    {
        int end = i;
        while (end < pattern.Length && char.IsAsciiDigit(pattern[end]))
            end++;
        if (end == i)
            return false;
        if (end < pattern.Length && pattern[end] == ',')
        {
            end++;
            while (end < pattern.Length && char.IsAsciiDigit(pattern[end]))
                end++;
        }
        if (end >= pattern.Length || pattern[end] != '}')
            return false;
        i = end + 1;
        return true;
    }
}
