using System.Xml.Linq;

namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterXmlNodePaths()
    {
        Test("XML node paths: unique.element.path, child/children/attribute/parent steps and worked WAF example", () =>
        {
            string formatsDir = Path.Combine(AppContext.BaseDirectory, "examples", "formats");
            string source = PropertiesDocument.Load(Path.Combine(formatsDir, "waf-report.xmlparser.properties")).Source;
            string sample = File.ReadAllText(Path.Combine(formatsDir, "waf-report.xml"));
            Check(ParserInspection.Inspect(source) is { Family: "XML", Supported: true }, "unique.element.path marks the XML family");
            var evaluator = new XmlParserEvaluator(source);
            Check(evaluator.UsesNodePaths);

            var events = new EventPipelineSession(source, fileName: "waf-report.xmlparser.properties").EvaluateAll(sample);
            Check(events.Count == 2, "one event per upstream");
            Check(events.All(e => e.Complete), string.Join("; ", events.SelectMany(e => e.Diagnostics)));
            var first = events[0].Fields;
            Check(first["event.externalId"] == "r-1001" && first["event.deviceSeverity"] == "high");
            Check(first["event.deviceHostName"] == "edge-gw-01" && first["event.deviceEventClassId"] == "WAF-1301");
            Check(first["event.deviceAction"] == "blocked");
            Check(first["event.sourceAddress"] == "198.51.100.7" && first["event.destinationAddress"] == "192.0.2.10");
            Check(first["event.destinationPort"] == "443" && first["event.deviceCustomString2"] == "dmz");
            Check(first["event.deviceCustomString3"] == "R7", "prefixed attribute(waf:rev)");
            Check(first["event.deviceCustomString1"] == "shop-eu", "child filter on a sibling text value");
            Check(first["event.message"] == "q=<script>alert(1)</script>", "quoted child name and cdata");
            Check(events[1].Fields["event.destinationAddress"] == "192.0.2.11" && events[1].Fields["event.destinationPort"] == "8080");
            Check(events[1].Fields["event.deviceCustomString2"] == "core");

            var fixture = File.ReadAllText(Path.Combine(formatsDir, "waf-report.expected.json"));
            var results = EventExpectations.Run(source, fixture, formatsDir, fileName: "waf-report.xmlparser.properties");
            Check(results.Count == 1 && results[0].Status == "PASS", string.Join("; ", results.SelectMany(r => r.Differences)));
        });
        Test("XML node paths: filters with =, !=, In, Matches and self references", () =>
        {
            var doc = XDocument.Parse("""
                <root>
                  <defs><def id="a">first</def><def id="b">second</def></defs>
                  <items>
                    <item id="b" status="open"><ip>10.0.0.1</ip><t>Blue team queue</t></item>
                    <item id="a" status="closed"><ip>127.0.0.1</ip><t>Other</t></item>
                    <item id="c" status="pending-review"><ip>10.0.0.3</ip><t>Red team queue</t></item>
                  </items>
                </root>
                """);
            string[] Ids(string path) => XmlNodePath.Parse(path).SelectElements(doc).Select(e => (string)e.Attribute("id")!).ToArray();
            Check(Ids("root.children(items).children(item)").SequenceEqual(["b", "a", "c"]));
            Check(Ids("root.children(items).children(item){attribute(status)=\"open\"}").SequenceEqual(["b"]));
            Check(Ids("root.children(items).children(item){child(ip).text!=\"127.0.0.1\"}").SequenceEqual(["b", "c"]));
            Check(Ids("root.children(items).children(item){attribute(status).In.\"open,pending-review\"}").SequenceEqual(["b", "c"]));
            Check(Ids("root.children(items).children(item){child(t).text.Matches.\"(Blue|Red) team queue\"}").SequenceEqual(["b", "c"]));
            Check(Ids("root.children(items).children(item)[1]").SequenceEqual(["a"]));

            var item = doc.Root!.Element("items")!.Elements("item").First();
            var def = XmlNodePath.Parse("parent.parent.child(defs).child(def){attribute(id)=self.attribute(id)}.text").First(item, item);
            Check(def?.Value == "second", "self refers to the event element inside a filter");
            Check(XmlNodePath.Parse("child(t).element").First(item, item)?.Value == "<t>Blue team queue</t>");
            Check(XmlNodePath.Parse("child(missing).text").First(item, item) is null);

            Throws<FormatException>(() => XmlNodePath.Parse("child(a).bogus"));
            Throws<FormatException>(() => XmlNodePath.Parse("child(a"));
            Throws<FormatException>(() => XmlNodePath.Parse("children(a){attribute(x)=\"1\""));
            Check(XmlNodePath.LooksLikeNodePath("parent.child(x).text") && XmlNodePath.LooksLikeNodePath("root.children(Event)"));
            Check(!XmlNodePath.LooksLikeNodePath("/Events/Event") && !XmlNodePath.LooksLikeNodePath("System/EventID"));
        });
        Test("XML node paths: trigger key round trip, leaf discovery and duplicate token names", () =>
        {
            const string xml = "<Events><Event><System><EventID>4624</EventID><Computer Name=\"dc1\"/></System></Event></Events>";
            var leaves = XmlParserEvaluator.InspectLeaves(xml, "root.children(Event)");
            Check(leaves.Any(l => l.Selector == "child(System).child(EventID).text" && l.Value == "4624"));
            Check(leaves.Any(l => l.Selector == "child(System).child(Computer).attribute(Name)" && l.Value == "dc1"));
            Check(XmlNodePath.FromAbsoluteXPath("/Events/Event") == "root.children(Event)");

            var applied = new PropertiesDocument(XmlParserEvaluator.Apply("trigger.node.location=/Events/Event\n", "root.children(Event)",
                [new(0, "Id", "child(System).child(EventID).text", "Integer", "")]));
            Check(applied.Get("unique.element.path") == "root.children(Event)" && !applied.Values.ContainsKey("trigger.node.location"));
            var evaluated = new XmlParserEvaluator(applied.Source).Evaluate(xml);
            Check(evaluated.Success && evaluated.Events[0].Tokens[0].Value == "4624");
            var back = new PropertiesDocument(XmlParserEvaluator.Apply(applied.Source, "/Events/Event", [new(0, "Id", "System/EventID", "Integer", "")]));
            Check(back.Get("trigger.node.location") == "/Events/Event" && !back.Values.ContainsKey("unique.element.path"));

            const string duplicate = "unique.element.path=root.children(Event)\ntoken.count=2\n" +
                "token[0].name=Id\ntoken[0].location=child(Missing).text\ntoken[1].name=Id\ntoken[1].location=child(System).child(EventID).text\n" +
                "event.deviceEventClassId=Id\n";
            var dupEvaluator = new XmlParserEvaluator(duplicate);
            Check(dupEvaluator.Warnings.Count == 1);
            var preview = EventPipeline.Evaluate(duplicate, xml, null, "dup.xmlparser.properties");
            Check(preview.Fields["event.deviceEventClassId"] == "4624", "last non-null duplicate wins");
            Check(preview.Diagnostics.Any(d => d.Contains("Duplicate token name 'Id'", StringComparison.Ordinal)));
            Throws<FormatException>(() => new XmlParserEvaluator("unique.element.path=root.children(Event)\ntoken.count=1\ntoken[0].name=A\ntoken[0].location=child(x).nope\n"));
        });
    }
}
