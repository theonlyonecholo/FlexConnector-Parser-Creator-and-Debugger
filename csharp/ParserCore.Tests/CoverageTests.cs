namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterCoverage()
    {
        Test("Parser coverage: unfilled tokens, additional data and unparsed events", () =>
        {
            const string parser = "trigger.node.location=/\n" +
                "token.count=3\n" +
                "token[0].name=user\ntoken[0].type=String\ntoken[0].location=user\n" +
                "token[1].name=action\ntoken[1].type=String\ntoken[1].location=action\n" +
                "token[2].name=neverThere\ntoken[2].type=String\ntoken[2].location=missing/field\n" +
                "additionaldata.enabled=true\n" +
                "event.sourceUserName=user\nevent.name=action\n";
            var session = new EventPipelineSession(parser, fileName: "coverage.jsonparser.properties");
            Check(session.TokenNames.SequenceEqual(["user", "action", "neverThere"]), "Declared token names");
            var coverage = new ParserCoverage(session.TokenNames);
            var entries = JsonParserEvaluator.SplitBatchEntries(
                "{\"user\":\"alice\",\"action\":\"login\",\"region\":\"eu\"}\n" +
                "{\"user\":\"bob\",\"region\":\"us\",\"tenant\":\"t1\"}\n");
            foreach (var entry in entries)
                coverage.Add(session.EvaluateWithSummary(entry.Text).Preview);
            Check(coverage.ParsedEvents == 2, "Parsed events: " + coverage.ParsedEvents);
            Check(coverage.UnfilledTokens.SequenceEqual(["neverThere"]), "Unfilled: " + string.Join(",", coverage.UnfilledTokens));
            Check(coverage.AdditionalDataKeys.Count > 0 && coverage.AverageAdditionalData > 0, "Additional data is counted");
            var hints = coverage.Hints();
            Check(hints.Count == 2 && hints[0].StartsWith("1 of 3 tokens", StringComparison.Ordinal) &&
                hints[1].Contains("additionaldata.enabled=false", StringComparison.Ordinal), string.Join(" | ", hints));

            var quiet = new ParserCoverage(["a"]);
            quiet.Add(new EventPreview("JSON", "MainMismatch", "/", false, new Dictionary<string, string?>(), [], [], []));
            Check(quiet.ParsedEvents == 0 && quiet.Hints().Count == 0, "Unparsed events produce no hints");
        });
        Test("Batch splitting: blank NDJSON lines and empty arrays are not events", () =>
        {
            var lines = JsonParserEvaluator.SplitBatchEntries("{\"a\":1}\n\n{\"a\":2}\r\n   \r\n{\"a\":3}\n\n");
            Check(lines.Select(e => e.LineNumber).SequenceEqual([1, 3, 5]) && lines.All(e => e.Text.StartsWith('{')),
                "Blank lines skipped, original line numbers kept: " + string.Join(",", lines.Select(e => e.LineNumber)));
            Check(JsonParserEvaluator.SplitBatchEntries("[]").Count == 0 && JsonParserEvaluator.SplitBatchEntries(" [ ] \n").Count == 0,
                "An empty root array holds no events");
            Check(JsonParserEvaluator.SplitBatchEntries("[{\"a\":1},{\"a\":2}]").Count == 2, "Root array elements are events");
            var rows = DatabaseParserEvaluator.SplitBatchEntries("\n\n{\"a\":1}\n\n{\"a\":2}\n");
            Check(rows.Select(e => e.LineNumber).SequenceEqual([3, 5]), "Database JSON rows keep original line numbers");
            Check(DatabaseParserEvaluator.SplitBatchEntries("a=1\n  \nb=2").Count == 2, "Database key=value rows skip whitespace lines");
        });
        Test("Inspection: @-prefixed JSON keys and XML samples for ambiguous pasted parsers", () =>
        {
            // Microsoft Defender alert evidence (released alertv2_evidence.jsonparser.properties) and Elastic keys.
            const string graph = "trigger.node.location=/\ntoken.count=2\ntoken[0].name=type\ntoken[0].location=@odata.type\n" +
                "token[1].name=time\ntoken[1].location=@timestamp\nevent.name=type\n";
            Check(ParserInspection.Inspect(graph).Family == "JSON", "@odata.type / @timestamp keys select JSON");
            Check(ParserInspection.SampleFamilyHint(graph, null, "{\"@odata.type\":\"x\"}") is null, "JSON sample keeps JSON");

            const string xml = "token.count=2\ntoken[0].name=id\ntoken[0].location=/Event/System/EventID\n" +
                "token[1].name=host\ntoken[1].location=/Event/System/Computer\nevent.deviceEventClassId=id\n";
            Check(ParserInspection.Inspect(xml).Family == "JSON", "Plain absolute paths alone stay JSON (ambiguous)");
            string sample = "﻿  <?xml version=\"1.0\"?><Event><System><EventID>4624</EventID><Computer>dc1</Computer></System></Event>";
            Check(ParserInspection.SampleFamilyHint(xml, null, sample) == "pasted.xmlparser.properties", "XML sample pins a pasted parser to XML");
            string? named = ParserInspection.SampleFamilyHint(xml, Path.Combine("parsers", "winevent.properties"), sample);
            Check(named == Path.Combine("parsers", "winevent.xmlparser.properties"), "Hint keeps folder and stem: " + named);
            var preview = new EventPipelineSession(xml, fileName: ParserInspection.SampleFamilyHint(xml, null, sample)).Evaluate(sample.TrimStart('﻿', ' '));
            Check(preview.Family == "XML" && preview.Fields.GetValueOrDefault("event.deviceEventClassId") == "4624",
                "Hinted session evaluates the XML sample: " + string.Join(" | ", preview.Diagnostics));
            Check(ParserInspection.SampleFamilyHint(xml, null, "<134>Oct 11 22:14:15 host app: {\"a\":1}") is null, "A syslog priority is not XML");
            Check(ParserInspection.SampleFamilyHint(xml, "events.jsonparser.properties", sample) is null, "An explicit JSON file name wins");
            Check(ParserInspection.SampleFamilyHint("regex=(.*)\ntoken.count=1\ntoken[0].name=a\n", null, sample) is null, "Non-JSON parsers are untouched");
        });
    }
}
