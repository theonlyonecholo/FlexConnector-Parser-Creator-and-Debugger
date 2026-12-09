using Avalonia;
using Avalonia.Controls;
using ParserCore;

namespace ParserDesigner.CrossPlatform;

internal sealed class MappingDialog : Window
{
    private sealed record TokenChoice(string Name, string Snippet)
    {
        public override string ToString() => Name + " · " + Snippet;
    }
    private sealed record MappingRow(TextBox Field, TextBox Expression, TextBlock Snippet, Control Container);
    private readonly List<MappingRow> rows = [];
    private readonly ComboBox fields = new() { PlaceholderText = "Field catalog…", MinWidth = 240, MaxWidth = 650 };
    private readonly TextBlock fieldDetails = Ui.Label("Select a field to see its type, length and restrictions.");
    public MappingDialog(string source, string sample = "", string? pattern = null, System.Text.RegularExpressions.RegexOptions options = 0, bool full = false, bool trim = false, int timeoutMs = 250, EventFieldCatalog? catalogStore = null)
    {
        catalogStore ??= new EventFieldCatalog(Ui.LocalDataPath("event-fields.json"));
        Dictionary<string, EventFieldDefinition> catalog = [];
        HashSet<string> localFields = [];
        Dictionary<string, string> fieldTypes = [];
        void LoadCatalog()
        {
            var overrides = catalogStore.LoadOverrides();
            localFields = overrides.Select(f => f.Field).ToHashSet(StringComparer.Ordinal);
            var merged = EventFieldCatalog.BuiltIn.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            foreach (var item in overrides)
                merged[item.Field] = item;
            catalog = merged;
            fieldTypes = catalog.ToDictionary(p => p.Key, p => p.Value.Type, StringComparer.Ordinal);
        }
        LoadCatalog();
        string[] declaredTokenNames = EventMapping.Tokens(source).Keys.ToArray();
        Ui.Setup(this, "Event mapping", 1100, 760);
        MinHeight = 540;
        var table = new StackPanel { Spacing = 6 };
        var values = new Dictionary<string, string>();
        string previewStatus = "Loading sample preview…";
        string Preview(string expression)
        {
            if (expression.Length == 0)
                return "Select a token to preview its sample value";
            if (values.TryGetValue(expression, out string? captured))
                return captured.Length == 0 ? "(empty capture)" : captured;
            if (expression.StartsWith("__stringConstant(", StringComparison.Ordinal) && expression.EndsWith(')'))
            {
                try
                {
                    return "Constant: " + System.Text.Json.JsonSerializer.Deserialize<string>(expression[17..^1]);
                }
                catch (System.Text.Json.JsonException) { return "Invalid string constant"; }
            }
            return expression.StartsWith("__", StringComparison.Ordinal) ? "Expression: not evaluated locally" : previewStatus;
        }
        void UpdateSnippet(TextBlock target, string expression)
        {
            string text = Preview(expression);
            target.Text = text.Length > 120 ? text[..120] + "…" : text;
            Ui.Tip(target, text[..Math.Min(2000, text.Length)]);
        }
        table.Children.Add(Ui.Columns("*,2*,2*,110", Ui.Label("Event field / additional data"), Ui.Label("Token / expression"), Ui.Label("Message snippet"), Ui.Label("")));
        var diagnostics = Ui.Label("");
        var field = Ui.Input("", "Target event.fieldName or additionaldata.name. Choose from the catalog or enter a custom field.");
        fields.ItemsSource = catalog.Values.OrderBy(f => f.Field, StringComparer.Ordinal).ToArray();
        void Describe(string key)
        {
            fieldDetails.Text = EventMapping.IsAdditionalDataField(key)
                ? "Additional data · vendor-specific name=value pair sent with the event (not a schema field).\nThe connector keeps the value as text; additionaldata.enabled=false drops these entries."
                : key == EventMapping.AdditionalDataPrefix
                ? "Type the additional data name after additionaldata. (letters, digits, _, - or .)."
                : catalog.TryGetValue(key, out var definition)
                ? $"{definition.Type} · Documented length: {definition.Length} · {(localFields.Contains(key) ? "Local definition / override" : "Vendor documentation")}\n{definition.Restrictions}\nSource: {definition.Source}"
                : "Field is not in the catalog. Use Manage fields to define its type and limitations.";
        }
        field.TextChanged += (_, _) => Describe(field.Text ?? "");
        fields.SelectionChanged += (_, _) =>
        {
            if (fields.SelectedItem is EventFieldDefinition definition)
            {
                field.Text = definition.Field;
                Describe(definition.Field);
            }
        };
        var mode = new ComboBox { ItemsSource = new[] { "Token", "Constant", "Expression" }, SelectedIndex = 0 };
        var value = Ui.Input("", "Token name, literal constant or decoded connector expression.");
        var draftSnippet = Ui.Label("");
        value.TextChanged += (_, _) => UpdateSnippet(draftSnippet, value.Text ?? "");
        var tokenSearch = Ui.Input("", "Search token names or captured sample text.");
        tokenSearch.PlaceholderText = "Search tokens…";
        tokenSearch.Width = 180;
        var tokens = new ComboBox { PlaceholderText = "Declared tokens…", MinWidth = 180, MaxWidth = 350 };
        void FilterTokens()
        {
            string query = tokenSearch.Text ?? "";
            tokens.ItemsSource = declaredTokenNames
                .Select(n => new TokenChoice(n, Preview(n).Replace("\r", " ").Replace("\n", " ")))
                .Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || t.Snippet.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(t => t with { Snippet = t.Snippet.Length > 65 ? t.Snippet[..65] + "…" : t.Snippet }).ToArray();
        }
        tokenSearch.TextChanged += (_, _) => FilterTokens();
        tokens.SelectionChanged += (_, _) => { if (tokens.SelectedItem is TokenChoice token) { value.Text = token.Name; mode.SelectedIndex = 0; } };
        FilterTokens();
        void Diagnose() => diagnostics.Text = string.Join("\n", EventMapping.Warnings(source, rows.Select(r => new EventAssignment(r.Field.Text ?? "", r.Expression.Text ?? "")).ToArray(),
            fieldTypes));
        var additionalData = Ui.Button("Additional data", () =>
        {
            fields.SelectedItem = null;
            field.Text = EventMapping.AdditionalDataPrefix;
            field.Focus();
            field.CaretIndex = field.Text.Length;
        }, "Start an additionaldata.name target for a vendor-specific value.");
        var manage = Ui.AsyncButton("Manage fields…", () => Ui.Guard(this, async () =>
        {
            await new FieldCatalogDialog(catalogStore, field.Text).ShowDialog(this);
            LoadCatalog();
            fields.ItemsSource = catalog.Values.OrderBy(f => f.Field, StringComparer.Ordinal).ToArray();
            Describe(field.Text ?? "");
            Diagnose();
        }));
        void Add(string target, string expression)
        {
            var f = Ui.Input(target, "Target event.fieldName or additionaldata.name. Duplicate fields are rejected when applying.");
            var e = Ui.Input(expression, "Decoded token reference or connector expression; not executed in the preview.");
            MappingRow? row = null;
            var snippet = Ui.Label("");
            UpdateSnippet(snippet, expression);
            var container = Ui.Columns("*,2*,2*,110", f, e, snippet, Ui.Button("Remove", () => { if (row is null) return; rows.Remove(row); table.Children.Remove(row.Container); Diagnose(); }));
            row = new(f, e, snippet, container);
            rows.Add(row);
            table.Children.Add(container);
            f.TextChanged += (_, _) => Diagnose();
            e.TextChanged += (_, _) => { Diagnose(); UpdateSnippet(snippet, e.Text ?? ""); };
        }
        foreach (var assignment in EventMapping.Load(source))
            Add(assignment.Field, assignment.Expression);
        void ClearDraft()
        {
            field.Text = "";
            value.Text = "";
            fields.SelectedItem = null;
            tokens.SelectedItem = null;
        }
        var add = Ui.AsyncButton("Add / update", () => Ui.Guard(this, () =>
        {
            string target = field.Text ?? "", expression = mode.SelectedIndex == 1 ? EventMapping.Constant(value.Text ?? "") : value.Text ?? "";
            _ = EventMapping.Apply(source, [new(target, expression)]);
            var existing = rows.FirstOrDefault(r => r.Field.Text == target);
            if (existing is not null)
                existing.Expression.Text = expression;
            else
                Add(target, expression);
            ClearDraft();
            Diagnose();
            return Task.CompletedTask;
        }));
        var clearDraft = Ui.Button("Clear draft", ClearDraft, "Clear the draft field and value inputs.");
        Content = new Border
        {
            Padding = new Thickness(18),
            Child = Ui.Rows("Auto,Auto,Auto,*,Auto,Auto",
            Ui.Label("Assign tokens, constants or expressions to event fields or additionaldata.name entries. Add the draft to the table, then apply.\nSnippets use the first match of the working regex against Message (last repeated capture). Hover for more text.\nValues are raw, before type/format conversion. String constants are shown; other connector operations are not executed."),
            Ui.Stack(Ui.Bar(fields, manage, additionalData, tokenSearch, tokens), Ui.Columns("*,140,2*", field, mode, value), draftSnippet),
            Ui.Stack(Ui.Bar(add, clearDraft), new ScrollViewer { MaxHeight = 78, Content = fieldDetails }),
            new ScrollViewer { Content = table }, new ScrollViewer { MaxHeight = 88, Content = diagnostics },
            Ui.Bar(Ui.AsyncButton("Apply to configuration", () => Ui.Guard(this, () =>
            {
                if (!string.IsNullOrEmpty(field.Text) || !string.IsNullOrEmpty(value.Text))
                    throw new FormatException("Add or clear the unfinished draft first.");
                Close(EventMapping.Apply(source, rows.Select(r => new EventAssignment(r.Field.Text ?? "", r.Expression.Text ?? "")).ToArray()));
                return Task.CompletedTask;
            })), Ui.Button("Cancel", () => Close()), Ui.Help(this, "mapping")))
        };
        Diagnose();
        bool closed = false;
        var previewCancellation = new CancellationTokenSource();
        Closed += (_, _) => { closed = true; previewCancellation.Cancel(); };
        Opened += async (_, _) =>
        {
            try
            {
                var doc = new PropertiesDocument(source);
                string family = ParserInspection.Inspect(source).Family;
                if (family == "JSON")
                {
                    var jsonResult = await Task.Run(() => new JsonParserEvaluator(source).Evaluate(sample, previewCancellation.Token), previewCancellation.Token);
                    if (closed || previewCancellation.IsCancellationRequested)
                        return;
                    if (jsonResult.Events.FirstOrDefault() is { } firstEvent)
                        foreach (var token in firstEvent.Tokens.Where(t => t.Found))
                            values[token.Name] = token.Value ?? "";
                    previewStatus = jsonResult.Error ?? (jsonResult.Success ? "No extracted JSON token with this name" : jsonResult.Status);
                }
                else if (family is "Delimited" or "Key-value" or "XML" or "Database")
                {
                    StructuredEvaluationResult structuredResult = await Task.Run(() => family switch
                    {
                        "Delimited" => new DelimitedParserEvaluator(source).Evaluate(sample, previewCancellation.Token),
                        "Key-value" => new KeyValueParserEvaluator(source).Evaluate(sample, previewCancellation.Token),
                        "XML" => new XmlParserEvaluator(source).Evaluate(sample, previewCancellation.Token),
                        _ => new DatabaseParserEvaluator(source).Evaluate(sample, previewCancellation.Token)
                    }, previewCancellation.Token);
                    if (closed || previewCancellation.IsCancellationRequested)
                        return;
                    if (structuredResult.Events.FirstOrDefault() is { } firstEvent)
                        foreach (var token in firstEvent.Tokens.Where(t => t.Found))
                            values[token.Name] = token.Value ?? "";
                    previewStatus = structuredResult.Error ?? (structuredResult.Success ? $"No extracted {family} token with this name" : structuredResult.Status);
                }
                else
                {
                    var result = await Task.Run(() => RegexDebugger.Analyze(pattern ?? doc.Get("regex"), sample, options, full, trim, timeoutMs, previewCancellation.Token), previewCancellation.Token);
                    if (closed || previewCancellation.IsCancellationRequested)
                        return;
                    foreach (var capture in result.Rows.Where(r => r.Match == 1 && r.Group > 0 && r.Success))
                        values[doc.Get($"token[{capture.Group - 1}].name")] = capture.Value;
                    previewStatus = result.Error ?? (result.Matches.Count == 0 ? "No sample match" : "No captured token with this name");
                }
                FilterTokens();
                foreach (var row in rows)
                    UpdateSnippet(row.Snippet, row.Expression.Text ?? "");
                UpdateSnippet(draftSnippet, value.Text ?? "");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (closed)
                    return;
                previewStatus = "Preview unavailable: " + ex.Message;
                foreach (var row in rows)
                    UpdateSnippet(row.Snippet, row.Expression.Text ?? "");
                UpdateSnippet(draftSnippet, value.Text ?? "");
            }
        };
        Ui.HelpKey(this, "mapping");
    }
}
