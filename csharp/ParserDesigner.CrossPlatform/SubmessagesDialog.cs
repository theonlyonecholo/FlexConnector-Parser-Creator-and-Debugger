using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit;
using ParserCore;

namespace ParserDesigner.CrossPlatform;

/// <summary>Edits ordered submessage definitions while retaining unknown properties in the core model.</summary>
internal sealed class SubmessagesDialog : Window
{
    private sealed record Node(int Message, int? Pattern, string Label, string Detail = "", bool Collapsed = false)
    {
        public override string ToString() => Label;
    }
    // Definitions whose patterns are hidden in the sidebar. Search results always show matching patterns.
    private readonly HashSet<int> collapsed = [];
    internal const int AutoCollapsePatterns = 12;
    private readonly string source;
    private readonly SubmessageConfiguration model;
    private readonly ListBox nodes = new();
    private readonly TextBox search = Ui.Input("", "Search message IDs, regexes and mapping values. Original definition/pattern indices are retained.");
    private readonly TextEditor idPreview = Ui.Editor(readOnly: true);
    private readonly TextBlock idStatus = Ui.Label("MESSAGE ID INPUT · not tested");
    private readonly ComboBox body, idToken;
    private readonly TextBox messageId;
    private readonly CheckBox trim, fallback;
    private readonly Dictionary<string, TextEditor> fields = [];
    private readonly TextEditor sample, originalLog, result = Ui.Editor(readOnly: true);
    private readonly TextBlock bodyStatus = Ui.Label("SUBMESSAGE INPUT · press F5 to extract the configured token");
    private readonly CaptureHighlighter painter;
    private readonly SemaphoreSlim worker = new(1);
    private CancellationTokenSource? pending;
    private Node? selected;
    private bool loading, closed, opened;
    private int revision;
    private readonly ListBox captures = new(), elements = new();
    private readonly TextBlock selectionTitle = Ui.Label("Select a pattern", 16), previewStatus = Ui.Label("Test the draft to inspect this pattern.");
    private readonly TextBlock routeStatus = Ui.Label("Actual route: not tested");
    private readonly CheckBox automatic = new() { Content = "Automatic preview", IsChecked = true };
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly TabControl previewTabs;
    private DebugResult? captureResult;
    private IReadOnlyList<RegexGroupRegion> groupRegions = [];
    private IReadOnlyList<RegexElement> elementResults = [];
    private ElementDebugResult? elementPreview;
    private bool selectingElement;
    private sealed record CaptureItem(DebugRow Row, string Field)
    {
        public override string ToString() => $"Group {Row.Group} · {Field} · " + (Row.Success ? $"[{Row.Index}..{Row.Index + Row.Length}) · {Row.Value[..Math.Min(100, Row.Value.Length)].Replace("\n", "\\n").Replace("\r", "\\r")}" : "no capture");
    }

    public SubmessagesDialog(string source, string log, int selectedMessage = -1, int selectedPattern = -1)
    {
        this.source = source;
        model = SubmessageConfiguration.Load(source);
        search.PlaceholderText = "Search submessages…";
        Ui.Setup(this, "Submessages · pattern workbench", 1180, 760);
        MinWidth = 900;
        MinHeight = 620;
        string[] declaredTokens = EventMapping.Tokens(source).Keys.ToArray();
        ComboBox TokenPicker(string value, string hint)
        {
            // Retain an unknown configured value so opening the editor never silently replaces it.
            var picker = new ComboBox
            {
                ItemsSource = new[] { "" }.Concat(declaredTokens).Append(value).Distinct(StringComparer.Ordinal).ToArray(),
                SelectedItem = value,
                PlaceholderText = "Select a declared token…",
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
            };
            Ui.Tip(picker, hint);
            return picker;
        }
        body = TokenPicker(model.BodyToken, "Declared main token containing the body: submessage.token. An existing unknown value is retained until you select a valid token.");
        idToken = TokenPicker(model.IdToken, "Declared main token used for routing: submessage.messageid.token. Select the empty entry for no ID token.");
        trim = new()
        {
            Content = "Trim submessage",
            IsChecked = model.Trim
        };
        Ui.Tip(trim, "Trim spaces/tabs around the body before matching.");
        messageId = Ui.Input("", "Exact, case-sensitive value of the Message ID token, such as LOGIN. This is not a display name. For regex-only selection use a default definition with multiple patterns.");
        fallback = new()
        {
            Content = "Default for unknown IDs"
        };
        Ui.Tip(fallback, "Omit this definition's messageid property. For an unknown ID (or no ID token), try its patterns in order until the first match. A known ID with mismatching patterns does not fall back. An empty messageid property is not the same as omitting it.");
        Ui.Tip(automatic, "Refresh routing and highlights after a typing pause, just like the main window. Turn off to test manually with F5.");
        originalLog = Ui.Editor(log);
        sample = Ui.Editor(readOnly: true);
        painter = CaptureHighlighter.Attach(sample);
        Ui.Tip(sample, "Raw value of submessage.token extracted by the main regex. Highlights use token-relative positions and refresh automatically while Automatic preview is enabled.");
        Ui.Tip(originalLog, "Full event used by the main parser to extract the body and message ID tokens. Editing refreshes the extracted input and preview.");
        var mappings = new StackPanel { Spacing = 8 };
        var advanced = new StackPanel { Spacing = 8 };
        var hints = new Dictionary<string, string>
        {
            ["regex"] = "Decoded regex for the entire body. Highlights refresh after a typing pause. Click a group to locate its captured text.",
            ["fields"] = "Comma-separated event fields in group order. $1 is the first submessage group.",
            ["types"] = "Comma-separated connector types in field order. Not converted locally.",
            ["formats"] = "Formats in field order. null means no format. Not evaluated locally.",
            ["mappings"] = "connector expressions in field order, separated by | by default. Not executed locally.",
            ["mappings.delimiter"] = "Custom mappings separator instead of |.",
            ["extramappings"] = "Additional event.field=expression assignments, separated by | by default.",
            ["extramappings.delimiter"] = "Custom extramappings separator instead of |."
        };
        foreach (var (key, hint) in hints)
        {
            var input = key == "regex" ? Ui.RegexEditor() : Ui.Editor();
            input.MinHeight = 48;
            input.Height = key == "regex" ? 60 : 52;
            Ui.Tip(input, hint);
            fields[key] = input;
            if (key != "regex")
            {
                var page = key is "fields" or "types" or "formats" ? mappings : advanced;
                page.Children.Add(Ui.Stack(Ui.Label(key), input));
            }
            input.TextChanged += (_, _) => Changed();
        }
        mappings.Children.Insert(0, Ui.Bar(
            Ui.AsyncButton("Choose event field…", () => Ui.Guard(this, ChooseFieldAsync),
                "Replace the comma-separated field at the caret, or append at the end. Field order corresponds to mappings or capture groups.")));
        fields["regex"].TextArea.Caret.PositionChanged += (_, _) => HighlightGroup();
        var tools = Ui.Bar(
            Ui.Button("Add submessage", () =>
            {
                Store();
                ClearSearch();
                var message = new SubmessageDefinition { MessageId = "NEW_" + model.Messages.Count };
                message.Patterns.Add(SubmessageConfiguration.NewPattern());
                model.Messages.Add(message);
                Refresh(model.Messages.Count - 1, 0);
            }, "Add a new message ID with its first pattern."),
            Ui.Button("Add pattern", () =>
            {
                if (selected is null)
                    return;
                Store();
                ClearSearch();
                var patterns = model.Messages[selected.Message].Patterns;
                patterns.Add(SubmessageConfiguration.NewPattern());
                Refresh(selected.Message, patterns.Count - 1);
            }, "Add an alternative body regex to the selected definition."),
            Ui.Button("Remove", Remove, "Remove the selected pattern or entire definition."),
            Ui.Button("Earlier", () => Move(-1), "Move the selected definition or pattern earlier. The first matching pattern wins."),
            Ui.Button("Later", () => Move(1), "Move the selected definition or pattern later in the order."));
        previewTabs = new TabControl
        {
            ItemsSource = new[]
            {
                new TabItem { Header = Ui.Label("Captures"), Content = captures },
                new TabItem { Header = Ui.Label("Elements"), Content = elements },
                new TabItem { Header = Ui.Label("Fields / types"), Content = new ScrollViewer { Content = mappings } },
                new TabItem { Header = Ui.Label("Mappings"), Content = new ScrollViewer { Content = advanced } },
                new TabItem { Header = Ui.Label("Diagnostics"), Content = result },
                new TabItem { Header = Ui.Label("Original log"), Content = originalLog }
            }
        };
        var controls = Ui.Bar(Ui.AsyncButton("Test preview (F5)", RunPreviewAsync, "F5: test routing and the selected pattern independently."),
            Ui.AsyncButton("Regex presets…", () => Ui.Guard(this, () => RegexEditorActions.PresetsAsync(this, fields["regex"]))),
            Ui.AsyncButton("Check duplicates", CheckDuplicatesAsync, "Find identical regexes within each definition."),
            Ui.AsyncButton("Group selection", () => Ui.Guard(this, () => { RegexEditorActions.Group(fields["regex"]); return Task.CompletedTask; }), "Wrap the selection in a capturing group. Review field mappings after group numbers change."),
            Ui.Button("Previous element", () => MoveElement(-1)), Ui.Button("Next element", () => MoveElement(1)), automatic);
        // Keep editors tall enough for Linux caret scroll margins while fitting compact remote screens.
        idPreview.MinHeight = 60;
        idPreview.Height = 60;
        sample.MinHeight = 60;
        sample.Height = 60;
        selectionTitle.MaxHeight = 22;
        selectionTitle.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        var extractedInputs = Ui.Columns("1*,2*",
            Ui.Stack(idStatus, idPreview),
            Ui.Stack(bodyStatus, sample));
        var right = Ui.Rows("Auto,Auto,Auto,60,Auto,Auto,*",
            selectionTitle, extractedInputs,
            Ui.Label("SELECTED REGEX · click a group or use Regex elements; long expressions wrap"), fields["regex"],
            controls, new ScrollViewer { MaxHeight = 36, Content = Ui.Stack(routeStatus, previewStatus) }, previewTabs);
        right.RowSpacing = 3;
        var navigationTitle = Ui.Label("Definitions", 14);
        navigationTitle.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        const string navigationHint = "Select a pattern to edit. Definitions and patterns are tried in order.\nDouble-click a definition, or press Left/Right, to collapse or expand its patterns.\nDefault = no messageid property; tries its patterns for unknown IDs. App limits: 1,000 definitions; 1,000 patterns per definition; 5,000 patterns total.";
        Ui.Tip(navigationTitle, navigationHint);
        Ui.Tip(nodes, navigationHint);
        var toggleAll = Ui.Button("Collapse all", ToggleAll, "Collapse or expand every definition. The selected pattern stays visible.");
        toggleAllButton = toggleAll;
        var navigation = Ui.Rows("Auto,Auto,Auto,Auto,*", Ui.Columns("*,Auto", navigationTitle, toggleAll),
            tools, Ui.Stack(Ui.Label("Message ID"), messageId, fallback), search, nodes);
        // A quieter sidebar: smaller commands and tighter rows than the editing area.
        navigation.Styles.Add(new Avalonia.Styling.Style(s => s.OfType<Button>().Class("action"))
        {
            Setters =
            {
                new Avalonia.Styling.Setter(MinHeightProperty, 26d),
                new Avalonia.Styling.Setter(Button.PaddingProperty, new Thickness(6, 1)),
                new Avalonia.Styling.Setter(Button.FontSizeProperty, 12d)
            }
        });
        navigation.Styles.Add(new Avalonia.Styling.Style(s => s.OfType<ListBoxItem>())
        {
            Setters = { new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(8, 3)) }
        });
        nodes.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Node?>((node, _) => NodeView(node));
        nodes.DoubleTapped += (_, _) => { if (nodes.SelectedItem is Node { Pattern: null } node) SetCollapsed(node.Message, !collapsed.Contains(node.Message)); };
        // Tunnel so Left/Right toggle definitions before the list's own keyboard navigation.
        nodes.AddHandler(KeyDownEvent, (object? _, KeyEventArgs e) =>
        {
            if (nodes.SelectedItem is not Node node || e.Key is not (Key.Left or Key.Right))
                return;
            e.Handled = true;
            if (e.Key == Key.Right)
                SetCollapsed(node.Message, false);
            else if (node.Pattern is null)
                SetCollapsed(node.Message, true);
            else
            {
                Store();
                collapsed.Add(node.Message);
                Refresh(node.Message, null);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        int totalPatterns = model.Messages.Sum(m => m.Patterns.Count);
        if (totalPatterns > AutoCollapsePatterns)
            for (int i = 0; i < model.Messages.Count; i++)
                if (i != Math.Max(0, selectedMessage))
                    collapsed.Add(i);
        var topTokens = Ui.Columns("Auto,*,Auto,*,Auto",
            Ui.Label("Body token"), body, Ui.Label("Message ID token"), idToken, trim);
        var layout = Ui.Rows("Auto,*,Auto",
            topTokens,
            Ui.Columns("220,*", Ui.Card(navigation), Ui.Card(right)),
            Ui.Bar(Ui.AsyncButton("Apply to configuration", () => Ui.Guard(this, () => { Close(BuildSource()); return Task.CompletedTask; })),
                Ui.Button("Cancel", () => Close()), Ui.Help(this, "submessages")));
        layout.RowSpacing = 6;
        Content = new Border
        {
            Padding = new Thickness(10),
            Child = layout
        };
        nodes.SelectionChanged += (_, _) => SelectNode();
        search.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty || loading)
                return;
            Store();
            Refresh(selected?.Message ?? 0, selected?.Pattern);
        };
        // TextBox.TextChanged is deferred; observe the property synchronously so loading
        // another node cannot cancel a test started immediately after that load.
        messageId.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) Changed(); };
        body.SelectionChanged += (_, _) => InputChanged();
        idToken.SelectionChanged += (_, _) => InputChanged();
        trim.IsCheckedChanged += (_, _) => Changed();
        fallback.IsCheckedChanged += (_, _) => { messageId.IsEnabled = fallback.IsChecked != true; Changed(); };
        originalLog.TextChanged += (_, _) => InputChanged();
        captures.SelectionChanged += (_, _) => { if (captures.SelectedItem is CaptureItem item) HighlightCapture(item.Row); };
        elements.SelectionChanged += (_, _) => SelectElement();
        automatic.IsCheckedChanged += (_, _) => { debounce.Stop(); if (opened && automatic.IsChecked == true) debounce.Start(); };
        debounce.Tick += async (_, _) => { debounce.Stop(); await RunPreviewAsync(); };
        KeyDown += async (_, e) => { if (e.Key == Key.F5) { e.Handled = true; await RunPreviewAsync(); } };
        Closed += (_, _) => { closed = true; debounce.Stop(); pending?.Cancel(); };
        Ui.HelpKey(this, "submessages");
        Refresh(selectedMessage >= 0 ? selectedMessage : 0, selectedPattern >= 0 ? selectedPattern : 0);
        Opened += async (_, _) => { opened = true; await RunPreviewAsync(); };
    }
    private void Changed()
    {
        if (loading)
            return;
        revision++;
        debounce.Stop();
        pending?.Cancel();
        captureResult = null;
        groupRegions = [];
        elementResults = [];
        elementPreview = null;
        captures.ItemsSource = null;
        elements.ItemsSource = null;
        painter.Paint(sample, []);
        // Pattern edits invalidate highlights, not the independently extracted main token.
        sample.Select(0, 0);
        previewStatus.Text = automatic.IsChecked == true ? "Draft changed. Updating routing and highlights…" : "Draft changed. Press F5 to refresh routing and highlights.";
        result.Text = "Draft changed. Test again to refresh the route and field highlights.";
        routeStatus.Text = "Actual route: preview out of date";
        if (opened && !closed && automatic.IsChecked == true)
            debounce.Start();
    }
    private void InputChanged()
    {
        if (loading)
            return;
        Changed();
        sample.Text = "";
        idPreview.Text = "";
        idStatus.Text = "MESSAGE ID INPUT · extracting selected token…";
        bodyStatus.Text = "SUBMESSAGE INPUT · extracting selected token…";
        if (opened && !closed)
            debounce.Start();
    }
    private void Store()
    {
        model.BodyToken = body.SelectedItem as string ?? "";
        model.IdToken = idToken.SelectedItem as string ?? "";
        model.Trim = trim.IsChecked == true;
        if (selected is null)
            return;
        var definition = model.Messages[selected.Message];
        definition.MessageId = fallback.IsChecked == true ? null : messageId.Text ?? "";
        if (selected.Pattern is not int p)
            return;
        foreach (var (key, input) in fields)
        {
            if (key != "regex" && input.Text.Length == 0)
                definition.Patterns[p].Remove(key);
            else
                definition.Patterns[p][key] = input.Text;
        }
    }
    private void SelectNode()
    {
        if (loading)
            return;
        Store();
        selected = nodes.SelectedItem as Node;
        LoadNode();
        Changed();
    }
    private void LoadNode()
    {
        loading = true;
        try
        {
            var definition = selected is null ? null : model.Messages[selected.Message];
            selectionTitle.Text = selected is null ? string.IsNullOrWhiteSpace(search.Text) ? "Add a submessage to get started" : "No matching submessages" : $"submessage[{selected.Message}] · {definition?.MessageId ?? "DEFAULT"}" + (selected.Pattern is int selectedPattern ? $" · pattern[{selectedPattern}]" : " · select a pattern below");
            messageId.Text = definition?.MessageId ?? "";
            fallback.IsChecked = definition?.MessageId is null;
            messageId.IsEnabled = definition is not null && fallback.IsChecked != true;
            fallback.IsEnabled = definition is not null;
            foreach (var (key, input) in fields)
            {
                input.IsEnabled = selected?.Pattern is not null;
                Ui.Reset(input, selected?.Pattern is int p ? definition!.Patterns[p].GetValueOrDefault(key, "") : "");
            }
        }
        finally { loading = false; }
    }
    private void ClearSearch()
    {
        loading = true;
        try
        {
            search.Text = "";
        }
        finally { loading = false; }
    }
    private static string Snippet(string regex)
    {
        string flat = regex.Replace("\r", " ").Replace("\n", " ").Trim();
        return flat.Length == 0 ? "(empty regex)" : flat.Length > 48 ? flat[..48] + "…" : flat;
    }
    private static Control NodeView(Node? node)
    {
        if (node is null)
            return new TextBlock();
        var detail = new TextBlock { Text = node.Detail, FontSize = 11.5, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        Appearance.Use(detail, TextBlock.ForegroundProperty, Appearance.MutedText);
        if (node.Pattern is null)
        {
            var title = new TextBlock
            {
                Text = (node.Collapsed ? "▸ " : "▾ ") + node.Label,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
            };
            return new StackPanel { Children = { title, detail } };
        }
        detail.FontFamily = Ui.Mono;
        detail.FontSize = 11;
        var name = new TextBlock { Text = node.Label, FontSize = 12.5 };
        return new StackPanel { Margin = new Thickness(16, 0, 0, 0), Children = { name, detail } };
    }
    private Button? toggleAllButton;
    // True when every definition other than the selected one hides its patterns; the button then offers Expand all.
    private bool OthersCollapsed => model.Messages.Count > 1 &&
        Enumerable.Range(0, model.Messages.Count).Where(i => i != selected?.Message).All(collapsed.Contains);
    private void SetCollapsed(int message, bool value)
    {
        if (value ? !collapsed.Add(message) : !collapsed.Remove(message))
            return;
        Store();
        int? pattern = selected?.Message == message && !value ? selected.Pattern : null;
        Refresh(message, value ? null : pattern ?? (model.Messages[message].Patterns.Count > 0 ? 0 : null));
    }
    private void ToggleAll()
    {
        Store();
        bool collapse = !OthersCollapsed;
        collapsed.Clear();
        if (collapse)
            for (int i = 0; i < model.Messages.Count; i++)
                if (i != selected?.Message)
                    collapsed.Add(i);
        Refresh(selected?.Message ?? 0, selected?.Pattern);
    }
    /// <summary>Keeps collapse state attached to definitions when they move or are removed.</summary>
    private void RemapCollapsed(Func<int, int?> map)
    {
        var next = collapsed.Select(map).OfType<int>().ToArray();
        collapsed.Clear();
        collapsed.UnionWith(next);
    }
    private void Refresh(int message, int? pattern)
    {
        // Navigating to a pattern always reveals it.
        if (pattern is not null)
            collapsed.Remove(message);
        loading = true;
        try
        {
            var items = new List<Node>();
            for (int i = 0; i < model.Messages.Count; i++)
            {
                string query = search.Text?.Trim() ?? "";
                var definition = model.Messages[i];
                bool definitionMatches = $"submessage[{i}] {definition.MessageId ?? "DEFAULT"}".Contains(query, StringComparison.OrdinalIgnoreCase);
                var visiblePatterns = Enumerable.Range(0, definition.Patterns.Count).Where(p =>
                    definitionMatches || $"pattern[{p}] {string.Join(" ", definition.Patterns[p].Values)}".Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (!definitionMatches && visiblePatterns.Length == 0)
                    continue;
                bool hidden = query.Length == 0 && collapsed.Contains(i);
                int count = definition.Patterns.Count;
                items.Add(new(i, null, $"submessage[{i}] · {definition.MessageId ?? "DEFAULT"}",
                    (definition.MessageId is null ? "default · " : "") + (count == 1 ? "1 pattern" : $"{count} patterns"), hidden));
                if (!hidden)
                    foreach (int p in visiblePatterns)
                        items.Add(new(i, p, $"pattern[{p}]", Snippet(definition.Patterns[p].GetValueOrDefault("regex", ""))));
            }
            nodes.ItemsSource = items;
            selected = items.FirstOrDefault(n => n.Message == message && n.Pattern == pattern) ?? items.FirstOrDefault();
            nodes.SelectedItem = selected;
            if (toggleAllButton is not null)
                toggleAllButton.Content = OthersCollapsed ? "Expand all" : "Collapse all";
        }
        finally { loading = false; }
        LoadNode();
        Changed();
    }
    private async Task ChooseFieldAsync()
    {
        if (selected?.Pattern is null)
            throw new FormatException("Select a pattern before choosing a field.");
        var editor = fields["fields"];
        int caret = editor.CaretOffset;
        string? field = await new EventFieldPicker().ShowDialog<string?>(this);
        if (field is null)
            return;
        string text = editor.Text;
        // At the end append; inside an existing entry replace that whole entry.
        int start = caret == 0 ? 0 : text.LastIndexOf(',', Math.Min(caret - 1, text.Length - 1)) + 1;
        int end = text.IndexOf(',', caret);
        if (end < 0)
            end = text.Length;
        if (caret == text.Length && text.TrimEnd().Length > 0 && !text.TrimEnd().EndsWith(','))
        {
            start = end = text.Length;
            field = "," + field;
        }
        editor.Document.Replace(start, end - start, field);
        editor.CaretOffset = start + field.Length;
    }
    private void Remove()
    {
        if (selected is null)
            return;
        Store();
        int index = selected.Message;
        if (selected.Pattern is int p)
            model.Messages[index].Patterns.RemoveAt(p);
        else
        {
            model.Messages.RemoveAt(index);
            RemapCollapsed(i => i == index ? null : i > index ? i - 1 : i);
        }
        selected = null;
        Refresh(Math.Min(index, model.Messages.Count - 1), null);
    }
    private void Move(int direction)
    {
        if (selected is null)
            return;
        Store();
        int m = selected.Message;
        if (selected.Pattern is int p)
        {
            var list = model.Messages[m].Patterns;
            int target = p + direction;
            if (target < 0 || target >= list.Count)
                return;
            (list[p], list[target]) = (list[target], list[p]);
            Refresh(m, target);
        }
        else
        {
            int target = m + direction;
            if (target < 0 || target >= model.Messages.Count)
                return;
            (model.Messages[m], model.Messages[target]) = (model.Messages[target], model.Messages[m]);
            RemapCollapsed(i => i == m ? target : i == target ? m : i);
            Refresh(target, null);
        }
    }
    private async Task CheckDuplicatesAsync()
    {
        Store();
        var duplicates = model.DuplicatePatternDiagnostics().ToArray();
        await Ui.Ask(this, "Duplicate submessage patterns", duplicates.Length == 0
            ? "No identical regexes within a single submessage."
            : string.Join("\n\n", duplicates), "Close");
    }

    internal string BuildSource(bool validate = true)
    {
        Store();
        return model.Apply(source, validate);
    }
    internal async Task TestAsync()
    {
        debounce.Stop();
        string configuration = BuildSource(validate: false), text = originalLog.Text;
        string patternText = fields["regex"].Text;
        int message = selected?.Message ?? -1, pattern = selected?.Pattern ?? -1;
        string[] names = fields["fields"].Text.Split(',');
        pending?.Cancel();
        pending = new();
        var cancellation = pending.Token;
        int current = ++revision;
        result.Text = "Testing draft…";
        await worker.WaitAsync(cancellation);
        SubmessageDebugResult debug;
        try
        {
            debug = await Task.Run(() => SubmessageDebugger.Analyze(configuration, text, message, pattern, cancellation), cancellation);
        }
        finally { worker.Release(); }
        if (closed || current != revision || cancellation.IsCancellationRequested)
            return;
        idPreview.Text = debug.IdValue ?? "";
        idStatus.Text = "MESSAGE ID INPUT · " + debug.IdStatus;
        sample.Text = debug.BodyText ?? "";
        bodyStatus.Text = debug.BodyText is null
            ? "SUBMESSAGE INPUT · " + debug.Status
            : $"SUBMESSAGE INPUT · {body.SelectedItem} · {debug.BodyText.Length} characters · positions relative to token";
        // Core/batch results retain original-log positions. This editor displays only the body token.
        int offset = debug.BodyOffset;
        if (debug.Captures is { } localCaptures)
            debug = debug with
            {
                Captures = localCaptures with
                {
                    Matches = localCaptures.Matches.Select(s => s with { Index = s.Index - offset }).ToArray(),
                    Rows = localCaptures.Rows.Select(r => r.Success ? r with { Index = r.Index - offset } : r).ToArray()
                }
            };
        if (debug.Elements is { } localElements)
            debug = debug with
            {
                Elements = localElements with
                {
                    PartialSpan = localElements.PartialSpan is { } span ? span with
                    {
                        Index = span.Index - offset
                    } : null,
                    Elements = localElements.Elements.Select(e => e with
                    {
                        Captures = e.Captures.Select(s => s with { Index = s.Index - offset }).ToArray()
                    }).ToArray()
                }
            };
        routeStatus.Text = "Actual route: " + debug.Route.Route + " · " + debug.Route.State;
        captureResult = debug.Captures;
        groupRegions = RegexGroupMap.Build(patternText);
        elementResults = debug.Elements?.Elements ?? [];
        elementPreview = debug.Elements;
        result.Text = "ACTUAL ROUTE: " + debug.Route.Route + "\n" + debug.Route.Description + "\n"
            + string.Join("\n", debug.Route.Attempts.Select(a => $"submessage[{a.Submessage}].pattern[{a.Pattern}]: {(a.Matched ? "MATCH" : "mismatch")}"))
            + "\n\nSELECTED PATTERN: " + debug.Status + "\n\nELEMENT PREVIEW: " + (debug.Elements?.Status ?? "Select a pattern with a captured body.");
        previewStatus.Text = debug.Route.State == ParseState.Error ? "Unable to test draft: " + debug.Route.Description
            : debug.Elements?.IsPartial == true ? debug.Elements.Summary : debug.Status;
        captures.ItemsSource = captureResult?.Rows.Select(r => new CaptureItem(r,
            r.Group == 0 ? "Entire body match" : r.Group <= names.Length ? names[r.Group - 1].Trim() : "$" + r.Group)).ToArray();
        selectingElement = true;
        try
        {
            elements.ItemsSource = elementResults.Select(e => $"[{e.Start}..{e.Start + e.Length}) {e.Expression} → "
                + (e.Captures.Count == 0 ? "no final capture" : string.Join(", ", e.Captures.Take(10).Select(c => $"text[{c.Index}..{c.Index + c.Length})")))).ToArray();
        }
        finally { selectingElement = false; }
        Paint();
        // Editing can leave the caret inside a group without another caret event.
        // Restore its visual association after the asynchronous preview completes.
        if (fields["regex"].IsKeyboardFocusWithin)
            HighlightGroup();
    }
    private void HighlightGroup()
    {
        if (loading || selectingElement || captureResult is null)
            return;
        int caret = fields["regex"].CaretOffset;
        if (previewTabs.SelectedIndex == 1 || elementPreview?.IsPartial == true)
        {
            int selectedIndex = -1;
            int bestLength = int.MaxValue;
            for (int i = 0; i < elementResults.Count; i++)
            {
                var e = elementResults[i];
                if (e.Start <= caret && caret < e.Start + e.Length && e.Length < bestLength)
                {
                    bestLength = e.Length;
                    selectedIndex = i;
                }
            }
            if (selectedIndex >= 0)
            {
                selectingElement = true;
                try
                {
                    elements.SelectedIndex = selectedIndex;
                }
                finally { selectingElement = false; }
                SelectElement(selectRegex: false);
            }
            return;
        }
        var group = RegexGroupMap.At(groupRegions, caret);
        Paint(group?.Number);
        if (group is null)
        {
            sample.Select(0, 0);
            return;
        }
        var row = captureResult.Rows.FirstOrDefault(r => r.Group == group.Number && r.Success);
        if (row is not null)
            Locate(row.Index, row.Length);
        else
            sample.Select(0, 0);
        previewStatus.Text = row is null ? $"Group {group.Number}: no capture." : $"Group {group.Number}: position {row.Index}, length {row.Length}.";
    }
    private async Task RunPreviewAsync()
    {
        try
        {
            await TestAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (closed)
                return;
            previewStatus.Text = "Unable to test draft: " + ex.Message;
            bodyStatus.Text = "SUBMESSAGE INPUT · " + ex.Message;
            idPreview.Text = "";
            idStatus.Text = "MESSAGE ID INPUT · unavailable: " + ex.Message;
            result.Text = ex.Message;
        }
    }
    private void Paint(int? group = null, DebugRow? selectedCapture = null)
    {
        if (elementPreview is { IsPartial: true, PartialSpan: { } span })
        {
            painter.Paint(sample, [new Highlight(span.Index, span.Length, 1)]);
            return;
        }
        painter.Paint(sample, captureResult?.Rows.Where(r => r.Success).Select(r =>
            new Highlight(r.Index, r.Length, r.Group == 0 ? 4 : r.Group - 1, r == selectedCapture || r.Group == group)) ?? []);
    }
    private void HighlightCapture(DebugRow row)
    {
        Paint(selectedCapture: row);
        if (row.Success)
            Locate(row.Index, row.Length);
        else
            sample.Select(0, 0);
        previewStatus.Text = row.Success ? $"Group {row.Group}: position {row.Index}, length {row.Length}. Raw value; no connector conversion." : $"Group {row.Group}: no capture.";
    }
    private void Locate(int index, int length)
    {
        sample.Select(index, length);
        sample.ScrollToLine(sample.Document.GetLineByOffset(index).LineNumber);
    }
    private void MoveElement(int direction)
    {
        previewTabs.SelectedIndex = 1;
        if (elementResults.Count == 0)
        {
            previewStatus.Text = "Press F5 to create element preview. See Route / diagnostics for errors or unsupported syntax.";
            return;
        }
        elements.SelectedIndex = Math.Clamp(elements.SelectedIndex < 0 ? 0 : elements.SelectedIndex + direction, 0, elementResults.Count - 1);
        elements.ScrollIntoView(elements.SelectedItem!);
    }
    private void SelectElement(bool selectRegex = true)
    {
        if (selectingElement || elements.SelectedIndex < 0 || elements.SelectedIndex >= elementResults.Count)
            return;
        var element = elementResults[elements.SelectedIndex];
        selectingElement = true;
        try
        {
            if (selectRegex)
            {
                fields["regex"].Select(element.Start, element.Length);
                fields["regex"].ScrollToLine(fields["regex"].Document.GetLineByOffset(element.Start).LineNumber);
            }
        }
        finally { selectingElement = false; }
        painter.Paint(sample, element.Captures.Select(c => new Highlight(c.Index, c.Length, 0, true)));
        if (element.Captures.FirstOrDefault() is { } span)
            Locate(span.Index, span.Length);
        else
            sample.Select(0, 0);
        previewStatus.Text = (elementPreview?.IsPartial == true ? "PARTIAL · full match failed · " : "") + $"Element {elements.SelectedIndex + 1}/{elementResults.Count}: {element.Expression} — "
            + (element.Captures.Count == 0 ? "no final capture" : $"{element.Captures.Count} span(s); first position {element.Captures[0].Index}, length {element.Captures[0].Length}. Zero length means an assertion or empty match.");
    }
}
