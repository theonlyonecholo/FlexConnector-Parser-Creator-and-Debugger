namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterRegex()
    {
        Test("Regex: all matches and exact highlight spans", () =>
        {
            var r = RegexDebugger.Analyze(@"\d+", "abc12 x345");
            Check(r.Error is null && r.Matches.SequenceEqual(new[] { new TextSpan(3, 2), new TextSpan(7, 3) }));
        });
        Test("Regex: named groups, repeated captures and unmatched optional group", () =>
        {
            var r = RegexDebugger.Analyze(@"(?<digits>\d)+(x)?", "123");
            Check(r.Rows.Count(row => row.Name == "digits") == 3);
            Check(r.Rows.Any(row => row.Group == 1 && !row.Success && row.Index == -1));
            Check(r.Rows.Where(row => row.Name == "digits").Select(row => row.Index).SequenceEqual([0, 1, 2]));
        });
        Test("Regex: zero-length results terminate and have positions", () =>
        {
            var r = RegexDebugger.Analyze(@"(?=a)", "aa");
            Check(r.Matches.Count == 2 && r.Matches.All(m => m.Length == 0));
            Check(r.Matches[1].Index == 1);
        });
        Test("Regex: original UTF-16 positions after trim", () =>
        {
            var r = RegexDebugger.Analyze(@"\d+", " \t😀12  ", trim: true);
            Check(r.Matches.Single() == new TextSpan(4, 2));
        });
        Test("Regex: full-event alternative backtracks and rejects partial match", () =>
        {
            Check(RegexDebugger.Analyze("a|ab", "ab", fullEvent: true).Matches.Single().Length == 2);
            Check(RegexDebugger.Analyze("ab", "xab", fullEvent: true).Matches.Count == 0);
        });
        Test("Regex: option flags", () =>
        {
            Check(RegexDebugger.Analyze("abc", "ABC", RegexOptions.IgnoreCase).Matches.Count == 1);
            Check(RegexDebugger.Analyze("^b", "a\nb", RegexOptions.Multiline).Matches.Single().Index == 2);
            Check(RegexDebugger.Analyze("a.b", "a\nb", RegexOptions.Singleline).Matches.Count == 1);
        });
        Test("Regex: invalid syntax returns diagnostic and no stale spans", () =>
        {
            var r = RegexDebugger.Analyze("(", "text");
            Check(r.Error is not null && r.ErrorOffset is not null && r.Matches.Count == 0 && r.Rows.Count == 0);
        });
        Test("Regex: timeout on catastrophic backtracking", () =>
        {
            var r = RegexDebugger.Analyze(@"(a+)+$", new string('a', 10000) + "!", timeoutMs: 10);
            Check(r.Error is not null && r.Status.Contains("timeout"));
            Check(r.Matches.Count == 0);
        });
        Test("Regex: cancellation and bounded match output", () =>
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Throws<OperationCanceledException>(() => RegexDebugger.Analyze(".*", "x", cancellation: cts.Token));
            var r = RegexDebugger.Analyze("a", new string('a', 2000));
            Check(r.Matches.Count == RegexDebugger.MaxMatches && r.Status.Contains("truncated"));
            Check(RegexDebugger.Analyze("a", new string('a', RegexDebugger.MaxInputLength + 1)).Error is not null);
        });
        Test("Repository examples: parsing, severity, file round trip", () =>
        {
            string examples = Path.Combine(AppContext.BaseDirectory, "examples");
            foreach (string file in Directory.GetFiles(examples, "*.properties"))
            {
                var d = PropertiesDocument.Load(file);
                string pairedLog = Path.GetFileName(file).Replace(".sdkrfilereader.properties", ".log", StringComparison.Ordinal);
                string logFile = File.Exists(Path.Combine(examples, pairedLog)) ? pairedLog : "demo.log";
                string log = File.ReadLines(Path.Combine(examples, logFile)).First();
                var r = RegexDebugger.Analyze(d.Get("regex"), log, fullEvent: true);
                Check(r.Error is null && r.Matches.Count == 1, file);
                if (logFile.StartsWith("severity"))
                    Check(AdvancedConfiguration.PreviewSeverity(d, "404").Contains("high"));
                string temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".properties");
                try
                {
                    d.Save(temp);
                    var other = PropertiesDocument.Load(temp);
                    Check(d.Values.Count == other.Values.Count && d.Values.All(kv => other.Get(kv.Key) == kv.Value));
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        });
    }
}
