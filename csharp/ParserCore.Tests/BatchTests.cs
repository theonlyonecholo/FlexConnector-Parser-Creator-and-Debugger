namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterBatch()
    {
        Test("Batch: main mismatch does not attempt submessages", () =>
        {
            var r = new ParserEvaluator(SubSource()).Evaluate("invalid");
            Check(r.State == ParseState.MainMismatch && !r.MainMatched && r.Attempts.Count == 0);
        });
        Test("Batch: ID route, first matching pattern and capture positions", () =>
        {
            const string text = "id=A body=user=alice";
            var r = new ParserEvaluator(SubSource()).Evaluate(text);
            Check(r.Success && r.MainMatched && r.Route == "submessage[0].pattern[0]");
            Check(r.MessageId == "A" && r.Attempts.Count == 1);
            var field = r.Captures.Single(c => c.Name == "event.sourceUserName");
            Check(field.Index == text.IndexOf("alice", StringComparison.Ordinal) && text.Substring(field.Index, field.Length) == "alice");
        });
        Test("Batch: second pattern is tried in order", () =>
        {
            var r = new ParserEvaluator(SubSource()).Evaluate("id=A body=anonymous");
            Check(r.Success && r.Route == "submessage[0].pattern[1]");
            Check(r.Attempts.Count == 2 && !r.Attempts[0].Matched && r.Attempts[1].Matched);
        });
        Test("Batch: unknown ID uses default", () =>
        {
            var r = new ParserEvaluator(SubSource()).Evaluate("id=UNKNOWN body=hello");
            Check(r.Success && r.Route == "submessage[1].pattern[0] (default)");
        });
        Test("Batch: known ID mismatch never falls back to default", () =>
        {
            var r = new ParserEvaluator(SubSource()).Evaluate("id=A body=wrong payload");
            Check(r.State == ParseState.SubmessageMismatch && r.MainMatched);
            Check(r.Attempts.Count == 2 && r.Attempts.All(a => a.Submessage == 0));
        });
        Test("Batch: missing route distinguished from pattern mismatch", () =>
        {
            var doc = new PropertiesDocument(SubSource());
            doc.Set("submessage.count", "1");
            var r = new ParserEvaluator(doc.Source).Evaluate("id=B body=hello");
            Check(r.State == ParseState.NoSubmessage && r.MainMatched && r.Route == "—");
        });
        Test("Batch: trim offsets in original message including Unicode", () =>
        {
            var doc = new PropertiesDocument(SubSource());
            doc.Set("trim.message", "true");
            doc.Set("trim.submessage", "true");
            const string text = " \tid=A body=  user=Žan  ";
            var r = new ParserEvaluator(doc.Source).Evaluate(text);
            Check(r.Success);
            var field = r.Captures.Single(c => c.Name == "event.sourceUserName");
            Check(text.Substring(field.Index, field.Length) == "Žan");
        });
        Test("Batch: invalid token references and pattern syntax", () =>
        {
            var d = new PropertiesDocument(SubSource());
            d.Set("submessage.token", "MISSING");
            Throws<FormatException>(() => new ParserEvaluator(d.Source));
            d.Set("submessage.token", "Body");
            d.Set("submessage[0].pattern[0].regex", "(");
            Throws<FormatException>(() => new ParserEvaluator(d.Source));
        });
        Test("Batch: no submessages succeeds; summary avoids retaining captures", () =>
        {
            var d = new PropertiesDocument(SubSource());
            d.Set("submessage.count", "0");
            var r = new ParserEvaluator(d.Source).Evaluate("id=A body=hello", details: false);
            Check(r.Success && r.Captures.Count == 0 && r.Attempts.Count == 0);
        });
        Test("Batch: timeout result and cancellation", () =>
        {
            var d = new PropertiesDocument("regex=(a+)+$\ntoken.count=1\ntoken[0].name=A");
            var evaluator = new ParserEvaluator(d.Source, 10);
            Check(evaluator.Evaluate(new string('a', 10000) + "!").State == ParseState.Error);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Throws<OperationCanceledException>(() => evaluator.Evaluate("a", cancellation: cts.Token));
        });
        Test("Log file: blank lines, CRLF and original numbering", () =>
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".log");
            try
            {
                File.WriteAllText(file, "first\r\n\r\nčeský log\n");
                var entries = LogFile.Read(file);
                Check(entries.Count == 3 && entries[1].LineNumber == 2 && entries[1].Text == "" && entries[2].Text == "český log");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        });
    }
}
