namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterProcessors()
    {
        Test("Event map CSV: regex and range getters, expression and additionaldata setters", () =>
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".csv");
            var dep = new MapDependency("extraprocessor[0]", "map", path, path, "Ready");
            Dictionary<string, string?> Run(string csv, Dictionary<string, string?> fields, List<EventWrite>? trace = null)
            {
                File.WriteAllText(path, csv);
                MapFileProcessor.Apply(new PropertiesDocument(""), dep, fields, trace ?? [], default);
                return fields;
            }
            try
            {
                // Regex getters: rows are tried in order and the first full match wins.
                const string regexMap = "regex.event.message,set.event.deviceEventClassId,set.event.name\n" +
                    "Parameter '.*' changed from .* to .*,param-change,Parameter changed\n" +
                    ".*,other,Other\n";
                var hit = Run(regexMap, new()
                {
                    ["event.message"] = "Parameter 'Max' changed from 1 to 2"
                });
                Check(hit["event.deviceEventClassId"] == "param-change" && hit["event.name"] == "Parameter changed");
                Check(Run(regexMap, new()
                {
                    ["event.message"] = "anything"
                })["event.deviceEventClassId"] == "other");
                Check(Run("regex.event.message,set.event.name\nabc,x\n", new() { ["event.message"] = "xabcx" }).GetValueOrDefault("event.name") is null,
                    "regex getters must match the whole value");

                // Range getters: inclusive numeric and IPv4 ranges, mixed with exact getters.
                const string rangeMap = "event.transportProtocol,range.event.destinationPort,range.event.sourceAddress,set.event.deviceCustomString1\n" +
                    "TCP,0-1023,10.0.0.0-10.255.255.255,internal-wellknown\n" +
                    "TCP,1024-65535,10.0.0.0-10.255.255.255,internal-high\n" +
                    "TCP,0-65535,0.0.0.0-255.255.255.255,external\n";
                Check(Run(rangeMap, new()
                {
                    ["event.transportProtocol"] = "TCP",
                    ["event.destinationPort"] = "443",
                    ["event.sourceAddress"] = "10.1.2.3"
                })["event.deviceCustomString1"] == "internal-wellknown");
                Check(Run(rangeMap, new()
                {
                    ["event.transportProtocol"] = "TCP",
                    ["event.destinationPort"] = "8443",
                    ["event.sourceAddress"] = "10.1.2.3"
                })["event.deviceCustomString1"] == "internal-high");
                Check(Run(rangeMap, new()
                {
                    ["event.transportProtocol"] = "TCP",
                    ["event.destinationPort"] = "22",
                    ["event.sourceAddress"] = "198.51.100.1"
                })["event.deviceCustomString1"] == "external");
                Check(MapFileProcessor.InRange("2001:db8::-2001:db8::ffff", "2001:db8::10") && !MapFileProcessor.InRange("1-5", "6"));
                Check(MapFileProcessor.InRange("2001:db8::..2001:db8::ffff", "2001:db8::10") && MapFileProcessor.InRange("7", "7"));

                // set.expr(vars) evaluates each cell as an expression over the named fields.
                const string exprMap = "regex.event.flexString1,set.expr(flexString1).event.deviceCustomString2,set.expr(deviceProcessName|flexString1).event.message,set.additionaldata.source\n" +
                    "\\d+,\"__concatenate(flexString1,\"\"000\"\")\",\"__concatenate(deviceProcessName,\"\":\"\",flexString1)\",numeric\n" +
                    ".*,,\"__stringConstant(\"\"text\"\")\",text\n";
                var trace = new List<EventWrite>();
                var expr = Run(exprMap, new()
                {
                    ["event.flexString1"] = "1767225600",
                    ["event.deviceProcessName"] = "sshd"
                }, trace);
                Check(expr["event.deviceCustomString2"] == "1767225600000" && expr["event.message"] == "sshd:1767225600", string.Join("; ", trace.Select(t => t.Status)));
                Check(expr["additionaldata.source"] == "numeric");
                var text = Run(exprMap, new()
                {
                    ["event.flexString1"] = "abc",
                    ["event.deviceProcessName"] = "x"
                });
                Check(!text.ContainsKey("event.deviceCustomString2") && text["event.message"] == "text", "empty expression cells leave the field unchanged");

                File.WriteAllText(path, "bogus.header,set.event.name\na,b\n");
                Throws<NotSupportedException>(() => MapFileProcessor.Apply(new PropertiesDocument(""), dep, new(), [], default));
                File.WriteAllText(path, "regex.event.name,set.event.message\n(unclosed,b\n");
                Throws<FormatException>(() => MapFileProcessor.Apply(new PropertiesDocument(""), dep, new() { ["event.name"] = "x" }, [], default));
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        });
        Test("NT subparser: event source selects nt/nt_eventlog.<source>, _include_ and common fallback", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "pd-ntsub-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "nt"));
            try
            {
                File.WriteAllText(Path.Combine(root, "nt", "nt_eventlog.common.sdkrfilereader.properties"),
                    "regex=(?s)([^=]+?)=(.*)\ntoken.count=2\ntoken[0].name=Key\ntoken[1].name=Value\n" +
                    "submessage.messageid.token=Key\nsubmessage.token=Value\nevent.deviceCustomString3=Key\nevent.message=Value\n");
                File.WriteAllText(Path.Combine(root, "nt", "nt_eventlog.servicecontrolmanager.sdkrfilereader.properties"),
                    "submessage.count=1\nsubmessage[0].messageid=Service Control Manager\nsubmessage[0].pattern.count=1\n" +
                    "submessage[0].pattern[0].regex=The (.+) service entered the (\\\\S+) state.*\n" +
                    "submessage[0].pattern[0].fields=event.destinationServiceName,event.deviceAction\n" +
                    "submessage[0].pattern[0].mappings=$1|$2\n\n_include_ nt/nt_eventlog.common.sdkrfilereader.properties\n");

                string parent = """
                    regex=(\\S+) (.*)
                    token.count=2
                    token[0].name=Host
                    token[1].name=Body
                    event.deviceHostName=Host
                    event.deviceCustomString6=Body
                    extraprocessor.count=1
                    extraprocessor[0].type=ntsubparser
                    extraprocessor[0].eventsourcefield=event.deviceCustomString6
                    extraprocessor[0].eventnamefield=event.deviceCustomString6
                    extraprocessor[0].clearfieldafterparsing=true
                    extraprocessor[0].overrideeventmappings=false
                    """;
                Check(AdvancedConfiguration.ValidateProcessors(new PropertiesDocument(parent[parent.IndexOf("extraprocessor", StringComparison.Ordinal)..])) == 1);
                var dependency = MapFileProcessor.Inspect(new PropertiesDocument(parent), root).Single();
                Check(dependency.Status == "Ready", dependency.Status);

                var scm = EventPipeline.Evaluate(parent, "srv01 Service Control Manager=The Spooler service entered the stopped state.", root);
                Check(scm.Complete, string.Join("; ", scm.Diagnostics));
                Check(scm.Fields["event.destinationServiceName"] == "Spooler" && scm.Fields["event.deviceAction"] == "stopped");
                Check(scm.Fields["event.deviceCustomString3"] == "Service Control Manager", "included common tokens");
                Check(!scm.Fields.ContainsKey("event.deviceCustomString6"), "clearfieldafterparsing");
                Check(scm.Trace.Any(t => t.Status.Contains("nt_eventlog.servicecontrolmanager", StringComparison.Ordinal)));

                var other = EventPipeline.Evaluate(parent, "srv02 Unknown Source=Free text", root);
                Check(other.Complete && other.Fields["event.message"] == "Free text" && other.Fields["event.deviceCustomString3"] == "Unknown Source",
                    "unknown sources fall back to nt_eventlog.common");

                var noRoot = EventPipeline.Evaluate(parent, "srv01 Service Control Manager=x");
                Check(!noRoot.Complete && noRoot.Diagnostics.Any(d => d.Contains("dependency root", StringComparison.Ordinal)));

                // Includes are expanded for any parser read with a dependency root, and stay inside it.
                var problems = new List<string>();
                string expanded = PropertiesIncludes.Expand("a=1\n_include_ nt/nt_eventlog.common.sdkrfilereader.properties\nevent.message=override\n", root, problems);
                Check(problems.Count == 0 && new PropertiesDocument(expanded).Get("event.message") == "override" && new PropertiesDocument(expanded).Get("token.count") == "2");
                PropertiesIncludes.Expand("_include_ ../outside.properties\n", root, problems);
                Check(problems.Count == 1 && problems[0].Contains("outside", StringComparison.Ordinal));
                File.WriteAllText(Path.Combine(root, "loop.properties"), "_include_ loop.properties\n");
                problems.Clear();
                PropertiesIncludes.Expand("_include_ loop.properties\n", root, problems);
                Check(problems.Any(p => p.Contains("cycle", StringComparison.Ordinal)));
            }
            finally { Directory.Delete(root, true); }
        });
    }
}
