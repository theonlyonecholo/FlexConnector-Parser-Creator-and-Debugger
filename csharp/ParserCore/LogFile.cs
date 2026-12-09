using System.Text;
using System.Text.RegularExpressions;

namespace ParserCore;

public sealed record LogEntry(int LineNumber, string Text);

/// <summary>Loads bounded log samples with optional multiline assembly and ignore/filter regex rules.</summary>
public static class LogFile
{
    private const int MaxAssembledEventLength = 250_000;

    public static IReadOnlyList<LogEntry> Read(string path, bool latin1 = false, CancellationToken cancellation = default)
    {
        const long maxSize = 32L * 1024 * 1024;
        if (new FileInfo(path).Length > maxSize)
            throw new FormatException("The preview file size limit is 32 MB.");
        var entries = new List<LogEntry>();
        using var reader = new StreamReader(path, latin1 ? Encoding.Latin1 : new UTF8Encoding(false, true), true);
        string? line;
        int number = 0;
        long totalChars = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            cancellation.ThrowIfCancellationRequested();
            number++;
            if (number > 50000)
                throw new FormatException("The preview limit is 50,000 lines.");
            totalChars += line.Length + 1;
            if (totalChars > maxSize)
                throw new FormatException("The preview file size limit is 32 MB.");
            entries.Add(new(number, line)); // Includes blank lines; line numbers remain faithful to the file.
        }
        return entries;
    }

    public static IReadOnlyList<LogEntry> ReadForParser(string path, string? parserSource, bool latin1 = false, CancellationToken cancellation = default)
    {
        var raw = Read(path, latin1, cancellation);
        return ApplyParserRules(raw, parserSource, cancellation);
    }

    public static bool HasLineRules(string? parserSource)
    {
        if (string.IsNullOrWhiteSpace(parserSource))
            return false;
        try
        {
            var doc = new PropertiesDocument(parserSource);
            return doc.Values.ContainsKey("multiline.starts.regex")
                || doc.Values.ContainsKey("multiline.ends.regex")
                || doc.Values.ContainsKey("ignore.regex")
                || doc.Values.ContainsKey("line.filter.regex");
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static IReadOnlyList<LogEntry> ApplyParserRules(IReadOnlyList<LogEntry> rawLines, string? parserSource, CancellationToken cancellation = default)
    {
        if (rawLines.Count == 0 || string.IsNullOrWhiteSpace(parserSource))
            return rawLines;
        var doc = new PropertiesDocument(parserSource);
        string startsPattern = doc.Get("multiline.starts.regex");
        string endsPattern = doc.Get("multiline.ends.regex");
        string ignorePattern = doc.Get("ignore.regex");
        string filterPattern = doc.Get("line.filter.regex");
        if (startsPattern.Length == 0 && endsPattern.Length == 0 && ignorePattern.Length == 0 && filterPattern.Length == 0)
            return rawLines;

        var assembled = rawLines;
        if (startsPattern.Length > 0)
        {
            var startsRx = CompileRule(startsPattern, "multiline.starts.regex");
            var merged = new List<LogEntry>();
            int currentLine = -1;
            var buffer = new StringBuilder();
            void Flush()
            {
                if (currentLine >= 0)
                {
                    merged.Add(new(currentLine, buffer.ToString()));
                    buffer.Clear();
                    currentLine = -1;
                }
            }
            foreach (var entry in rawLines)
            {
                cancellation.ThrowIfCancellationRequested();
                bool isStart = startsRx.IsMatch(entry.Text);
                if (isStart || currentLine < 0)
                {
                    Flush();
                    currentLine = entry.LineNumber;
                    buffer.Append(entry.Text);
                }
                else
                {
                    if (buffer.Length + 1 + entry.Text.Length > MaxAssembledEventLength)
                        throw new FormatException($"Assembled multiline event starting at line {currentLine} exceeds {MaxAssembledEventLength:N0} characters.");
                    buffer.Append('\n').Append(entry.Text);
                }
            }
            Flush();
            assembled = merged;
        }
        else if (endsPattern.Length > 0)
        {
            var endsRx = CompileRule(endsPattern, "multiline.ends.regex");
            var merged = new List<LogEntry>();
            int currentLine = -1;
            var buffer = new StringBuilder();
            foreach (var entry in rawLines)
            {
                cancellation.ThrowIfCancellationRequested();
                if (currentLine < 0)
                {
                    currentLine = entry.LineNumber;
                    buffer.Append(entry.Text);
                }
                else
                {
                    if (buffer.Length + 1 + entry.Text.Length > MaxAssembledEventLength)
                        throw new FormatException($"Assembled multiline event starting at line {currentLine} exceeds {MaxAssembledEventLength:N0} characters.");
                    buffer.Append('\n').Append(entry.Text);
                }
                if (endsRx.IsMatch(entry.Text))
                {
                    merged.Add(new(currentLine, buffer.ToString()));
                    buffer.Clear();
                    currentLine = -1;
                }
            }
            if (currentLine >= 0)
                merged.Add(new(currentLine, buffer.ToString()));
            assembled = merged;
        }

        Regex? ignoreRx = ignorePattern.Length > 0 ? CompileRule(ignorePattern, "ignore.regex") : null;
        Regex? filterRx = filterPattern.Length > 0 ? CompileRule(filterPattern, "line.filter.regex") : null;
        if (ignoreRx is null && filterRx is null)
            return assembled;

        var filtered = new List<LogEntry>(assembled.Count);
        foreach (var entry in assembled)
        {
            cancellation.ThrowIfCancellationRequested();
            if (ignoreRx is not null && ignoreRx.IsMatch(entry.Text))
                continue;
            if (filterRx is not null && !filterRx.IsMatch(entry.Text))
                continue;
            filtered.Add(entry);
        }
        return filtered;
    }

    private static Regex CompileRule(string pattern, string keyName)
    {
        if (pattern.Length > 16000)
            throw new FormatException($"{keyName} exceeds 16,000 characters.");
        try
        {
            return new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
        }
        catch (ArgumentException ex)
        {
            throw new FormatException($"Invalid {keyName}: {ex.Message}", ex);
        }
    }
}
