using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit;
using ParserCore;

namespace ParserDesigner.CrossPlatform;

/// <summary>Tests logs, JSON, CSV/delimited, key-value, XML, or database sample rows against an immutable parser snapshot.</summary>
internal sealed class BatchWindow : Window
{
    private sealed record MappingSummary(bool Complete, bool Categorized, string Summary);
    private sealed record LogRow(int Index, int Line, string Text, ParserResult? Result, string Mapping = "")
    {
        public override string ToString() => $"{Line} · {State(Result)} · {Result?.MessageId} · {Result?.Route} · {Mapping}\n{Text[..Math.Min(150, Text.Length)]}";
    }
    private readonly ListBox list = new(), captures = new();
    private readonly ComboBox filter = new() { ItemsSource = new[] { "All logs", "Matches", "Problems", "Untested", "Incomplete event processing", "No category values" }, SelectedIndex = 0, MinWidth = 130 };
    private readonly ComboBox encoding = new() { ItemsSource = new[] { "UTF-8", "Latin-1" }, SelectedIndex = 0 };
    private readonly TextBlock summary = Ui.Label("Open a log, CSV, JSON, XML, or sample-row file. Line-oriented formats test one line per event; JSON/XML/Database split records automatically.");
    private readonly TextBlock hints = new()
    {
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false,
        Margin = new Thickness(0, 4, 0, 0)
    };
    private readonly TextEditor message = Ui.Editor(readOnly: true), description = Ui.Editor(readOnly: true);
    private readonly CaptureHighlighter painter;
    private readonly SemaphoreSlim batchWorker = new(1), detailWorker = new(1);
    private IReadOnlyList<LogEntry> logs = [];
    private ParserResult?[] results = [];
    private MappingSummary?[] mappingResults = [];
    private readonly string? dependencyRoot;
    private readonly string? fileName;
    private string parserFamily = "Regex";
    private ParserEvaluator? evaluator;
    private JsonParserEvaluator? jsonEvaluator;
    private DelimitedParserEvaluator? delimitedEvaluator;
    private KeyValueParserEvaluator? keyValueEvaluator;
    private XmlParserEvaluator? xmlEvaluator;
    private DatabaseParserEvaluator? databaseEvaluator;
    private EventPipelineSession pipelineSession;
    private CancellationTokenSource? runCancellation, detailCancellation;
    private int runVersion, detailVersion;
    private bool closed, refreshing;
    private BatchHighlighting? selectedHighlighting;
    public string ConfigurationSource
    {
        get; private set;
    }

    public BatchWindow(string source, string? dependencyRoot = null, string? fileName = null)
    {
        ConfigurationSource = source;
        this.dependencyRoot = dependencyRoot;
        this.fileName = fileName;
        CompileSnapshot(source, out parserFamily, out evaluator, out jsonEvaluator, out delimitedEvaluator,
            out keyValueEvaluator, out xmlEvaluator, out databaseEvaluator, out pipelineSession);
        Ui.Setup(this, "Log workbench · Cross-platform", 1300, 860);
        painter = CaptureHighlighter.Attach(message);
        Appearance.Use(hints, TextBlock.ForegroundProperty, Appearance.WarningText);
        Ui.Tip(encoding, "Encoding used the next time a log file is opened. BOMs are recognized.");
        Ui.Tip(filter, "Filter by parser result; arrows navigate only visible logs.");
        Ui.Tip(list, "Original line/record number, result, message ID and selected route. Select an entry for capture details.");
        string HelpTopic() => parserFamily switch
        {
            "JSON" => "json",
            "Delimited" or "Key-value" or "XML" or "Database" => "parser-formats",
            _ => "batch"
        };
        var tools = Ui.Bar(Ui.AsyncButton("Open logs…", () => Ui.Guard(this, OpenAsync)), encoding,
            Ui.AsyncButton("Test all", () => Ui.Guard(this, RunAsync)), Ui.Button("Stop", () => runCancellation?.Cancel()),
            Ui.Button("Previous log", () => Move(-1)), Ui.Button("Next log", () => Move(1)), filter,
            Ui.AsyncButton("Edit submessage…", () => Ui.Guard(this, EditSubmessageAsync)),
            Ui.AsyncButton("Edit parser…", () => Ui.Guard(this, EditParserAsync)), Ui.Help(this, HelpTopic));
        tools.Children.Insert(tools.Children.Count - 1, Ui.AsyncButton("Event preview / tests…", () => Ui.Guard(this,
            () => new EventPreviewDialog(ConfigurationSource, (list.SelectedItem as LogRow)?.Text ?? "", dependencyRoot, fileName).ShowDialog(this))));
        tools.Children.Insert(tools.Children.Count - 1, Ui.AsyncButton("Category maps…", () => Ui.Guard(this, async () =>
        {
            if (dependencyRoot is null)
                throw new FormatException("Save the parser in the main window and reopen the log workbench first.");
            string? updated = await new CategoryMapDialog(ConfigurationSource, dependencyRoot).ShowDialog<string?>(this);
            if (updated is not null)
                await ApplyAsync(updated);
        })));
        Content = new Border
        {
            Padding = new Thickness(18),
            Child = Ui.Rows("Auto,Auto,Auto,*,Auto", tools, summary, hints,
            Ui.Columns("*,*", list, Ui.Rows("Auto,2*,*,*", Ui.Label("LOG DETAIL · Green: passed · Red: failed stage / route · Orange: partial / uncertain\nSelect a capture to highlight it in blue."), message, captures, description)),
            Ui.Label("Edits return to the main configuration when this window closes. Use Save there to write to disk."))
        };
        filter.SelectionChanged += (_, _) => Refresh();
        list.SelectionChanged += async (_, _) => { if (!refreshing) await Ui.Guard(this, DetailAsync); };
        captures.SelectionChanged += (_, _) => Paint(captures.SelectedItem is CaptureItem item ? item.Capture : null);
        Closed += (_, _) => { closed = true; runVersion++; detailVersion++; runCancellation?.Cancel(); detailCancellation?.Cancel(); };
        Ui.HelpKey(this, HelpTopic);
    }

    private void CompileSnapshot(string source, out string family, out ParserEvaluator? regexEval,
        out JsonParserEvaluator? jsonEval, out DelimitedParserEvaluator? delimEval,
        out KeyValueParserEvaluator? kvEval, out XmlParserEvaluator? xmlEval,
        out DatabaseParserEvaluator? dbEval, out EventPipelineSession session)
    {
        family = ParserInspection.Inspect(source, fileName).Family;
        regexEval = null;
        jsonEval = null;
        delimEval = null;
        kvEval = null;
        xmlEval = null;
        dbEval = null;
        switch (family)
        {
            case "JSON":
                jsonEval = new JsonParserEvaluator(source);
                session = new EventPipelineSession(source, dependencyRoot, fileName);
                break;
            case "Delimited":
                delimEval = new DelimitedParserEvaluator(source);
                session = new EventPipelineSession(source, dependencyRoot, fileName);
                break;
            case "Key-value":
                kvEval = new KeyValueParserEvaluator(source);
                session = new EventPipelineSession(source, dependencyRoot, fileName);
                break;
            case "XML":
                xmlEval = new XmlParserEvaluator(source);
                session = new EventPipelineSession(source, dependencyRoot, fileName);
                break;
            case "Database":
                dbEval = new DatabaseParserEvaluator(source);
                session = new EventPipelineSession(source, dependencyRoot, fileName);
                break;
            default:
                regexEval = new ParserEvaluator(source);
                session = new EventPipelineSession(source, dependencyRoot, fileName, regexEval);
                break;
        }
    }

    internal static string State(ParserResult? result) => result?.State switch
    {
        ParseState.Matched => "Match",
        ParseState.MainMismatch => "Main pattern / format mismatch",
        ParseState.NoSubmessage => "No matching message ID / default",
        ParseState.SubmessageMismatch => "Submessage mismatch",
        ParseState.Error => "Error / timeout",
        _ => "Untested"
    };
    private async Task OpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Open sample data or log file",
            FileTypeFilter = [new("Log and structured files") { Patterns = ["*.log", "*.txt", "*.csv", "*.tsv", "*.json", "*.jsonl", "*.xml"] }, FilePickerFileTypes.All]
        });
        if (files.Count == 0)
            return;
        string file = files[0].TryGetLocalPath() ?? throw new IOException("Select a local file.");
        bool latin1 = encoding.SelectedIndex == 1;
        string family = parserFamily;
        string configSnapshot = ConfigurationSource;
        var loaded = await Task.Run(() =>
        {
            if (family is "JSON" or "XML" or "Database")
            {
                if (new FileInfo(file).Length > 32 * 1024 * 1024)
                    throw new FormatException("The preview file size limit is 32 MB.");
                string content = File.ReadAllText(file, latin1 ? System.Text.Encoding.Latin1 : new System.Text.UTF8Encoding(false, true));
                return family switch
                {
                    "JSON" => JsonParserEvaluator.SplitBatchEntries(content),
                    "XML" => XmlParserEvaluator.SplitBatchEntries(content),
                    _ => DatabaseParserEvaluator.SplitBatchEntries(content)
                };
            }
            return LogFile.ReadForParser(file, configSnapshot, latin1);
        });
        if (closed)
            return;
        Title = "Log workbench · " + files[0].Name;
        await LoadLogsAsync(loaded);
    }
    internal async Task LoadLogsAsync(IReadOnlyList<LogEntry> loaded)
    {
        runCancellation?.Cancel();
        detailCancellation?.Cancel();
        detailVersion++;
        logs = loaded;
        results = new ParserResult?[logs.Count];
        mappingResults = new MappingSummary?[logs.Count];
        await RunAsync();
    }
    internal async Task RunAsync()
    {
        runCancellation?.Cancel();
        runCancellation = new();
        var cancellation = runCancellation.Token;
        int version = ++runVersion;
        detailCancellation?.Cancel();
        detailVersion++;
        var snapshot = evaluator;
        var entries = logs;
        var output = new ParserResult?[entries.Count];
        var mapped = new MappingSummary?[entries.Count];
        string source = ConfigurationSource;
        string family = parserFamily;
        // Rebuild session so external CSV or parser processor edits on disk are picked up when retesting.
        var session = new EventPipelineSession(source, dependencyRoot, fileName, snapshot);
        var coverage = new ParserCoverage(session.TokenNames);
        hints.IsVisible = false;
        pipelineSession = session;
        mappingResults = mapped;
        results = output;
        Refresh();
        bool finished = false;
        try
        {
            await batchWorker.WaitAsync(cancellation);
            try
            {
                await Task.Run(() =>
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var (parseSummary, preview) = session.EvaluateWithSummary(entries[i].Text, cancellation);
                        output[i] = parseSummary;
                        coverage.Add(preview);
                        bool categorized = CategoryMap.Fields.Any(f => !string.IsNullOrEmpty(preview.Fields.GetValueOrDefault("event." + f)));
                        mapped[i] = new MappingSummary(preview.Complete, categorized, preview.Complete
                            ? categorized ? "Event processed · categorized" : "Event processed · no categories"
                            : "Event processing incomplete");
                        if (i % 100 == 0)
                        {
                            int completed = i + 1;
                            Dispatcher.UIThread.Post(() => { if (!closed && !finished && version == runVersion) summary.Text = $"Testing {completed:N0} / {entries.Count:N0} logs…"; });
                        }
                    }
                }, cancellation);
            }
            finally { batchWorker.Release(); }
        }
        catch (OperationCanceledException) { }
        finally
        {
            finished = true;
            if (!closed && version == runVersion)
            {
                int tested = output.Count(r => r is not null), matched = output.Count(r => r?.Success == true);
                summary.Text = $"{entries.Count:N0} logs · {matched:N0} {family} matches · {tested - matched:N0} {family} problems · {entries.Count - tested:N0} untested\n" +
                    $"{mapped.Count(r => r?.Complete == true):N0} complete event previews · {mapped.Count(r => r?.Categorized == true):N0} with category values";
                ShowHints(coverage);
                Refresh();
            }
        }
    }

    /// <summary>Parser quality hints over the whole run; the tooltip carries the complete lists.</summary>
    private void ShowHints(ParserCoverage coverage)
    {
        var lines = coverage.Hints();
        hints.Text = string.Join(Environment.NewLine, lines.Select(l => "Hint: " + l));
        hints.IsVisible = lines.Count > 0;
        var tip = new List<string>();
        var unfilled = coverage.UnfilledTokens;
        if (unfilled.Count > 0)
        {
            tip.Add("Tokens without a value:");
            tip.AddRange(unfilled);
        }
        var extra = coverage.AdditionalDataKeys;
        if (extra.Count > 0)
        {
            if (tip.Count > 0)
                tip.Add("");
            tip.Add("Additional data keys (events carrying them):");
            tip.AddRange(extra.Take(60).Select(k => $"{k.Key} ({k.Events:N0})"));
            if (extra.Count > 60)
                tip.Add($"… +{extra.Count - 60} more");
        }
        ToolTip.SetTip(hints, tip.Count == 0 ? null : string.Join(Environment.NewLine, tip));
    }

    private void Refresh()
    {
        if (closed)
            return;
        int previous = (list.SelectedItem as LogRow)?.Index ?? -1;
        var currentResults = results;
        var currentMapped = mappingResults;
        var visible = Enumerable.Range(0, logs.Count).Where(i => filter.SelectedIndex switch
        {
            1 => currentResults.ElementAtOrDefault(i)?.Success == true,
            2 => currentResults.ElementAtOrDefault(i) is { Success: false },
            3 => currentResults.ElementAtOrDefault(i) is null,
            4 => currentMapped.ElementAtOrDefault(i)?.Complete == false,
            5 => currentMapped.ElementAtOrDefault(i)?.Categorized == false,
            _ => true
        }).Select(i => new LogRow(i, logs[i].LineNumber, logs[i].Text, currentResults.ElementAtOrDefault(i), currentMapped.ElementAtOrDefault(i)?.Summary ?? "")).ToArray();
        refreshing = true;
        try
        {
            list.ItemsSource = visible;
            list.SelectedItem = visible.FirstOrDefault(r => r.Index == previous) ?? visible.FirstOrDefault();
        }
        finally { refreshing = false; }
        _ = Ui.Guard(this, DetailAsync);
    }
    private void Move(int delta)
    {
        if (list.ItemCount > 0)
            list.SelectedIndex = Math.Clamp(list.SelectedIndex + delta, 0, list.ItemCount - 1);
    }
    private async Task DetailAsync()
    {
        detailCancellation?.Cancel();
        detailCancellation = new();
        int version = ++detailVersion;
        var cancellation = detailCancellation.Token;
        selectedHighlighting = null;
        captures.ItemsSource = null;
        painter.Paint(message, []);
        if (list.SelectedItem is not LogRow row)
        {
            message.Text = "";
            description.Text = "No log selected.";
            return;
        }
        message.Text = row.Text;
        description.Text = "Evaluating selected log…";
        var regexSnapshot = evaluator;
        var jsonSnapshot = jsonEvaluator;
        var delimSnapshot = delimitedEvaluator;
        var kvSnapshot = keyValueEvaluator;
        var xmlSnapshot = xmlEvaluator;
        var dbSnapshot = databaseEvaluator;
        string family = parserFamily;
        var session = pipelineSession;
        string source = ConfigurationSource;
        try
        {
            await detailWorker.WaitAsync(cancellation);
            ParserResult detail;
            BatchHighlighting highlighting;
            EventPreview eventPreview;
            try
            {
                if (jsonSnapshot is not null)
                {
                    var jsonEval = await Task.Run(() => jsonSnapshot.Evaluate(row.Text, cancellation), cancellation);
                    eventPreview = await Task.Run(() => session.Evaluate(row.Text, cancellation), cancellation);
                    var firstEvent = jsonEval.Events.FirstOrDefault();
                    var jsonCaptures = firstEvent?.Tokens.Where(t => t.Found).Select(t =>
                        new ParserCapture("JSON", t.Name, Math.Max(0, t.ValueIndex), Math.Max(0, t.ValueLength), t.Value ?? "(null)")).ToArray() ?? [];
                    detail = new ParserResult(jsonEval.Success ? ParseState.Matched : ParseState.MainMismatch,
                        jsonEval.Success, "", firstEvent?.TriggerPath ?? jsonSnapshot.TriggerLocation,
                        jsonEval.Error ?? jsonEval.Status, jsonCaptures, []);
                    var spans = jsonEval.Success
                        ? jsonCaptures.Where(c => c.Length > 0).Select((c, idx) => new Highlight(c.Index, c.Length, idx)).ToArray()
                        : row.Text.Length > 0 ? [new Highlight(0, row.Text.Length, 0, Background: BatchHighlighting.Failed)] : Array.Empty<Highlight>();
                    highlighting = new BatchHighlighting(spans, jsonEval.Success
                        ? "Highlighted JSON values were extracted by token[n].location."
                        : "Red: JSON parsing or trigger.node.location failed.");
                }
                else if (delimSnapshot is not null || kvSnapshot is not null || xmlSnapshot is not null || dbSnapshot is not null)
                {
                    StructuredEvaluationResult structuredEval = await Task.Run(() =>
                        delimSnapshot is not null ? delimSnapshot.Evaluate(row.Text, cancellation)
                        : kvSnapshot is not null ? kvSnapshot.Evaluate(row.Text, cancellation)
                        : xmlSnapshot is not null ? xmlSnapshot.Evaluate(row.Text, cancellation)
                        : dbSnapshot!.Evaluate(row.Text, cancellation), cancellation);
                    eventPreview = await Task.Run(() => session.Evaluate(row.Text, cancellation), cancellation);
                    var firstEvent = structuredEval.Events.FirstOrDefault();
                    var structuredCaptures = firstEvent?.Tokens.Where(t => t.Found).Select(t =>
                        new ParserCapture(family, t.Name, Math.Max(0, t.ValueIndex), Math.Max(0, t.ValueLength), t.Value ?? "(null)")).ToArray() ?? [];
                    detail = new ParserResult(structuredEval.Success ? ParseState.Matched : ParseState.MainMismatch,
                        structuredEval.Success, "", firstEvent?.Route ?? family,
                        structuredEval.Error ?? structuredEval.Status, structuredCaptures, []);
                    var spans = structuredEval.Success
                        ? structuredCaptures.Where(c => c.Length > 0).Select((c, idx) => new Highlight(c.Index, c.Length, idx)).ToArray()
                        : row.Text.Length > 0 ? [new Highlight(0, row.Text.Length, 0, Background: BatchHighlighting.Failed)] : Array.Empty<Highlight>();
                    highlighting = new BatchHighlighting(spans, structuredEval.Success
                        ? $"Highlighted {family} values were extracted by configured tokens."
                        : $"Red: {family} parsing failed.");
                }
                else
                {
                    detail = await Task.Run(() => regexSnapshot!.Evaluate(row.Text, true, cancellation), cancellation);
                    highlighting = await Task.Run(() => BatchHighlighting.Analyze(source, row.Text, detail, cancellation), cancellation);
                    eventPreview = await Task.Run(() => session.Evaluate(row.Text, cancellation), cancellation);
                }
            }
            finally { detailWorker.Release(); }
            if (closed || version != detailVersion || cancellation.IsCancellationRequested)
                return;
            selectedHighlighting = highlighting;
            captures.ItemsSource = detail.Captures.Select(c => new CaptureItem(c)).ToArray();
            description.Text = $"Line {row.Line} · {State(detail)}\n{highlighting.Explanation}\n{detail.Description}\nMessage ID: {detail.MessageId}\nRoute: {detail.Route}\n" +
                string.Join("\n", detail.Attempts.Select(a => $"submessage[{a.Submessage}].pattern[{a.Pattern}]: {(a.Matched ? "MATCH" : "mismatch")}")) +
                $"\n\nEvent processing: {(eventPreview.Complete ? "complete local preview" : "INCOMPLETE")}\n" +
                string.Join("\n", eventPreview.Trace.Where(t => t.Stage.StartsWith("extraprocessor", StringComparison.Ordinal) || t.Stage == "Categorizer")
                    .Select(t => $"{t.Stage} · {t.Field} · {t.Status} · {t.After}")) +
                "\n" + string.Join("\n", CategoryMap.Fields.Select(f => $"event.{f}: {eventPreview.Fields.GetValueOrDefault("event." + f) ?? "(unset)"}")) +
                "\n" + string.Join("\n", eventPreview.Diagnostics) +
                "\nHighlight colors describe extraction/routing only. Category values and processing failures are shown above.";
            Paint();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!closed && version == detailVersion)
                description.Text = "Unable to evaluate selected log: " + ex.Message;
        }
    }
    private void Paint(ParserCapture? selected = null)
    {
        IEnumerable<Highlight> spans = selectedHighlighting?.Spans ?? [];
        if (selected is not null && selected.Length > 0)
            spans = spans.Append(new(selected.Index, selected.Length, 0, Selected: true));
        painter.Paint(message, spans);
        if (selected is not null && selected.Index >= 0 && selected.Index + selected.Length <= message.Document.TextLength)
        {
            message.Select(selected.Index, selected.Length);
            message.ScrollToLine(message.Document.GetLineByOffset(selected.Index).LineNumber);
        }
    }
    private async Task EditSubmessageAsync()
    {
        var row = list.SelectedItem as LogRow;
        string text = row?.Text ?? "";
        if (parserFamily == "JSON")
        {
            string? updatedJson = await new JsonTokensDialog(ConfigurationSource, text).ShowDialog<string?>(this);
            if (updatedJson is not null)
                await ApplyAsync(updatedJson);
            return;
        }
        if (parserFamily is "Delimited" or "Key-value" or "XML" or "Database")
        {
            string? updatedStructured = await new StructuredTokensDialog(parserFamily, ConfigurationSource, text).ShowDialog<string?>(this);
            if (updatedStructured is not null)
                await ApplyAsync(updatedStructured);
            return;
        }
        var snapshot = evaluator!;
        var detail = await Task.Run(() => snapshot.Evaluate(text));
        if (closed)
            return;
        string? updated = await new SubmessagesDialog(ConfigurationSource, text, detail.UsedSubmessage ?? detail.Attempts.FirstOrDefault()?.Submessage ?? -1,
            detail.UsedPattern ?? detail.Attempts.FirstOrDefault()?.Pattern ?? -1).ShowDialog<string?>(this);
        if (updated is not null)
            await ApplyAsync(updated);
    }
    private async Task EditParserAsync()
    {
        var editor = Ui.PropertiesEditor(ConfigurationSource);
        var dialog = new Window();
        Ui.Setup(dialog, "Edit parser and retest", 1000, 760);
        dialog.Content = new Border
        {
            Padding = new Thickness(18),
            Child = Ui.Rows("Auto,*,Auto",
            Ui.Label("Full .properties configuration. Apply validates the configuration for its parser family, then retests the file."), editor,
            Ui.Bar(Ui.AsyncButton("Apply and retest", () => Ui.Guard(dialog, () =>
            {
                CompileSnapshot(editor.Text, out _, out _, out _, out _, out _, out _, out _, out _);
                dialog.Close(editor.Text);
                return Task.CompletedTask;
            })),
                Ui.AsyncButton("Check configuration", () => Ui.Guard(dialog, async () =>
                {
                    string source = editor.Text;
                    var issues = await Task.Run(() => ConfigurationDiagnostics.Check(source, fileName));
                    if (dialog.IsVisible)
                        await Ui.Ask(dialog, "Configuration check", issues.Count == 0 ? "No issues found by the local checker." : string.Join("\n\n", issues), "Close");
                })),
                Ui.Button("Cancel", () => dialog.Close()), Ui.Help(dialog, "properties")))
        };
        Ui.HelpKey(dialog, "properties");
        string? updated = await dialog.ShowDialog<string?>(this);
        if (updated is not null)
            await ApplyAsync(updated);
    }
    internal async Task ApplyAsync(string source)
    {
        CompileSnapshot(source, out string family, out var validatedRegex, out var validatedJson,
            out var validatedDelim, out var validatedKv, out var validatedXml, out var validatedDb, out var session);
        parserFamily = family;
        evaluator = validatedRegex;
        jsonEvaluator = validatedJson;
        delimitedEvaluator = validatedDelim;
        keyValueEvaluator = validatedKv;
        xmlEvaluator = validatedXml;
        databaseEvaluator = validatedDb;
        pipelineSession = session;
        ConfigurationSource = source;
        await RunAsync();
    }
    private sealed record CaptureItem(ParserCapture Capture)
    {
        public override string ToString() => $"{Capture.Stage} · {Capture.Name} · @{Capture.Index} +{Capture.Length} · {Capture.Value}";
    }
}
