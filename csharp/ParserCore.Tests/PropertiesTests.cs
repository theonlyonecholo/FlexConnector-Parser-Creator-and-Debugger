namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterProperties()
    {
        Test("Editor syntax shares Java properties comment and continuation rules", () =>
        {
            const string source = "# regex=invalid\\u12\\\r\n ! token.count=99\r\nregex=(\\\\d+)\ntoken.count=1\n"
                + "token[0].name=Id\nname=left\\\n  #right\\\n  !end\ninline=value # kept\n";
            var document = new PropertiesDocument(source);
            Check(document.Get("name") == "left#right!end" && document.Get("inline") == "value # kept");
            Check(new ParserEvaluator(source).Evaluate("123").Success);
            Check(EditorSyntax.Properties(source).Count(s => s.Kind == SyntaxKind.Comment) == 2);
            var escape = EditorSyntax.Properties(source).Single(s => s.Kind == SyntaxKind.Escape);
            Check(source.Substring(escape.Start, escape.Length) == @"\\d");
        });
        Test("Configuration check reports a line and a fix for a malformed draft", () =>
        {
            Check(ConfigurationDiagnostics.Check("# regex=x\nregex=(\ntoken.count=0").Any(s => s.Contains("Line 2") && s.Contains("Close the unmatched")));
            Check(ConfigurationDiagnostics.Check(@"regex=(\d+)" + "\ntoken.count=0").Any(s => s.Contains(@"\\d in .properties")));
            Check(ConfigurationDiagnostics.Check("# ignored\\u1\nregex=\\u1").Single().Contains("Line 2"));
        });
        Test("Include detection ignores comments and continued property values", () =>
        {
            const string text = "# _include_ ignored.properties\nvalue=left\\\n  _include_ literal.properties\n";
            Check(!PropertiesIncludes.HasIncludes(text));
            Check(PropertiesIncludes.HasIncludes("header=1\r\n_include_ sample.properties\r\n"));
            var problems = new List<string>();
            Check(PropertiesIncludes.Expand(text, null, problems) == text && problems.Count == 0);
        });
        Test("Properties: escape, separator, case and duplicates", () =>
        {
            var d = new PropertiesDocument("# comment\\\r\nregex=(\\\\d+)\r\nx:first\nx second\nX=UPPER\nkey\\:part=value\n");
            Check(d.Get("regex") == @"(\d+)");
            Check(d.Get("x") == "second" && d.Get("X") == "UPPER");
            Check(d.Get("key:part") == "value");
        });
        Test("Properties: logical continuation and comment semantics", () =>
        {
            var d = new PropertiesDocument("x=a\\\r\n  b\ny=\\\\\nz=ok\n\\\n#literal=value\n");
            Check(d.Get("x") == "ab" && d.Get("y") == "\\" && d.Get("z") == "ok");
            Check(d.Get("#literal") == "value");
        });
        Test("Properties: Unicode, whitespace, unknown escapes", () =>
        {
            var d = new PropertiesDocument(@"x=\u010D\t\ value  " + "\n" + @"y=\q");
            Check(d.Get("x") == "č\t value  " && d.Get("y") == "q");
            Throws<FormatException>(() => new PropertiesDocument(@"bad=\u0xx0"));
            Throws<FormatException>(() => new PropertiesDocument(@"bad=\u00"));
            string value = " č 😀\n\\ :#!=";
            Check(PropertiesDocument.Decode(PropertiesDocument.Escape(value)) == value);
        });
        Test("Properties: set removes continued duplicate and preserves other raw blocks", () =>
        {
            var d = new PropertiesDocument("# keep\nx=one\\\n two\nx=last\ncustom.option: untouched\n");
            d.Set("x", "updated");
            var reread = new PropertiesDocument(d.Source);
            Check(reread.Get("x") == "updated" && reread.Get("custom.option") == "untouched");
            Check(d.Source.Contains("custom.option: untouched\n") && d.Source.Contains("# keep\n"));
            Check(!d.Source.Contains("x=last"));
            d.Set("x", null);
            Check(!new PropertiesDocument(d.Source).Values.ContainsKey("x"));
        });
        Test("Properties: terminal continuation cannot swallow a new property", () =>
        {
            var d = new PropertiesDocument("x=a\\");
            d.Set("regex", @"\d+");
            Check(new PropertiesDocument(d.Source).Get("regex") == @"\d+");
        });
        Test("Properties: ASCII export and Unicode round trip", () =>
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".properties");
            try
            {
                var d = new PropertiesDocument("# č\nvalue=\\č\nregex=(\\\\d+)\n");
                d.Set("other", "Žluťoučký 😀");
                d.Save(file);
                Check(File.ReadAllBytes(file).All(b => b < 128));
                var reloaded = PropertiesDocument.Load(file);
                Check(reloaded.Get("value") == "č" && reloaded.Get("other") == "Žluťoučký 😀");
                Check(reloaded.Get("regex") == @"(\d+)");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        });
        Test("Severity: lists, bounds and overlap", () =>
        {
            Check(AdvancedConfiguration.SeverityMatches("400..599", "400"));
            Check(AdvancedConfiguration.SeverityMatches("400..599", "599"));
            Check(!AdvancedConfiguration.SeverityMatches("400..599", "600"));
            Check(AdvancedConfiguration.SeverityMatches("OPEN,CLOSE", "CLOSE"));
            Check(!AdvancedConfiguration.SeverityMatches("OPEN,CLOSE", "Open"));
            Check(AdvancedConfiguration.SeverityMatches("1,400..599", "500"));
            Check(!AdvancedConfiguration.SeverityMatches("", ""));
            Throws<FormatException>(() => AdvancedConfiguration.ValidateSeverity("2..1"));
            Throws<FormatException>(() => AdvancedConfiguration.ValidateSeverity("1,,2"));
            var d = new PropertiesDocument("severity.map.high.if.deviceSeverity=400..599\nseverity.map.low.if.deviceSeverity=500");
            Check(AdvancedConfiguration.PreviewSeverity(d, "500").Contains("ambiguous"));
        });
        Test("Processors: templates, unknown options, count normalization", () =>
        {
            foreach (string kind in AdvancedConfiguration.ProcessorTypes)
                Check(AdvancedConfiguration.ValidateProcessors(new(AdvancedConfiguration.ProcessorTemplate(kind, 0))) == 1);
            string extras = AdvancedConfiguration.ProcessorTemplate("regex", 0) +
                AdvancedConfiguration.ProcessorTemplate("map", 1) + "extraprocessor.count=99\nextraprocessor[0].custom=keep\n";
            string merged = AdvancedConfiguration.Apply("regex=(.*)\ncustom=keep\n# comment\n", "Status", Rules("400..599"), extras);
            var d = new PropertiesDocument(merged);
            Check(d.Get("extraprocessor.count") == "2" && d.Get("extraprocessor[0].custom") == "keep");
            Check(d.Get("custom") == "keep" && merged.Contains("# comment"));
            Check(d.Get("event.deviceSeverity") == "Status");
        });
        Test("Processors: reject gap, invalid index, boolean and missing filename", () =>
        {
            Throws<FormatException>(() => AdvancedConfiguration.ValidateProcessors(new(AdvancedConfiguration.ProcessorTemplate("map", 1))));
            Throws<FormatException>(() => AdvancedConfiguration.ValidateProcessors(new("extraprocessor[-1].type=map")));
            Throws<FormatException>(() => AdvancedConfiguration.ValidateProcessors(new("extraprocessor[00].type=map")));
            Throws<FormatException>(() => AdvancedConfiguration.ValidateProcessors(new("extraprocessor[0].type=map")));
            Throws<FormatException>(() => AdvancedConfiguration.ValidateProcessors(new(AdvancedConfiguration.ProcessorTemplate("map", 0) + "extraprocessor[0].allowoverwrite=maybe")));
        });
        Test("Advanced apply: removal, no duplicate mappings, custom data preserved", () =>
        {
            string old = "regex=(.*)\nseverity.map.high.if.deviceSeverity=1,\\\n 2\nseverity.map.high.if.deviceSeverity=3\nevent.deviceSeverity.custom=keep\n" + AdvancedConfiguration.ProcessorTemplate("map", 0);
            var d = new PropertiesDocument(AdvancedConfiguration.Apply(old, "", Rules(), ""));
            Check(!d.Values.ContainsKey(AdvancedConfiguration.SeverityKey("high")));
            Check(d.Get("extraprocessor.count") == "0" && !d.Values.ContainsKey("extraprocessor[0].type"));
            Check(d.Get("event.deviceSeverity.custom") == "keep");
        });
    }
}
