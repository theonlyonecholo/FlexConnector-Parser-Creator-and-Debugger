using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit;
using ParserCore;

namespace ParserDesigner.CrossPlatform;

/// <summary>Owns the native editing session. Background previews use immutable snapshots and revision guards.</summary>
internal sealed partial class MainWindow : Window
{
    /// <summary>Release version from csharp/Directory.Build.props, shown in the title bar.</summary>
    internal static readonly string AppVersion = typeof(MainWindow).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";
    internal const string Example = "# connector parser Regex Configuration File\nregex=status=(\\\\d+) message=(.*)\ntoken.count=2\ntoken[0].name=Status\ntoken[0].type=String\ntoken[1].name=Message\ntoken[1].type=String\nevent.deviceSeverity=Status\nevent.message=Message\nseverity.map.high.if.deviceSeverity=400..599\n";
    internal readonly TextEditor Source = Ui.PropertiesEditor(Example);
    internal readonly TextEditor Pattern = Ui.RegexEditor(@"status=(\d+) message=(.*)");
    internal readonly TextEditor Message = Ui.Editor("status=404 message=Resource missing");
    private readonly TextEditor report = Ui.Editor(readOnly: true);
    private readonly ListBox captures = new();
    private readonly TextBlock status = Ui.Label("Ready");
    private readonly TextBlock eventCounter = Ui.Label("");
    private readonly Button previousEventButton;
    private readonly Button nextEventButton;
    private readonly StackPanel eventNavigator;
    private int currentEvent;
    private bool scrollToEvent;
    private readonly TextBlock patternLabel = Ui.Label("REGEX · click inside a capturing group to locate its text");
    private readonly TextBlock elementsTabHeader = Ui.Label("Regex elements", 14);
    private readonly TextBlock capturesTabHeader = Ui.Label("Regex captures", 14);
    private readonly CheckBox automatic = new() { Content = "Automatic", IsChecked = true };
    private readonly CheckBox ignoreCase = new() { Content = "Ignore case" };
    private readonly CheckBox multiline = new() { Content = "Multiline" };
    private readonly CheckBox singleline = new() { Content = "Singleline" };
    private readonly CheckBox entire = new() { Content = "Entire message" };
    private readonly CheckBox trim = new() { Content = "Trim spaces/tabs" };
    private readonly NumericUpDown timeout = new() { Minimum = 10, Maximum = 2000, Value = 250, Increment = 50, Width = 150 };
    private readonly Button submessagesButton;
    private readonly Button presetsButton;
    private readonly Button groupButton;
    private readonly Button javaCheckButton;
    private readonly Button writePatternButton;
    private readonly Button loadPatternButton;
    private readonly CaptureHighlighter painter;
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly SemaphoreSlim worker = new(1);
    private CancellationTokenSource? previewCancellation;
    private int revision;
    private bool closing, allowClose, checkingClose, loading;
    private string savedSource = Example, savedPattern = @"status=(\d+) message=(.*)";
    private string? path;
    private DebugResult? result;
    private JsonEvaluationResult? jsonResult;
    private IReadOnlyList<JsonLeaf> jsonLeaves = [];
    private StructuredEvaluationResult? structuredResult;
    private IReadOnlyList<StructuredLeaf> structuredLeaves = [];
    private IReadOnlyList<RegexGroupRegion> groups = [];
    private readonly TabControl tabs;
    private readonly ListBox elements = new();
    private IReadOnlyList<RegexElement> elementResults = [];
    private ElementDebugResult? elementPreview;
    private bool selectingElement;
    internal bool IsDirty => Source.Text != savedSource || Pattern.Text != savedPattern;
    // A pasted parser with plain absolute paths fits JSON and XML; an XML sample in Message decides (see SampleFamilyHint).
    private string? InspectionName => ParserInspection.SampleFamilyHint(Source.Text, path, Message.Text) ?? path;
    internal string ParserFamily
    {
        get
        {
            try
            {
                return ParserInspection.Inspect(Source.Text, InspectionName).Family;
            }
            catch (FormatException) { return "Unknown"; }
        }
    }
    internal bool IsJsonMode => ParserFamily == "JSON";
    private static bool IsStructuredFamily(string family) => family is "Delimited" or "Key-value" or "XML" or "Database";

    public MainWindow()
    {
        Ui.Setup(this, "Connector Parser Studio · New parser · " + AppVersion, 1240, 820);
        MinWidth = 880;
        MinHeight = 760;
        painter = CaptureHighlighter.Attach(Message);
        var subtitle = new TextBlock { Text = "connector · Cross-platform workbench", FontSize = 12 };
        Appearance.Use(subtitle, TextBlock.ForegroundProperty, Appearance.HeaderSubtle);
        themeChoice.SelectedIndex = (int)Appearance.Current.Theme;
        densityChoice.SelectedIndex = (int)Appearance.Current.Density;
        themeChoice.SelectionChanged += (_, _) => ChangeAppearance();
        densityChoice.SelectionChanged += (_, _) => ChangeAppearance();
        Ui.Tip(themeChoice, "Color theme. System follows the operating system's light or dark setting. Saved for this user.");
        Ui.Tip(densityChoice, "Control spacing. Compact fits more on small or scaled displays. Saved for this user.");
        Avalonia.Automation.AutomationProperties.SetName(themeChoice, "Theme");
        Avalonia.Automation.AutomationProperties.SetName(densityChoice, "Density");
        var appearance = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children = { themeChoice, densityChoice }
        };
        var header = new Border
        {
            Padding = new Thickness(16, 8),
            Child = Ui.Columns("*,Auto", Ui.Stack(new TextBlock { Text = "PARSER STUDIO", FontSize = 19, Foreground = Brushes.White }, subtitle), appearance)
        };
        Appearance.Use(header, Border.BackgroundProperty, Appearance.HeaderBackground);
        Button Command(string name, Func<Task> action, string hint) => Ui.AsyncButton(name, () => Ui.Guard(this, action), hint);
        string HelpTopicForMode() => ParserFamily switch
        {
            "JSON" => "json",
            "Delimited" or "Key-value" or "XML" or "Database" => "parser-formats",
            _ => "start"
        };
        submessagesButton = Command("Submessages…", EditSubmessagesAsync, "Edit message IDs, ordered body patterns and mappings (regex parsers).");
        // Commands are grouped by task: files, parser definition, and testing, in one wrapping row.
        var toolbar = Ui.Bar([
            .. Ui.Group("File", false,
                Command("New…", NewParserAsync, "Start a new parser from a template (Regex, JSON, Delimited, Key-value, XML, or Database)."),
                Command("Open…", OpenAsync, "Open a .properties parser (Regex, JSON, Delimited, Key-value, XML, or Database)."),
                Command("Save", () => SaveAsync(false), "Save configuration and optionally synchronize the working pattern/setting. Ctrl+S."),
                Command("Save as…", () => SaveAsync(true), "Save the parser to another file."),
                Command("Load message…", LoadMessageAsync, "Load a sample log, JSON, CSV, or XML file into Message.")),
            .. Ui.Group("Parser", true,
                Command("Tokens…", EditTokensAsync, "Configure named tokens and formats for the active parser family."),
                submessagesButton,
                Command("Event mapping…", EditMappingAsync, "Assign tokens, constants or expressions to event fields and additionaldata entries."),
                Command("Category maps…", EditCategoryMapsAsync, "Create CSV category maps and edit the persistent category dictionary."),
                Command("Severity / processors…", EditAdvancedAsync, "Normalize severity and configure downstream parsers (regex, JSON, delimited, key-value, XML, CSV maps, NT subparser).")),
            .. Ui.Group("Testing", true,
                Command("Event preview / tests…", () => new EventPreviewDialog(Source.Text, Message.Text,
                    path is null ? null : Path.GetDirectoryName(path), InspectionName).ShowDialog(this),
                    "Inspect configuration compatibility, final event fields, schema checks, downstream processors and expected-field tests."),
                Command("Test log file…", OpenBatchAsync, "Batch-test logs, JSON/NDJSON, CSV, XML, or database sample rows and inspect routes.")),
            Ui.Help(this, HelpTopicForMode)]);
        previousEventButton = Command("Previous event", () => MoveEventAsync(-1), "Show tokens and highlights for the previous event loaded in Message.");
        nextEventButton = Command("Next event", () => MoveEventAsync(1), "Show tokens and highlights for the next event loaded in Message.");
        eventNavigator = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            IsVisible = false,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children = { previousEventButton, eventCounter, nextEventButton }
        };
        eventCounter.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        status.TextWrapping = TextWrapping.Wrap;
        status.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        var statusRow = Ui.Columns("*,Auto", status, eventNavigator);
        var options = Ui.Bar(automatic, ignoreCase, multiline, singleline, entire, trim, Ui.Columns("Auto,Auto", Ui.Label("Timeout (ms)"), timeout));
        foreach (var check in new[] { automatic, ignoreCase, multiline, singleline, entire, trim })
        {
            check.Margin = new Thickness(0, 0, 16, 0);
            check.IsCheckedChanged += (_, _) => Invalidate();
        }
        timeout.ValueChanged += (_, _) => Invalidate();
        Ui.Tip(automatic, "Refresh after a typing pause. Turn off to run with F5 only.");
        Ui.Tip(ignoreCase, "Preview flag i; ignores letter case. Not saved to the parser.");
        Ui.Tip(multiline, "Preview flag m changes ^ and $ boundaries; it does not assemble multiline log events.");
        Ui.Tip(singleline, "Preview flag s makes the dot match newlines.");
        Ui.Tip(entire, "Require a whole-input match. File testing always uses whole-event matching.");
        Ui.Tip(trim, "Trim spaces/tabs at both ends for preview; keep original capture positions.");
        Ui.Tip(timeout, "Time limit for each regex operation, from 10 to 2000 milliseconds.");
        Ui.Tip(Pattern, "Working regex, JSON/XML trigger location, delimiter, key-value delimiters, or database SQL query.");
        Ui.Tip(Source, "Java properties syntax. Backslashes are doubled here. Changes remain in memory until Save.");
        Ui.Tip(Message, "Paste a sample log, JSON, CSV, key-value, XML, or database sample row. Extracted tokens are highlighted.");
        Ui.Tip(captures, "Extracted captures or structured tokens. Click to highlight in Message.");
        presetsButton = Command("Regex presets…", () => RegexEditorActions.PresetsAsync(this, Pattern), "Manage saved regex presets and replace matching selected text.");
        groupButton = Command("Group selection", () => { RegexEditorActions.Group(Pattern); return Task.CompletedTask; }, "Wrap selected regex text in a capturing group. This changes group numbering; review tokens.");
        javaCheckButton = Command("Java regex check…", () => new JavaRegexDialog(Pattern.Text, Message.Text,
            ignoreCase.IsChecked == true, multiline.IsChecked == true, singleline.IsChecked == true).ShowDialog(this),
            "Compare the regex in java.util.regex (connector) and .NET (this preview) for the events in Message.");
        writePatternButton = Command("Write regex to configuration", () => { WritePattern(); return Task.CompletedTask; }, "Write the working pattern/trigger/delimiter/query into configuration.");
        loadPatternButton = Command("Load regex from configuration", ReadPatternAsync, "Load regex, trigger location, delimiter, or query from configuration into the working field.");
        var actions = Ui.Bar(Command("Test / Debug (F5)", () => AnalyzeAsync(true), "Inspect regex elements/captures or structured token extractions from the current Message."),
            presetsButton,
            groupButton,
            javaCheckButton,
            Ui.Button("Previous element", () => MoveElement(-1)), Ui.Button("Next element", () => MoveElement(1)),
            Ui.Button("Stop", Stop, "Cancel the preview; a running regex is bounded by its timeout."),
            writePatternButton,
            loadPatternButton, Command("Check configuration", CheckConfigurationAsync, "Show suggested fixes in Diagnostics."));
        tabs = new TabControl
        {
            ItemsSource = new[]
            {
                new TabItem { Header = Ui.Label("Configuration .properties", 14), Content = Source },
                new TabItem { Header = elementsTabHeader, Content = elements },
                new TabItem { Header = capturesTabHeader, Content = Ui.Rows("Auto,*", Ui.Bar(Ui.Button("Previous capture", () => MoveCapture(-1)), Ui.Button("Next capture", () => MoveCapture(1))), captures) },
                new TabItem { Header = Ui.Label("Diagnostics", 14), Content = report }
            }
        };
        var editors = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(new GridLength(76, GridUnitType.Pixel)) { MinHeight = 48 },
                new RowDefinition(new GridLength(6, GridUnitType.Pixel)),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(new GridLength(56, GridUnitType.Pixel)) { MinHeight = 36 },
                new RowDefinition(new GridLength(6, GridUnitType.Pixel)),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star) { MinHeight = 100 }
            }
        };
        static GridSplitter MakeSplitter()
        {
            var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Height = 6, Margin = new Thickness(0, 2) };
            Appearance.Use(splitter, GridSplitter.BackgroundProperty, Appearance.Splitter);
            return splitter;
        }
        Control[] editorRows =
        [
            Ui.Label("MESSAGE · token colors follow capture groups or structured field locations"),
            Message,
            MakeSplitter(),
            patternLabel,
            Pattern,
            MakeSplitter(),
            options,
            actions,
            statusRow,
            tabs
        ];
        for (int i = 0; i < editorRows.Length; i++)
        {
            Grid.SetRow(editorRows[i], i);
            editors.Children.Add(editorRows[i]);
        }
        Content = Ui.Rows("Auto,Auto,*", header, new Border { Padding = new Thickness(16, 0), Child = toolbar },
            new Border { Padding = new Thickness(16, 0, 16, 16), Child = Ui.Card(editors) });
        Source.TextChanged += (_, _) => { UpdateModeUi(); UpdateTitle(); Invalidate(); };
        Source.TextArea.Caret.PositionChanged += (_, _) => HighlightPropertyInMessage();
        Pattern.TextChanged += (_, _) => { UpdateTitle(); Invalidate(); };
        Message.TextChanged += (_, _) => { currentEvent = 0; Invalidate(); };
        Pattern.TextArea.Caret.PositionChanged += (_, _) => HighlightGroup();
        elements.SelectionChanged += (_, _) => SelectElement();
        captures.SelectionChanged += (_, _) =>
        {
            if (captures.SelectedItem is CaptureItem item)
                Paint(item.Row);
            else if (captures.SelectedItem is JsonCaptureItem jsonItem)
                PaintJson(jsonItem.Token);
            else if (captures.SelectedItem is StructuredCaptureItem structuredItem)
                PaintStructured(structuredItem.Token);
        };
        debounce.Tick += async (_, _) => { debounce.Stop(); await AnalyzeAsync(); };
        Opened += async (_, _) => await AnalyzeAsync();
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.F5)
            {
                e.Handled = true;
                await AnalyzeAsync(true);
            }
            if (e.Key == Key.S && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
            {
                e.Handled = true;
                await Ui.Guard(this, () => SaveAsync(false));
            }
        };
        Ui.HelpKey(this, HelpTopicForMode);
        Closing += async (_, e) =>
        {
            if (allowClose || !IsDirty)
                return;
            e.Cancel = true;
            if (checkingClose)
                return;
            checkingClose = true;
            try
            {
                if (await ConfirmDiscardAsync())
                {
                    allowClose = true;
                    Close();
                }
            }
            finally { checkingClose = false; }
        };
        Closed += (_, _) => { closing = true; debounce.Stop(); previewCancellation?.Cancel(); };
    }

    private void UpdateModeUi()
    {
        string family = ParserFamily;
        bool isRegex = family is "Regex" or "Unknown";
        var colorizer = Pattern.TextArea.TextView.LineTransformers.OfType<SyntaxColorizer>().Single();
        if (colorizer.Enabled != isRegex)
        {
            colorizer.Enabled = isRegex;
            Pattern.TextArea.TextView.Redraw();
        }
        patternLabel.Text = family switch
        {
            "JSON" => "JSON TRIGGER LOCATION · e.g. / or /records · inspect JSON tokens in Captures and leaf paths in Elements",
            "Delimited" => @"DELIMITED SEPARATOR · e.g. , | ; or \t · inspect columns in Elements and tokens in Captures",
            "Key-value" => "KEY-VALUE DELIMITERS · key.delimiter (or key.delimiter | key.value.delimiter, e.g. && | =)",
            "XML" => "XML EVENT LOCATION · XPath (trigger.node.location, e.g. /Events/Event) or dotted node path (unique.element.path, e.g. root.children(Event))",
            "Database" => "DATABASE SQL QUERY · simulated offline against JSON / CSV / key=value sample rows in Message",
            _ => "REGEX · click inside a capturing group to locate its text"
        };
        elementsTabHeader.Text = family switch
        {
            "JSON" => "JSON fields",
            "Delimited" => "Delimited columns",
            "Key-value" => "Key-value pairs",
            "XML" => "XML fields",
            "Database" => "Database columns",
            _ => "Regex elements"
        };
        capturesTabHeader.Text = isRegex ? "Regex captures" : $"{family} tokens";
        string writeLabel = isRegex ? "Write regex to configuration" : "Write setting to configuration";
        string loadLabel = isRegex ? "Load regex from configuration" : "Load setting from configuration";
        if (!Equals(writePatternButton.Content, writeLabel))
        {
            writePatternButton.Content = writeLabel;
            Avalonia.Automation.AutomationProperties.SetName(writePatternButton, writeLabel);
        }
        if (!Equals(loadPatternButton.Content, loadLabel))
        {
            loadPatternButton.Content = loadLabel;
            Avalonia.Automation.AutomationProperties.SetName(loadPatternButton, loadLabel);
        }
        ignoreCase.IsEnabled = isRegex;
        multiline.IsEnabled = isRegex;
        singleline.IsEnabled = isRegex;
        entire.IsEnabled = isRegex;
        trim.IsEnabled = isRegex;
        timeout.IsEnabled = isRegex;
        presetsButton.IsEnabled = isRegex;
        javaCheckButton.IsEnabled = isRegex;
        groupButton.IsEnabled = isRegex;
        submessagesButton.IsEnabled = isRegex;
    }

    private static string ReadWorkingPatternFromDoc(PropertiesDocument doc, string family) => family switch
    {
        "JSON" => JsonParserEvaluator.NormalizePath(doc.Get("trigger.node.location")),
        "Delimited" => (doc.Get("delimiter") is { Length: > 0 } d ? d : doc.Get("delimited.delimiter") is { Length: > 0 } d2 ? d2 : ",") switch
        {
            "\t" => @"\t",
            var other => other
        },
        "Key-value" => FormatKeyValueWorkingPattern(doc),
        "XML" => XmlParserEvaluator.ReadTrigger(doc),
        "Database" => doc.Get("query"),
        _ => doc.Get("regex")
    };

    private static string FormatKeyValueWorkingPattern(PropertiesDocument doc)
    {
        string kd = doc.Get("key.delimiter") is { Length: > 0 } k ? k : " ";
        if (kd == "\t")
            kd = @"\t";
        string kvd = doc.Get("key.value.delimiter") is { Length: > 0 } kv ? kv : "=";
        return kvd == "=" ? kd : $"{kd} | {kvd}";
    }

    private static void WriteWorkingPatternToDoc(PropertiesDocument doc, string family, string pattern)
    {
        switch (family)
        {
            case "JSON":
                doc.Set("trigger.node.location", JsonParserEvaluator.NormalizePath(pattern));
                break;
            case "Delimited":
                string d = pattern == @"\t" ? "\t" : (pattern.Length == 0 ? "," : pattern);
                doc.Set("delimiter", d);
                break;
            case "Key-value":
                int pipe = pattern.IndexOf(" | ", StringComparison.Ordinal);
                if (pipe > 0)
                {
                    string kd = pattern[..pipe];
                    doc.Set("key.delimiter", kd == @"\t" ? "\t" : kd);
                    doc.Set("key.value.delimiter", pattern[(pipe + 3)..]);
                }
                else
                {
                    string kd = pattern == @"\t" ? "\t" : (pattern.Length == 0 ? " " : pattern);
                    doc.Set("key.delimiter", kd);
                }
                break;
            case "XML":
                XmlParserEvaluator.WriteTrigger(doc, pattern);
                break;
            case "Database":
                doc.Set("query", pattern.Trim());
                break;
            default:
                doc.Set("regex", pattern);
                break;
        }
    }

    private static bool IsPatternSynced(PropertiesDocument doc, string family, string workingPattern)
    {
        string configured = ReadWorkingPatternFromDoc(doc, family);
        return family == "JSON"
            ? JsonParserEvaluator.NormalizePath(configured) == JsonParserEvaluator.NormalizePath(workingPattern)
            : configured == workingPattern;
    }

    private static string SuggestedFileNameForFamily(string family) => family switch
    {
        "JSON" => "parser.jsonparser.properties",
        "Delimited" => "parser.sdkfilereader.properties",
        "Key-value" => "parser.sdkkeyvaluefilereader.properties",
        "XML" => "parser.xmlparser.properties",
        "Database" => "parser.sdkdatabase.properties",
        _ => "parser.sdkrfilereader.properties"
    };

    private void UpdateTitle() => Title = $"Connector Parser Studio · {Path.GetFileName(path) ?? "New parser"}{(IsDirty ? " *" : "")} · {AppVersion}";
    internal RegexOptions Options => (ignoreCase.IsChecked == true ? RegexOptions.IgnoreCase : RegexOptions.None)
        | (multiline.IsChecked == true ? RegexOptions.Multiline : RegexOptions.None)
        | (singleline.IsChecked == true ? RegexOptions.Singleline : RegexOptions.None);
    private void Invalidate()
    {
        revision++;
        previewCancellation?.Cancel();
        debounce.Stop();
        result = null;
        jsonResult = null;
        jsonLeaves = [];
        structuredResult = null;
        structuredLeaves = [];
        painter.Paint(Message, []);
        captures.ItemsSource = null;
        elementResults = [];
        elementPreview = null;
        elements.ItemsSource = null;
        if (loading || closing)
            return;
        status.Text = "Preview out of date. Press F5 to evaluate.";
        if (automatic.IsChecked == true)
            debounce.Start();
    }
    private void Stop()
    {
        revision++;
        debounce.Stop();
        previewCancellation?.Cancel();
        status.Text = "Evaluation stopped.";
    }
    private void SetStatus(string text, string tone = "neutral")
    {
        status.Text = text;
        statusTone?.Dispose();
        statusTone = Appearance.Track(status, TextBlock.ForegroundProperty, tone switch
        {
            "error" => Appearance.ErrorText,
            "warn" => Appearance.WarningText,
            "ok" => Appearance.OkText,
            _ => Appearance.NeutralText
        });
    }
    private IDisposable? statusTone;
    private readonly ComboBox themeChoice = new() { ItemsSource = new[] { "Light", "Dark", "System theme" }, MinWidth = 130 };
    private readonly ComboBox densityChoice = new() { ItemsSource = new[] { "Comfortable", "Compact" }, MinWidth = 130 };
    private void ChangeAppearance()
    {
        if (Application.Current is not { } app || themeChoice.SelectedIndex < 0 || densityChoice.SelectedIndex < 0)
            return;
        var settings = new AppearanceSettings((ThemeChoice)themeChoice.SelectedIndex, (DensityChoice)densityChoice.SelectedIndex);
        if (settings == Appearance.Current)
            return;
        if (Appearance.Change(app, settings) is { } problem)
            SetStatus(problem, "warn");
    }
    private async Task CheckConfigurationAsync()
    {
        debounce.Stop();
        previewCancellation?.Cancel();
        int current = ++revision;
        string source = Source.Text;
        string? inspectionName = InspectionName;
        var issues = await Task.Run(() => ConfigurationDiagnostics.Check(source, inspectionName));
        if (closing || current != revision || Source.Text != source)
            return;
        report.Text = issues.Count == 0 ? "No issues found by the local checker." : string.Join("\n\n", issues);
        tabs.SelectedIndex = 3;
        SetStatus(issues.Count == 0 ? "Configuration checked" : $"Configuration issues: {issues.Count}", issues.Count == 0 ? "ok" : "warn");
    }

    internal async Task AnalyzeAsync(bool switchTab = false)
    {
        debounce.Stop();
        previewCancellation?.Cancel();
        previewCancellation = new();
        var cancellation = previewCancellation.Token;
        int current = ++revision;
        string pattern = Pattern.Text, text = Message.Text, source = Source.Text;
        string? inspectionName = InspectionName;
        int eventIndex = currentEvent;
        var options = Options;
        bool full = entire.IsChecked == true, trimValue = trim.IsChecked == true;
        int timeoutMs = (int)(timeout.Value ?? 250);
        string family;
        try
        {
            family = ParserInspection.Inspect(source, inspectionName).Family;
        }
        catch (FormatException ex)
        {
            SetStatus("Invalid configuration. See Diagnostics.", "error");
            report.Text = ex.Message;
            if (switchTab)
                tabs.SelectedIndex = 3;
            return;
        }
        UpdateModeUi();
        SetStatus(family == "Regex" ? "Evaluating regex…" : $"Evaluating {family} parser…");
        try
        {
            await worker.WaitAsync(cancellation);
            if (family == "JSON")
            {
                JsonEvaluationResult evaluated;
                IReadOnlyList<JsonLeaf> leaves;
                IReadOnlyList<string> warnings;
                PropertiesDocument? doc = null;
                string configError = "";
                try
                {
                    (evaluated, leaves, warnings, doc, configError) = await Task.Run(() =>
                    {
                        PropertiesDocument? parsedDoc = null;
                        string err = "";
                        try
                        {
                            parsedDoc = new PropertiesDocument(source);
                            var draft = new PropertiesDocument(source);
                            draft.Set("trigger.node.location", JsonParserEvaluator.NormalizePath(pattern));
                            var evaluator = new JsonParserEvaluator(draft.Source);
                            var eval = evaluator.Evaluate(text, cancellation);
                            IReadOnlyList<JsonLeaf> foundLeaves;
                            try
                            {
                                foundLeaves = JsonParserEvaluator.InspectLeavesForEvent(text, pattern, eventIndex, cancellation);
                            }
                            catch (System.Text.Json.JsonException)
                            {
                                foundLeaves = [];
                            }
                            return (eval, foundLeaves, evaluator.Warnings, parsedDoc, err);
                        }
                        catch (FormatException ex)
                        {
                            err = ex.Message;
                            return (new JsonEvaluationResult(false, ex.Message, [], ex.Message), (IReadOnlyList<JsonLeaf>)[], (IReadOnlyList<string>)[], parsedDoc, err);
                        }
                    }, cancellation);
                }
                finally { worker.Release(); }
                if (closing || current != revision || cancellation.IsCancellationRequested)
                    return;
                jsonResult = evaluated;
                jsonLeaves = leaves;
                structuredResult = null;
                structuredLeaves = [];
                result = null;
                elementResults = [];
                elementPreview = null;
                selectingElement = true;
                try
                {
                    elements.ItemsSource = leaves.Select(l => $"{l.Path} ({l.SuggestedType}) → {(l.Value.Length > 100 ? l.Value[..100] + "…" : l.Value)}").ToArray();
                }
                finally { selectingElement = false; }
                if (currentEvent >= evaluated.Events.Count)
                    currentEvent = Math.Max(0, evaluated.Events.Count - 1);
                var firstEvent = CurrentJsonEvent;
                captures.ItemsSource = firstEvent?.Tokens.Select(t => new JsonCaptureItem(t)).ToArray() ?? [];
                UpdateEventNavigator(evaluated.Events.Count);
                string jsonStatus = evaluated.Events.Count > 1 && firstEvent is not null
                    ? $"Event {currentEvent + 1} of {evaluated.Events.Count} ({firstEvent.TriggerPath}) · {firstEvent.Tokens.Count(t => t.Found)}/{firstEvent.Tokens.Count} tokens extracted. Use Previous/Next event, or Test log file… to check all events at once."
                    : evaluated.Status;
                SetStatus(jsonStatus, !evaluated.Success || configError.Length > 0 ? "error" : warnings.Count > 0 ? "warn" : "ok");
                var diag = new StringBuilder("Mode: connector JSON parser preview.\n");
                if (configError.Length > 0)
                    diag.AppendLine(configError);
                foreach (string w in warnings)
                    diag.AppendLine("Warning: " + w);
                if (evaluated.Error is not null)
                    diag.AppendLine("JSON error: " + evaluated.Error);
                if (doc is not null)
                {
                    var inspection = ParserInspection.Inspect(source, inspectionName);
                    if (inspection.Diagnostics.Count > 0)
                        diag.AppendLine(string.Join("\n", inspection.Diagnostics));
                    if (!IsPatternSynced(doc, family, pattern))
                        diag.AppendLine("The working trigger.node.location differs from the configuration. Synchronize before file testing.");
                    string sevToken = doc.Get("event.deviceSeverity");
                    var sevMatch = firstEvent?.Tokens.LastOrDefault(t => t.Found && t.Name == sevToken && t.Value is not null);
                    if (sevMatch is not null)
                        try
                        {
                            diag.AppendLine(AdvancedConfiguration.PreviewSeverity(doc, sevMatch.Value!));
                        }
                        catch (FormatException ex) { diag.AppendLine(ex.Message); }
                }
                diag.AppendLine($"Discovered JSON leaf paths under {JsonParserEvaluator.NormalizePath(pattern)}: {leaves.Count}.");
                report.Text = diag.ToString();
                PaintJson();
                if (scrollToEvent && firstEvent?.Tokens.FirstOrDefault(t => t.Found && t.ValueIndex >= 0) is { } anchor)
                    ScrollMessageTo(anchor.ValueIndex, 0);
                scrollToEvent = false;
                if (switchTab && tabs.SelectedIndex == 0)
                    tabs.SelectedIndex = !evaluated.Success || configError.Length > 0 ? 3 : 2;
                return;
            }
            if (IsStructuredFamily(family))
            {
                StructuredEvaluationResult evaluated;
                IReadOnlyList<StructuredLeaf> leaves;
                PropertiesDocument? doc = null;
                string configError = "";
                try
                {
                    (evaluated, leaves, doc, configError) = await Task.Run(() =>
                    {
                        PropertiesDocument? parsedDoc = null;
                        string err = "";
                        try
                        {
                            parsedDoc = new PropertiesDocument(source);
                            var draft = new PropertiesDocument(source);
                            WriteWorkingPatternToDoc(draft, family, pattern);
                            StructuredEvaluationResult eval;
                            IReadOnlyList<StructuredLeaf> foundLeaves;
                            switch (family)
                            {
                                case "Delimited":
                                    var delimEval = new DelimitedParserEvaluator(draft.Source);
                                    eval = delimEval.Evaluate(text, cancellation);
                                    string quoteText = draft.Get("quote");
                                    char? q = quoteText.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : quoteText.Length > 0 ? quoteText[0] : '"';
                                    foundLeaves = DelimitedParserEvaluator.InspectLeaves(text, delimEval.Delimiter, q,
                                        draft.Get("trim.tokens").Equals("true", StringComparison.OrdinalIgnoreCase), cancellation);
                                    break;
                                case "Key-value":
                                    var kvEval = new KeyValueParserEvaluator(draft.Source);
                                    eval = kvEval.Evaluate(text, cancellation);
                                    foundLeaves = KeyValueParserEvaluator.InspectLeaves(text, kvEval.KeyDelimiter, kvEval.KeyValueDelimiter, cancellation);
                                    break;
                                case "XML":
                                    var xmlEval = new XmlParserEvaluator(draft.Source);
                                    eval = xmlEval.Evaluate(text, cancellation);
                                    try
                                    {
                                        foundLeaves = XmlParserEvaluator.InspectLeaves(text, xmlEval.TriggerLocation, cancellation);
                                    }
                                    catch (Exception)
                                    {
                                        foundLeaves = [];
                                    }
                                    break;
                                default:
                                    var dbEval = new DatabaseParserEvaluator(draft.Source);
                                    eval = dbEval.Evaluate(text, cancellation);
                                    foundLeaves = DatabaseParserEvaluator.InspectLeaves(text, dbEval.Query, cancellation);
                                    break;
                            }
                            return (eval, foundLeaves, parsedDoc, err);
                        }
                        catch (FormatException ex)
                        {
                            err = ex.Message;
                            return (new StructuredEvaluationResult(false, ex.Message, [], ex.Message), (IReadOnlyList<StructuredLeaf>)[], parsedDoc, err);
                        }
                    }, cancellation);
                }
                finally { worker.Release(); }
                if (closing || current != revision || cancellation.IsCancellationRequested)
                    return;
                structuredResult = evaluated;
                structuredLeaves = leaves;
                jsonResult = null;
                jsonLeaves = [];
                result = null;
                elementResults = [];
                elementPreview = null;
                selectingElement = true;
                try
                {
                    elements.ItemsSource = leaves.Select(l => $"{l.Selector} ({l.SuggestedType}) → {(l.Value.Length > 100 ? l.Value[..100] + "…" : l.Value)}").ToArray();
                }
                finally { selectingElement = false; }
                if (currentEvent >= evaluated.Events.Count)
                    currentEvent = Math.Max(0, evaluated.Events.Count - 1);
                var firstEvent = CurrentStructuredEvent;
                captures.ItemsSource = firstEvent?.Tokens.Select(t => new StructuredCaptureItem(t)).ToArray() ?? [];
                UpdateEventNavigator(evaluated.Events.Count);
                string structuredStatus = evaluated.Events.Count > 1 && firstEvent is not null
                    ? $"Event {currentEvent + 1} of {evaluated.Events.Count} · {firstEvent.Tokens.Count(t => t.Found)}/{firstEvent.Tokens.Count} tokens extracted. Use Previous/Next event, or Test log file… to check all events at once."
                    : evaluated.Status;
                SetStatus(structuredStatus, !evaluated.Success || configError.Length > 0 ? "error" : "ok");
                var diag = new StringBuilder($"Mode: connector {family} parser preview.\n");
                if (family == "Database")
                    diag.AppendLine("Offline simulation: sample rows from Message (JSON, CSV with header, or key=value) are evaluated without a JDBC connection.");
                if (configError.Length > 0)
                    diag.AppendLine(configError);
                if (evaluated.Error is not null)
                    diag.AppendLine($"{family} error: {evaluated.Error}");
                if (doc is not null)
                {
                    var inspection = ParserInspection.Inspect(source, inspectionName);
                    if (inspection.Diagnostics.Count > 0)
                        diag.AppendLine(string.Join("\n", inspection.Diagnostics));
                    if (!IsPatternSynced(doc, family, pattern))
                        diag.AppendLine("The working setting differs from the configuration. Synchronize before file testing.");
                    string sevToken = doc.Get("event.deviceSeverity");
                    var sevMatch = firstEvent?.Tokens.FirstOrDefault(t => t.Found && t.Name == sevToken && t.Value is not null);
                    if (sevMatch is not null)
                        try
                        {
                            diag.AppendLine(AdvancedConfiguration.PreviewSeverity(doc, sevMatch.Value!));
                        }
                        catch (FormatException ex) { diag.AppendLine(ex.Message); }
                }
                diag.AppendLine($"Discovered {family} fields/leaves: {leaves.Count}.");
                report.Text = diag.ToString();
                PaintStructured();
                if (switchTab && tabs.SelectedIndex == 0)
                    tabs.SelectedIndex = !evaluated.Success || configError.Length > 0 ? 3 : 2;
                return;
            }
            DebugResult analyzed;
            ElementDebugResult elementDebug;
            try
            {
                analyzed = await Task.Run(() => RegexDebugger.Analyze(pattern, text, options, full, trimValue, timeoutMs, cancellation), cancellation);
                elementDebug = await Task.Run(() => RegexElementDebugger.Analyze(pattern, text, options, full, trimValue, timeoutMs, cancellation), cancellation);
            }
            finally { worker.Release(); }
            if (closing || current != revision || cancellation.IsCancellationRequested)
                return;
            result = analyzed;
            UpdateEventNavigator(0);
            jsonResult = null;
            jsonLeaves = [];
            structuredResult = null;
            structuredLeaves = [];
            elementResults = elementDebug.Elements;
            elementPreview = elementDebug;
            selectingElement = true;
            try
            {
                elements.ItemsSource = elementResults.Select(e => $"[{e.Start}..{e.Start + e.Length})  {e.Expression}  → " + (e.Captures.Count == 0 ? "no capture" : string.Join(", ", e.Captures.Take(12).Select(c => $"text[{c.Index}..{c.Index + c.Length})")))).ToArray();
            }
            finally { selectingElement = false; }
            groups = RegexGroupMap.Build(pattern, options);
            PropertiesDocument? regexDoc = null;
            string diagnostics = "Engine: .NET, not Java. Debug shows captures, not backtracking. Positions are UTF-16 indices.\nPreview switches are not saved to the parser.\n";
            try
            {
                regexDoc = new(source);
            }
            catch (FormatException ex) { diagnostics += ex.Message + "\n"; }
            captures.ItemsSource = analyzed.Rows.Select(row => new CaptureItem(row, row.Group > 0 ? regexDoc?.Get($"token[{row.Group - 1}].name") ?? "" : "Entire match")).ToArray();
            SetStatus(elementDebug.IsPartial ? elementDebug.Summary : analyzed.Status + $" ({analyzed.Milliseconds:F1} ms)",
                analyzed.Error is not null ? "error" : analyzed.Matches.Count > 0 ? "ok" : "warn");
            if (analyzed.Error is not null)
                diagnostics += analyzed.Error + $"\nRegex error position: {analyzed.ErrorOffset}\n";
            if (regexDoc is not null)
            {
                diagnostics += string.Join("\n", ParserInspection.Inspect(source, inspectionName).Diagnostics) + "\n";
                if (regexDoc.Get("regex") != pattern)
                    diagnostics += "The working regex differs from the configuration. Synchronize before file testing.\n";
                int count = analyzed.Rows.Where(r => r.Match == 1 && r.Group > 0).Select(r => r.Group).Distinct().Count();
                if (analyzed.Matches.Count > 0 && regexDoc.Get("token.count") != count.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    diagnostics += "token.count differs from the number of capture groups.\n";
                var severity = analyzed.Rows.LastOrDefault(r => r.Match == 1 && r.Group > 0 && r.Success && regexDoc.Get($"token[{r.Group - 1}].name") == regexDoc.Get("event.deviceSeverity"));
                if (severity is not null)
                    try
                    {
                        diagnostics += AdvancedConfiguration.PreviewSeverity(regexDoc, severity.Value) + "\n";
                    }
                    catch (FormatException ex) { diagnostics += ex.Message + "\n"; }
            }
            report.Text = diagnostics + "\nElement debugger: " + elementDebug.Status;
            Paint();
            if (switchTab && tabs.SelectedIndex == 0)
                tabs.SelectedIndex = analyzed.Error is not null ? 3 : 2;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!closing && current == revision) { SetStatus(ex.Message, "error"); result = null; jsonResult = null; structuredResult = null; elementPreview = null; Paint(); if (switchTab && tabs.SelectedIndex == 0) tabs.SelectedIndex = 3; } }
    }
    private JsonEventResult? CurrentJsonEvent =>
        jsonResult is { Events.Count: > 0 } r ? r.Events[Math.Clamp(currentEvent, 0, r.Events.Count - 1)] : null;
    private StructuredEventResult? CurrentStructuredEvent =>
        structuredResult is { Events.Count: > 0 } r ? r.Events[Math.Clamp(currentEvent, 0, r.Events.Count - 1)] : null;
    private void UpdateEventNavigator(int count)
    {
        eventNavigator.IsVisible = count > 1;
        eventCounter.Text = count > 1 ? $"Event {currentEvent + 1} / {count}" : "";
        previousEventButton.IsEnabled = currentEvent > 0;
        nextEventButton.IsEnabled = currentEvent < count - 1;
    }
    private async Task MoveEventAsync(int direction)
    {
        int count = jsonResult?.Events.Count ?? structuredResult?.Events.Count ?? 0;
        if (count <= 1)
            return;
        int target = Math.Clamp(currentEvent + direction, 0, count - 1);
        if (target == currentEvent)
            return;
        currentEvent = target;
        scrollToEvent = true;
        await AnalyzeAsync();
    }
    private sealed record CaptureItem(DebugRow Row, string Token)
    {
        public override string ToString() => $"Match {Row.Match} · group {Row.Group} ({Token}) · capture {Row.Capture} · @{Row.Index} +{Row.Length} · {(Row.Success ? Row.Value.Length == 0 ? "(empty capture)" : Row.Value[..Math.Min(500, Row.Value.Length)] : "— no capture")}";
    }
    private sealed record JsonCaptureItem(JsonExtractedToken Token)
    {
        public override string ToString() => $"Token[{Token.Index}] · {Token.Name} ({Token.Location}) · {(Token.Found ? Token.Value is null ? "(null)" : Token.Value.Length == 0 ? "(empty)" : Token.Value[..Math.Min(500, Token.Value.Length)] : "— not found")}";
    }
    private sealed record StructuredCaptureItem(StructuredExtractedToken Token)
    {
        public override string ToString() => $"Token[{Token.Index}] · {Token.Name} ({Token.Selector}) · {(Token.Found ? Token.Value is null ? "(null)" : Token.Value.Length == 0 ? "(empty)" : Token.Value[..Math.Min(500, Token.Value.Length)] : "— not found")}";
    }
}
