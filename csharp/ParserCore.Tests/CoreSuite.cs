namespace ParserCore.Tests;

/// <summary>One named regression check. Shared by the console runner and the xunit adapter.</summary>
public sealed record CoreTestCase(string Name, Action Body)
{
    public override string ToString() => Name;
}

/// <summary>
/// The ParserCore regression suite. Each topic file registers its checks with <see cref="Test"/>;
/// <see cref="Cases"/> returns them in source order.
/// </summary>
public static partial class CoreSuite
{
    private static readonly Lazy<IReadOnlyList<CoreTestCase>> cases = new(Build);

    public static IReadOnlyList<CoreTestCase> Cases => cases.Value;

    private static List<CoreTestCase>? registry;

    private static IReadOnlyList<CoreTestCase> Build()
    {
        registry = [];
        RegisterProperties();
        RegisterRegex();
        RegisterBatch();
        RegisterTokensAndSubmessageEditor();
        RegisterRegexAnalysis();
        RegisterLayout();
        RegisterSubmessageDebug();
        RegisterCatalogs();
        RegisterPipelineBasics();
        RegisterPipeline();
        RegisterStructuredParsers();
        RegisterCompatibility();
        RegisterCoverage();
        RegisterXmlNodePaths();
        RegisterProcessors();
        RegisterJavaRegex();
        RegisterSchemaProfiles();
        var built = registry;
        registry = null;
        var duplicate = built.GroupBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException("Duplicate test name: " + duplicate.Key);
        return built;
    }

    private static void Test(string name, Action action) =>
        (registry ?? throw new InvalidOperationException("Tests register only while the suite is built.")).Add(new(name, action));

    private static void Check(bool condition, string description = "Assertion failed")
    {
        if (!condition)
            throw new Exception(description);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static Dictionary<string, string> Rules(string high = "") => new() { ["veryhigh"] = "", ["high"] = high, ["medium"] = "", ["low"] = "" };

    private static string SubSource() => "regex=id=(\\\\w+) body=(.*)\ntoken.count=2\ntoken[0].name=ID\ntoken[1].name=Body\n" +
        "submessage.messageid.token=ID\nsubmessage.token=Body\nsubmessage.count=2\n" +
        "submessage[0].messageid=A\nsubmessage[0].pattern.count=2\nsubmessage[0].pattern[0].regex=user=(\\\\w+)\n" +
        "submessage[0].pattern[0].fields=event.sourceUserName\nsubmessage[0].pattern[1].regex=anonymous\n" +
        "submessage[1].pattern.count=1\nsubmessage[1].pattern[0].regex=(.*)\n";

    private static string PipelineExample() => PropertiesDocument.Load(Path.Combine(AppContext.BaseDirectory, "examples", "event-pipeline.sdkrfilereader.properties")).Source;
}
