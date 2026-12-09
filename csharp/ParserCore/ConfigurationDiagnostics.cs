using System.Text.RegularExpressions;

namespace ParserCore;

/// <summary>Actionable diagnostics for the local Regex connector parser editor.</summary>
public static class ConfigurationDiagnostics
{
    public static IReadOnlyList<string> Check(string source, string? fileName = null, CancellationToken cancellation = default)
    {
        PropertiesDocument document;
        try
        {
            document = new(source);
        }
        catch (FormatException ex) { return [ex.Message]; }

        var inspection = ParserInspection.Inspect(document, fileName);
        var issues = inspection.Diagnostics.ToList();
        if (!inspection.Supported)
        {
            if (inspection.Family == "Unknown")
                issues.Add("Fix: add the declaration for the intended parser family. For a regex parser, enter the decoded expression in Regex and use Write regex to configuration.");
            return issues;
        }

        var declarations = document.Declarations().GroupBy(p => p.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        bool invalidRegex = false, regexWarning = false;
        foreach (var declaration in declarations.Values.Where(p => EditorSyntax.IsRegexKey(p.Key)))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                _ = ParserEvaluator.Compile(declaration.Value, declaration.Key, 250);
            }
            catch (FormatException ex)
            {
                invalidRegex = true;
                issues.Add($"Line {declaration.Line} · {ex.Message}");
            }
            if (!regexWarning && declaration.Value.Contains(@"\s\*", StringComparison.Ordinal))
            {
                issues.Add($@"Line {declaration.Line} · {declaration.Key} contains \s\* (one whitespace followed by a literal asterisk). If you meant optional whitespace, use \s* in the Regex editor and write it to the configuration again.");
                regexWarning = true;
            }
        }
        foreach (var block in PropertiesDocument.ReadBlocks(source))
        {
            cancellation.ThrowIfCancellationRequested();
            if (block.Comment || block.Logical.Length == 0)
                continue;
            var (keyEnd, valueStart) = PropertiesDocument.SplitProperty(block.Logical);
            string key = PropertiesDocument.Decode(block.Logical[..keyEnd]);
            if (!EditorSyntax.IsRegexKey(key) || declarations[key].Line != block.Line)
                continue;
            string? escape = LostRegexEscape(block.Logical.AsSpan(valueStart));
            if (escape is not null)
                issues.Add($@"Line {block.Line} · {key}: properties decoding removes the backslash in {escape}. If it belongs to the regex, write \{escape} in .properties, or enter {escape} in the Regex editor.");
        }

        if (!invalidRegex)
            try
            {
                _ = inspection.Family switch
                {
                    "Regex" => (object)new ParserEvaluator(source),
                    "JSON" => new JsonParserEvaluator(source),
                    "Delimited" => new DelimitedParserEvaluator(source),
                    "Key-value" => new KeyValueParserEvaluator(source),
                    "XML" => new XmlParserEvaluator(source),
                    "Database" => new DatabaseParserEvaluator(source),
                    _ => throw new InvalidOperationException("Unsupported parser family.")
                };
            }
            catch (FormatException ex) { issues.Add(ex.Message); }
        if (document.Get("submessage.count").Length > 0)
            try
            {
                issues.AddRange(SubmessageConfiguration.Load(source).DuplicatePatternDiagnostics());
            }
            catch (FormatException) { /* The parser evaluator reports invalid counts. */ }
        return issues;
    }

    private static string? LostRegexEscape(ReadOnlySpan<char> value)
    {
        for (int i = 0; i + 1 < value.Length; i++)
        {
            if (value[i] != '\\')
                continue;
            char escaped = value[++i];
            if (escaped == 'u')
                i += 4;
            else if ("dDsSwWbBAzZGpPkKcQEx0123456789.*+?()[]{}|^$".Contains(escaped))
                return "\\" + escaped;
        }
        return null;
    }

    internal static string RegexFix(RegexParseException error) => error.Error switch
    {
        RegexParseError.InsufficientClosingParentheses => "Close the unmatched '(' or escape it if it is literal.",
        RegexParseError.InsufficientOpeningParentheses => "Remove the unmatched ')' or escape it if it is literal.",
        RegexParseError.UnterminatedBracket => "Close the character class with ']' or escape the opening '[' if it is literal.",
        RegexParseError.UnescapedEndingBackslash => "Complete the escape or double the trailing backslash if it is literal.",
        RegexParseError.UnrecognizedEscape => "Check the escaped character. Escape a literal backslash with another backslash.",
        RegexParseError.NestedQuantifiersNotParenthesized or RegexParseError.QuantifierAfterNothing =>
            "Check what the quantifier repeats. Group the entire expression you want to repeat, or escape the symbol if it is literal.",
        RegexParseError.ReversedCharacterRange or RegexParseError.ReversedQuantifierRange =>
            "Put the smaller bound first, or escape the dash/braces if they are literal.",
        _ => "Review the indicated expression in its Regex editor. Write it back through the editor to apply properties escaping."
    };
}
