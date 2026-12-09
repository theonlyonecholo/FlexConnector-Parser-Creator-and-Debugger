namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterCompatibility()
    {
        Test("EventExpressions: __useCurrentYear, __regexToken, __stringReplace, __getProtocolName, __simpleMap and timezones", () =>
        {
            var vals = new Dictionary<string, string?>
            {
                ["Raw"] = "From: alice@example.com",
                ["Proto"] = "6",
                ["Code"] = "200",
                ["SyslogTime"] = "Oct 14 09:30:05"
            };
            Check(EventExpressions.Evaluate("__regexToken(Raw,\"From: ([^@]+)\")", vals) == "alice");
            Check(EventExpressions.Evaluate("__regexToken(Raw,\"s/From: ([^@]+).*/$1/\")", vals) == "alice");
            Check(EventExpressions.Evaluate("__stringReplace(Raw,\"From: \",\"User=\")", vals) == "User=alice@example.com");
            Check(EventExpressions.Evaluate("__getProtocolName(Proto)", vals) == "TCP");
            Check(EventExpressions.Evaluate("__simpleMap(Code,\"other\",\"200\",\"ok\",\"404\",\"missing\")", vals) == "ok");
            Check(EventExpressions.Evaluate("__simpleMap(\"500\",\"other\",\"200\",\"ok\")", vals) == "other");

            string? cy = EventExpressions.Evaluate("__useCurrentYear(SyslogTime)", vals);
            Check(cy is not null && DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(cy, System.Globalization.CultureInfo.InvariantCulture)).Year == DateTimeOffset.UtcNow.Year);

            // Non-UTC deviceTimeZone (+02:00): 2026-10-20 12:00:00 +02:00 == 2026-10-20 10:00:00 UTC.
            string tzSource = """
        regex=(.*)
        token.count=1
        token[0].name=Ts
        token[0].type=TimeStamp
        token[0].format=yyyy-MM-dd HH:mm:ss
        event.deviceTimeZone=__stringConstant("+02:00")
        event.deviceReceiptTime=Ts
        """;
            var tzPreview = EventPipeline.Evaluate(tzSource, "2026-10-20 12:00:00");
            long expectedMs = new DateTimeOffset(2026, 10, 20, 10, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            Check(tzPreview.Complete && tzPreview.Fields["event.deviceReceiptTime"] == expectedMs.ToString(System.Globalization.CultureInfo.InvariantCulture), string.Join("; ", tzPreview.Diagnostics));
        });
        Test("EventPipeline: severity.map evaluation, ambiguity detection and conditional extra processors", () =>
        {
            string sevSource = """
        regex=status=(\\d+) kind=(\\S+) payload=(.*)
        token.count=3
        token[0].name=Status
        token[0].type=String
        token[1].name=Kind
        token[1].type=String
        token[2].name=Body
        token[2].type=String
        event.deviceSeverity=Status
        event.deviceCustomString1=Kind
        event.message=Body
        severity.map.high.if.deviceSeverity=400..599
        severity.map.low.if.deviceSeverity=100..299
        """;
            var sevHigh = EventPipeline.Evaluate(sevSource, "status=404 kind=text payload=missing");
            Check(sevHigh.Complete && sevHigh.Fields["event.agentSeverity"] == "High", string.Join("; ", sevHigh.Diagnostics));

            string ambigSource = sevSource + "\nseverity.map.medium.if.deviceSeverity=404\n";
            var sevAmbig = EventPipeline.Evaluate(ambigSource, "status=404 kind=text payload=missing");
            Check(!sevAmbig.Complete && sevAmbig.Diagnostics.Any(d => d.Contains("ambiguous")));

            string tmpDir = Path.Combine(Path.GetTempPath(), "pd-condproc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                File.WriteAllText(Path.Combine(tmpDir, "body.jsonparser.properties"),
                    "trigger.node.location=/\ntoken.count=1\ntoken[0].name=U\ntoken[0].location=/user\ntoken[0].type=String\nevent.sourceUserName=U\n");
                string condSource = sevSource + "\n" + """
            extraprocessor.count=1
            extraprocessor[0].type=json
            extraprocessor[0].filename=body.jsonparser.properties
            extraprocessor[0].field=event.message
            extraprocessor[0].conditionfield=event.deviceCustomString1
            extraprocessor[0].conditiontype=equals
            extraprocessor[0].conditionvalues=json
            """;
                // Non-matching condition skips JSON processor cleanly without failing on non-JSON payload.
                var skipped = EventPipeline.Evaluate(condSource, "status=200 kind=text payload=plain-text", tmpDir);
                Check(skipped.Complete && !skipped.Fields.ContainsKey("event.sourceUserName") &&
                    skipped.Trace.Any(t => t.Status.Contains("Skipped: condition")), string.Join("; ", skipped.Diagnostics));

                // Matching condition runs JSON processor and extracts user.
                var matched = EventPipeline.Evaluate(condSource, "status=200 kind=json payload={\"user\":\"alice\"}", tmpDir);
                Check(matched.Complete && matched.Fields["event.sourceUserName"] == "alice" && matched.Fields["event.agentSeverity"] == "Low",
                    string.Join("; ", matched.Diagnostics));
            }
            finally { Directory.Delete(tmpDir, true); }
        });
        Test("LogFile & EventPipeline: multiline assembly, ignore.regex and line.filter.regex", () =>
        {
            LogEntry[] raw =
            [
                new(1, "2026-10-20 ERROR Boom"),
        new(2, "  at App.Run()"),
        new(3, "2026-10-20 DEBUG noise"),
        new(4, "2026-10-20 WARN Disk low")
            ];
            string config = """
        multiline.starts.regex=^\\d{4}-\\d{2}-\\d{2}
        ignore.regex=DEBUG
        line.filter.regex=ERROR|WARN
        regex=(\\S+) (\\S+) ([\\s\\S]+)
        token.count=3
        token[0].name=Date
        token[0].type=String
        token[1].name=Level
        token[1].type=String
        token[2].name=Msg
        token[2].type=String
        event.message=Msg
        """;
            var assembled = LogFile.ApplyParserRules(raw, config);
            Check(assembled.Count == 2);
            Check(assembled[0].LineNumber == 1 && assembled[0].Text == "2026-10-20 ERROR Boom\n  at App.Run()");
            Check(assembled[1].LineNumber == 4 && assembled[1].Text == "2026-10-20 WARN Disk low");

            var ignoredSingle = EventPipeline.Evaluate(config, "2026-10-20 DEBUG noise");
            Check(ignoredSingle.Complete && ignoredSingle.ParseState == "Filtered");
            var matchedSingle = EventPipeline.Evaluate(config, assembled[0].Text);
            Check(matchedSingle.Complete && matchedSingle.Fields["event.message"] == "Boom\n  at App.Run()", string.Join("; ", matchedSingle.Diagnostics));
        });
        Test("Azure Activity Log JSON: URL claim keys, __replaceAll, __createOptionalTimeStampFromString, k=v __simpleMap and 7-digit fractional timestamps", () =>
        {
            string azureParser = """
        trigger.node.location=/
        token.count=9
        token[0].name=time
        token[0].type=String
        token[0].location=time
        token[1].name=startTime
        token[1].type=String
        token[1].location=properties/startTime
        token[2].name=durationMs
        token[2].type=Integer
        token[2].location=durationMs
        token[3].name=statusCode
        token[3].type=String
        token[3].location=properties/statusCode
        token[4].name=objectIdentifier
        token[4].type=String
        token[4].location=identity/claims/http://schemas.microsoft.com/identity/claims/objectidentifier
        token[5].name=identityProvider
        token[5].type=String
        token[5].location=identity/claims/http://schemas.microsoft.com/identity/claims/identityprovider
        token[6].name=callerIpAddress
        token[6].type=String
        token[6].location=callerIpAddress
        token[7].name=level
        token[7].type=String
        token[7].location=level
        token[8].name=operationName
        token[8].type=String
        token[8].location=operationName
        additionaldata.enabled=true
        additionaldata.azureIdentityProvider=identityProvider
        event.name=operationName
        event.sourceAddress=callerIpAddress
        event.sourceUserName=objectIdentifier
        event.deviceCustomNumber1=durationMs
        event.deviceAction=__simpleMap(statusCode,"OK=Success","Error=Failure")
        event.deviceReceiptTime=__createOptionalTimeStampFromString(__replaceAll(time,"(\\.\\d+)?Z$"," UTC"),"yyyy-MM-dd'T'HH:mm:ss z")
        event.startTime=__createOptionalTimeStampFromString(__replaceAll(startTime,"(\\.\\d+)?Z$"," UTC"),"yyyy-MM-dd'T'HH:mm:ss z")
        event.deviceSeverity=level
        severity.map.low.if.deviceSeverity=0,4,5,Informational,Verbose,Information
        """;
            string sampleWithClaims = """{"time":"2026-12-06T05:03:13.3063057Z","operationName":"MICROSOFT.STORAGE/STORAGEACCOUNTS/LISTACCOUNTSAS/ACTION","durationMs":"111","callerIpAddress":"198.18.0.1","identity":{"claims":{"http://schemas.microsoft.com/identity/claims/identityprovider":"https://sts.windows.net/tenant/","http://schemas.microsoft.com/identity/claims/objectidentifier":"00000000-0000-4000-8000-000000000005"}},"level":"Information","properties":{"statusCode":"OK"}}""";
            string sampleNoClaims = """{"time":"2026-12-06T05:32:50Z","operationName":"Microsoft.Compute/virtualMachineScaleSets/upgradeVMAgent/action","durationMs":0,"level":"Informational","properties":{"startTime":"2026-12-06T05:32:50Z"}}""";

            // Pasted without a file name, URL-style claim keys ("http://...") must not be mistaken for XPath "//".
            var pasted = ParserInspection.Inspect(azureParser);
            Check(pasted.Family == "JSON" && pasted.Supported, "Pasted Azure parser detected as " + pasted.Family);
            Check(new EventPipelineSession(azureParser).Evaluate(sampleWithClaims).Complete, "Pasted Azure parser evaluates without a file name");
            Check(ParserInspection.Inspect("token.count=1\ntoken[0].name=a\ntoken[0].location=//Event/System/EventID").Family == "XML",
                "XPath descendant syntax still selects XML");

            var session = new EventPipelineSession(azureParser, fileName: "action.jsonparser.properties");
            var ev1 = session.Evaluate(sampleWithClaims);
            Check(ev1.Complete, string.Join("; ", ev1.Diagnostics));
            Check(ev1.Fields["event.sourceUserName"] == "00000000-0000-4000-8000-000000000005");
            Check(ev1.Fields["additionaldata.azureIdentityProvider"] == "https://sts.windows.net/tenant/");
            Check(ev1.Fields["event.deviceAction"] == "Success");
            Check(ev1.Fields["event.deviceCustomNumber1"] == "111");
            Check(ev1.Fields["event.agentSeverity"] == "Low");
            Check(ev1.Fields["event.deviceReceiptTime"] == new DateTimeOffset(2026, 12, 6, 5, 3, 13, TimeSpan.Zero).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            Check(ev1.Fields["event.startTime"] is null);

            var ev2 = session.Evaluate(sampleNoClaims);
            Check(ev2.Complete, string.Join("; ", ev2.Diagnostics));
            Check(ev2.Fields["event.deviceCustomNumber1"] == "0");
            Check(ev2.Fields["event.agentSeverity"] == "Low");
            Check(ev2.Fields["event.startTime"] == new DateTimeOffset(2026, 12, 6, 5, 32, 50, TimeSpan.Zero).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            Check(ev2.Fields["event.deviceAction"] is null);

            // Also test direct 7-digit fractional ISO timestamp conversion.
            string? iso7 = EventExpressions.Convert("2026-12-06T05:03:13.3063057Z", "TimeStamp", "yyyy-MM-dd'T'HH:mm:ss.SSSXXX");
            Check(iso7 == new DateTimeOffset(2026, 12, 6, 5, 3, 13, 306, TimeSpan.Zero).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        });
        Test("connector parser compatibility: XQuery separation, Java possessive quantifiers and top expressions/types", () =>
        {
            var xq = ParserInspection.Inspect("token.count=1\ntoken[0].name=A", "bsm10.xqueryparser.properties");
            Check(xq.Family == "XQuery" && !xq.Supported);

            // Java possessive quantifiers rewrite cleanly to atomic groups without changing group numbers or character classes.
            Check(JavaRegexCompat.RewritePossessiveQuantifiers(@"syslog:SOURCE\[([^\]]++)\]:(.*+)") == @"syslog:SOURCE\[((?>[^\]]+))\]:((?>.*))");
            Check(JavaRegexCompat.RewritePossessiveQuantifiers(@"""{1,}+([^""]+)""{1,}") == @"(?>""{1,})([^""]+)""{1,}");
            Check(JavaRegexCompat.RewritePossessiveQuantifiers(@"[a*+]") == @"[a*+]");
            var possEval = new ParserEvaluator("regex=SOURCE\\\\[([^\\\\]]++)\\\\]:(.*+)\ntoken.count=2\ntoken[0].name=Src\ntoken[1].name=Msg\n");
            var possRes = possEval.Evaluate("SOURCE[alpha]:hello world");
            Check(possRes.Success && possRes.Captures.Single(c => c.Name == "Src").Value == "alpha" && possRes.Captures.Single(c => c.Name == "Msg").Value == "hello world");

            var vals = new Dictionary<string, string?>
            {
                ["term"] = "?",
                ["ppid"] = "",
                ["host"] = "web01",
                ["nt"] = @"CORP\alice",
                ["upn"] = "bob@example.com",
                ["badIp"] = "not-an-ip",
                ["goodIp"] = "192.0.2.10",
                ["v6"] = "2001:db8::1",
                ["hexIp"] = "C000020A",
                ["numIp"] = "3221225994",
                ["mac"] = "00:11:22:33:44:55",
                ["epochSec"] = "1700000000",
                ["addrRaw"] = "198.51.100.7:443",
                ["portRaw"] = "443/tcp"
            };
            Check(EventExpressions.Evaluate("__ifThenElse(term,\"?\",,term)", vals) is null);
            Check(EventExpressions.Evaluate("__ifThenElse(ppid,,,\"Parent\")", vals) is null);
            Check(EventExpressions.Evaluate("__ifThenElse(host,,,\"HasHost\")", vals) == "HasHost");
            Check(EventExpressions.Evaluate("__oneOfAddress(badIp,goodIp)", vals) == "192.0.2.10");
            Check(EventExpressions.Evaluate("__extractNTUser(nt)", vals) == "alice");
            Check(EventExpressions.Evaluate("__extractNTDomain(nt)", vals) == "CORP");
            Check(EventExpressions.Evaluate("__extractNTUser(upn)", vals) == "bob");
            Check(EventExpressions.Evaluate("__extractNTDomain(upn)", vals) == "example.com");
            Check(EventExpressions.Evaluate("__stringToIPv6Address(v6)", vals) == "2001:db8::1");
            Check(EventExpressions.Evaluate("__hexStringToAddress(hexIp)", vals) == "192.0.2.10");
            Check(EventExpressions.Evaluate("__numberToAddress(numIp)", vals) == "192.0.2.10");
            Check(EventExpressions.Evaluate("__getLongMACAddressByHexString(mac)", vals) == "73588229205");
            Check(EventExpressions.Evaluate("__createLocalTimeStampFromSecondsSinceEpoch(epochSec)", vals) == "1700000000000");
            Check(EventExpressions.Evaluate("__longToTimeStamp(\"1700000000123\")", vals) == "1700000000123");
            Check(EventExpressions.Evaluate("__regexTokenAsAddress(addrRaw,\"([0-9.]+)\")", vals) == "198.51.100.7");
            Check(EventExpressions.Evaluate("__regexTokenAsInteger(portRaw,\"(\\\\d+)\")", vals) == "443");
            Check(EventExpressions.Evaluate("__safeToDouble(\"3.14\")", vals) == "3.14");
            Check(EventExpressions.Evaluate("__safeToDate(\"2026-10-20T12:00:00Z\",\"yyyy-MM-dd'T'HH:mm:ssX\")", vals) is not null);
            Check(EventExpressions.Evaluate("__safeToDate(\"bad-date\",\"yyyy-MM-dd\")", vals) is null);
            Check(EventExpressions.Convert("2026-10-20T12:00:00Z", "TimeStamp", "yyyy-MM-dd'T'HH:mm:ss'Z'") is not null);
            Check(EventExpressions.Convert("20261020T120000500", "TimeStamp", "yyyyMMdd'T'HHmmssSSS") is not null);
            Check(EventExpressions.Convert("From: alice", "RegexToken", "s/From: (.*)/$1/") == "alice");
            Check(EventExpressions.Convert("00:11:22:33:44:55", "MacAddress", "") == "00:11:22:33:44:55");
            Check(EventExpressions.Convert("42.5", "Double", "") == "42.5");
        });
        Test("JSON parser: duplicate token warning, fallback non-null merge and multi-line NDJSON evaluation", () =>
        {
            string dupJsonParser = """
        trigger.node.location=/
        token.count=3
        token[0].name=sev
        token[0].type=String
        token[0].location=level
        token[1].name=sev
        token[1].type=String
        token[1].location=properties/severity
        token[2].name=action
        token[2].type=String
        token[2].location=operationName
        event.deviceSeverity=sev
        event.deviceAction=action
        """;
            var eval = new JsonParserEvaluator(dupJsonParser);
            Check(eval.Warnings.Count == 1 && eval.Warnings[0].Contains("token[0], token[1]", StringComparison.Ordinal));
            string ndjson = "{\"level\":\"Information\",\"operationName\":\"Start\"}\n{\"properties\":{\"severity\":\"High\"},\"operationName\":\"Alert\"}\n";
            var res = eval.Evaluate(ndjson);
            Check(res.Success && res.Events.Count == 2);
            var leaves = JsonParserEvaluator.InspectLeaves(ndjson, "/");
            Check(leaves.Any(l => l.Path == "/level" && l.Value == "Information"));
            // Verify EventPipeline evaluates both NDJSON events, preserves non-null fallback, and surfaces duplicate warning.
            var previews = new EventPipelineSession(dupJsonParser, "test.jsonparser.properties").EvaluateAll(ndjson);
            Check(previews.Count == 2);
            Check(previews[0].Fields["event.deviceSeverity"] == "Information");
            Check(previews[1].Fields["event.deviceSeverity"] == "High");
            Check(previews[0].Diagnostics.Any(d => d.Contains("Duplicate token name 'sev'", StringComparison.Ordinal)));
            // Verify Regex parser duplicate error names the exact colliding token and indices.
            try
            {
                _ = new ParserEvaluator("regex=(a)(b)\ntoken.count=2\ntoken[0].name=dup\ntoken[1].name=dup\n");
                Check(false, "Expected duplicate regex token error");
            }
            catch (FormatException ex)
            {
                Check(ex.Message.Contains("'dup'", StringComparison.Ordinal) && ex.Message.Contains("token[0], token[1]", StringComparison.Ordinal));
            }
        });
    }
}
