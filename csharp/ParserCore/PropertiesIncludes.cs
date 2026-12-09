using System.Text;
using System.Text.RegularExpressions;

namespace ParserCore;

/// <summary>
/// Expands connector parser <c>_include_ relative/path.properties</c> lines with the referenced file's text,
/// read beneath the dependency root. Later definitions override earlier ones, so the included text takes
/// the position of the include line exactly as the connector reads it.
/// </summary>
public static class PropertiesIncludes
{
    private const int MaxDepth = 8;
    private const long MaxFileSize = 4 * 1024 * 1024;
    private static readonly Regex IncludeLine = new(@"^[ \t]*_include_[ \t]+(?<path>\S[^\r\n]*?)[ \t]*$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    public static bool HasIncludes(string source) => source.Contains("_include_", StringComparison.Ordinal) && FindIncludes(source).Any();

    private static IEnumerable<(PropertyBlock Block, Match Match)> FindIncludes(string source)
    {
        foreach (var block in PropertiesDocument.ReadBlocks(source))
        {
            if (block.Comment || !block.Logical.StartsWith("_include_", StringComparison.Ordinal))
                continue;
            string physical = source.Substring(block.Offset, block.Length).TrimEnd('\r', '\n');
            if (physical.Contains('\n') || physical.Contains('\r') || block.Continued)
                continue;
            var match = IncludeLine.Match(physical);
            if (match.Success)
                yield return (block, match);
        }
    }

    /// <summary>
    /// Returns <paramref name="source"/> with every include expanded. Problems (no root, missing file,
    /// reference outside the root, a cycle or excessive nesting) are reported in <paramref name="problems"/>
    /// and leave the include line in place.
    /// </summary>
    public static string Expand(string source, string? root, List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!HasIncludes(source))
            return source;
        return ExpandCore(source, root, problems, [], 0);
    }

    private static string ExpandCore(string source, string? root, List<string> problems, HashSet<string> active, int depth)
    {
        var result = new StringBuilder(source.Length);
        int cursor = 0;
        foreach (var (block, match) in FindIncludes(source))
        {
            int start = block.Offset + match.Index;
            result.Append(source, cursor, start - cursor);
            result.Append(ExpandReference(match));
            cursor = start + match.Length;
        }
        return result.Append(source, cursor, source.Length - cursor).ToString();

        string ExpandReference(Match match)
        {
            string reference = match.Groups["path"].Value;
            if (string.IsNullOrWhiteSpace(root))
            {
                problems.Add($"_include_ {reference}: choose a dependency root directory to read included files.");
                return match.Value;
            }
            if (depth >= MaxDepth)
            {
                problems.Add($"_include_ {reference}: includes are nested more than {MaxDepth} levels.");
                return match.Value;
            }
            string? path = Resolve(root, reference);
            if (path is null)
            {
                problems.Add($"_include_ {reference}: the file is outside the dependency root or does not exist.");
                return match.Value;
            }
            if (!active.Add(path))
            {
                problems.Add($"_include_ {reference}: include cycle.");
                return match.Value;
            }
            try
            {
                if (new FileInfo(path).Length > MaxFileSize)
                {
                    problems.Add($"_include_ {reference}: the file exceeds 4 MB.");
                    return match.Value;
                }
                string included = File.ReadAllText(path, Encoding.UTF8);
                return ExpandCore(included.TrimEnd('\r', '\n'), root, problems, active, depth + 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"_include_ {reference}: {ex.Message}");
                return match.Value;
            }
            finally
            {
                active.Remove(path);
            }
        }
    }

    /// <summary>Resolves a root-relative reference, rejecting paths that leave the root.</summary>
    internal static string? Resolve(string root, string reference)
    {
        try
        {
            string fullRoot = Path.GetFullPath(root);
            string basePath = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
            string relative = reference.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            string path = Path.GetFullPath(Path.Combine(basePath, relative));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return path.StartsWith(basePath, comparison) && File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}
