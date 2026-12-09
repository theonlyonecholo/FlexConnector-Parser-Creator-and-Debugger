using Avalonia;
using Avalonia.Controls;
using ParserCore;

namespace ParserDesigner.CrossPlatform;

/// <summary>Compares the working regex in .NET with java.util.regex semantics (and a local Java runtime when present).</summary>
internal sealed class JavaRegexDialog : Window
{
    private readonly AvaloniaEdit.TextEditor pattern;
    private readonly AvaloniaEdit.TextEditor samples;
    private readonly AvaloniaEdit.TextEditor output = Ui.Editor(readOnly: true);
    private readonly CheckBox useJava;
    private readonly CheckBox ignoreCase = new() { Content = "Ignore case" };
    private readonly CheckBox multiline = new() { Content = "Multiline" };
    private readonly CheckBox dotAll = new() { Content = "Singleline (DOTALL)" };
    private readonly string? java = JavaRegexCheck.FindJava();
    private CancellationTokenSource? running;

    internal string ReportText => output.Text;

    public JavaRegexDialog(string regex, string message, bool ignoreCaseFlag = false, bool multilineFlag = false, bool dotAllFlag = false)
    {
        Ui.Setup(this, "Java regex check", 980, 720);
        pattern = Ui.RegexEditor(regex);
        samples = Ui.Editor(message);
        Ui.Tip(samples, "One event per line. Each line is matched as a whole event, as the connector does.");
        ignoreCase.IsChecked = ignoreCaseFlag;
        multiline.IsChecked = multilineFlag;
        dotAll.IsChecked = dotAllFlag;
        useJava = new CheckBox
        {
            // A TextBlock, not a string: Avalonia reads "_" in string content as an access-key marker (JAVA_HOME).
            Content = new TextBlock { Text = java is null ? "Java runtime: not found (set JAVA_HOME or add java to PATH)" : "Also run java.util.regex with " + java },
            IsChecked = false,
            IsEnabled = java is not null
        };
        Ui.Tip(useJava, "Runs a small Java program (source-file mode, Java 11 or later) on this computer. Nothing is sent anywhere.");
        var run = Ui.AsyncButton("Run check", RunAsync, "Scan the pattern for engine differences and compare whole-event matches.");
        Content = new Border
        {
            Padding = new Thickness(18),
            Child = Ui.Rows("Auto,80,Auto,*,Auto,2*,Auto",
                Ui.Label("The connector runs regexes with java.util.regex; this application previews them with .NET. " +
                    "This check lists constructs that only one engine accepts or that behave differently, and compares matches on your samples."),
                Ui.Columns("Auto,*", Ui.Label("Regex"), pattern),
                Ui.Bar(ignoreCase, multiline, dotAll, useJava),
                Ui.Rows("Auto,*", Ui.Label("Samples (one event per line)"), samples),
                Ui.Label("Result"),
                output,
                Ui.Bar(run, Ui.Button("Close", () => Close()), Ui.Help(this, "java-regex")))
        };
        Ui.HelpKey(this, "java-regex");
        Opened += async (_, _) => await RunAsync();
        Closed += (_, _) => running?.Cancel();
    }

    internal async Task RunAsync()
    {
        running?.Cancel();
        var cancellation = running = new CancellationTokenSource();
        string regex = pattern.Text ?? "";
        string[] lines = (samples.Text ?? "").Replace("\r\n", "\n").Split('\n').Where(l => l.Length > 0).ToArray();
        bool i = ignoreCase.IsChecked == true, m = multiline.IsChecked == true, s = dotAll.IsChecked == true;
        string? javaPath = useJava.IsChecked == true ? java : null;
        output.Text = javaPath is null ? "Checking…" : "Checking… (starting Java can take a few seconds)";
        try
        {
            var report = await Task.Run(() => JavaRegexCheck.Compare(regex, lines, i, m, s, javaPath, cancellation.Token), cancellation.Token);
            if (!cancellation.IsCancellationRequested)
                output.Text = JavaRegexCheck.Describe(report);
        }
        catch (OperationCanceledException) { }
    }
}
