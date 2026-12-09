using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using ParserCore;

namespace ParserDesigner.CrossPlatform;

/// <summary>Edits Delimited, Key-value, XML, and Database parser settings and tokens with live sample extraction.</summary>
internal sealed class StructuredTokensDialog : Window
{
    private sealed record TokenRow(TextBox Name, TextBox Selector, ComboBox Type, TextBox Format, TextBlock Snippet, Control Container);
    private readonly List<TokenRow> rows = [];
    private readonly string family;
    private readonly string source;
    private readonly string sample;
    private readonly TextBox primarySetting;
    private readonly TextBox? secondarySetting;
    private readonly CheckBox? trimSetting;
    private readonly StackPanel table = new() { Spacing = 6 };
    private readonly CancellationTokenSource cancellation = new();
    private bool closed;

    public StructuredTokensDialog(string family, string source, string sample, string? workingPattern = null)
    {
        this.family = family;
        this.source = source;
        this.sample = sample;

        string title = family switch
        {
            "Delimited" => "Delimited tokens & columns",
            "Key-value" => "Key-value tokens & keys",
            "XML" => "XML tokens & XPath locations",
            "Database" => "Database query & columns",
            _ => $"{family} tokens"
        };
        Ui.Setup(this, title, 1120, 720);
        MinWidth = 760;

        var doc = new PropertiesDocument(source);
        Control headerBar;
        string introText;
        string selectorHeading;
        string selectorTooltip;

        if (family == "Delimited")
        {
            string delim = workingPattern ?? (doc.Get("delimiter") is { Length: > 0 } d ? d : doc.Get("delimited.delimiter") is { Length: > 0 } d2 ? d2 : ",");
            primarySetting = Ui.Input(delim == "\t" ? @"\t" : delim, @"Column separator, e.g. , | ; or \t for tab.");
            primarySetting.Width = 120;
            secondarySetting = Ui.Input(doc.Get("quote") is { Length: > 0 } q ? q : "\"", "Quote character (or 'none' to disable quoting).");
            secondarySetting.Width = 100;
            trimSetting = new CheckBox { Content = "Trim tokens", IsChecked = doc.Get("trim.tokens").Equals("true", StringComparison.OrdinalIgnoreCase) };
            headerBar = Ui.Bar(Ui.Label("Delimiter"), primarySetting, Ui.Label("Quote"), secondarySetting, trimSetting);
            introText = "Configure the column delimiter and token positions (0-based column index). Sample values are extracted from Message.";
            selectorHeading = "Column index";
            selectorTooltip = "0-based column index (e.g. 0, 1, 2).";
        }
        else if (family == "Key-value")
        {
            string kd = doc.Get("key.delimiter") is { Length: > 0 } k ? k : " ";
            string kvd = doc.Get("key.value.delimiter") is { Length: > 0 } kv ? kv : "=";
            if (!string.IsNullOrEmpty(workingPattern))
            {
                int pipe = workingPattern.IndexOf(" | ", StringComparison.Ordinal);
                if (pipe > 0)
                {
                    kd = workingPattern[..pipe];
                    kvd = workingPattern[(pipe + 3)..];
                }
                else
                    kd = workingPattern;
            }
            primarySetting = Ui.Input(kd == "\t" ? @"\t" : kd, @"Pair separator (key.delimiter), e.g. space, comma, or &&.");
            primarySetting.Width = 120;
            secondarySetting = Ui.Input(kvd, "Key-value separator (key.value.delimiter), e.g. = or :.");
            secondarySetting.Width = 100;
            trimSetting = new CheckBox { Content = "Trim tokens", IsChecked = !doc.Values.ContainsKey("trim.tokens") || doc.Get("trim.tokens").Equals("true", StringComparison.OrdinalIgnoreCase) };
            headerBar = Ui.Bar(Ui.Label("Key delimiter"), primarySetting, Ui.Label("Key-value delimiter"), secondarySetting, trimSetting);
            introText = "Configure key.delimiter, key.value.delimiter, and the key names to extract into tokens. Sample values are extracted from Message.";
            selectorHeading = "Key name";
            selectorTooltip = "Source key name in the log (defaults to token name if identical).";
        }
        else if (family == "XML")
        {
            string trigger = !string.IsNullOrWhiteSpace(workingPattern) ? workingPattern.Trim() : XmlParserEvaluator.ReadTrigger(doc);
            primarySetting = Ui.Input(trigger, "Each event element: an XPath for trigger.node.location (/ or /Events/Event) or an dotted node path for unique.element.path (root.children(Event)).");
            headerBar = Ui.Columns("Auto,*", Ui.Label("XML event location"), primarySetting);
            introText = "Configure the event location and token locations. XPath parsers use trigger.node.location with locations such as System/EventID or System/TimeCreated/@SystemTime; " +
                "Connector parsers use unique.element.path with node paths such as child(System).child(EventID).text, parent.attribute(id) or child(Field){child(Name).text=\"Port\"}.child(Value).text.";
            selectorHeading = "Location";
            selectorTooltip = "XPath (element text or @attribute) or dotted node path (child(x), children(x)[n], attribute(x), parent, text, cdata, element, {filters}).";
        }
        else
        {
            string query = !string.IsNullOrWhiteSpace(workingPattern) ? workingPattern.Trim() : doc.Get("query");
            primarySetting = Ui.Input(query, "SQL SELECT query configured for the database connector parser. Tested offline against sample rows in Message.");
            headerBar = Ui.Columns("Auto,*", Ui.Label("SQL query"), primarySetting);
            introText = "Configure the SQL query and column tokens. Offline preview evaluates against JSON, CSV (with header), or key=value sample rows in Message.";
            selectorHeading = "Column name";
            selectorTooltip = "Result-set column name or alias from the SQL query.";
        }

        table.Children.Add(Ui.Columns("*,1.5*,140,1.6*,1.5*,95",
            Ui.Label("Name"), Ui.Label(selectorHeading), Ui.Label("Type"), Ui.Label("Format"), Ui.Label("Sample value"), Ui.Label("")));

        void AddRow(StructuredTokenDefinition token)
        {
            var name = Ui.Input(token.Name, "Unique token name referenced by event mappings.");
            var selector = Ui.Input(token.Selector, selectorTooltip);
            var type = new ComboBox
            {
                ItemsSource = TokenFormats.Types.Append(token.Type).Distinct().ToArray(),
                SelectedItem = token.Type,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
            };
            var format = Ui.Input(token.Format, TokenFormats.Help(token.Type));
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
            }, "Remove this token declaration.");
            type.SelectionChanged += (_, _) =>
            {
                string selected = type.SelectedItem?.ToString() ?? "String";
                if (string.IsNullOrEmpty(format.Text))
                    format.Text = TokenFormats.Suggestions(selected).FirstOrDefault() ?? "";
                Ui.Tip(format, TokenFormats.Help(selected));
            };
            var container = Ui.Columns("*,1.5*,140,1.6*,1.5*,95", name, selector, type, Ui.Columns("*,Auto", format, builder), snippet, remove);
            row = new(name, selector, type, format, snippet, container);
            rows.Add(row);
            table.Children.Add(container);
        }

        foreach (var token in LoadInitialTokens(doc))
            AddRow(token);

        var addButton = Ui.Button("Add token", () =>
        {
            string defaultSelector = family == "Delimited" ? rows.Count.ToString(CultureInfo.InvariantCulture)
                : family == "XML" ? "/Field" + (rows.Count + 1)
                : "field" + (rows.Count + 1);
            AddRow(new(rows.Count, "Field" + (rows.Count + 1), defaultSelector, "String", ""));
        }, "Add a new token row.");

        var discoverButton = Ui.AsyncButton("Discover from sample", () => Ui.Guard(this, () =>
        {
            var existingSelectors = rows.Select(r => r.Selector.Text?.Trim() ?? "").Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existingNames = rows.Select(r => r.Name.Text?.Trim() ?? "").Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
            foreach (var leaf in DiscoverLeaves())
            {
                if (existingSelectors.Contains(leaf.Selector))
                    continue;
                string baseName = StructuredParserHelpers.MakeTokenName(leaf.Selector, family == "Delimited" ? "Col" : "Field");
                string name = baseName;
                int suffix = 2;
                while (!existingNames.Add(name))
                    name = baseName + "_" + suffix++;
                existingSelectors.Add(leaf.Selector);
                AddRow(new(rows.Count, name, leaf.Selector, leaf.SuggestedType, ""));
            }
            return RefreshSnippetsAsync();
        }), "Discover fields, columns, keys, or XML leaves from the current Message sample.");

        var apply = Ui.AsyncButton("Apply to configuration", () => Ui.Guard(this, () =>
        {
            string updated = BuildConfiguration(this.source, CollectDefinitions(strict: true));
            Close(updated);
            return Task.CompletedTask;
        }), "Write parser settings and token declarations to the configuration.");

        Content = new Border
        {
            Padding = new Thickness(18),
            Child = Ui.Rows("Auto,Auto,Auto,*,Auto",
                Ui.Label(introText),
                headerBar,
                Ui.Bar(addButton, discoverButton, Ui.AsyncButton("Test preview", () => Ui.Guard(this, RefreshSnippetsAsync))),
                new ScrollViewer { Content = table },
                Ui.Bar(apply, Ui.Button("Cancel", () => Close()), Ui.Help(this, "parser-formats")))
        };

        Ui.HelpKey(this, "parser-formats");
        Closed += (_, _) => { closed = true; cancellation.Cancel(); };
        Opened += async (_, _) => await Ui.Guard(this, RefreshSnippetsAsync);
    }

    private IReadOnlyList<StructuredTokenDefinition> LoadInitialTokens(PropertiesDocument doc)
    {
        int count = int.TryParse(doc.Get("token.count"), NumberStyles.None, CultureInfo.InvariantCulture, out int parsedCount)
            ? Math.Clamp(parsedCount, 0, 5000) : 0;
        if (count > 0)
        {
            var list = new List<StructuredTokenDefinition>(count);
            for (int i = 0; i < count; i++)
            {
                string prefix = $"token[{i}].";
                string name = doc.Get(prefix + "name");
                string selector = doc.Get(prefix + "location");
                if (selector.Length == 0 && family == "Key-value")
                    selector = doc.Get(prefix + "key");
                if (selector.Length == 0 && family == "Database")
                    selector = doc.Get(prefix + "column");
                if (selector.Length == 0)
                    selector = family == "Delimited" ? i.ToString(CultureInfo.InvariantCulture) : name;
                string type = doc.Get(prefix + "type");
                string format = doc.Get(prefix + "format");
                list.Add(new(i, name, selector, type.Length > 0 ? type : "String", format));
            }
            return list;
        }
        var discovered = DiscoverLeaves();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var drafted = new List<StructuredTokenDefinition>(discovered.Count);
        for (int i = 0; i < discovered.Count; i++)
        {
            string baseName = StructuredParserHelpers.MakeTokenName(discovered[i].Selector, family == "Delimited" ? "Col" : "Field");
            string name = baseName;
            int suffix = 2;
            while (!used.Add(name))
                name = baseName + "_" + suffix++;
            drafted.Add(new(i, name, discovered[i].Selector, discovered[i].SuggestedType, ""));
        }
        return drafted;
    }

    private IReadOnlyList<StructuredLeaf> DiscoverLeaves()
    {
        try
        {
            return family switch
            {
                "Delimited" => DelimitedParserEvaluator.InspectLeaves(sample, UnescapeDelimiter(primarySetting.Text ?? ","), ParseQuote(secondarySetting?.Text), trimSetting?.IsChecked == true),
                "Key-value" => KeyValueParserEvaluator.InspectLeaves(sample, UnescapeDelimiter(primarySetting.Text ?? " "), string.IsNullOrEmpty(secondarySetting?.Text) ? "=" : secondarySetting.Text!),
                "XML" => XmlParserEvaluator.InspectLeaves(sample, string.IsNullOrWhiteSpace(primarySetting.Text) ? "/" : primarySetting.Text!.Trim()),
                "Database" => DatabaseParserEvaluator.InspectLeaves(sample, primarySetting.Text),
                _ => []
            };
        }
        catch (Exception)
        {
            return [];
        }
    }

    private StructuredTokenDefinition[] CollectDefinitions(bool strict) =>
        rows.Select((r, i) =>
        {
            string name = strict ? (r.Name.Text ?? "") : (string.IsNullOrWhiteSpace(r.Name.Text) ? "T" + i : r.Name.Text!.Trim());
            string sel = strict ? (r.Selector.Text ?? "") : (string.IsNullOrWhiteSpace(r.Selector.Text) ? (family == "Delimited" ? i.ToString(CultureInfo.InvariantCulture) : name) : r.Selector.Text!.Trim());
            return new StructuredTokenDefinition(i, name, sel, r.Type.SelectedItem?.ToString() ?? "String", r.Format.Text ?? "");
        }).ToArray();

    private string BuildConfiguration(string baseSource, IReadOnlyList<StructuredTokenDefinition> definitions)
    {
        if (family == "Delimited")
        {
            string updated = DelimitedParserEvaluator.Apply(baseSource, UnescapeDelimiter(primarySetting.Text ?? ","), definitions);
            var doc = new PropertiesDocument(updated);
            string q = secondarySetting?.Text?.Trim() ?? "";
            doc.Set("quote", q.Length == 0 ? null : q);
            doc.Set("trim.tokens", trimSetting?.IsChecked == true ? "true" : null);
            return doc.Source;
        }
        if (family == "Key-value")
        {
            string updated = KeyValueParserEvaluator.Apply(baseSource, UnescapeDelimiter(primarySetting.Text ?? " "),
                string.IsNullOrEmpty(secondarySetting?.Text) ? "=" : secondarySetting.Text!, definitions);
            var doc = new PropertiesDocument(updated);
            doc.Set("trim.tokens", trimSetting?.IsChecked == false ? "false" : null);
            return doc.Source;
        }
        if (family == "XML")
            return XmlParserEvaluator.Apply(baseSource, string.IsNullOrWhiteSpace(primarySetting.Text) ? "/" : primarySetting.Text!.Trim(), definitions);
        return DatabaseParserEvaluator.Apply(baseSource, primarySetting.Text ?? "", definitions);
    }

    private static string UnescapeDelimiter(string value) =>
        value == @"\t" ? "\t" : value.Length == 0 ? "," : value;

    private static char? ParseQuote(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return '"';
        if (text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;
        return text.Trim()[0];
    }

    private async Task RefreshSnippetsAsync()
    {
        var snapshot = CollectDefinitions(strict: false);
        if (snapshot.Length == 0)
            return;
        string draft;
        try
        {
            draft = BuildConfiguration(family == "XML" ? source : "", snapshot);
        }
        catch (Exception ex)
        {
            foreach (var row in rows)
            {
                row.Snippet.Text = "— " + ex.Message;
                Ui.Tip(row.Snippet, ex.Message);
            }
            return;
        }
        try
        {
            StructuredEvaluationResult eval = await Task.Run(() => family switch
            {
                "Delimited" => new DelimitedParserEvaluator(draft).Evaluate(sample, cancellation.Token),
                "Key-value" => new KeyValueParserEvaluator(draft).Evaluate(sample, cancellation.Token),
                "XML" => new XmlParserEvaluator(draft).Evaluate(sample, cancellation.Token),
                "Database" => new DatabaseParserEvaluator(draft).Evaluate(sample, cancellation.Token),
                _ => new StructuredEvaluationResult(false, "Unsupported family.", [], "Unsupported family.")
            }, cancellation.Token);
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
