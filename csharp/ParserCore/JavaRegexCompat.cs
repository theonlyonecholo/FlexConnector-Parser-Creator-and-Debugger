using System.Text;

namespace ParserCore;

/// <summary>Translates Java-only possessive quantifiers (*+, ++, ?+, {m,n}+) into equivalent .NET atomic groups (?>...).</summary>
public static class JavaRegexCompat
{
    public static string RewritePossessiveQuantifiers(string pattern)
    {
        if (string.IsNullOrEmpty(pattern) || (!pattern.Contains("*+", StringComparison.Ordinal) &&
            !pattern.Contains("++", StringComparison.Ordinal) && !pattern.Contains("?+", StringComparison.Ordinal) &&
            !pattern.Contains("}+", StringComparison.Ordinal)))
            return pattern;

        var output = new StringBuilder(pattern.Length + 16);
        var groupStarts = new Stack<int>();
        int lastAtomStart = -1;
        bool inClass = false;
        int classDepth = 0;

        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\')
            {
                if (!inClass)
                    lastAtomStart = output.Length;
                output.Append(c);
                if (i + 1 < pattern.Length)
                {
                    char next = pattern[++i];
                    output.Append(next);
                    if (!inClass && next is 'p' or 'P' && i + 1 < pattern.Length && pattern[i + 1] == '{')
                    {
                        int close = pattern.IndexOf('}', i + 2);
                        if (close > i)
                        {
                            output.Append(pattern, i + 1, close - i);
                            i = close;
                        }
                    }
                    else if (!inClass && next == 'x' && i + 2 < pattern.Length)
                    {
                        output.Append(pattern, i + 1, 2);
                        i += 2;
                    }
                    else if (!inClass && next == 'u' && i + 4 < pattern.Length)
                    {
                        output.Append(pattern, i + 1, 4);
                        i += 4;
                    }
                }
                continue;
            }

            if (inClass)
            {
                output.Append(c);
                if (c == '[' && i + 1 < pattern.Length && pattern[i + 1] is ':' or '.' or '=')
                    classDepth++;
                else if (c == ']')
                {
                    if (classDepth > 0)
                        classDepth--;
                    else
                        inClass = false;
                }
                continue;
            }

            if (c == '[')
            {
                lastAtomStart = output.Length;
                inClass = true;
                output.Append(c);
                if (i + 1 < pattern.Length && pattern[i + 1] == '^')
                    output.Append(pattern[++i]);
                if (i + 1 < pattern.Length && pattern[i + 1] == ']')
                    output.Append(pattern[++i]);
                continue;
            }

            if (c == '(')
            {
                groupStarts.Push(output.Length);
                lastAtomStart = -1;
                output.Append(c);
                continue;
            }

            if (c == ')')
            {
                output.Append(c);
                lastAtomStart = groupStarts.Count > 0 ? groupStarts.Pop() : -1;
                continue;
            }

            if ((c is '*' or '+' or '?') && i + 1 < pattern.Length && pattern[i + 1] == '+' && lastAtomStart >= 0)
            {
                output.Insert(lastAtomStart, "(?>");
                output.Append(c);
                output.Append(')');
                i++; // consume possessive '+'
                lastAtomStart = -1;
                continue;
            }

            if (c == '{' && lastAtomStart >= 0)
            {
                int close = MatchBraceQuantifier(pattern, i);
                if (close > i && close + 1 < pattern.Length && pattern[close + 1] == '+')
                {
                    output.Insert(lastAtomStart, "(?>");
                    output.Append(pattern, i, close - i + 1);
                    output.Append(')');
                    i = close + 1; // consume '}' and possessive '+'
                    lastAtomStart = -1;
                    continue;
                }
            }

            if (c is '*' or '+' or '?')
            {
                output.Append(c);
                lastAtomStart = -1;
                continue;
            }

            lastAtomStart = output.Length;
            output.Append(c);
        }

        return output.ToString();
    }

    private static int MatchBraceQuantifier(string pattern, int openIndex)
    {
        int j = openIndex + 1;
        if (j >= pattern.Length || !char.IsAsciiDigit(pattern[j]))
            return -1;
        while (j < pattern.Length && char.IsAsciiDigit(pattern[j]))
            j++;
        if (j < pattern.Length && pattern[j] == ',')
        {
            j++;
            while (j < pattern.Length && char.IsAsciiDigit(pattern[j]))
                j++;
        }
        return j < pattern.Length && pattern[j] == '}' ? j : -1;
    }
}
