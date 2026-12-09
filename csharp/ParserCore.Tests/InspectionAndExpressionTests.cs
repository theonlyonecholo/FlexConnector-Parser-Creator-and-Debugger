namespace ParserCore.Tests;

public static partial class CoreSuite
{
    private static void RegisterPipelineBasics()
    {
        Test("Inspection: parser families and duplicate physical source lines", () =>
        {
            string source = "# header\r\nregex=(.*)\r\nevent.name=first\\\r\n continued\r\nevent.name=last";
            var doc = new PropertiesDocument(source);
            var report = ParserInspection.Inspect(source);
            Check(report.Supported && report.Diagnostics.Single().Contains("lines 3, 5"));
            Check(doc.Source == source && doc.Get("event.name") == "last");
            Check(ParserInspection.Inspect("key.delimiter=&&").Supported && ParserInspection.Inspect("key.delimiter=&&").Family == "Key-value");
            Check(!ParserInspection.Inspect("regex=(.*)\nkey.delimiter=&&").Supported);
            Check(!ParserInspection.Inspect("event.name=Only").Supported);
            Check(ParserInspection.Inspect("query=select 1").Family == "Database" && ParserInspection.Inspect("query=select 1").Supported);
            Check(ParserInspection.Inspect("regex=(.*)", "test.sdkjsonfilereader.properties").Family.Contains("JSON"));
        });
        Test("Event expressions: nested calls, quoted commas, null and numeric conversion", () =>
        {
            var values = new Dictionary<string, string?> { ["User"] = "Alice", ["Empty"] = "", ["Bad"] = "-", ["Number"] = "42" };
            Check(EventExpressions.Evaluate("__concatenate(\"Hello, \",__toLowerCase(User))", values) == "Hello, alice");
            Check(EventExpressions.Evaluate("__oneOf(Empty,User)", values) == "Alice");
            Check(EventExpressions.Evaluate("__oneOfInteger(Bad,Number)", values) is null);
            Check(EventExpressions.Evaluate("__safeToInteger(\"2147483648\")", values) is null);
            Check(EventExpressions.Evaluate("__safeToLong(Number)", values) == "42");
            Throws<NotSupportedException>(() => EventExpressions.Evaluate("__unknown(User)", values));
            Check(EventExpressions.Convert("1970-01-01 00:00:01.000", "TimeStamp", "yyyy-MM-dd HH:mm:ss.SSS") == "1000");
        });
    }
}
