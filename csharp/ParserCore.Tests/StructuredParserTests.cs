namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterStructuredParsers()
    {
        Test("JSON parser: standalone evaluation, array trigger, root fallback, spans and additional data", () =>
        {
            string source = """
        trigger.node.location=/records
        token.count=4
        token[0].name=BatchId
        token[0].location=/batchId
        token[0].type=String
        token[1].name=User
        token[1].location=/records/actor/user
        token[1].type=String
        token[2].name=Port
        token[2].location=/port
        token[2].type=Integer
        token[3].name=Tags
        token[3].location=/tags
        token[3].type=String
        token[3].isarray=true
        additionaldata.enabled=true
        event.name=__concatenate("Login ",User)
        event.sourceUserName=User
        event.destinationPort=Port
        event.deviceCustomString1=BatchId
        event.deviceCustomString2=Tags
        """;
            string sample = """{"batchId":"B-99","records":[{"actor":{"user":"alice"},"port":443,"tags":["web","mfa"],"extra":"v1"},{"actor":{"user":"bob"},"port":22,"tags":["ssh"],"extra":"v2"}]}""";
            var inspection = ParserInspection.Inspect(source, "audit.jsonparser.properties");
            Check(inspection.Supported && inspection.Family == "JSON", inspection.Family);

            var evaluator = new JsonParserEvaluator(source);
            var evaluated = evaluator.Evaluate(sample);
            Check(evaluated.Success && evaluated.Events.Count == 2, evaluated.Status);
            Check(evaluated.Events[0].Tokens.Single(t => t.Name == "User").Value == "alice");
            Check(evaluated.Events[0].Tokens.Single(t => t.Name == "BatchId").Value == "B-99");
            Check(evaluated.Events[0].Tokens.Single(t => t.Name == "Tags").Value == "web,mfa");
            var userTok = evaluated.Events[0].Tokens.Single(t => t.Name == "User");
            Check(userTok.ValueIndex >= 0 && sample.Substring(userTok.ValueIndex, userTok.ValueLength) == "\"alice\"");

            var session = new EventPipelineSession(source, fileName: "audit.jsonparser.properties");
            var allEvents = session.EvaluateAll(sample);
            Check(allEvents.Count == 2 && allEvents.All(e => e.Complete));
            Check(allEvents[0].Fields["event.sourceUserName"] == "alice" && allEvents[0].Fields["event.destinationPort"] == "443");
            Check(allEvents[0].Fields["additionaldata.extra"] == "v1");
            Check(allEvents[1].Fields["event.sourceUserName"] == "bob" && allEvents[1].Fields["event.destinationPort"] == "22");

            Check(!evaluator.Evaluate("{invalid").Success);
            Check(!evaluator.Evaluate("{\"other\":1}").Success);
        });
        Test("JSON token generator, suggester, batch splitting and worked cloud-audit example", () =>
        {
            string ndjson = "{\"srcIp\":\"10.0.0.1\",\"dport\":443,\"user\":\"alice\",\"timestamp\":\"2026-10-20T12:00:00Z\"}\n{\"srcIp\":\"10.0.0.2\",\"dport\":80,\"user\":\"bob\",\"timestamp\":\"2026-10-20T12:01:00Z\"}";
            Check(JsonParserEvaluator.SplitBatchEntries(ndjson).Count == 2);
            Check(JsonParserEvaluator.SplitBatchEntries("[{\"a\":1},{\"a\":2}]").Count == 2);
            Check(JsonParserEvaluator.SplitBatchEntries("{\n  \"a\": 1\n}").Count == 1);

            var proposal = JsonTokenGenerator.SuggestParser(ndjson);
            var proposedDoc = new PropertiesDocument(proposal.Source);
            Check(proposedDoc.Get("trigger.node.location") == "/");
            Check(proposedDoc.Get("event.sourceAddress") == "SrcIp" && proposedDoc.Get("event.destinationPort") == "Dport");
            var proposedPreview = EventPipeline.Evaluate(proposal.Source, "{\"srcIp\":\"10.0.0.1\",\"dport\":443,\"user\":\"alice\",\"timestamp\":\"2026-10-20T12:00:00Z\"}");
            Check(proposedPreview.Complete && proposedPreview.Fields["event.sourceAddress"] == "10.0.0.1");

            var drafted = JsonTokenGenerator.Draft("", "{\"a\":1,\"nested\":{\"b\":\"hi\"}}", "/");
            Check(drafted.Count == 2 && drafted.Any(d => d.Location == "/nested/b"));
            string applied = JsonTokenGenerator.Apply("", "/", drafted);
            Check(new PropertiesDocument(applied).Get("token.count") == "2");

            string jsonDir = Path.Combine(AppContext.BaseDirectory, "examples", "json");
            string cloudSource = PropertiesDocument.Load(Path.Combine(jsonDir, "cloud-audit.jsonparser.properties")).Source;
            string cloudFixture = File.ReadAllText(Path.Combine(jsonDir, "cloud-audit.expected.json"));
            var cloudResults = EventExpectations.Run(cloudSource, cloudFixture, jsonDir, fileName: "cloud-audit.jsonparser.properties");
            Check(cloudResults.Count == 2 && cloudResults.All(r => r.Status == "PASS"), string.Join("; ", cloudResults.SelectMany(r => r.Differences)));
        });
        Test("Syslog Regex + JSON extra processor: worked example, stem resolution, override and error handling", () =>
        {
            string jsonDir = Path.Combine(AppContext.BaseDirectory, "examples", "json");
            string syslogSource = PropertiesDocument.Load(Path.Combine(jsonDir, "syslog-json.sdkrfilereader.properties")).Source;
            string syslogFixture = File.ReadAllText(Path.Combine(jsonDir, "syslog-json.expected.json"));
            var results = EventExpectations.Run(syslogSource, syslogFixture, jsonDir, fileName: "syslog-json.sdkrfilereader.properties");
            Check(results.Count == 1 && results[0].Status == "PASS", string.Join("; ", results.SelectMany(r => r.Differences)));

            // Stem resolution (without .jsonparser.properties suffix) + overrideeventmappings=false retains parent event.name.
            var stemDoc = new PropertiesDocument(syslogSource);
            stemDoc.Set("extraprocessor[0].filename", "syslog-payload");
            stemDoc.Set("extraprocessor[0].overrideeventmappings", "false");
            stemDoc.Set("extraprocessor[0].clearfieldafterparsing", "false");
            string sampleLine = File.ReadLines(Path.Combine(jsonDir, "syslog-json.log")).First();
            var preview = EventPipeline.Evaluate(stemDoc.Source, sampleLine, jsonDir, "syslog-json.sdkrfilereader.properties");
            Check(preview.Complete, string.Join("; ", preview.Diagnostics));
            Check(preview.Fields["event.name"] == "Syslog JSON event", "overrideeventmappings=false must keep parent event.name");
            Check(preview.Fields["event.sourceUserName"] == "alice" && preview.Fields.ContainsKey("event.message"));

            // Malformed JSON payload inside syslog marks preview incomplete.
            var bad = EventPipeline.Evaluate(syslogSource, "<134>2026-10-20T12:00:00Z gateway01 authd: {not-valid-json}", jsonDir, "syslog-json.sdkrfilereader.properties");
            Check(!bad.Complete && bad.Diagnostics.Any(d => d.Contains("JSON")));
        });
        Test("Delimited parser: quoting, trimming, comments, suggester and worked firewall-csv example", () =>
        {
            string formatsDir = Path.Combine(AppContext.BaseDirectory, "examples", "formats");
            string csvSource = PropertiesDocument.Load(Path.Combine(formatsDir, "firewall-csv.sdkfilereader.properties")).Source;
            string csvFixture = File.ReadAllText(Path.Combine(formatsDir, "firewall-csv.expected.json"));
            Check(ParserInspection.Inspect(csvSource, "firewall-csv.sdkfilereader.properties") is { Family: "Delimited", Supported: true });
            var results = EventExpectations.Run(csvSource, csvFixture, formatsDir, fileName: "firewall-csv.sdkfilereader.properties");
            Check(results.Count == 2 && results.All(r => r.Status == "PASS"), string.Join("; ", results.SelectMany(r => r.Differences)));

            var eval = new DelimitedParserEvaluator(csvSource);
            Check(!eval.Evaluate("# comment line").Success);
            var row = eval.Evaluate("2026-10-20 12:00:00,ALLOW,192.0.2.10,198.51.100.20,443,\"TLS, ok\"");
            Check(row.Success && row.Events[0].Tokens.Single(t => t.Name == "Reason").Value == "TLS, ok");
            var leaves = DelimitedParserEvaluator.InspectLeaves("a|192.0.2.1|443", "|");
            Check(leaves.Count == 3 && leaves[1].SuggestedType == "IPAddress" && leaves[2].SuggestedType == "Integer");

            var proposed = DelimitedParserEvaluator.SuggestParser("2026-10-20 12:00:00|ALLOW|192.0.2.10|443\n2026-10-20 12:01:00|DENY|192.0.2.11|22");
            var proposedPreview = EventPipeline.Evaluate(proposed.Source, "2026-10-20 12:00:00|ALLOW|192.0.2.10|443");
            Check(proposedPreview.Complete, string.Join("; ", proposedPreview.Diagnostics));
        });
        Test("Key-value parser: multi-char delimiter, quotes, concatenatevalues, additional data and worked sysmon-kv example", () =>
        {
            string formatsDir = Path.Combine(AppContext.BaseDirectory, "examples", "formats");
            string kvSource = PropertiesDocument.Load(Path.Combine(formatsDir, "sysmon-kv.sdkkeyvaluefilereader.properties")).Source;
            string kvFixture = File.ReadAllText(Path.Combine(formatsDir, "sysmon-kv.expected.json"));
            Check(ParserInspection.Inspect(kvSource, "sysmon-kv.sdkkeyvaluefilereader.properties") is { Family: "Key-value", Supported: true });
            var results = EventExpectations.Run(kvSource, kvFixture, formatsDir, fileName: "sysmon-kv.sdkkeyvaluefilereader.properties");
            Check(results.Count == 1 && results[0].Status == "PASS", string.Join("; ", results.SelectMany(r => r.Differences)));

            string concatSource = """
        key.delimiter=,
        key.value.delimiter==
        concatenatevalues=true
        token.count=1
        token[0].name=Tags
        token[0].location=tag
        token[0].type=String
        event.message=Tags
        """;
            var concatPreview = EventPipeline.Evaluate(concatSource, "tag=alpha,tag=beta");
            Check(concatPreview.Complete && concatPreview.Fields["event.message"] == "alpha,beta");

            var suggested = KeyValueParserEvaluator.SuggestParser("src=192.0.2.10 dport=443 user=alice action=allow\nsrc=192.0.2.11 dport=22 user=bob action=deny");
            var sugPreview = EventPipeline.Evaluate(suggested.Source, "src=192.0.2.10 dport=443 user=alice action=allow");
            Check(sugPreview.Complete && sugPreview.Fields["event.sourceAddress"] == "192.0.2.10" && sugPreview.Fields["event.destinationPort"] == "443");
        });
        Test("XML parser: XPath, attributes, namespaces, multi-event trigger, XXE protection and worked windows-event example", () =>
        {
            string formatsDir = Path.Combine(AppContext.BaseDirectory, "examples", "formats");
            string xmlSource = PropertiesDocument.Load(Path.Combine(formatsDir, "windows-event.xmlparser.properties")).Source;
            string xmlFixture = File.ReadAllText(Path.Combine(formatsDir, "windows-event.expected.json"));
            string xmlSample = File.ReadAllText(Path.Combine(formatsDir, "windows-event.xml"));
            Check(ParserInspection.Inspect(xmlSource, "windows-event.xmlparser.properties") is { Family: "XML", Supported: true });
            // Also disambiguates XML without filename via @ attribute syntax.
            Check(ParserInspection.Inspect(xmlSource) is { Family: "XML", Supported: true });
            var results = EventExpectations.Run(xmlSource, xmlFixture, formatsDir, fileName: "windows-event.xmlparser.properties");
            Check(results.Count == 1 && results[0].Status == "PASS", string.Join("; ", results.SelectMany(r => r.Differences)));

            var session = new EventPipelineSession(xmlSource, fileName: "windows-event.xmlparser.properties");
            var allEvents = session.EvaluateAll(xmlSample);
            Check(allEvents.Count == 2 && allEvents.All(e => e.Complete));
            Check(allEvents[0].Fields["event.sourceUserName"] == "alice" && allEvents[1].Fields["event.sourceUserName"] == "mallory");

            // Default-namespaced XML works cleanly.
            string nsXml = "<Events xmlns=\"http://schemas.microsoft.com/win/2004/08/events/event\"><Event><System><EventID>4688</EventID><TimeCreated SystemTime=\"2026-10-20T12:00:00Z\" /><Computer>srv01</Computer></System><EventData><TargetUserName>carol</TargetUserName><IpAddress>192.0.2.88</IpAddress></EventData></Event></Events>";
            var nsPreview = session.Evaluate(nsXml);
            Check(nsPreview.Complete && nsPreview.Fields["event.deviceEventClassId"] == "4688" && nsPreview.Fields["event.sourceUserName"] == "carol");

            // DTD / XXE is prohibited.
            string xxe = "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><Events><Event><System><EventID>&xxe;</EventID></System></Event></Events>";
            Check(!new XmlParserEvaluator(xmlSource).Evaluate(xxe).Success);

            Check(XmlParserEvaluator.SplitBatchEntries(xmlSample).Count == 2);
            var proposed = XmlParserEvaluator.SuggestParser(xmlSample, "/Events/Event");
            Check(new PropertiesDocument(proposed.Source).Get("trigger.node.location") == "/Events/Event");
        });
        Test("Database parser: JSON/CSV/KV offline sample rows, SQL column extraction and worked audit-db example", () =>
        {
            string formatsDir = Path.Combine(AppContext.BaseDirectory, "examples", "formats");
            string dbSource = PropertiesDocument.Load(Path.Combine(formatsDir, "audit-db.sdkdatabase.properties")).Source;
            string dbFixture = File.ReadAllText(Path.Combine(formatsDir, "audit-db.expected.json"));
            string dbRows = File.ReadAllText(Path.Combine(formatsDir, "audit-db.json"));
            Check(ParserInspection.Inspect(dbSource, "audit-db.sdkdatabase.properties") is { Family: "Database", Supported: true });
            var results = EventExpectations.Run(dbSource, dbFixture, formatsDir, fileName: "audit-db.sdkdatabase.properties");
            Check(results.Count == 1 && results[0].Status == "PASS", string.Join("; ", results.SelectMany(r => r.Differences)));

            var session = new EventPipelineSession(dbSource, fileName: "audit-db.sdkdatabase.properties");
            var allRows = session.EvaluateAll(dbRows);
            Check(allRows.Count == 2 && allRows.All(r => r.Complete));
            Check(allRows[0].Fields["event.sourceUserName"] == "alice" && allRows[1].Fields["event.sourceUserName"] == "bob");
            Check(allRows[0].Diagnostics.Any(d => d.Contains("offline", StringComparison.OrdinalIgnoreCase)));

            // CSV with header row and key=value sample rows both work offline.
            var csvRow = session.Evaluate("event_id,event_time,username,src_ip,action\n2001,2026-10-20 15:00:00,dave,192.0.2.30,LOGIN");
            Check(csvRow.Complete && csvRow.Fields["event.sourceUserName"] == "dave" && csvRow.Fields["event.sourceAddress"] == "192.0.2.30");
            var kvRow = session.Evaluate("event_id=2002 event_time=\"2026-10-20 15:01:00\" username=erin src_ip=192.0.2.31 action=LOGOUT");
            Check(kvRow.Complete && kvRow.Fields["event.sourceUserName"] == "erin" && kvRow.Fields["event.deviceAction"] == "LOGOUT");

            var cols = DatabaseParserEvaluator.ExtractQueryColumns("SELECT a.event_id AS id, username, src_ip FROM security_audit a WHERE id > 0");
            Check(cols.SequenceEqual(["id", "username", "src_ip"]));
            Check(DatabaseParserEvaluator.SplitBatchEntries(dbRows).Count == 2);

            var proposed = DatabaseParserEvaluator.SuggestParser(dbRows);
            Check(new PropertiesDocument(proposed.Source).Get("query").StartsWith("SELECT ", StringComparison.Ordinal));
        });
        Test("Extra processors: keyvalue, standardkeyvalue, delimited, regex and xml downstream chaining", () =>
        {
            string formatsDir = Path.Combine(AppContext.BaseDirectory, "examples", "formats");
            string syslogKv = PropertiesDocument.Load(Path.Combine(formatsDir, "syslog-kv.sdkrfilereader.properties")).Source;
            string syslogKvFixture = File.ReadAllText(Path.Combine(formatsDir, "syslog-kv.expected.json"));
            var kvResults = EventExpectations.Run(syslogKv, syslogKvFixture, formatsDir, fileName: "syslog-kv.sdkrfilereader.properties");
            Check(kvResults.Count == 1 && kvResults[0].Status == "PASS", string.Join("; ", kvResults.SelectMany(r => r.Differences)));

            string tmpDir = Path.Combine(Path.GetTempPath(), "pd-extraproc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                File.WriteAllText(Path.Combine(tmpDir, "stdkv.properties"), "token.count=2\ntoken[0].name=U\ntoken[0].location=user\ntoken[0].type=String\ntoken[1].name=P\ntoken[1].location=port\ntoken[1].type=Integer\nevent.sourceUserName=U\nevent.destinationPort=P\n");
                File.WriteAllText(Path.Combine(tmpDir, "delim.sdkfilereader.properties"), "delimiter=|\ntoken.count=2\ntoken[0].name=Action\ntoken[0].type=String\ntoken[1].name=Ip\ntoken[1].type=IPAddress\nevent.deviceAction=Action\nevent.sourceAddress=Ip\n");
                File.WriteAllText(Path.Combine(tmpDir, "subrx.sdkrfilereader.properties"), "regex=code=(\\\\d+)\ntoken.count=1\ntoken[0].name=Code\ntoken[0].type=Integer\nevent.deviceEventClassId=Code\n");
                File.WriteAllText(Path.Combine(tmpDir, "subxml.xmlparser.properties"), "trigger.node.location=/Alert\ntoken.count=1\ntoken[0].name=Actor\ntoken[0].location=User\ntoken[0].type=String\nevent.sourceUserName=Actor\n");

                string MakeParent(string type, string stem) => $"""
            regex=(\\S+) (.*)
            token.count=2
            token[0].name=Host
            token[0].type=String
            token[1].name=Body
            token[1].type=String
            event.deviceHostName=Host
            event.message=Body
            extraprocessor.count=1
            extraprocessor[0].type={type}
            extraprocessor[0].filename={stem}
            extraprocessor[0].field=event.message
            extraprocessor[0].clearfieldafterparsing=true
            """;

                var stdKv = EventPipeline.Evaluate(MakeParent("standardkeyvalue", "stdkv"), "h1 user=alice,port=443", tmpDir);
                Check(stdKv.Complete && stdKv.Fields["event.sourceUserName"] == "alice" && stdKv.Fields["event.destinationPort"] == "443" && !stdKv.Fields.ContainsKey("event.message"), string.Join("; ", stdKv.Diagnostics));

                var delim = EventPipeline.Evaluate(MakeParent("delimited", "delim"), "h2 ALLOW|192.0.2.5", tmpDir);
                Check(delim.Complete && delim.Fields["event.deviceAction"] == "ALLOW" && delim.Fields["event.sourceAddress"] == "192.0.2.5", string.Join("; ", delim.Diagnostics));

                var rx = EventPipeline.Evaluate(MakeParent("regex", "subrx"), "h3 code=503", tmpDir);
                Check(rx.Complete && rx.Fields["event.deviceEventClassId"] == "503", string.Join("; ", rx.Diagnostics));

                var xml = EventPipeline.Evaluate(MakeParent("xml", "subxml"), "h4 <Alert><User>zoe</User></Alert>", tmpDir);
                Check(xml.Complete && xml.Fields["event.sourceUserName"] == "zoe", string.Join("; ", xml.Diagnostics));
            }
            finally { Directory.Delete(tmpDir, true); }
        });
    }
}
