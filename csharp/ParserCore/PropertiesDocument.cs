using System.Globalization;
using System.Text;

namespace ParserCore;

internal sealed record PropertyBlock(int Offset, int Length, int Line, string Logical, int[]? Positions, bool Comment, bool Continued);

public sealed record PropertyDeclaration(string Key, string Value, int Line);

/// <summary>Java properties syntax; keeps untouched source blocks and comments.</summary>
public sealed class PropertiesDocument
{
    private sealed record Entry(string Raw, string? Key, string? Value);
    private readonly List<Entry> entries = [];
    private readonly string newline;
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
    public string Source => string.Concat(entries.Select(e => e.Raw));
    public string Get(string key) => Values.GetValueOrDefault(key, "");
    /// <summary>All declarations, including duplicates, with physical one-based source lines.</summary>
    public IReadOnlyList<PropertyDeclaration> Declarations()
    {
        var result = new List<PropertyDeclaration>();
        int line = 1;
        foreach (var entry in entries)
        {
            if (entry.Key is not null)
                result.Add(new(entry.Key, entry.Value!, line));
            for (int i = 0; i < entry.Raw.Length; i++)
                if (entry.Raw[i] == '\n' || entry.Raw[i] == '\r' && (i + 1 == entry.Raw.Length || entry.Raw[i + 1] != '\n'))
                    line++;
        }
        return result;
    }

    public PropertiesDocument(string source)
    {
        newline = DetectNewline(source);
        foreach (var block in ReadBlocks(source))
        {
            string raw = source.Substring(block.Offset, block.Length);
            if (block.Comment || block.Logical.Length == 0)
            {
                entries.Add(new(raw, null, null));
                continue;
            }
            var (keyEnd, valueStart) = SplitProperty(block.Logical);
            try
            {
                string key = Decode(block.Logical[..keyEnd]), value = Decode(block.Logical[valueStart..]);
                entries.Add(new(raw, key, value));
                Values[key] = value;
            }
            catch (FormatException ex)
            {
                throw new FormatException($"Line {block.Line}: {ex.Message} Fix: use four hexadecimal digits after \\u (for example \\u0041). For a literal backslash, write \\\\.", ex);
            }
        }
    }

    // Comment markers are meaningful only at the start of a new logical line.
    // Use this same scanner for parsing and for syntax coloring unfinished drafts.
    internal static IEnumerable<PropertyBlock> ReadBlocks(string source, bool trackPositions = false)
    {
        int cursor = 0, line = 1;
        while (cursor < source.Length)
        {
            int offset = cursor, firstLine = line;
            bool comment = false, first = true, continued = false;
            var logical = new StringBuilder();
            List<int>? positions = trackPositions ? [] : null;
            do
            {
                int start = cursor;
                int end = start;
                while (end < source.Length && source[end] is not ('\r' or '\n'))
                    end++;
                cursor = end;
                if (cursor < source.Length && source[cursor++] == '\r' &&
                    cursor < source.Length && source[cursor] == '\n')
                    cursor++;
                line++;
                while (start < end && White(source[start]))
                    start++;
                if (first && (start == end || (comment = source[start] is '#' or '!')))
                    break;
                first = false;
                int tail = end;
                while (tail > start && source[tail - 1] == '\\')
                    tail--;
                continued = (end - tail) % 2 != 0;
                int stop = continued ? end - 1 : end;
                logical.Append(source, start, stop - start);
                if (positions is not null)
                    for (int i = start; i < stop; i++)
                        positions.Add(i);
                if (!continued)
                    break;
            } while (cursor < source.Length);
            yield return new(offset, cursor - offset, firstLine, logical.ToString(), positions?.ToArray(), comment, continued);
        }
    }

    internal static (int KeyEnd, int ValueStart) SplitProperty(string s)
    {
        int k = 0;
        bool escaped = false;
        while (k < s.Length)
        {
            if (!escaped && (White(s[k]) || s[k] is '=' or ':'))
                break;
            escaped = s[k] == '\\' && !escaped;
            k++;
        }
        int v = k;
        while (v < s.Length && White(s[v]))
            v++;
        if (v < s.Length && s[v] is '=' or ':')
            v++;
        while (v < s.Length && White(s[v]))
            v++;
        return (k, v);
    }

    private static string DetectNewline(string source)
    {
        int firstNewline = source.IndexOfAny(['\r', '\n']);
        return firstNewline < 0 ? "\r\n"
            : source[firstNewline] == '\r' && firstNewline + 1 < source.Length && source[firstNewline + 1] == '\n'
                ? "\r\n"
                : source[firstNewline].ToString();
    }

    private static bool White(char c) => c is ' ' or '\t' or '\f';
    /// <summary>Decodes Java properties escapes, including four-digit Unicode escapes.</summary>
    public static string Decode(string s) => Decode(s, null);
    internal static string Decode(string s, List<int>? boundaries)
    {
        var b = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            boundaries?.Add(i);
            char c = s[i];
            if (c != '\\')
            {
                b.Append(c);
                continue;
            }
            if (++i == s.Length)
                break;
            c = s[i];
            if (c == 'u')
            {
                if (i + 4 >= s.Length || !ushort.TryParse(s.AsSpan(i + 1, 4),
                    NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code))
                    throw new FormatException("Invalid Unicode escape sequence in properties.");
                b.Append((char)code);
                i += 4;
            }
            else
                b.Append(c switch
                {
                    't' => '\t',
                    'r' => '\r',
                    'n' => '\n',
                    'f' => '\f',
                    _ => c
                });
        }
        boundaries?.Add(s.Length);
        return b.ToString();
    }

    /// <summary>Encodes a decoded property value for ASCII-safe output.</summary>
    public static string Escape(string value)
    {
        var b = new StringBuilder();
        foreach (char c in value)
            b.Append(c switch
            {
                '\\' => @"\\",
                '\n' => @"\n",
                '\r' => @"\r",
                '\t' => @"\t",
                '\f' => @"\f",
                ' ' or '=' or ':' or '#' or '!' => "\\" + c,
                < ' ' or > '~' => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
                _ => c.ToString()
            });
        return b.ToString();
    }

    public void RemoveWhere(Func<string, bool> predicate)
    {
        entries.RemoveAll(e => e.Key is not null && predicate(e.Key));
        foreach (string key in Values.Keys.Where(predicate).ToArray())
            Values.Remove(key);
    }
    /// <summary>Updates in place, inserts new keys beside their category, removes duplicates, or deletes null values.</summary>
    public void Set(string key, string? value)
    {
        if (value is null)
        {
            RemoveWhere(k => k == key);
            return;
        }
        string line = Escape(key) + "=" + Escape(value) + newline;
        int first = entries.FindIndex(e => e.Key == key);
        if (first >= 0)
        {
            if (entries[first].Value == value && entries.Count(e => e.Key == key) == 1)
                return;
            entries[first] = new(line, key, value);
            for (int i = entries.Count - 1; i > first; i--)
                if (entries[i].Key == key)
                    entries.RemoveAt(i);
        }
        else
        {
            Insert(InsertionIndex(key), new(line, key, value));
        }
        Values[key] = value;
    }

    private void Insert(int index, Entry entry)
    {
        if (index > 0)
        {
            var previous = entries[index - 1];
            string boundary = Boundary(previous.Raw, previous.Key is not null).Replace("\r\n", newline, StringComparison.Ordinal);
            if (boundary.Length > 0)
                entries[index - 1] = previous with
                {
                    Raw = previous.Raw + boundary
                };
        }
        entries.Insert(index, entry);
    }
    private int BeforeHeading(int index)
    {
        int start = index;
        while (start > 0 && entries[start - 1].Key is null)
            start--;
        // Keep an initial file banner at the start of the file.
        return start == 0 ? index : start;
    }
    private int InsertionIndex(string key)
    {
        var target = PropertyLayout.Describe(key);
        if (target is null)
            return entries.Count;
        var peers = entries.Select((entry, index) => (Position: entry.Key is null ? null : PropertyLayout.Describe(entry.Key), Index: index))
            .Where(e => e.Position is not null).ToArray();
        var same = peers.Where(e => e.Position!.Category == target.Category).ToArray();
        if (same.Length > 0)
        {
            var preceding = same.Where(e => PropertyLayout.Compare(e.Position!, target) <= 0)
                .OrderBy(e => e.Position, Comparer<PropertyLayout.Position?>.Create((a, b) => PropertyLayout.Compare(a!, b!))).ThenBy(e => e.Index).ToArray();
            if (preceding.Length > 0)
                return preceding[^1].Index + 1;
            return BeforeHeading(same[0].Index);
        }
        var lower = peers.Where(e => e.Position!.Category < target.Category).ToArray();
        if (lower.Length > 0)
        {
            int category = lower.Max(e => e.Position!.Category);
            return lower.Last(e => e.Position!.Category == category).Index + 1;
        }
        return peers.Length > 0 ? BeforeHeading(peers[0].Index) : entries.Count;
    }

    /// <summary>Updates edited keys in place and imports new comments without duplicating existing comments.</summary>
    public void MergeFrom(PropertiesDocument edited)
    {
        foreach (var (key, value) in edited.Values)
            Set(key, value);
        var available = entries.Where(e => e.Key is null && !string.IsNullOrWhiteSpace(e.Raw))
            .GroupBy(e => e.Raw.Trim(), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        int? trailingIndex = null;
        for (int i = 0; i < edited.entries.Count; i++)
        {
            var entry = edited.entries[i];
            if (entry.Key is not null || string.IsNullOrWhiteSpace(entry.Raw))
                continue;
            string comment = entry.Raw.Trim();
            if (available.GetValueOrDefault(comment) > 0)
            {
                available[comment]--;
                continue;
            }
            string? next = edited.entries.Skip(i + 1).FirstOrDefault(e => e.Key is not null)?.Key;
            string? previous = edited.entries.Take(i).LastOrDefault(e => e.Key is not null)?.Key;
            int index = next is not null ? entries.FindIndex(e => e.Key == next)
                : trailingIndex ?? (previous is not null ? entries.FindLastIndex(e => e.Key == previous) + 1 : entries.Count);
            Insert(index, entry with
            {
                Raw = entry.Raw + Boundary(entry.Raw, isProperty: false).Replace("\r\n", newline, StringComparison.Ordinal)
            });
            if (next is null)
                trailingIndex = index + 1;
        }
    }

    // Add only the required line boundary. An unfinished continuation requires
    // one extra empty physical line, otherwise it would consume the next key.
    private static string Boundary(string source, bool? isProperty = null)
    {
        if (source.Length == 0)
            return "";
        bool hasNewline = source[^1] is '\r' or '\n';
        string last = source;
        if (last.EndsWith("\r\n", StringComparison.Ordinal))
            last = last[..^2];
        else if (hasNewline)
            last = last[..^1];
        int start = Math.Max(last.LastIndexOf('\n'), last.LastIndexOf('\r')) + 1;
        last = last[start..];
        int slashes = last.Length - last.TrimEnd('\\').Length;
        string trimmed = last.TrimStart(' ', '\t', '\f');
        bool isComment = isProperty.HasValue
            ? !isProperty.Value
            : start == 0 && (trimmed.StartsWith('#') || trimmed.StartsWith('!'));
        bool continuation = slashes % 2 == 1 && !isComment;
        return (hasNewline ? "" : "\r\n") + (continuation ? "\r\n" : "");
    }
    public static string JoinSources(string source, string addition)
    {
        if (addition.Length == 0)
            return source;
        string eol = DetectNewline(source);
        bool? lastIsProperty = null;
        if (source.Length > 0)
        {
            var doc = new PropertiesDocument(source);
            if (doc.entries.Count > 0)
                lastIsProperty = doc.entries[^1].Key is not null;
        }
        return source + Boundary(source, lastIsProperty).Replace("\r\n", eol, StringComparison.Ordinal) + addition;
    }

    public static PropertiesDocument Load(string path) => new(ReadSource(path));

    public static string ReadSource(string path)
    {
        using var reader = new StreamReader(path, Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>Writes ASCII with Unicode escapes through a temporary file in the destination directory.</summary>
    public void Save(string path)
    {
        // Re-encode only non-ASCII property blocks, so an escaped non-ASCII character
        // does not turn into a literal backslash + u on export. Comments stay UTF-8-safe ASCII.
        var b = new StringBuilder();
        foreach (var e in entries)
        {
            if (e.Raw.All(c => c <= 127))
                b.Append(e.Raw);
            else if (e.Key is not null)
                b.Append(Escape(e.Key)).Append('=').Append(Escape(e.Value!)).Append(newline);
            else
                foreach (char c in e.Raw)
                    b.Append(c <= 127 ? c.ToString() : "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
        string full = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, b.ToString(), Encoding.ASCII);
            File.Move(temp, full, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
