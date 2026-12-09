namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterPipeline()
    {
        Test("Event pipeline: conditional branches, map order and overwrite trace", () =>
        {
            var result = EventPipeline.Evaluate(PipelineExample(), "user=alice action=allow port=80", Path.Combine(AppContext.BaseDirectory, "examples"));
            Check(result.Complete, string.Join("\n", result.Diagnostics));
            Check(result.Fields["event.name"] == "Allowed alice" && result.Fields["event.message"] == "HTTP traffic");
            Check(result.Fields["additionaldata.originalUser"] == "alice");
            Check(result.Trace.Any(t => t.Status.Contains("overwrite disabled")));
            Check(result.Trace.Any(t => t.Stage == "extraprocessor[1]" && t.After == "HTTP traffic"));
            var denied = EventPipeline.Evaluate(PipelineExample(), "user=Bob action=deny port=22", Path.Combine(AppContext.BaseDirectory, "examples"));
            Check(denied.Complete && denied.Fields["event.name"] == "Denied" && denied.Fields["event.sourceUserName"] == "bob");
        });
        Test("Event pipeline: unsupported stages and unavailable dependencies cannot pass", () =>
        {
            var doc = new PropertiesDocument(PipelineExample());
            doc.Set("event.name", "__unknown(User)");
            var unsupported = EventPipeline.Evaluate(doc.Source, "user=alice action=allow port=80");
            Check(!unsupported.Complete && unsupported.Diagnostics.Any(d => d.Contains("Unsupported operation")));
            Check(unsupported.Dependencies.All(d => d.Status.Contains("root")));
            doc.Set("extraprocessor[0].filename", "../outside.csv");
            Check(MapFileProcessor.Inspect(doc, AppContext.BaseDirectory)[0].Status.Contains("outside"));
            doc.Set("extraprocessor[0].filename", "missing-map.csv");
            Check(MapFileProcessor.Inspect(doc, AppContext.BaseDirectory)[0].Status == "File not found.");
            Check(!EventPipeline.Evaluate("regex=(.*)\nkey.delimiter=&&", "x=1").Complete);
            Check(!EventPipeline.Evaluate("event.name=Only", "x=1").Complete);
        });
        Test("Event pipeline: submessage reordered mappings and extra fields", () =>
        {
            var doc = new PropertiesDocument(SubSource());
            doc.Set("submessage[0].pattern[0].regex", @"user=(\w+) result=(\w+)");
            doc.Set("submessage[0].pattern[0].fields", "event.name,event.message");
            doc.Set("submessage[0].pattern[0].mappings", "$2|__toUpperCase($1)");
            doc.Set("submessage[0].pattern[0].extramappings", "additionaldata.actor=$1");
            var result = EventPipeline.Evaluate(doc.Source, "id=A body=user=alice result=ok");
            Check(result.Complete && result.Fields["event.name"] == "ok" && result.Fields["event.message"] == "ALICE");
            Check(result.Fields["additionaldata.actor"] == "alice");
        });
        Test("Event map CSV: quoting, flags, empty setters and duplicate getter rows", () =>
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".csv");
            try
            {
                File.WriteAllText(path, "!Flags,CaseSens-,Overwrite-\nevent.name,set.event.message\n\"a,b\",\"line1\nline2\"\n");
                var fields = new Dictionary<string, string?> { ["event.name"] = "A,B", ["event.message"] = "before" };
                var trace = new List<EventWrite>();
                var dep = new MapDependency("extraprocessor[0]", "map", path, path, "Ready");
                MapFileProcessor.Apply(new PropertiesDocument(""), dep, fields, trace, default);
                Check(fields["event.message"] == "before" && trace.Single().Status.Contains("retained"));
                File.WriteAllText(path, "set.event.message\n\"\"\n");
                MapFileProcessor.Apply(new PropertiesDocument(""), dep, fields, trace, default);
                Check(fields["event.message"] == "");
                File.WriteAllText(path, "event.name,set.event.message\nA,B\nA,C\n");
                fields["event.name"] = "A";
                trace.Clear();
                MapFileProcessor.Apply(new PropertiesDocument(""), dep, fields, trace, default);
                Check(fields["event.message"] == "B" && trace.Single().Status.Contains("first of duplicate getter rows 2, 3"), trace.Single().Status);
                File.WriteAllText(path, "!Flags,EnfrcUniqID\nevent.name,set.event.message\nA,B\nA,C\n");
                Throws<FormatException>(() => MapFileProcessor.Apply(new PropertiesDocument(""), dep, fields, trace, default));
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        });
        Test("Expected event fixtures: pass, differences, absence, null and incomplete states", () =>
        {
            string root = Path.Combine(AppContext.BaseDirectory, "examples");
            string json = File.ReadAllText(Path.Combine(root, "event-pipeline.expected.json"));
            Check(EventExpectations.Run(PipelineExample(), json, root).All(r => r.Status == "PASS"));
            Check(EventExpectations.Run(PipelineExample(), json.Replace("HTTP traffic", "WRONG"), root)[0].Status == "FAIL");
            Check(EventExpectations.Run(PipelineExample(), json)[0].Status == "INCOMPLETE");
            Throws<FormatException>(() => EventExpectations.Load("{\"Version\":1,\"Cases\":[]}"));
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            Throws<OperationCanceledException>(() => EventExpectations.Run(PipelineExample(), json, root, cancel.Token));
        });
        Test("Submessage ID preview: independent extraction, empty and missing captures", () =>
        {
            var doc = new PropertiesDocument("regex=id=(\\w*) body=(.*)\ntoken.count=2\ntoken[0].name=ID\ntoken[1].name=Body\nsubmessage.count=0\n");
            doc.Set("regex", @"id=(\w*) body=(.*)");
            doc.Set("submessage.messageid.token", "ID");
            doc.Set("submessage.token", "Body");
            Check(SubmessageDebugger.Analyze(doc.Source, "id=LOGIN body=https://example.com/a", -1, -1).IdValue == "LOGIN");
            var empty = SubmessageDebugger.Analyze(doc.Source, "id= body=x", -1, -1);
            Check(empty.IdValue == "" && empty.IdStatus.Contains("empty capture"));
            Check(SubmessageDebugger.Analyze(doc.Source, "invalid", -1, -1).IdValue is null);
            doc.Set("submessage.token", "Unknown");
            Check(SubmessageDebugger.Analyze(doc.Source, "id=LOGIN body=x", -1, -1).IdValue == "LOGIN");
            doc.Set("submessage.messageid.token", "Unknown");
            Check(SubmessageDebugger.Analyze(doc.Source, "id=LOGIN body=x", -1, -1).IdStatus.Contains("not declared"));
            doc.Set("submessage.messageid.token", "");
            Check(SubmessageDebugger.Analyze(doc.Source, "id=LOGIN body=x", -1, -1).IdStatus.Contains("No ID token"));
        });
        Test("Category maps: quoted CSV round trip and invalid inputs", () =>
        {
            var map = new CategoryMap();
            map.Rows.Add(["ID,\"quoted\"\nline", "/Host/Resource", "/Create", "", "/Application", "/Normal", "/Success"]);
            Check(CategoryMap.Parse(map.ToCsv()).Rows.Single().SequenceEqual(map.Rows.Single()));
            map.Rows.Add(["id,\"quoted\"\nline", "", "", "", "", "", ""]);
            Throws<FormatException>(map.Validate);
            Throws<FormatException>(() => CategoryMap.Parse("event.name,set.event.categoryOutcome\nA,/Success"));
            map.Rows.RemoveAt(1);
            map.Rows[0][6] = "Success";
            Throws<FormatException>(map.Validate);
        });
        Test("Category maps: attach preserves processors and prevents escaped paths", () =>
        {
            string source = "# Keep this\nextraprocessor.count=1\nextraprocessor[0].type=regex\nextraprocessor[0].filename=original.properties\n";
            string updated = CategoryMap.Attach(source, "maps/categories.csv");
            var doc = new PropertiesDocument(CategoryMap.Attach(updated, "maps/categories.csv"));
            Check(doc.Get("extraprocessor.count") == "2" && doc.Get("extraprocessor[0].type") == "regex");
            Check(doc.Get("extraprocessor[1].filename") == "maps/categories.csv" && doc.Source.Contains("# Keep this"));
            Throws<FormatException>(() => CategoryMap.Attach(source, "../outside.csv"));
            Throws<FormatException>(() => CategoryMap.Attach(source, @"..\outside.csv"));
            Check(CategoryMap.NativeName("It's a Big Product") == "it_s_a_big_product");
        });
        Test("Category dictionary: persistence, removal and corruption detection", () =>
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var catalog = new CategoryCatalog(file);
                var entries = catalog.Load();
                entries.Add(new("categoryTechnique", "/Custom", "Local example"));
                catalog.Save(entries);
                Check(new CategoryCatalog(file).Load().Last().Value == "/Custom");
                catalog.Save([]);
                Check(catalog.Load().Count == 0);
                Throws<FormatException>(() => catalog.Save([new("invalid", "/Value", "")]));
                File.WriteAllText(file, "{corrupt");
                Throws<System.Text.Json.JsonException>(() => catalog.Load());
                Check(File.ReadAllText(file) == "{corrupt");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        });
        Test("Category processing: extra maps, native maps, no match and native skip", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "category-test-" + Guid.NewGuid());
            Directory.CreateDirectory(root);
            string parser = "regex=(.*)\ntoken.count=1\ntoken[0].name=ID\ntoken[0].type=String\nevent.deviceEventClassId=ID\nevent.deviceVendor=__stringConstant(Test Vendor)\nevent.deviceProduct=__stringConstant(Product)\n";
            var map = new CategoryMap();
            map.Rows.Add(["LOGIN", "/Host/Resource", "/Create", "", "/Application", "/Normal", "/Success"]);
            try
            {
                File.WriteAllText(Path.Combine(root, "categories.csv"), map.ToCsv());
                string mapped = CategoryMap.Attach(parser, "categories.csv");
                var result = EventPipeline.Evaluate(mapped, " login ", root);
                Check(result.Complete && result.Fields["event.categoryOutcome"] == "/Success", string.Join("; ", result.Diagnostics));
                var unmatched = EventPipeline.Evaluate(mapped, "unknown", root);
                Check(unmatched.Complete && !unmatched.Fields.ContainsKey("event.categoryOutcome") && unmatched.Trace.Any(t => t.Status == "No map row matched"));
                string native = Path.Combine(root, "categorizer", "test_vendor");
                Directory.CreateDirectory(native);
                File.WriteAllText(Path.Combine(native, "product.csv"), map.ToCsv());
                result = EventPipeline.Evaluate(parser, "login", root);
                Check(result.Complete && result.Fields["event.categoryOutcome"] == "/Success" && result.Trace.Any(t => t.Stage == "Categorizer"));
                result = EventPipeline.Evaluate(parser + "event.categoryOutcome=__stringConstant(/Failure)\n", "LOGIN", root);
                Check(result.Fields["event.categoryOutcome"] == "/Failure" && result.Trace.Any(t => t.Status.StartsWith("Skipped:")));
                File.Delete(Path.Combine(native, "product.csv"));
                Check(!EventPipeline.Evaluate(parser, "LOGIN", root).Complete);
                Check(!EventPipeline.Evaluate(mapped, "LOGIN", null).Complete);
            }
            finally { Directory.Delete(root, true); }
        });
        Test("Inspection: path directories and regex-suffix filenames do not misclassify Regex parsers", () =>
        {
            var dirReport = ParserInspection.Inspect("regex=(.*)", @"D:\database_parsers\json_gateway.sdkrfilereader.properties");
            Check(dirReport.Supported && dirReport.Family == "Regex", "Got: " + dirReport.Family);
            var unixReport = ParserInspection.Inspect("regex=(.*)", "/opt/xml_maps/sample.sdkrfilereader.properties");
            Check(unixReport.Supported && unixReport.Family == "Regex", "Got: " + unixReport.Family);
            Check(!ParserInspection.Inspect("regex=(.*)", "/opt/parsers/sample.sdkjsonfilereader.properties").Supported);
        });
        Test("MapFileProcessor: drive root containment, Casesensitive, ragged !Flags and row numbers", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "map-fix-" + Guid.NewGuid());
            Directory.CreateDirectory(tempDir);
            try
            {
                string csv = Path.Combine(tempDir, "flags.csv");
                File.WriteAllText(csv, "!Flags,Overwrite-,CaseSens-,,,\nevent.name,set.event.message\nLogin,Matched\n");
                var doc = new PropertiesDocument("extraprocessor.count=1\nextraprocessor[0].type=map\nextraprocessor[0].filename=flags.csv\nextraprocessor[0].Casesensitive=true\n");
                var dep = MapFileProcessor.Inspect(doc, tempDir).Single();
                Check(dep.Status == "Ready", dep.Status);
                var fields = new Dictionary<string, string?> { ["event.name"] = "LOGIN" };
                var trace = new List<EventWrite>();
                MapFileProcessor.Apply(doc, dep, fields, trace, default);
                Check(fields["event.message"] == "Matched");
                Check(trace.Single().Status.Contains("CSV row 3"), "Expected CSV row 3, got: " + trace.Single().Status);

                File.WriteAllText(csv, "!Flags,Overwrite\nevent.name,set.event.message\n");
                var headerOnly = new List<EventWrite>();
                MapFileProcessor.Apply(doc, dep, fields, headerOnly, default);
                Check(headerOnly.Single().Status.StartsWith("No map row matched", StringComparison.Ordinal), "a header-only map loads and never matches");

                if (OperatingSystem.IsWindows())
                {
                    string? driveRoot = Path.GetPathRoot(csv);
                    if (!string.IsNullOrEmpty(driveRoot))
                    {
                        string rel = Path.GetRelativePath(driveRoot, csv);
                        var rootDoc = new PropertiesDocument($"extraprocessor.count=1\nextraprocessor[0].type=map\nextraprocessor[0].filename={PropertiesDocument.Escape(rel)}\n");
                        Check(MapFileProcessor.Inspect(rootDoc, driveRoot).Single().Status == "Ready");
                    }
                }
            }
            finally { Directory.Delete(tempDir, true); }
        });
        Test("EventExpressions: Split/Literal edge cases, strict IPv4 and expanded timestamps", () =>
        {
            var empty = new Dictionary<string, string?>();
            Check(EventExpressions.Split("").Count == 0);
            Throws<FormatException>(() => EventExpressions.Evaluate("__stringConstant()", empty));
            Check(EventExpressions.Evaluate("__stringConstant(\"\")", empty) == "");
            Throws<FormatException>(() => EventExpressions.Evaluate("\"foo\\\"", empty));
            Throws<FormatException>(() => EventExpressions.Evaluate("\"a\" + \"b\"", empty));
            Throws<FormatException>(() => EventExpressions.Split("\"unterminated\\"));
            Check(EventExpressions.Split("a\\,b").Count == 2);
            Throws<FormatException>(() => EventExpressions.Convert("12345", "IPAddress", ""));
            Throws<FormatException>(() => EventExpressions.Convert("10.1", "IPAddress", ""));
            Check(EventExpressions.Convert("10.0.0.1", "IPAddress", "") == "10.0.0.1");
            Check(EventExpressions.Convert("01/Jan/1970:00:00:01 +0000", "TimeStamp", "dd/MMM/yyyy:HH:mm:ss Z") == "1000");
            Check(EventExpressions.Convert("1970/01/01 00:00:02", "TimeStamp", "yyyy/MM/dd HH:mm:ss") == "2000");
            Check(EventExpressions.Convert("Thu Jan  1 00:00:03 1970", "TimeStamp", "EEE MMM dd HH:mm:ss yyyy") == "3000");
            Check(EventExpressions.Convert("1970-01-01T00:00:04.000z", "TimeStamp", "yyyy-MM-dd'T'HH:mm:ss.SSSXXX") == "4000");
            Check(EventExpressions.Evaluate("__parseMultipleTimeStamp(\"1970-01-01 00:00:05\",\"unsupported\",\"yyyy-MM-dd HH:mm:ss\")", empty) == "5000");
        });
        Test("EventPipelineSession: reusable snapshot, quoted format commas and strict additionaldata", () =>
        {
            Check(!EventPipeline.IsAssignment("additionaldata."));
            Check(!EventPipeline.IsAssignment("additionaldata.bad key"));
            Check(EventPipeline.IsAssignment("additionaldata.okKey"));
            string root = Path.Combine(AppContext.BaseDirectory, "examples");
            var session = new EventPipelineSession(PipelineExample(), root);
            var (sum1, prev1) = session.EvaluateWithSummary("user=alice action=allow port=80");
            var (sum2, prev2) = session.EvaluateWithSummary("user=Bob action=deny port=22");
            Check(sum1.Success && sum1.Captures.Count == 0 && prev1.Complete && prev1.Fields["event.message"] == "HTTP traffic");
            Check(sum2.Success && sum2.Captures.Count == 0 && prev2.Complete && prev2.Fields["event.name"] == "Denied");
            Throws<FormatException>(() => EventExpectations.Load("{\"Version\":1,\"Cases\":[{\"Name\":\"bad\",\"Log\":\"x\",\"Fields\":{},\"AbsentFields\":[null]}]}"));
        });
        Test("ParserEvaluator & SubmessageDebugger: contiguous groups, (?x) comments and invalid main safety", () =>
        {
            Throws<FormatException>(() => new ParserEvaluator("regex=(?<5>\\w+)\ntoken.count=1\ntoken[0].name=A\n"));
            var xEval = new ParserEvaluator("regex=(?x)(\\\\d+) # comment\ntoken.count=1\ntoken[0].name=Num\n");
            Check(xEval.Evaluate("123").Success);
            var dbg = RegexDebugger.Analyze("(?x)(\\d+) # trailing", "123", fullEvent: true);
            Check(dbg.Error is null && dbg.Matches.Count == 1);
            var badSub = SubmessageDebugger.Analyze("regex=(\ntoken.count=1\ntoken[0].name=Body\nsubmessage.token=Body\n", "hello", -1, -1);
            Check(!badSub.Route.Success && badSub.Status.Contains("configuration error"));
            var subCfg = new SubmessageConfiguration { BodyToken = "Body" };
            var def = new SubmessageDefinition { MessageId = "A" };
            def.Options["messageid"] = "SPOOF";
            def.Patterns.Add(SubmessageConfiguration.NewPattern());
            subCfg.Messages.Add(def);
            string applied = subCfg.Apply("regex=(.*)\ntoken.count=1\ntoken[0].name=Body\n", validate: false);
            Check(new PropertiesDocument(applied).Get("submessage[0].messageid") == "A");
        });
        Test("PropertiesDocument, AdvancedConfiguration, CategoryMap & EventMapping fixes", () =>
        {
            var hashCont = new PropertiesDocument("a=first\\\n#continued\\");
            hashCont.Set("b", "second");
            var reparsed = new PropertiesDocument(hashCont.Source);
            Check(reparsed.Get("b") == "second", "Continuation line starting with # must not swallow next key");
            string joined = PropertiesDocument.JoinSources("a=1\n", "b=2\n");
            Check(!joined.Contains("\r\n"), "JoinSources must preserve LF");

            string adv = AdvancedConfiguration.Apply("regex=(.*)\n", "Sev", new Dictionary<string, string> { ["high"] = "1..5" }, "");
            Check(new PropertiesDocument(adv).Get("severity.map.high.if.deviceSeverity") == "1..5");
            Check(!AdvancedConfiguration.SeverityMatches("1..5", " 3 "));
            Throws<ArgumentOutOfRangeException>(() => AdvancedConfiguration.ProcessorTemplate("map", -1));
            Throws<FormatException>(() => AdvancedConfiguration.ValidateProcessors(new PropertiesDocument("extraprocessor.count=abc\n")));

            string attached = CategoryMap.Attach("extraprocessor[0].type=regex\nextraprocessor[0].filename=keep.properties\n", "cat.csv");
            var attachedDoc = new PropertiesDocument(attached);
            Check(attachedDoc.Get("extraprocessor[0].filename") == "keep.properties" && attachedDoc.Get("extraprocessor[1].filename") == "cat.csv");

            var warnDoc = "token.count=1\ntoken[0].name=A\ntoken[1].name=Orphan\n";
            Check(EventMapping.Tokens(warnDoc).Count == 1 && EventMapping.Tokens(warnDoc).ContainsKey("A"));
            var uriWarnings = EventMapping.Warnings("token.count=2\ntoken[0].name=U\ntoken[1].name=H\n",
                [new("event.name", "U"), new("event.requestUrl", "U"), new("event.requestUrlHost", "H")]);
            Check(!uriWarnings.Any(w => w.Contains("unknown field")) && !uriWarnings.Any(w => w.Contains("has type ;")));
            Check(uriWarnings.Any(w => w.Contains("conflict")));
            Check(EventMapping.Fields.ContainsKey("event.oldFileSize") && EventMapping.Fields.ContainsKey("event.oldFileType"));
        });
        Test("RegexElementDebugger, RegexPresets, ParserSuggester & LogFile edge fixes", () =>
        {
            var bracketEl = RegexElementDebugger.Analyze(@"[[](\w+)", "[abc", full: true);
            Check(bracketEl.Elements.Count > 0 && !bracketEl.IsPartial, bracketEl.Status);
            var braceEl = RegexElementDebugger.Analyze(@"\{""a"":(\d+)\}", "{\"a\":42}", full: true);
            Check(braceEl.Elements.Count > 0 && !braceEl.IsPartial, braceEl.Status);
            var litBraceEl = RegexElementDebugger.Analyze(@"{""a"":(\d+)}", "{\"a\":42}", full: true);
            Check(litBraceEl.Elements.Count > 0 && !litBraceEl.IsPartial, litBraceEl.Status);
            var atomicEl = RegexElementDebugger.Analyze(@"(?>a+)b", "aaab", full: true);
            Check(atomicEl.Elements.Count > 0 && !atomicEl.IsPartial, atomicEl.Status);

            Throws<FormatException>(() => RegexPresetEditing.Replacement("[123]", 1, 3, "[0-9]+"));
            Throws<FormatException>(() => RegexPresetEditing.Replacement(new string('a', 15995) + "123", 15995, 3, "[0-9]{1,20}"));

            var emptyValProp = ParserSuggester.Generate("src=10.0.0.1 note=\nsrc=10.0.0.2 note=ok");
            Check(new ParserEvaluator(emptyValProp.Source).Evaluate("src=10.0.0.1 note=").Success);
            var plusProp = ParserSuggester.Generate("sport=+80 msg=a\nsport=+443 msg=b");
            Check(new ParserEvaluator(plusProp.Source).Evaluate("sport=+80 msg=a").Success);
            var crProp = ParserSuggester.Generate("a=1 b=2\ra=3 b=4");
            Check(new ParserEvaluator(crProp.Source).Evaluate("a=1 b=2").Success);
            var intIpProp = ParserSuggester.Generate("src=12345 msg=a\nsrc=67890 msg=b");
            Check(new PropertiesDocument(intIpProp.Source).Get("token[0].type") == "String");

            string logTmp = Path.Combine(Path.GetTempPath(), "logfile-test-" + Guid.NewGuid() + ".log");
            try
            {
                File.WriteAllBytes(logTmp, [0x61, 0xE9, 0x0A]); // Latin-1 'aé\n' (invalid UTF-8)
                Throws<System.Text.DecoderFallbackException>(() => LogFile.Read(logTmp, latin1: false));
                Check(LogFile.Read(logTmp, latin1: true).Single().Text == "aé");
            }
            finally { if (File.Exists(logTmp)) File.Delete(logTmp); }
        });
    }
}
