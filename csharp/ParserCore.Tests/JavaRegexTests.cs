namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterJavaRegex()
    {
        Test("Java regex check: syntax only one engine accepts and constructs that differ", () =>
        {
            bool Has(string pattern, string kind, string text) =>
                JavaRegexCheck.Analyze(pattern).Any(f => f.Kind == kind && f.Message.Contains(text, StringComparison.Ordinal));
            Check(Has(@"(?'user'\w+)", "Java error", "(?'name'"));
            Check(Has(@"(?<open>\()(?<close-open>\))", "Java error", "Balancing"));
            Check(Has(@"(?<user_name>\w+)", "Java error", "Group name 'user_name'"));
            Check(Has(@"(?<=user=.*)x", "Java error", "Lookbehind"));
            Check(!Has(@"(?<=user=\w{1,8})x", "Java error", "Lookbehind"), "bounded lookbehind is fine in Java");
            Check(Has(@"(?#note)a", "Java error", "(?#comment)"));
            Check(Has(@"(?n)(a)", "Java error", "(n)"));
            Check(Has(@"a\hb", ".NET error", @"\h"));
            Check(Has(@"\Qa.b\E", ".NET error", @"\Q"));
            Check(Has(@"\p{Alpha}+", ".NET error", "POSIX"));
            Check(Has(@"\p{InGreek}", ".NET error", "IsGreek"));
            Check(Has(@"\p{IsLatin}", "Differs", "block"));
            Check(!Has(@"\p{Lu}", ".NET error", "p{Lu}"), "general categories work in both");
            Check(Has(@"[a-z&&[^aeiou]]", "Differs", "intersection"));
            Check(Has(@"[a-z-[aeiou]]", "Differs", "subtraction"));
            Check(Has(@"(?U)\w+", ".NET error", "(U)"));
            Check(JavaRegexCheck.Analyze(@"\d+").Single().Kind == "Note", "ASCII-only classes are a note without a non-ASCII sample");
            Check(JavaRegexCheck.Analyze(@"\w+", "naïve").Single().Kind == "Differs");
            Check(JavaRegexCheck.Analyze(@"(.*)", "a\rb").Single().Kind == "Differs");
            Check(JavaRegexCheck.Analyze(@"user=(\S+) port=(\d+)").All(f => f.Kind == "Note"));
        });
        Test("Java regex check: Java-default rewrite exposes Unicode and carriage-return differences", () =>
        {
            Check(JavaRegexCheck.EmulateJavaDefaults(@"\d+\.\w") == @"[0-9]+\.[a-zA-Z0-9_]");
            Check(JavaRegexCheck.EmulateJavaDefaults(@"[\d,]") == "[0-9,]");
            Check(JavaRegexCheck.EmulateJavaDefaults(@"[^\S]") is null);
            Check(JavaRegexCheck.EmulateJavaDefaults(@"\Qa.b\E") == @"a\.b");
            Check(JavaRegexCheck.EmulateJavaDefaults("a.b", dotAll: true) == "a.b");

            var unicode = JavaRegexCheck.Compare(@"user=(\w+)", ["user=alice", "user=José"]);
            Check(unicode.JavaRuntime is null || unicode.JavaStatus is not null);
            Check(!unicode.Samples[0].Differs, "ASCII values agree");
            Check(unicode.Samples[1].DotNetMatched && unicode.Samples[1].EmulatedMatched == false && unicode.Samples[1].Differs,
                ".NET \\w matches é; Java's does not");
            Check(unicode.HasDifferences);

            var cr = JavaRegexCheck.Compare(@"msg=(.*)", ["msg=line1\rline2"]);
            Check(cr.Samples[0].DotNetMatched && cr.Samples[0].EmulatedMatched == false);
            var dotAll = JavaRegexCheck.Compare(@"msg=(.*)", ["msg=line1\rline2"], dotAll: true);
            Check(!dotAll.Samples[0].Differs);

            var same = JavaRegexCheck.Compare(@"(\d+) (\S+)", ["42 ok", "x"]);
            Check(!same.Samples.Any(s => s.Differs) && same.Samples[0].DotNetGroups.SequenceEqual(["42", "ok"]));
        });
        Test("Java regex check: real java.util.regex when a Java runtime is installed", () =>
        {
            string? java = JavaRegexCheck.FindJava();
            if (java is null)
                return; // Optional: no JDK on this machine. The .NET-side protocol is covered above.
            var report = JavaRegexCheck.Compare(@"user=(\w+)(?: port=(\d+))?", ["user=alice port=22", "user=José", "nope"], javaExecutable: java);
            Check(report.JavaStatus!.StartsWith("Compared", StringComparison.Ordinal), report.JavaStatus);
            Check(report.Samples[0].JavaMatched == true && report.Samples[0].JavaGroups!.SequenceEqual(["alice", "22"]));
            Check(report.Samples[1].JavaMatched == false && report.Samples[1].DotNetMatched);
            Check(report.Samples[2].JavaMatched == false);
            var invalid = JavaRegexCheck.Compare(@"(?<a_b>x)", ["x"], javaExecutable: java);
            Check(invalid.JavaStatus!.Contains("cannot compile", StringComparison.Ordinal), invalid.JavaStatus);
        });
    }
}
