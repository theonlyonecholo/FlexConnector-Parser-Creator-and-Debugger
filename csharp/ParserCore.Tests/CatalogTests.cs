namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterCatalogs()
    {
        Test("Regex presets: network defaults and full selection validation", () =>
        {
            var defaults = RegexPresetStore.Defaults().ToDictionary(p => p.Id);
            void Accept(string id, string value) => Check(RegexPresetEditing.Replacement(value, 0, value.Length, defaults[id].Pattern).Length > 0);
            void Reject(string id, string value) => Throws<FormatException>(() => RegexPresetEditing.Replacement(value, 0, value.Length, defaults[id].Pattern));
            foreach (string value in new[] { "0.0.0.0", "255.255.255.255", "192.0.2.1" })
                Accept("ipv4", value);
            foreach (string value in new[] { "256.0.0.1", "01.2.3.4", "1.2.3.4extra" })
                Reject("ipv4", value);
            foreach (string value in new[] { "::", "::1", "2001:db8::1", "1:2:3:4:5:6:7:8", "::ffff:192.0.2.1", "1:2:3:4:5:6:192.0.2.1" })
                Accept("ipv6", value);
            foreach (string value in new[] { "1::2::3", "1:2:3:4:5:6:7", "1:2:3:4:5:6:7:8:9", "::ffff:999.1.2.3", "[::1]", "fe80::1%eth0" })
                Reject("ipv6", value);
            Accept("fqdn", "host.example.com");
            Accept("fqdn", "xn--bcher-kva.example.");
            Reject("fqdn", "-host.example");
            Reject("fqdn", "single");
            Reject("fqdn", new string('a', 64) + ".example");
            Accept("mac", "01:ab:CD:23:45:67");
            Accept("uuid", "12345678-1234-1234-1234-123456789abc");
        });
        Test("Regex presets: persistence, editing, deletion and invalid-file preservation", () =>
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var store = new RegexPresetStore(path);
                var items = store.Load();
                items.Add(new("custom", "Custom", "[A-Z]+", "Letters"));
                store.Save(items);
                items = new RegexPresetStore(path).Load();
                Check(items.Any(p => p.Id == "custom"));
                items[0] = items[0] with
                {
                    Name = "Edited"
                };
                store.Save(items);
                Check(new RegexPresetStore(path).Load()[0].Name == "Edited");
                store.Save([]);
                Check(new RegexPresetStore(path).Load().Count == 0, "Deleted defaults must not reappear.");
                string before = File.ReadAllText(path);
                Throws<ArgumentException>(() => store.Save([new("bad", "Bad", "(", "")]));
                Check(File.ReadAllText(path) == before, "Invalid edits must not overwrite stored data.");
                File.WriteAllText(path, "{broken");
                Throws<System.Text.Json.JsonException>(() => store.Load());
                Check(File.ReadAllText(path) == "{broken");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        });
        Test("Regex presets: replacement preserves alternative scope and rejects mismatches", () =>
        {
            Check(RegexPresetEditing.Replacement("prefix=abc end", 7, 3, "abc|def") == "(?:abc|def)");
            Throws<FormatException>(() => RegexPresetEditing.Replacement("123x", 0, 4, "[0-9]+"));
            Throws<FormatException>(() => RegexPresetEditing.Replacement("abc", 0, 0, ".*"));
            Throws<ArgumentException>(() => RegexPresetEditing.Replacement("(", 0, 1, "("));
            Throws<ArgumentException>(() => RegexPresetEditing.Replacement("(123", 1, 3, "[0-9]+"));
        });
        Test("Field catalog: documented lengths, ranges and complete existing field coverage", () =>
        {
            var fields = EventFieldCatalog.BuiltIn;
            Check(EventMapping.Fields.Keys.All(fields.ContainsKey));
            Check(fields["event.deviceCustomString1"].Length == "4000" && fields["event.deviceCustomString1Label"].Length == "1023");
            Check(fields["event.deviceHostName"].Length == "63" && fields["event.sourceHostName"].Length == "1023");
            Check(fields["event.sourcePort"].Type == "Integer" && fields["event.sourcePort"].Restrictions == "0 .. 65535");
            Check(fields["event.deviceCustomNumber1"].Restrictions.StartsWith("-9223372036854775808"));
            Check(fields["event.oldFileSize"].Type == "Long");
            Check(fields["event.customerURI"].Length == "2048" && fields["event.bytesOut"].Restrictions.Contains("ambiguous"));
        });
        Test("Field catalog: event format reference producer fields, lengths and consumer-only fields", () =>
        {
            var fields = EventFieldCatalog.BuiltIn;
            Check(fields["event.deviceInboundInterface"].Length == "128" && fields["event.deviceOutboundInterface"].Length == "128");
            Check(fields["event.deviceCustomFloatingPoint4"].Type == "Double" && fields["event.deviceCustomFloatingPoint1Label"].Length == "1023");
            Check(fields["event.deviceDirection"].Restrictions.StartsWith("0 .. 1") && fields["event.sourceProcessId"].Type == "Integer");
            Check(fields["event.eventOutcome"].Length == "63" && fields["event.reason"].Length == "1023" && fields.ContainsKey("event.agentSeverity"));
            Check(fields["event.destinationProcessId"].Source == EventFieldCatalog.CefSource);
            Check(EventMapping.IsConsumerOnly("event.customerURI") && EventMapping.IsConsumerOnly("event.sourceZoneURI") &&
                EventMapping.IsConsumerOnly("event.deviceTranslatedZoneURI") && EventMapping.IsConsumerOnly("event.agentHostName"));
            Check(!EventMapping.IsConsumerOnly("event.agentSeverity") && !EventMapping.IsConsumerOnly("event.rawEvent") &&
                !EventMapping.IsConsumerOnly("event.sourceAddress"));
            Check(fields["event.customerURI"].Restrictions.Contains("event consumers"));

            var profile = SchemaProfileStore.Documented;
            var values = new Dictionary<string, string?>
            {
                ["event.deviceInboundInterface"] = new string('x', 100),
                ["event.deviceCustomFloatingPoint1"] = "3.5e2",
                ["event.deviceCustomFloatingPoint2"] = "abc",
                ["event.deviceDirection"] = "2",
                ["event.agentSeverity"] = "Very-High",
                ["event.customerURI"] = "/All Customers/X"
            };
            var issues = SchemaValidator.Validate(values, profile);
            Check(!issues.Any(i => i.Field is "event.deviceInboundInterface" or "event.deviceCustomFloatingPoint1" or "event.agentSeverity"),
                string.Join("; ", issues.Select(i => i.Field + ": " + i.Message)));
            Check(issues.Any(i => i.Field == "event.deviceCustomFloatingPoint2" && i.Severity == "Error"));
            Check(issues.Any(i => i.Field == "event.deviceDirection" && i.Severity == "Error"));
            Check(issues.Any(i => i.Field == "event.customerURI" && i.Severity == "Warning" && i.Message.Contains("event consumers")));
            Check(SchemaValidator.Validate(new Dictionary<string, string?> { ["event.agentSeverity"] = "Critical" }, profile).Any(i => i.Severity == "Warning"));

            var warnings = EventMapping.Warnings("token[0].name=U\ntoken[0].type=String", [new("event.name", "U"), new("event.deviceZoneURI", "U")]);
            Check(warnings.Any(w => w.StartsWith("event.deviceZoneURI: the event format reference reserves", StringComparison.Ordinal)));
        });
        Test("Event mapping: additionaldata names follow the event format custom extension guidelines", () =>
        {
            Check(EventMapping.AdditionalDataNameWarnings("additionaldata.AcmeFirewallRuleGroup").Count == 0);
            Check(EventMapping.AdditionalDataNameWarnings("additionaldata.threat-name").Single().Contains("one alphanumeric word"));
            Check(EventMapping.AdditionalDataNameWarnings("additionaldata.module.name").Count == 1);
            Check(EventMapping.AdditionalDataNameWarnings("additionaldata.suser").Single().Contains("event extension dictionary"));
            Check(EventMapping.AdditionalDataNameWarnings("additionaldata.SourceUserName").Single().Contains("event extension dictionary"));
            Check(EventMapping.AdditionalDataNameWarnings("event.name").Count == 0);
            var warnings = EventMapping.Warnings("token[0].name=U\ntoken[0].type=String", [new("event.name", "U"), new("additionaldata.AcmeRule", "U")]);
            Check(warnings.Count == 1 && warnings[0].Contains("not available for reports or correlation"), string.Join("; ", warnings));
        });
        Test("Field catalog: persistence, overrides, restoration and advisory types", () =>
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var store = new EventFieldCatalog(path);
                var custom = new EventFieldDefinition("event.myField", "Long", "n/a", "0 .. 100", "User");
                var overridden = EventFieldCatalog.BuiltIn["event.message"] with
                {
                    Length = "2048"
                };
                store.Save([custom, overridden]);
                var loaded = new EventFieldCatalog(path).Load();
                Check(loaded[custom.Field] == custom && loaded["event.message"].Length == "2048");
                var warnings = EventMapping.Warnings("token[0].name=MyToken\ntoken[0].type=String", [new("event.myField", "MyToken")],
                    loaded.ToDictionary(p => p.Key, p => p.Value.Type));
                Check(warnings.Any(w => w.Contains("expects Long")) && !warnings.Any(w => w.Contains("unknown field")));
                string before = File.ReadAllText(path);
                Throws<FormatException>(() => store.Save([custom, custom]));
                Throws<FormatException>(() => store.Save([custom with { Field = "event.bad name" }]));
                Check(File.ReadAllText(path) == before);
                store.Save([]);
                Check(!store.Load().ContainsKey(custom.Field) && store.Load()["event.message"].Length == "1023");
                File.WriteAllText(path, "{broken");
                Throws<System.Text.Json.JsonException>(() => store.Load());
                Check(File.ReadAllText(path) == "{broken");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        });
    }
}
