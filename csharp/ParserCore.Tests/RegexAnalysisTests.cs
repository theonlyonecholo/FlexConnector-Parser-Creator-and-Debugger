namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterRegexAnalysis()
    {
        Test("Regex group map: nested groups, boundaries and noncapturing wrappers", () =>
        {
            string pattern = @"prefix((ab)(?:cd))suffix";
            var map = RegexGroupMap.Build(pattern);
            Check(map.Count == 2);
            Check(RegexGroupMap.At(map, pattern.IndexOf("ab", StringComparison.Ordinal))?.Number == 2);
            Check(RegexGroupMap.At(map, pattern.IndexOf("cd", StringComparison.Ordinal))?.Number == 1);
            Check(RegexGroupMap.At(map, 6)?.Number == 1);
            Check(RegexGroupMap.At(map, 0) is null && RegexGroupMap.At(map, pattern.Length) is null);
        });
        Test("Regex group map: names use engine numbering, duplicates and explicit numbers", () =>
        {
            string pattern = @"(?<Word>a)(b)(?<Word>c)(?<7>d)";
            var map = RegexGroupMap.Build(pattern);
            var regex = new Regex(pattern);
            Check(map.Count == 4);
            Check(map[0].Number == regex.GroupNumberFromName("Word") && map[2].Number == map[0].Number);
            Check(map[1].Number == 1 && map[3].Number == 7);
        });
        Test("Regex group map: escaped brackets, classes, subtraction, comments and options", () =>
        {
            string pattern = @"(?x)(?<A>a) # (ignored)
[(](b)[a-z-[()]](?# ignored ()(?n:(c)(?<D>d))(?-n:(e))";
            var map = RegexGroupMap.Build(pattern);
            Check(map.Count == 4, "Only four capturing groups expected");
            Check(RegexGroupMap.At(map, pattern.IndexOf("(c)", StringComparison.Ordinal) + 1) is null);
            Check(RegexGroupMap.At(map, pattern.IndexOf("(e)", StringComparison.Ordinal) + 1)?.Number == 2);
            Check(RegexGroupMap.Build(@"\((a)\)[()]([]])").Count == 2);
            Check(RegexGroupMap.Build(@"[^^](a)[a-z-[^^]](b)").Count == 2);
            Check(RegexGroupMap.Build(@"[\-[(](a)").Count == 1);
        });
        Test("Regex group map: lookarounds, invalid and unsupported constructs", () =>
        {
            Check(RegexGroupMap.Build(@"(?<=(a))(?=(b))(?:c)(?>d)").Count == 2);
            Check(RegexGroupMap.Build("(").Count == 0);
            Check(RegexGroupMap.Build(@"(a)?(?(1)b|c)").Count == 0);
            Check(RegexGroupMap.Build(@"(?<A>a)(?<-A>b)").Count == 0);
        });
        Test("Token formats: documented suggestions and properties round trip", () =>
        {
            Check(TokenFormats.Types.Contains("IPv6Address") && TokenFormats.Types.Contains("Double"));
            Check(TokenFormats.Suggestions("Date")[0] == "MM/dd/yyyy");
            Check(TokenFormats.Suggestions("Time")[0] == "HH:mm:ss");
            foreach (string type in new[] { "Date", "Time", "TimeStamp", "RegexToken" })
                foreach (string format in TokenFormats.Suggestions(type))
                {
                    var updated = TokenGenerator.Apply("", "(.*)", [new(0, "Value", type, format)]);
                    Check(new PropertiesDocument(updated).Get("token[0].format") == format);
                }
            Check(TokenFormats.Suggestions("Integer").Count == 0 && TokenFormats.Suggestions("CustomType").Count == 0);
            string custom = "token.count=1\ntoken[0].name=Value\ntoken[0].type=CustomType\ntoken[0].format=custom";
            Check(TokenGenerator.Draft(custom, "(.*)")[0].Format == "custom");
        });
        Test("Event mapping: update, removal, duplicates and unrelated config preservation", () =>
        {
            string source = "# Keep\nregex=(.*)\ntoken[0].name=Msg\ntoken[0].type=String\nevent.message=Old\nevent.message=Msg\nevent.name=Old\nsubmessage[0].pattern[0].mappings=$1\ncustom.option=yes\nevent.name.someOption=keep\n";
            Check(EventMapping.Load(source).Count == 2);
            string updated = EventMapping.Apply(source, [new("event.message", "Msg"), new("event.deviceProduct", EventMapping.Constant("Produkt č. 1"))]);
            var doc = new PropertiesDocument(updated);
            Check(doc.Get("event.message") == "Msg" && !doc.Values.ContainsKey("event.name"));
            Check(doc.Get("event.deviceProduct") == "__stringConstant(\"Produkt č. 1\")");
            Check(doc.Get("event.name.someOption") == "keep" && doc.Get("custom.option") == "yes" && doc.Get("submessage[0].pattern[0].mappings") == "$1");
            Check(updated.StartsWith("# Keep", StringComparison.Ordinal));
            Throws<FormatException>(() => EventMapping.Apply(source, [new("event.message", "Msg"), new("event.message", "Other")]));
            Throws<FormatException>(() => EventMapping.Apply(source, [new("token[0].name", "Msg")]));
            Throws<FormatException>(() => EventMapping.Apply(source, [new("event.message", "")]));
        });
        Test("Event mapping: diagnostics and custom expressions", () =>
        {
            string source = "token[0].name=Port\ntoken[0].type=Integer\ntoken[1].name=Msg\ntoken[1].type=String";
            Check(EventMapping.Tokens(source)["Port"] == "Integer");
            var warnings = EventMapping.Warnings(source, [new("event.sourceAddress", "Port"), new("event.message", "Missing"), new("event.myCustomField", "__customOperation(Msg)")]);
            Check(warnings.Any(w => w.Contains("expects IPAddress", StringComparison.Ordinal)) && warnings.Any(w => w.Contains("Missing", StringComparison.Ordinal)));
            var valid = new EventAssignment[] { new("event.sourcePort", "Port"), new("event.name", EventMapping.Constant("Event")) };
            Check(EventMapping.Warnings(source, valid).Count == 0);
            string expression = "__customOperation(Msg,\"a,b|č\")";
            Check(new PropertiesDocument(EventMapping.Apply(source, [new("event.myCustomField", expression)])).Get("event.myCustomField") == expression);
            Check(EventMapping.Fields["event.deviceCustomNumber3"] == "Long" && EventMapping.Fields["event.destinationAddress"] == "IPAddress");
        });
        Test("Event mapping: additionaldata entries load, apply and keep settings", () =>
        {
            string source = "token[0].name=Msg\ntoken[0].type=String\nevent.message=Msg\nadditionaldata.enabled=true\nadditionaldata.duplicate.keys.allowed=true\nadditionaldata.threat-name=Msg\nadditionaldata.Old=Msg\n";
            var loaded = EventMapping.Load(source);
            Check(loaded.Count == 3 && loaded.Any(a => a.Field == "additionaldata.threat-name"));
            Check(!EventMapping.IsMappingTarget("additionaldata.enabled") && !EventMapping.IsMappingTarget("additionaldata.") && EventMapping.IsMappingTarget("additionaldata.module.name"));
            var doc = new PropertiesDocument(EventMapping.Apply(source, [new("event.message", "Msg"), new("additionaldata.threat-name", "Msg"), new("additionaldata.New", EventMapping.Constant("x"))]));
            Check(!doc.Values.ContainsKey("additionaldata.Old") && doc.Get("additionaldata.New") == "__stringConstant(\"x\")");
            Check(doc.Get("additionaldata.enabled") == "true" && doc.Get("additionaldata.duplicate.keys.allowed") == "true");
            Throws<FormatException>(() => EventMapping.Apply(source, [new("additionaldata.bad name", "Msg")]));
            var warnings = EventMapping.Warnings(source, [new("event.name", "Msg"), new("additionaldata.threat-name", "Msg")]);
            Check(warnings.Count == 2 && warnings.Any(w => w.Contains("one alphanumeric word")) && warnings.Any(w => w.Contains("Additional Data")),
                string.Join("; ", warnings));
            Check(EventMapping.Warnings(source.Replace("enabled=true", "enabled=false"), [new("event.name", "Msg"), new("additionaldata.x", "Msg")])
                .Any(w => w.Contains("additionaldata.enabled=false", StringComparison.Ordinal)));
        });
        Test("Suggestion: typed key values, quoting and unseen events", () =>
        {
            var proposal = ParserSuggester.Generate("user=alice src=10.0.0.1 dport=443 msg=\"hello world\"\nuser=bob src=10.0.0.2 dport=80 msg=\"bye world\"");
            var doc = new PropertiesDocument(proposal.Source);
            Check(doc.Get("token.count") == "4");
            Check(doc.Get("token[1].type") == "IPAddress" && doc.Get("token[2].type") == "Integer");
            Check(new ParserEvaluator(proposal.Source).Evaluate("user=carol src=10.0.0.3 dport=8080 msg=\"new text\"").Success);
            Check(!new ParserEvaluator(proposal.Source).Evaluate("unrelated line").Success);
            Check(!char.IsWhiteSpace(proposal.Source[0]));
        });
        Test("Suggestion: alternative submessages and coverage", () =>
        {
            var proposal = ParserSuggester.Generate("LOGIN user=alice result=ok\nLOGIN user=bob result=failed\nCONNECT host=server dport=443\nCONNECT host=proxy dport=80");
            var parser = new ParserEvaluator(proposal.Source);
            Check(new PropertiesDocument(proposal.Source).Get("submessage[0].pattern.count") == "2");
            Check(parser.Evaluate("LOGIN user=carol result=ok").UsedPattern == 0);
            Check(parser.Evaluate("CONNECT host=other dport=53").UsedPattern == 1);
            Check(!parser.Evaluate("DELETE everything").Success);
        });
        Test("Suggestion: constant logs, escaping and rejected samples", () =>
        {
            var proposal = ParserSuggester.Generate("[ready] server.up\n[ready] server.up");
            Check(new ParserEvaluator(proposal.Source).Evaluate("[ready] server.up").Success);
            Check(!new ParserEvaluator(proposal.Source).Evaluate("ready serverXup").Success);
            Throws<FormatException>(() => ParserSuggester.Generate("only one"));
            Throws<FormatException>(() => ParserSuggester.Generate(new string('x', 250001)));
            Throws<FormatException>(() => ParserSuggester.Generate("msg=\"unclosed\nmsg=\"also unclosed"));
        });
        Test("Elements: literals, quantifiers, anchors and trim offsets", () =>
        {
            var result = RegexElementDebugger.Analyze(@"^id=(\d+)$", "  id=123\t", full: true, trim: true);
            Check(result.Elements.Single(e => e.Expression == "i").Captures.Single() == new TextSpan(2, 1));
            Check(result.Elements.Single(e => e.Expression == @"\d+").Captures.Single() == new TextSpan(5, 3));
            Check(result.Elements.Single(e => e.Expression == "$").Captures.Single() == new TextSpan(8, 0));
        });
        Test("Elements: alternatives, lookahead and repeated groups", () =>
        {
            var result = RegexElementDebugger.Analyze(@"(?=ab)(?:(a)b)+|xyz", "abab", full: true);
            Check(result.Elements.Single(e => e.Expression == "a" && e.Start > 5).Captures.Count == 2);
            Check(result.Elements.Single(e => e.Expression == "x").Captures.Count == 0);
            Check(result.Elements.Single(e => e.Expression == "(?=ab)").Captures.Single().Length == 0);
        });
        Test("Elements: classes, escaped delimiters and lazy quantifiers", () =>
        {
            var result = RegexElementDebugger.Analyze(@"\[[a-z]{2,4}?\]\s+\p{L}+", "[ab] čaj", full: true);
            Check(result.Elements.Single(e => e.Expression == "[a-z]{2,4}?").Captures.Single() == new TextSpan(1, 2));
            Check(result.Elements.Single(e => e.Expression == @"\p{L}+").Captures.Single() == new TextSpan(5, 3));
        });
        Test("Elements: unsupported constructs and failures are explicit", () =>
        {
            Check(RegexElementDebugger.Analyze(@"(a)\1", "aa").Elements.Count == 0);
            Check(RegexElementDebugger.Analyze("(?x)a b", "ab").Elements.Count == 0);
            Check(RegexElementDebugger.Analyze("(", "a").Elements.Count == 0);
            var mismatch = RegexElementDebugger.Analyze("abc", "abd", full: true);
            Check(mismatch.IsPartial && mismatch.PartialSpan == new TextSpan(0, 2) && mismatch.Elements.Single(e => e.Expression == "c").Captures.Count == 0);
        });
        Test("Suggestion: severity conventions and cancellation", () =>
        {
            var proposal = ParserSuggester.Generate("severity=ERROR user=alice\nseverity=INFO user=bob");
            var doc = new PropertiesDocument(proposal.Source);
            Check(doc.Get("severity.map.high.if.deviceSeverity") == "ERROR");
            Check(doc.Get("severity.map.low.if.deviceSeverity") == "INFO");
            Check(doc.Get("token[0].name") == "Severity");
            var numeric = ParserSuggester.Generate("severity=1\nseverity=2");
            Check(!new PropertiesDocument(numeric.Source).Values.Keys.Any(k => k.StartsWith("severity.map.")));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Throws<OperationCanceledException>(() => ParserSuggester.Generate("a\nb", cancelled.Token));
        });
        Test("Suggestion: positional variables and custom-field overflow", () =>
        {
            var proposal = ParserSuggester.Generate("LOGIN alice 123\nLOGIN bob 456");
            Check(new ParserEvaluator(proposal.Source).Evaluate("LOGIN carol 789").Success);
            var overflow = ParserSuggester.Generate("a=1 b=2 c=3 d=4 e=5 f=6 g=7\na=2 b=3 c=4 d=5 e=6 f=7 g=8");
            Check(new PropertiesDocument(overflow.Source).Get("token.count") == "6");
            Check(overflow.Report.Contains("without capture"));
        });
        Test("Submessage debug: offsets include main and body trimming", () =>
        {
            string source = "regex=id=(\\\\w+) body=(.*)\ntoken.count=2\ntoken[0].name=ID\ntoken[1].name=Body\ntrim.message=true\ntrim.submessage=true\nsubmessage.token=Body\nsubmessage.messageid.token=ID\nsubmessage.count=1\nsubmessage[0].messageid=LOGIN\nsubmessage[0].pattern.count=1\nsubmessage[0].pattern[0].regex=user=(\\\\w+)\n";
            const string input = "  id=LOGIN body=  user=alice  ";
            var debug = SubmessageDebugger.Analyze(source, input, 0, 0);
            Check(debug.Route.Success);
            Check(debug.Captures!.Rows.Single(r => r.Group == 1).Index == input.IndexOf("alice", StringComparison.Ordinal));
            Check(debug.Elements!.Elements.First(e => e.Expression == "u").Captures.Single().Index == input.IndexOf("user", StringComparison.Ordinal));
        });
        Test("Submessage debug: selected alternative is distinct from actual routing", () =>
        {
            var doc = new PropertiesDocument(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "submessages.sdkrfilereader.properties")));
            doc.Set("submessage[0].pattern[1].regex", @"user=(\w+) result=(\w+)");
            var debug = SubmessageDebugger.Analyze(doc.Source, "id=LOGIN body=user=alice result=ok", 0, 1);
            Check(debug.Route.UsedPattern == 0 && debug.Captures!.Matches.Count == 1);
            Check(debug.Status.Contains("NOT used"));
            var failed = SubmessageDebugger.Analyze(doc.Source, "unrelated", 0, 1);
            Check(failed.Captures is null && failed.Elements is null);
        });
        Test("Submessage debug: body is not truncated and cancellation propagates", () =>
        {
            const string source = "regex=(.*)\ntoken.count=1\ntoken[0].name=Body\nsubmessage.token=Body\nsubmessage.count=1\nsubmessage[0].pattern.count=1\nsubmessage[0].pattern[0].regex=(.*)END\n";
            string input = new string('x', 3000) + "END";
            var debug = SubmessageDebugger.Analyze(source, input, 0, 0);
            Check(debug.Captures!.Matches.Single().Length == 3003);
            Check(debug.Elements!.Elements.Single(e => e.Expression == "E").Captures.Single().Index == 3000);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Throws<OperationCanceledException>(() => SubmessageDebugger.Analyze(source, input, 0, 0, cancellation.Token));
        });
    }
}
