namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterSchemaProfiles()
    {
        Test("Schema profiles: documented limits, validation findings and local profile storage", () =>
        {
            var documented = SchemaProfileStore.Documented;
            Check(documented.BuiltIn && documented.Rule("event.deviceVendor")?.MaxLength == 63);
            Check(documented.Rule("event.destinationPort") is { Min: 0, Max: 65535 });
            Check(documented.Rule("event.deviceCustomString1")?.MaxLength == 4000);

            var fields = new Dictionary<string, string?>
            {
                ["event.deviceVendor"] = new string('v', 64),
                ["event.destinationPort"] = "70000",
                ["event.sourceAddress"] = "not-an-ip",
                ["event.transportProtocol"] = "SCTP",
                ["event.deviceReceiptTime"] = "2026-01-01",
                ["event.name"] = "ok",
                ["event.notAField"] = "x",
                ["additionaldata.anything"] = new string('a', 9000)
            };
            var issues = SchemaValidator.Validate(fields, documented);
            bool Has(string field, string severity) => issues.Any(i => i.Field == field && i.Severity == severity);
            Check(Has("event.deviceVendor", "Error") && Has("event.destinationPort", "Error") && Has("event.sourceAddress", "Error"));
            Check(Has("event.transportProtocol", "Warning") && Has("event.deviceReceiptTime", "Error") && Has("event.notAField", "Warning"));
            Check(!issues.Any(i => i.Field is "event.name" or "additionaldata.anything"));

            // A stricter local profile changes the verdict for the same event.
            var strict = documented with
            {
                Name = "Strict destination",
                BuiltIn = false,
                Fields = [.. documented.Fields.Where(f => f.Field != "event.name"), new SchemaFieldRule("event.name", "String", 2)]
            };
            Check(SchemaValidator.Validate(new Dictionary<string, string?> { ["event.name"] = "ok!" }, strict).Single().Severity == "Error");

            string path = Path.Combine(Path.GetTempPath(), "pd-profiles-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new SchemaProfileStore(path);
                Check(store.Load().Count == 1);
                store.Save([documented, strict]);
                var loaded = store.Load();
                Check(loaded.Count == 2 && loaded[1].Name == "Strict destination" && !loaded[1].BuiltIn && loaded[1].Rule("event.name")?.MaxLength == 2);
                var parsed = SchemaProfileStore.Parse(SchemaProfileStore.ToJson(loaded[1]));
                Check(parsed.Fields.Count == loaded[1].Fields.Count);
                Throws<FormatException>(() => store.Save([strict, strict]));
                Throws<FormatException>(() => SchemaProfileStore.Parse("{\"Name\":\"" + SchemaProfileStore.DocumentedProfileName + "\",\"Description\":\"\",\"Fields\":[]}"));
                Throws<FormatException>(() => SchemaProfileStore.Parse("{\"Name\":\"x\",\"Description\":\"\",\"Fields\":[{\"Field\":\"bogus\",\"Type\":\"String\"}]}"));
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        });
        Test("Event field table: last writer, schema column and search", () =>
        {
            string root = Path.Combine(AppContext.BaseDirectory, "examples");
            var preview = EventPipeline.Evaluate(PipelineExample(), "user=alice action=allow port=99999", root);
            var rows = EventFieldTable.Build(preview, SchemaProfileStore.Documented);
            Check(rows.Count == preview.Fields.Count && rows[0].Field.StartsWith("event.", StringComparison.Ordinal), "event.* rows come first");
            var port = rows.Single(r => r.Field == "event.destinationPort");
            Check(port.Value == "99999" && port.Severity == "Error" && port.Check.Contains("0 .. 65535"), port.Check);
            Check(rows.Single(r => r.Field == "event.name") is { Value: "Allowed alice", Severity: "" } name && name.SetBy.Length > 0, "conditional map stage is named");
            Check(rows.Single(r => r.Field == "additionaldata.originalUser").Severity == "", "additionaldata is not schema-checked");
            Check(EventFieldTable.Filter(rows, "").Count == rows.Count);
            Check(EventFieldTable.Filter(rows, "Allowed alice").Single().Field == "event.name", "every word must match");
            Check(EventFieldTable.Filter(rows, "zzz-no-such-text").Count == 0);
            Check(EventFieldTable.Filter(rows, "error").Single().Field == "event.destinationPort");
        });
    }
}
