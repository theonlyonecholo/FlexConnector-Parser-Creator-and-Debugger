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

/// <summary>File, template, pattern synchronisation and dialog commands.</summary>
internal sealed partial class MainWindow
{
    internal void WritePattern()
    {
        var doc = new PropertiesDocument(Source.Text);
        WriteWorkingPatternToDoc(doc, ParserFamily, Pattern.Text);
        Ui.Replace(Source, doc.Source);
    }
    private async Task ReadPatternAsync()
    {
        var doc = new PropertiesDocument(Source.Text);
        string family = ParserFamily;
        if (family == "Regex" && !doc.Values.ContainsKey("regex"))
            throw new FormatException("The regex property is missing.");
        string value = ReadWorkingPatternFromDoc(doc, family);
        if (Pattern.Text != value && await Ui.Ask(this, "Replace working value", "Replace the working expression/setting with the configuration value?", "Replace", "Cancel") != "Replace")
            return;
        Ui.Replace(Pattern, value);
        if (family == "Regex")
            trim.IsChecked = doc.Get("trim.message").Equals("true", StringComparison.OrdinalIgnoreCase);
    }
    private async Task<bool> SynchronizeAsync()
    {
        var doc = new PropertiesDocument(Source.Text);
        string family = ParserFamily;
        if (IsPatternSynced(doc, family, Pattern.Text))
            return true;
        string heading = family == "Regex" ? "Synchronize regex" : $"Synchronize {family} setting";
        string prompt = family == "Regex"
            ? "The working regex differs from the configuration. Which value should this action use?"
            : $"The working {family} setting differs from the configuration. Which value should this action use?";
        var choice = await Ui.Ask(this, heading, prompt, "Write working regex", "Use configuration", "Cancel");
        if (choice == "Write working regex")
            WritePattern();
        return choice is "Write working regex" or "Use configuration";
    }
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!IsDirty)
            return true;
        var answer = await Ui.Ask(this, "Unsaved changes", "Save your parser changes before continuing?", "Save", "Discard", "Cancel");
        if (answer == "Discard")
            return true;
        if (answer != "Save")
            return false;
        bool saved = false;
        await Ui.Guard(this, async () => saved = await SaveAsync(false));
        return saved;
    }
    private static FilePickerFileType PropertiesType => new("connector parser parser") { Patterns = ["*.properties"] };
    private async Task NewParserAsync()
    {
        if (!await ConfirmDiscardAsync())
            return;
        var template = await new NewParserDialog().ShowDialog<ParserTemplate?>(this);
        if (template is null || closing)
            return;
        ApplyTemplate(template);
        await AnalyzeAsync();
    }
    internal void ApplyTemplate(ParserTemplate template)
    {
        var doc = new PropertiesDocument(template.Source);
        loading = true;
        try
        {
            Ui.Reset(Source, template.Source);
            Ui.Reset(Pattern, ReadWorkingPatternFromDoc(doc, template.Family));
            Ui.Reset(Message, template.SampleMessage);
            trim.IsChecked = doc.Get("trim.message").Equals("true", StringComparison.OrdinalIgnoreCase);
            path = null;
            savedSource = Source.Text;
            savedPattern = Pattern.Text;
        }
        finally { loading = false; }
        UpdateModeUi();
        UpdateTitle();
    }
    private async Task OpenAsync()
    {
        if (!await ConfirmDiscardAsync())
            return;
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Open parser",
            FileTypeFilter = [PropertiesType, FilePickerFileTypes.All]
        });
        if (files.Count == 0)
            return;
        string file = files[0].TryGetLocalPath() ?? throw new IOException("Select a local file.");
        string source = await Task.Run(() =>
        {
            if (new FileInfo(file).Length > 8 * 1024 * 1024)
                throw new IOException("Parser files are limited to 8 MB.");
            return PropertiesDocument.ReadSource(file);
        });
        if (closing)
            return;
        PropertiesDocument? doc = null;
        try
        {
            doc = new(source);
        }
        catch (FormatException) { /* Load malformed configuration so it can be repaired. */ }
        var inspection = doc is null ? null : ParserInspection.Inspect(source, file);
        if (inspection is { Supported: false, Family: not "Unknown" })
        {
            await new EventPreviewDialog(source, Message.Text, Path.GetDirectoryName(file), file).ShowDialog(this);
            return;
        }
        loading = true;
        try
        {
            Ui.Reset(Source, source);
            Ui.Reset(Pattern, doc is null ? "" : ReadWorkingPatternFromDoc(doc, inspection!.Family));
            trim.IsChecked = doc?.Get("trim.message").Equals("true", StringComparison.OrdinalIgnoreCase) == true;
            path = file;
            savedSource = Source.Text;
            savedPattern = Pattern.Text;
        }
        finally { loading = false; }
        UpdateModeUi();
        UpdateTitle();
        if (doc is null || inspection?.Family == "Unknown")
        {
            await CheckConfigurationAsync();
            return;
        }
        await AnalyzeAsync();
    }
    private async Task<bool> SaveAsync(bool saveAs)
    {
        if (!await SynchronizeAsync())
            return false;
        string family = ParserFamily;
        string? target = path;
        if (saveAs || target is null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Save parser",
                SuggestedFileName = Path.GetFileName(path) ?? SuggestedFileNameForFamily(family),
                DefaultExtension = "properties",
                FileTypeChoices = [PropertiesType]
            });
            if (file is null)
                return false;
            target = file.TryGetLocalPath() ?? throw new IOException("Select a local file.");
        }
        string sourceText = Source.Text;
        var doc = new PropertiesDocument(sourceText);
        await Task.Run(() => doc.Save(target));
        if (closing)
            return true;
        path = target;
        savedSource = sourceText;
        if (IsPatternSynced(doc, family, Pattern.Text))
            savedPattern = Pattern.Text;
        UpdateTitle();
        status.Text = "Saved " + path;
        return true;
    }
    private async Task LoadMessageAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Load message",
            FileTypeFilter = [FilePickerFileTypes.All]
        });
        if (files.Count == 0)
            return;
        // Structured documents (JSON/NDJSON, XML, CSV...) can hold many events; regex previews stay smaller.
        int limit = ParserFamily == "Regex" ? 1024 * 1024 : JsonParserEvaluator.MaxInputLength;
        string limitText = limit >= 4 * 1024 * 1024 ? "4 MB" : "1 MB";
        await using var stream = await files[0].OpenReadAsync();
        bool tooLarge = stream.CanSeek && stream.Length > limit;
        var content = new StringBuilder();
        if (!tooLarge)
        {
            using var reader = new StreamReader(stream);
            var buffer = new char[4096];
            int read;
            while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                if (content.Length + read > limit)
                {
                    tooLarge = true;
                    break;
                }
                content.Append(buffer, 0, read);
            }
        }
        if (tooLarge)
        {
            if (await Ui.Ask(this, "File too large for Message",
                $"Message holds up to {limitText} for interactive preview. Open Test log file… to evaluate every event in this file (up to 32 MB and 50,000 events)?",
                "Open Test log file…", "Cancel") == "Open Test log file…")
                await OpenBatchAsync();
            return;
        }
        if (!closing)
            Ui.Replace(Message, content.ToString());
    }
    private async Task EditTokensAsync()
    {
        string family = ParserFamily;
        if (family == "JSON")
        {
            string? updatedJson = await new JsonTokensDialog(Source.Text, Message.Text, Pattern.Text).ShowDialog<string?>(this);
            if (updatedJson is not null)
            {
                var doc = new PropertiesDocument(updatedJson);
                Ui.Replace(Source, updatedJson);
                Ui.Replace(Pattern, ReadWorkingPatternFromDoc(doc, family));
            }
            return;
        }
        if (IsStructuredFamily(family))
        {
            string? updatedStructured = await new StructuredTokensDialog(family, Source.Text, Message.Text, Pattern.Text).ShowDialog<string?>(this);
            if (updatedStructured is not null)
            {
                var doc = new PropertiesDocument(updatedStructured);
                Ui.Replace(Source, updatedStructured);
                Ui.Replace(Pattern, ReadWorkingPatternFromDoc(doc, family));
            }
            return;
        }
        string? updated = await new TokensDialog(Source.Text, Pattern.Text, Message.Text, Options, entire.IsChecked == true, trim.IsChecked == true, (int)(timeout.Value ?? 250)).ShowDialog<string?>(this);
        if (updated is not null)
            Ui.Replace(Source, updated);
    }
    private async Task EditSubmessagesAsync()
    {
        string family = ParserFamily;
        if (family != "Regex")
            throw new FormatException($"Submessages apply to regex parsers. For {family} parsers, configure tokens, conditional maps, or extra processors.");
        if (!await SynchronizeAsync())
            return;
        string? updated = await new SubmessagesDialog(Source.Text, Message.Text).ShowDialog<string?>(this);
        if (updated is not null)
            Ui.Replace(Source, updated);
    }
    private async Task EditMappingAsync()
    {
        string? updated = await new MappingDialog(Source.Text, Message.Text, Pattern.Text, Options, entire.IsChecked == true, trim.IsChecked == true, (int)(timeout.Value ?? 250)).ShowDialog<string?>(this);
        if (updated is not null)
            Ui.Replace(Source, updated);
    }
    private async Task EditCategoryMapsAsync()
    {
        if (!await SynchronizeAsync())
            return;
        if (path is null && !await SaveAsync(false))
            return;
        string? updated = await new CategoryMapDialog(Source.Text, Path.GetDirectoryName(path!)!).ShowDialog<string?>(this);
        if (updated is not null && updated != Source.Text)
            Ui.Replace(Source, updated);
    }
    private void MoveElement(int direction)
    {
        tabs.SelectedIndex = 1;
        string family = ParserFamily;
        int total = family == "JSON" ? jsonLeaves.Count : IsStructuredFamily(family) ? structuredLeaves.Count : elementResults.Count;
        if (total == 0)
        {
            status.Text = family == "Regex"
                ? "No element preview. Run F5 and check Diagnostics for unsupported syntax or errors."
                : $"No {family} fields found. Paste valid sample input into Message and press F5.";
            return;
        }
        elements.SelectedIndex = Math.Clamp(elements.SelectedIndex < 0 ? 0 : elements.SelectedIndex + direction, 0, total - 1);
        elements.ScrollIntoView(elements.SelectedItem!);
    }
    private void SelectElement(bool selectRegex = true)
    {
        if (selectingElement)
            return;
        string family = ParserFamily;
        if (family == "JSON")
        {
            if (elements.SelectedIndex < 0 || elements.SelectedIndex >= jsonLeaves.Count)
                return;
            var leaf = jsonLeaves[elements.SelectedIndex];
            PaintJson(selectedLeaf: leaf);
            status.Text = $"JSON field {elements.SelectedIndex + 1}/{jsonLeaves.Count}: {leaf.Path} ({leaf.SuggestedType}) = {leaf.Value[..Math.Min(120, leaf.Value.Length)]}";
            return;
        }
        if (IsStructuredFamily(family))
        {
            if (elements.SelectedIndex < 0 || elements.SelectedIndex >= structuredLeaves.Count)
                return;
            var leaf = structuredLeaves[elements.SelectedIndex];
            PaintStructured(selectedLeaf: leaf);
            status.Text = $"{family} field {elements.SelectedIndex + 1}/{structuredLeaves.Count}: {leaf.Selector} ({leaf.SuggestedType}) = {leaf.Value[..Math.Min(120, leaf.Value.Length)]}";
            return;
        }
        if (elements.SelectedIndex < 0 || elements.SelectedIndex >= elementResults.Count)
            return;
        var element = elementResults[elements.SelectedIndex];
        selectingElement = true;
        try
        {
            // Caret-driven highlighting must never turn typed text into a replacement selection.
            if (selectRegex)
                Pattern.Select(element.Start, element.Length);
        }
        finally { selectingElement = false; }
        painter.Paint(Message, element.Captures.Select(s => new Highlight(s.Index, s.Length, 0, true)));
        if (element.Captures.FirstOrDefault() is { } first)
        {
            Message.Select(first.Index, first.Length);
            Message.ScrollToLine(Message.Document.GetLineByOffset(first.Index).LineNumber);
        }
        else
            Message.Select(0, 0);
        status.Text = (elementPreview?.IsPartial == true ? "PARTIAL · full match failed · " : "") + $"Element {elements.SelectedIndex + 1}/{elementResults.Count}: {element.Expression} — " + (element.Captures.Count == 0 ? "no capture in this preview" : $"{element.Captures.Count} capture(s); first position {element.Captures[0].Index}, length {element.Captures[0].Length}. Zero length means an assertion or empty match.");
    }
    private async Task EditAdvancedAsync()
    {
        string? updated = await new AdvancedDialog(Source.Text).ShowDialog<string?>(this);
        if (updated is not null)
            Ui.Replace(Source, updated);
    }
    private async Task OpenBatchAsync()
    {
        if (!await SynchronizeAsync())
            return;
        string? inspectionName = InspectionName;
        var batch = new BatchWindow(Source.Text, path is null ? null : Path.GetDirectoryName(path), inspectionName);
        await batch.ShowDialog(this);
        if (batch.ConfigurationSource != Source.Text)
        {
            var doc = new PropertiesDocument(batch.ConfigurationSource);
            string batchFamily = ParserInspection.Inspect(batch.ConfigurationSource, inspectionName).Family;
            Ui.Replace(Source, batch.ConfigurationSource);
            Ui.Replace(Pattern, ReadWorkingPatternFromDoc(doc, batchFamily));
            trim.IsChecked = doc.Get("trim.message").Equals("true", StringComparison.OrdinalIgnoreCase);
            UpdateModeUi();
        }
    }
}
