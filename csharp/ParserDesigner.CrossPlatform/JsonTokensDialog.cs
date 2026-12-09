using Avalonia;
using Avalonia.Controls;
using ParserCore;

namespace ParserDesigner.CrossPlatform;

/// <summary>Edits JSON parser trigger location and token[n].location declarations with live sample extraction.</summary>
internal sealed class JsonTokensDialog : Window
{
    private sealed record TokenRow(TextBox Name, TextBox Location, ComboBox Type, TextBox Format, CheckBox IsArray, TextBlock Snippet, Control Container);
    private readonly List<TokenRow> rows = [];
    private readonly TextBox trigger;
    private readonly StackPanel table = new() { Spacing = 6 };
    private readonly string sample;
    private readonly CancellationTokenSource cancellation = new();
    private bool closed;

    public JsonTokensDialog(string source, string sample, string? triggerLocation = null)
    {
        this.sample = sample;
        Ui.Setup(this, "JSON tokens & locations", 1140, 720);
        MinWidth = 760;
        var doc = new PropertiesDocument(source);
        trigger = Ui.Input(JsonParserEvaluator.NormalizePath(triggerLocation ?? doc.Get("trigger.node.location")),
            "JSON path to each event node, e.g. / for a single object or /records for an array of events.");
        table.Children.Add(Ui.Columns("*,1.5*,140,1.6*,60,1.4*,95",
            Ui.Label("Name"), Ui.Label("JSON location"), Ui.Label("Type"), Ui.Label("Format"), Ui.Label("Array"), Ui.Label("Sample value"), Ui.Label("")));

        void AddRow(JsonTokenDefinition token)
        {
            var name = Ui.Input(token.Name, "Unique token name referenced by event mappings.");
            var location = Ui.Input(token.Location, "Path relative to trigger.node.location (e.g. /user/name) or absolute path from root.");
            var type = new ComboBox { ItemsSource = TokenFormats.Types.Append(token.Type).Distinct().ToArray(), SelectedItem = token.Type, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            var format = Ui.Input(token.Format, TokenFormats.Help(token.Type));
            var isArray = new CheckBox { IsChecked = token.IsArray, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            var snippet = Ui.Label("—");
            TokenRow? row = null;
            var builder = Ui.AsyncButton("Build…", () => Ui.Guard(this, async () =>
            {
                string? value = await new FormatDialog(type.SelectedItem?.ToString() ?? "String", format.Text ?? "").ShowDialog<string?>(this);
                if (value is not null)
                    format.Text = value;
            }), "Choose a format template or insert Java date/time symbols.");
            var remove = Ui.Button("Remove", () =>
            {
                if (row is null)
                    return;
                rows.Remove(row);
                table.Children.Remove(row.Container);
            }, "Remove this JSON token declaration.");
            type.SelectionChanged += (_, _) =>
            {
                string selected = type.SelectedItem?.ToString() ?? "String";
                if (string.IsNullOrEmpty(format.Text))
                    format.Text = TokenFormats.Suggestions(selected).FirstOrDefault() ?? "";
                Ui.Tip(format, TokenFormats.Help(selected));
            };
            var container = Ui.Columns("*,1.5*,140,1.6*,60,1.4*,95", name, location, type, Ui.Columns("*,Auto", format, builder), isArray, snippet, remove);
            row = new(name, location, type, format, isArray, snippet, container);
            rows.Add(row);
            table.Children.Add(container);
        }

        foreach (var token in JsonTokenGenerator.Draft(source, sample, trigger.Text))
            AddRow(token);

        var addButton = Ui.Button("Add token", () => AddRow(new(rows.Count, "Field" + (rows.Count + 1), "/", "String", "")), "Add a new JSON token row.");
        var discoverButton = Ui.AsyncButton("Discover from JSON", () => Ui.Guard(this, () =>
        {
            var existingLocations = rows.Select(r => JsonParserEvaluator.NormalizePath(r.Location.Text)).ToHashSet(StringComparer.Ordinal);
            var existingNames = rows.Select(r => r.Name.Text?.Trim() ?? "").Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
            foreach (var leaf in JsonParserEvaluator.InspectLeaves(sample, trigger.Text ?? "/"))
            {
                if (existingLocations.Contains(leaf.Path))
                    continue;
                string baseName = JsonTokenGenerator.MakeTokenName(leaf.Path);
                string name = baseName;
                int suffix = 2;
                while (!existingNames.Add(name))
                    name = baseName + "_" + suffix++;
                existingLocations.Add(leaf.Path);
                AddRow(new(rows.Count, name, leaf.Path, leaf.SuggestedType, ""));
            }
            return RefreshSnippetsAsync();
        }), "Discover leaf paths under trigger.node.location from the current Message JSON.");

        var apply = Ui.AsyncButton("Apply to configuration", () => Ui.Guard(this, () =>
        {
            var definitions = rows.Select((r, i) => new JsonTokenDefinition(
                i, r.Name.Text ?? "", r.Location.Text ?? "",
                r.Type.SelectedItem?.ToString() ?? "String", r.Format.Text ?? "", r.IsArray.IsChecked == true)).ToArray();
            string updated = JsonTokenGenerator.Apply(source, trigger.Text ?? "/", definitions);
            Close(updated);
            return Task.CompletedTask;
        }), "Write trigger.node.location and token declarations to the configuration.");

        Content = new Border
        {
            Padding = new Thickness(18),
            Child = Ui.Rows("Auto,Auto,Auto,*,Auto",
                Ui.Label("Configure trigger.node.location and JSON token paths. Paths can be relative to the trigger node (e.g. /user/name) or full paths from root.\nSample values are extracted from the first triggered event in Message."),
                Ui.Columns("Auto,*", Ui.Label("Trigger node location"), trigger),
                Ui.Bar(addButton, discoverButton, Ui.AsyncButton("Test preview", () => Ui.Guard(this, RefreshSnippetsAsync))),
                new ScrollViewer { Content = table },
                Ui.Bar(apply, Ui.Button("Cancel", () => Close()), Ui.Help(this, "json")))
        };

        Ui.HelpKey(this, "json");
        Closed += (_, _) => { closed = true; cancellation.Cancel(); };
        Opened += async (_, _) => await Ui.Guard(this, RefreshSnippetsAsync);
    }

    private async Task RefreshSnippetsAsync()
    {
        string triggerPath = trigger.Text ?? "/";
        var snapshot = rows.Select((r, i) => new JsonTokenDefinition(
            i, string.IsNullOrWhiteSpace(r.Name.Text) ? "T" + i : r.Name.Text!.Trim(),
            string.IsNullOrWhiteSpace(r.Location.Text) ? "/" : r.Location.Text!.Trim(),
            r.Type.SelectedItem?.ToString() ?? "String", r.Format.Text ?? "", r.IsArray.IsChecked == true)).ToArray();
        if (snapshot.Length == 0)
            return;
        try
        {
            string draft = JsonTokenGenerator.Apply("", triggerPath, snapshot);
            var eval = await Task.Run(() => new JsonParserEvaluator(draft).Evaluate(sample, cancellation.Token), cancellation.Token);
            if (closed || cancellation.IsCancellationRequested)
                return;
            var firstEvent = eval.Events.FirstOrDefault();
            for (int i = 0; i < rows.Count && i < snapshot.Length; i++)
            {
                var token = firstEvent?.Tokens.FirstOrDefault(t => t.Index == i);
                if (!eval.Success || token is null || !token.Found)
                {
                    rows[i].Snippet.Text = eval.Success ? "— not found" : "— " + (eval.Error ?? eval.Status);
                    Ui.Tip(rows[i].Snippet, eval.Error ?? eval.Status);
                }
                else
                {
                    string val = token.Value ?? "(null)";
                    rows[i].Snippet.Text = val.Length == 0 ? "(empty)" : val[..Math.Min(120, val.Length)].Replace("\r", "\\r").Replace("\n", "\\n");
                    Ui.Tip(rows[i].Snippet, val[..Math.Min(2000, val.Length)]);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (closed)
                return;
            foreach (var row in rows)
            {
                row.Snippet.Text = "— " + ex.Message;
                Ui.Tip(row.Snippet, ex.Message);
            }
        }
    }
}
