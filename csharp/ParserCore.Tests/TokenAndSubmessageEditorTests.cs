namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterTokensAndSubmessageEditor()
    {
        Test("Tokens: capture groups only, names and count", () =>
        {
            var draft = TokenGenerator.Draft("", @"(\d+)(?:-)(?<Kind>[A-Z]+)");
            Check(draft.Count == 2 && draft[0].Name == "Token1" && draft[1].Name == "Kind");
            var doc = new PropertiesDocument(TokenGenerator.Apply("# preserved\ncustom.option=keep", @"(\d+)(?:-)(?<Kind>[A-Z]+)", draft));
            Check(doc.Get("token.count") == "2" && doc.Get("token[1].type") == "String");
            Check(doc.Get("regex") == @"(\d+)(?:-)(?<Kind>[A-Z]+)" && doc.Get("custom.option") == "keep");
        });
        Test("Tokens: preserve metadata and remove obsolete declarations", () =>
        {
            const string source = "token.count=2\ntoken[0].name=Date\ntoken[0].type=TimeStamp\ntoken[0].format=yyyy-MM-dd\ntoken[0].custom=keep\ntoken[1].name=Old\ntoken[1].type=String\nevent.name=Old\n";
            var draft = TokenGenerator.Draft(source, "(.*)");
            Check(draft.Single().Name == "Date" && draft.Single().Format == "yyyy-MM-dd");
            var doc = new PropertiesDocument(TokenGenerator.Apply(source, "(.*)", draft));
            Check(doc.Get("token[0].type") == "TimeStamp" && doc.Get("token[0].custom") == "keep");
            Check(!doc.Values.Keys.Any(k => k.StartsWith("token[1]", StringComparison.Ordinal)));
            Check(doc.Get("event.name") == "Old", "Existing mappings must not be silently rewritten");
        });
        Test("Tokens: collisions, zero captures, invalid regex and duplicate names", () =>
        {
            var draft = TokenGenerator.Draft("token[1].name=Token1", "(a)(b)");
            Check(draft[0].Name == "Token1_2" && draft[1].Name == "Token1");
            Check(TokenGenerator.Draft("", "(?:abc)").Count == 0);
            Check(new PropertiesDocument(TokenGenerator.Apply("token[0].name=Old", "abc", [])).Get("token.count") == "0");
            Throws<RegexParseException>(() => TokenGenerator.Draft("", "("));
            Throws<FormatException>(() => TokenGenerator.Draft("", "(?<12>a)"));
            Throws<FormatException>(() => TokenGenerator.Apply("", "(a)(b)", [new(0, "Same", "String", ""), new(1, "Same", "String", "")]));
        });
        Test("Properties: insert and replace without leading whitespace or accumulating blank lines", () =>
        {
            var doc = new PropertiesDocument("");
            doc.Set("regex", "(.*)");
            Check(doc.Source == "regex=(.*)\r\n");
            doc.Set("token.count", "1");
            doc.Set("regex", "(a)");
            string expected = "regex=(a)\r\ntoken.count=1\r\n";
            Check(doc.Source == expected);
            doc = new PropertiesDocument(doc.Source);
            doc.Set("regex", "(a)");
            doc.Set("token.count", "1");
            Check(doc.Source == expected, "Repeated edits must be idempotent");
        });
        Test("Properties: append preserves unterminated last line, comments and continuations", () =>
        {
            foreach (string source in new[] { "x=a", "x=a\n", "x=a\\", "x=a\\\n", "# comment\\" })
            {
                var doc = new PropertiesDocument(source);
                doc.Set("regex", "(.*)");
                Check(new PropertiesDocument(doc.Source).Get("regex") == "(.*)");
                Check(!char.IsWhiteSpace(doc.Source[0]));
            }
            var preserved = new PropertiesDocument("# header\n\nx=one\nx=two\nother=keep\n");
            preserved.Set("x", "new");
            Check(preserved.Source.StartsWith("# header\n\nx=new", StringComparison.Ordinal));
            Check(!preserved.Source.Contains("x=two", StringComparison.Ordinal));
        });
        Test("Generated tokens and advanced config do not introduce leading blanks", () =>
        {
            var tokens = TokenGenerator.Draft("", "(a)(b)");
            string source = TokenGenerator.Apply("", "(a)(b)", tokens);
            Check(source.StartsWith("regex=", StringComparison.Ordinal) && !source.Contains("\r\n\r\n", StringComparison.Ordinal));
            Check(TokenGenerator.Apply(source, "(a)(b)", tokens) == source);
            const string unfinished = "token.count=1\ntoken[0].name=Message";
            source = TokenGenerator.Apply(unfinished, "(a)(b)", TokenGenerator.Draft(unfinished, "(a)(b)"));
            Check(!source.Contains("\r\n\r\n", StringComparison.Ordinal), "Replacing the formerly last line must not duplicate its separator");
            source = AdvancedConfiguration.Apply("", "Severity", Rules("400..599"), "");
            Check(!char.IsWhiteSpace(source[0]) && !source.Contains("\r\n\r\n", StringComparison.Ordinal));
        });
        Test("Submessage editor: round trip preserves custom metadata and unrelated properties", () =>
        {
            string source = SubSource() + "custom=keep\nsubmessage[0].custom=keep-sub\n" +
                "submessage[0].pattern[0].types=String\nsubmessage[0].pattern[0].formats=null\n" +
                "submessage[0].pattern[0].mappings=$1\nsubmessage[0].pattern[0].custom=keep-pattern\n";
            var model = SubmessageConfiguration.Load(source);
            string updated = model.Apply(source);
            var before = new PropertiesDocument(source);
            var after = new PropertiesDocument(updated);
            Check(before.Values.All(kv => after.Get(kv.Key) == kv.Value));
            Check(new ParserEvaluator(updated).Evaluate("id=A body=user=alice").Success);
        });
        Test("Submessage editor: add alternative fixes unmatched log and reports used indices", () =>
        {
            var model = SubmessageConfiguration.Load(SubSource());
            model.Messages[0].Patterns.Add(new()
            {
                ["regex"] = "other=(.*)",
                ["fields"] = "event.message"
            });
            var parser = new ParserEvaluator(model.Apply(SubSource()));
            var r = parser.Evaluate("id=A body=other=hello");
            Check(r.Success && r.UsedSubmessage == 0 && r.UsedPattern == 2 && r.Attempts.Count == 3);
            Check(parser.Evaluate("id=A body=user=alice").UsedPattern == 0);
            Check(parser.Evaluate("id=A body=anonymous").UsedPattern == 1);
        });
        Test("Submessage editor: reordering changes first winner", () =>
        {
            var model = SubmessageConfiguration.Load(SubSource());
            model.Messages[0].Patterns.Insert(0, SubmessageConfiguration.NewPattern());
            var first = new ParserEvaluator(model.Apply(SubSource())).Evaluate("id=A body=user=alice");
            Check(first.UsedPattern == 0 && first.Captures.Any(c => c.Name == "event.message"));
            var catchAll = model.Messages[0].Patterns[0];
            model.Messages[0].Patterns.RemoveAt(0);
            model.Messages[0].Patterns.Add(catchAll);
            var reordered = new ParserEvaluator(model.Apply(SubSource())).Evaluate("id=A body=user=alice");
            Check(reordered.Captures.Any(c => c.Name == "event.sourceUserName"));
        });
        Test("Submessage editor: removal reindexes default and removes stale patterns", () =>
        {
            var model = SubmessageConfiguration.Load(SubSource());
            model.Messages.RemoveAt(0);
            string result = model.Apply(SubSource());
            var doc = new PropertiesDocument(result);
            Check(doc.Get("submessage.count") == "1" && !doc.Values.Keys.Any(k => k.StartsWith("submessage[1]", StringComparison.Ordinal)));
            Check(!doc.Values.ContainsKey("submessage[0].messageid"));
            Check(new ParserEvaluator(result).Evaluate("id=A body=anything").Route == "submessage[0].pattern[0] (default)");
        });
        Test("Submessage editor: multiple definitions with same ID and zero definitions", () =>
        {
            var model = SubmessageConfiguration.Load(SubSource());
            var another = new SubmessageDefinition { MessageId = "A" };
            another.Patterns.Add(new()
            {
                ["regex"] = "third"
            });
            model.Messages.Add(another);
            var r = new ParserEvaluator(model.Apply(SubSource())).Evaluate("id=A body=third");
            Check(r.Success && r.UsedSubmessage == 2 && r.UsedPattern == 0);
            model.Messages.Clear();
            Check(new PropertiesDocument(model.Apply(SubSource())).Get("submessage.count") == "0");
        });
        Test("Submessage editor: invalid reference, empty pattern list and syntax rejected", () =>
        {
            var model = SubmessageConfiguration.Load(SubSource());
            model.BodyToken = "Unknown";
            Throws<FormatException>(() => model.Apply(SubSource()));
            model.BodyToken = "Body";
            model.Messages[0].Patterns[0]["regex"] = "(";
            Throws<FormatException>(() => model.Apply(SubSource()));
            model.Messages[0].Patterns.Clear();
            Throws<FormatException>(() => model.Apply(SubSource()));
        });
    }
}
