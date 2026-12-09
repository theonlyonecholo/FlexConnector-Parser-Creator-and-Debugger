namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterSubmessageDebug()
    {
        Test("Partial debug: nested groups expose completed atoms without inventing full captures", () =>
        {
            var result = RegexElementDebugger.Analyze(@"^(abc\d+)$", "abX", full: true);
            Check(result.IsPartial && result.PartialSpan == new TextSpan(0, 2));
            Check(result.Elements.Single(e => e.Expression == "b").Captures.Single() == new TextSpan(1, 1));
            Check(result.Elements.Single(e => e.Expression == @"(abc\d+)").Captures.Count == 0);
        });
        Test("Partial debug: progress beats a greedy prefix and supports alternatives", () =>
        {
            var result = RegexElementDebugger.Analyze(@".*abZ", "xxabY", full: true);
            Check(result.IsPartial && result.PartialSpan == new TextSpan(0, 4));
            Check(result.Elements.Single(e => e.Expression == "b").Captures.Single() == new TextSpan(3, 1));
            var alternate = RegexElementDebugger.Analyze(@"(?:abc|abd)Z", "abdX", full: true);
            Check(alternate.IsPartial && alternate.PartialSpan == new TextSpan(0, 3));
            Check(alternate.Elements.Single(e => e.Expression == "d").Captures.Single() == new TextSpan(2, 1));
        });
        Test("Partial debug: trailing input differs from an ordinary substring match", () =>
        {
            var strict = RegexElementDebugger.Analyze("abc", "abcXYZ", full: true);
            Check(strict.IsPartial && strict.RegexBoundary == 3 && strict.PartialSpan == new TextSpan(0, 3));
            Check(!RegexElementDebugger.Analyze("abc", "abcXYZ").IsPartial);
            var search = RegexElementDebugger.Analyze("abcZ", "ax abcY");
            Check(search.IsPartial && search.PartialSpan == new TextSpan(3, 3));
            Check(!RegexElementDebugger.Analyze("abcZ", "xxabcY", full: true).IsPartial);
        });
        Test("Partial debug: quantifier bounds and assertions are not weakened", () =>
        {
            Check(!RegexElementDebugger.Analyze(@"(ab){2}Z", "abX", full: true).IsPartial);
            Check(!RegexElementDebugger.Analyze(@"(?=SECRET)abc", "SECX", full: true).IsPartial);
            Check(!RegexElementDebugger.Analyze(@"\d{4}Z", "12X", full: true).IsPartial);
            Check(!RegexElementDebugger.Analyze("abc", "", full: true).IsPartial);
            Check(!RegexElementDebugger.Analyze(@"(a)\1Z", "aaX", full: true).IsPartial);
        });
        Test("Partial debug: trim and Unicode offsets are preserved", () =>
        {
            var result = RegexElementDebugger.Analyze("😀ABZ", "  😀ABX  ", full: true, trim: true);
            Check(result.IsPartial && result.PartialSpan == new TextSpan(2, 4));
            Check(result.Elements.Single(e => e.Expression == "B").Captures.Single() == new TextSpan(5, 1));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Throws<OperationCanceledException>(() => RegexElementDebugger.Analyze("abc", "abX", cancellation: cancellation.Token));
        });
        Test("Partial submessage preview retains failed routing and full-log positions", () =>
        {
            const string source = "regex=id=(\\\\w+) body=(.*)\ntoken.count=2\ntoken[0].name=ID\ntoken[1].name=Body\nsubmessage.token=Body\ntrim.submessage=true\nsubmessage.count=1\nsubmessage[0].pattern.count=1\nsubmessage[0].pattern[0].regex=abcZ\n";
            const string input = "id=TEST body=  abcX ";
            var preview = SubmessageDebugger.Analyze(source, input, 0, 0);
            Check(preview.Route.State == ParseState.SubmessageMismatch && preview.Captures!.Matches.Count == 0);
            Check(preview.Elements!.IsPartial && preview.Elements.PartialSpan == new TextSpan(input.IndexOf("abc", StringComparison.Ordinal), 3));
            Check(preview.Status.Contains("PARTIAL"));
        });
        Test("Submessage input: configured token, empty capture and missing capture are distinct", () =>
        {
            const string source = "regex=id=(\\\\w+) body=(.*)\ntoken.count=2\ntoken[0].name=ID\ntoken[1].name=Body\nsubmessage.token=Body\nsubmessage.count=1\nsubmessage[0].pattern.count=1\nsubmessage[0].pattern[0].regex=(.*)\n";
            var preview = SubmessageDebugger.Analyze(source, "id=TEST body=  abc  ", 0, 0);
            Check(preview.BodyText == "  abc  " && preview.BodyOffset == 13);
            Check(SubmessageDebugger.Analyze(source, "id=TEST body=", 0, 0).BodyText == "");
            Check(SubmessageDebugger.Analyze(source, "invalid", 0, 0).BodyText is null);
            Check(SubmessageDebugger.Analyze(source.Replace("submessage.token=Body", "submessage.token=ID"), "id=TEST body=abc", 0, 0).BodyText == "TEST");
            Check(SubmessageDebugger.Analyze(source, "id=TEST body=abc", 0, -1).BodyText == "abc");
        });
        Test("Submessage draft: invalid patterns and routing cannot hide a captured body", () =>
        {
            var doc = new PropertiesDocument(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "submessages.sdkrfilereader.properties")));
            const string input = "id=LOGIN body=user=alice result=ok";
            doc.Set("submessage[1].pattern[0].regex", "(");
            var model = SubmessageConfiguration.Load(doc.Source);
            string draft = model.Apply(doc.Source, validate: false);
            Throws<FormatException>(() => model.Apply(doc.Source));
            var preview = SubmessageDebugger.Analyze(draft, input, 0, 0);
            Check(preview.BodyText == "user=alice result=ok" && preview.Captures!.Matches.Count == 1 && preview.Route.State == ParseState.Error);
            doc.Set("submessage[0].pattern[0].regex", "(");
            preview = SubmessageDebugger.Analyze(doc.Source, input, 0, 0);
            Check(preview.BodyText == "user=alice result=ok" && preview.Captures!.Error is not null);
            doc.Set("submessage.token", "missing");
            preview = SubmessageDebugger.Analyze(doc.Source, input, 0, 0);
            Check(preview.BodyText is null && preview.Status.Contains("not declared"));
        });
        Test("Submessage input: pasted EM SPACE separators explain missing TAB matches", () =>
        {
            var doc = new PropertiesDocument("");
            doc.Set("regex", @"(header)\t(.*)");
            doc.Set("token.count", "2");
            doc.Set("token[0].name", "Header");
            doc.Set("token[1].name", "Body");
            doc.Set("submessage.token", "Body");
            doc.Set("submessage.count", "1");
            doc.Set("submessage[0].pattern.count", "1");
            doc.Set("submessage[0].pattern[0].regex", "(.*)");
            var pasted = SubmessageDebugger.Analyze(doc.Source, "header\u2003\u2003body", 0, 0);
            Check(pasted.BodyText is null && pasted.Status.Contains("EM SPACE (U+2003)"));
            Check(SubmessageDebugger.Analyze(doc.Source, "header\tbody", 0, 0).BodyText == "body");
            Check(SubmessageDebugger.Analyze(doc.Source, "header\t", 0, 0).BodyText == "");
        });
        Test("Default submessage: ordered alternatives, first winner and complete failure", () =>
        {
            var doc = new PropertiesDocument(SubSource());
            doc.Set("submessage[1].pattern.count", "3");
            doc.Set("submessage[1].pattern[0].regex", "first");
            doc.Set("submessage[1].pattern[1].regex", "second");
            doc.Set("submessage[1].pattern[2].regex", "second");
            var parser = new ParserEvaluator(doc.Source);
            var match = parser.Evaluate("id=UNKNOWN body=second");
            Check(match.Success && match.UsedSubmessage == 1 && match.UsedPattern == 1 && match.Attempts.Count == 2);
            var failure = parser.Evaluate("id=UNKNOWN body=other");
            Check(failure.State == ParseState.SubmessageMismatch && failure.Attempts.Count == 3 &&
                failure.Description.Contains("default submessage was selected"));
            Check(parser.Evaluate("id=A body=second").State == ParseState.SubmessageMismatch);
            doc.Set("submessage[0].messageid", null);
            doc.Set("submessage.messageid.token", null);
            Check(new ParserEvaluator(doc.Source).Evaluate("id=ANY body=second").UsedPattern == 1);
            doc.Set("submessage[1].messageid", "");
            doc.Set("submessage.messageid.token", "ID");
            Check(new ParserEvaluator(doc.Source).Evaluate("id=UNKNOWN body=second").State == ParseState.SubmessageMismatch,
                "An explicitly empty ID must not become a default definition.");
        });
        Test("Duplicate pattern check reports original indices within one definition", () =>
        {
            var model = new SubmessageConfiguration();
            model.Messages.Add(new());
            model.Messages.Add(new());
            model.Messages[0].Patterns.AddRange([new() { ["regex"] = "abc" }, new() { ["regex"] = "ABC" }, new() { ["regex"] = "abc", ["fields"] = "event.name" }]);
            model.Messages[1].Patterns.Add(new()
            {
                ["regex"] = "abc"
            });
            Check(model.DuplicatePatternDiagnostics().Single().Contains("submessage[0]: pattern[0], pattern[2]"));
        });
        Test("Submessage limits: definition and per-definition pattern boundaries", () =>
        {
            Check(SubmessageConfiguration.Load("submessage.count=1000").Messages.Count == 1000);
            Throws<FormatException>(() => SubmessageConfiguration.Load("submessage.count=1001"));
            Check(SubmessageConfiguration.Load("submessage.count=1\nsubmessage[0].pattern.count=1000").Messages[0].Patterns.Count == 1000);
            Throws<FormatException>(() => SubmessageConfiguration.Load("submessage.count=1\nsubmessage[0].pattern.count=1001"));
            var model = SubmessageConfiguration.Load(SubSource());
            while (model.Messages[0].Patterns.Count < 1001)
                model.Messages[0].Patterns.Add(SubmessageConfiguration.NewPattern());
            Throws<FormatException>(() => model.Apply(SubSource(), validate: false));
            var doc = new PropertiesDocument(SubSource());
            doc.Set("submessage.count", "1001");
            Throws<FormatException>(() => new ParserEvaluator(doc.Source));
            doc.Set("submessage.count", "1");
            doc.Set("submessage[0].pattern.count", "1001");
            Throws<FormatException>(() => new ParserEvaluator(doc.Source));
        });
        Test("Submessage limits: aggregate pattern boundary", () =>
        {
            string source = "submessage.count=6\n" + string.Join("\n", Enumerable.Range(0, 5).Select(i => $"submessage[{i}].pattern.count=1000"));
            Check(SubmessageConfiguration.Load(source).Messages.Sum(m => m.Patterns.Count) == 5000);
            Throws<FormatException>(() => SubmessageConfiguration.Load(source + "\nsubmessage[5].pattern.count=1"));
        });
    }
}
