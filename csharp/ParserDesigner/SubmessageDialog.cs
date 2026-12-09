using System.Runtime.InteropServices;
using ParserCore;

namespace ParserDesigner;

/// <summary>Edits ordered submessage definitions and previews the selected log using the draft configuration.</summary>
internal sealed class SubmessageDialog : Form
{
    private readonly string original;
    private readonly SubmessageConfiguration model;
    private readonly TreeView tree = new() { Dock = DockStyle.Fill, HideSelection = false };
    private readonly UndoTextBox bodyToken = new() { Width = 145 };
    private readonly UndoTextBox idToken = new() { Width = 145 };
    private readonly CheckBox trim = new() { Text = "Trim submessage", AutoSize = true };
    private readonly UndoTextBox id = new() { Dock = DockStyle.Fill };
    private readonly CheckBox fallback = new() { Text = "Default for unknown IDs", AutoSize = true };
    private readonly Dictionary<string, TextBox> edits = [];
    private readonly Label selection = new() { Dock = DockStyle.Top, Height = 34, Padding = new Padding(4), Font = Theme.SubheadingFont };
    private readonly RichTextBox sample = new() { ReadOnly = true, Dock = DockStyle.Fill, DetectUrls = false };
    private readonly TextBox result = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly System.Windows.Forms.Timer highlightDebounce = new() { Interval = 180 };
    private (int Message, int Pattern)? current;
    private bool switching;
    private int highlightVersion;
    private CancellationTokenSource? highlightCancellation;
    private readonly SemaphoreSlim highlightWorker = new(1, 1);
    public string ResultSource
    {
        get; private set;
    }

    public SubmessageDialog(string source, string sampleLog = "", int selectedSubmessage = -1, int selectedPattern = -1)
    {
        original = ResultSource = source;
        model = SubmessageConfiguration.Load(source);
        Text = "Submessages — definitions and pattern order";
        Size = new Size(1150, 830);
        MinimumSize = new Size(950, 720);
        StartPosition = FormStartPosition.CenterParent;
        bodyToken.Text = model.BodyToken;
        idToken.Text = model.IdToken;
        trim.Checked = model.Trim;
        var routing = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 54, Padding = new Padding(8), AutoScroll = true, WrapContents = false };
        routing.Controls.AddRange([new Label { Text = "Submessage token:", AutoSize = true }, bodyToken,
            new Label { Text = "Message ID token:", AutoSize = true }, idToken, trim]);
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8) };
        Button Add(Control parent, string label, Action action)
        {
            var b = new Button { Text = label, AutoSize = true };
            b.Click += (_, _) => Guard(action);
            parent.Controls.Add(b);
            return b;
        }
        Add(bottom, "Apply to configuration", () => { ResultSource = BuildSource(); DialogResult = DialogResult.OK; });
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        bottom.Controls.Add(cancel);
        CancelButton = cancel;
        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 8 };
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 112, Padding = new Padding(4) };
        Add(tools, "+ Submessage", () =>
        {
            Commit();
            var message = new SubmessageDefinition { MessageId = "NEW_" + model.Messages.Count };
            message.Patterns.Add(SubmessageConfiguration.NewPattern());
            model.Messages.Add(message);
            Rebuild(model.Messages.Count - 1, 0);
        });
        Add(tools, "+ Pattern", () =>
        {
            Commit();
            if (current is not { } c)
                return;
            model.Messages[c.Message].Patterns.Add(SubmessageConfiguration.NewPattern());
            Rebuild(c.Message, model.Messages[c.Message].Patterns.Count - 1);
        });
        Add(tools, "Remove", () =>
        {
            Commit();
            if (current is not { } c)
                return;
            if (c.Pattern < 0)
                model.Messages.RemoveAt(c.Message);
            else
                model.Messages[c.Message].Patterns.RemoveAt(c.Pattern);
            Rebuild(Math.Min(c.Message, model.Messages.Count - 1), -1);
        });
        Add(tools, "↑ Earlier", () => MoveDefinition(-1));
        Add(tools, "↓ Later", () => MoveDefinition(1));
        split.Panel1.Controls.Add(tree);
        split.Panel1.Controls.Add(tools);
        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 0, Padding = new Padding(8), AutoScroll = true };
        fields.ColumnStyles.Add(new(SizeType.Absolute, 190));
        fields.ColumnStyles.Add(new(SizeType.Percent, 100));
        void Field(string label, Control edit, int height = 34)
        {
            int row = fields.RowCount++;
            fields.RowStyles.Add(new(SizeType.Absolute, height));
            fields.Controls.Add(new Label { Text = label, AutoSize = true }, 0, row);
            fields.Controls.Add(edit, 1, row);
        }
        Field("Message ID", id);
        Field("", fallback);
        foreach (string key in new[] { "regex", "fields", "types", "formats", "mappings", "mappings.delimiter", "extramappings", "extramappings.delimiter" })
        {
            var edit = new UndoTextBox
            {
                Dock = DockStyle.Fill,
                Multiline = key == "regex",
                ScrollBars = key == "regex" ? ScrollBars.Vertical : ScrollBars.None,
                Font = Theme.MonoFont
            };
            edits[key] = edit;
            Field(key, edit, key == "regex" ? 70 : 34);
            edit.TextChanged += (_, _) => ClearGroupHighlight();
        }
        sample.Text = sampleLog;
        Field("Selected full log", sample, 60);
        var test = new Button { Text = "Test log with these changes", AutoSize = true };
        async Task RunTestAsync()
        {
            try
            {
                string draft = BuildSource(validate: false);
                string input = sample.Text;
                test.Enabled = false;
                var r = await Task.Run(() => new ParserEvaluator(draft).Evaluate(input));
                if (!IsDisposed)
                    result.Text = r.Route + "\r\n" + r.Description;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException) { if (!IsDisposed) result.Text = ex.Message; }
            finally { if (!IsDisposed) test.Enabled = true; }
        }
        test.Click += async (_, _) => await RunTestAsync();
        Field("", test, 38);
        Field("Result", result, 66);
        highlightDebounce.Tick += (_, _) => { highlightDebounce.Stop(); _ = HighlightGroupAsync(); };
        void ScheduleHighlight()
        {
            highlightDebounce.Stop();
            highlightDebounce.Start();
        }
        edits["regex"].MouseUp += (_, _) => ScheduleHighlight();
        edits["regex"].KeyUp += (_, _) => ScheduleHighlight();
        bodyToken.TextChanged += (_, _) => ClearGroupHighlight();
        idToken.TextChanged += (_, _) => ClearGroupHighlight();
        id.TextChanged += (_, _) => ClearGroupHighlight();
        fallback.CheckedChanged += (_, _) => ClearGroupHighlight();
        trim.CheckedChanged += (_, _) => ClearGroupHighlight();
        split.Panel2.Controls.Add(fields);
        split.Panel2.Controls.Add(selection);
        Controls.Add(split);
        Controls.Add(routing);
        Controls.Add(bottom);
        tree.AfterSelect += (_, _) =>
        {
            if (switching)
                return;
            Commit();
            current = tree.SelectedNode?.Tag as ValueTuple<int, int>?;
            LoadCurrent();
        };
        fallback.CheckedChanged += (_, _) => id.Enabled = !fallback.Checked;
        Theme.Apply(this);
        KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.F5)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                await RunTestAsync();
            }
        };
        FormClosing += (_, _) => { highlightDebounce.Stop(); highlightCancellation?.Cancel(); };
        FormClosed += (_, _) => highlightDebounce.Dispose();
        HelpUi.Describe(bodyToken, "submessages", "Main regex token containing the submessage body (submessage.token), for example Body.");
        HelpUi.Describe(idToken, "submessages", "Token whose value selects the submessage (submessage.messageid.token), for example MessageID.");
        HelpUi.Describe(id, "submessages", "The exact ID value for this definition, for example LOGIN.");
        HelpUi.Describe(fallback, "submessages", "A default has no messageid property. It is used only for unknown IDs, not a mismatching pattern for a known ID.");
        HelpUi.Describe(trim, "submessages", "Remove leading and trailing spaces/tabs from the body before testing (trim.submessage).");
        HelpUi.Describe(tree, "submessages", "Definitions and their patterns. Select a node to edit; the first matching pattern in order wins.");
        HelpUi.Describe(sample, "submessages", "The full log from the main window or file test. Click inside a regex group to highlight its field.");
        HelpUi.Describe(result, "submessages", "Draft test result: selected route, mismatch explanation or selected field position.");
        foreach (var edit in edits)
            HelpUi.Describe(edit.Value, "submessages", edit.Key switch
            {
                "regex" => "Decoded regex for the entire submessage body. Group numbering starts again at $1.",
                "fields" => "Comma-separated target event fields in group order, e.g. event.sourceUserName,event.deviceAction.",
                "types" => "Group types in the same order as fields, e.g. String,IPAddress,Integer. The preview does not convert values.",
                "formats" => "Group formats in the same order. null marks an item without a format.",
                "mappings" => "Expressions for fields, separated by | by default; e.g. __getProtocolName($1)|$2. Executed by the connector.",
                "mappings.delimiter" => "Custom separator for mappings instead of the default |.",
                "extramappings" => "Additional event.field=expression assignments, separated by | by default, such as an event.name constant.",
                _ => "Custom separator for extramappings instead of the default |."
            });
        Shown += (_, _) => split.SplitterDistance = 300;
        Rebuild(selectedSubmessage >= 0 ? selectedSubmessage : 0, selectedPattern);
        bodyToken.ResetHistory();
        idToken.ResetHistory();
    }
    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { MessageBox.Show(this, ex.Message, "Submessages", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
    private void Commit()
    {
        if (current is not { } c || c.Message < 0 || c.Message >= model.Messages.Count)
            return;
        var m = model.Messages[c.Message];
        m.MessageId = fallback.Checked ? null : id.Text;
        if (c.Pattern >= 0 && c.Pattern < m.Patterns.Count)
            foreach (var edit in edits)
            {
                if (edit.Key != "regex" && edit.Value.Text.Length == 0)
                    m.Patterns[c.Pattern].Remove(edit.Key);
                else
                    m.Patterns[c.Pattern][edit.Key] = edit.Value.Text;
            }
        var parent = tree.Nodes.Count > c.Message ? tree.Nodes[c.Message] : null;
        if (parent is not null)
            parent.Text = $"submessage[{c.Message}]  ·  {m.MessageId ?? "DEFAULT"}";
    }
    private void LoadCurrent()
    {
        ClearGroupHighlight();
        bool valid = current is { } c && c.Message >= 0 && c.Message < model.Messages.Count;
        id.Enabled = fallback.Enabled = valid;
        foreach (var edit in edits.Values)
        {
            edit.Text = "";
            edit.Enabled = false;
            ((UndoTextBox)edit).ResetHistory();
        }
        if (!valid)
        {
            selection.Text = "Add a submessage";
            id.Clear();
            id.ResetHistory();
            return;
        }
        var value = current!.Value;
        var m = model.Messages[value.Message];
        id.Text = m.MessageId ?? "";
        fallback.Checked = m.MessageId is null;
        id.Enabled = !fallback.Checked;
        id.ResetHistory();
        selection.Text = $"submessage[{value.Message}]" + (value.Pattern >= 0 ? $".pattern[{value.Pattern}] — click inside a regex group" : "");
        if (value.Pattern < 0)
            return;
        foreach (var edit in edits)
        {
            edit.Value.Text = m.Patterns[value.Pattern].GetValueOrDefault(edit.Key, "");
            edit.Value.Enabled = true;
            ((UndoTextBox)edit.Value).ResetHistory();
        }
    }
    private void Rebuild(int s, int p)
    {
        switching = true;
        current = null;
        tree.Nodes.Clear();
        for (int i = 0; i < model.Messages.Count; i++)
        {
            var m = model.Messages[i];
            var parent = new TreeNode($"submessage[{i}]  ·  {m.MessageId ?? "DEFAULT"}") { Tag = (i, -1) };
            for (int j = 0; j < m.Patterns.Count; j++)
                parent.Nodes.Add(new TreeNode($"pattern[{j}]") { Tag = (i, j) });
            tree.Nodes.Add(parent);
        }
        if (s >= 0 && s < tree.Nodes.Count)
        {
            var parent = tree.Nodes[s];
            parent.Expand();
            tree.SelectedNode = p >= 0 && p < parent.Nodes.Count ? parent.Nodes[p] : parent;
            current = ((int, int))tree.SelectedNode.Tag!;
        }
        switching = false;
        LoadCurrent();
    }
    private void MoveDefinition(int delta)
    {
        Commit();
        if (current is not { } c)
            return;
        if (c.Pattern >= 0)
        {
            var patterns = model.Messages[c.Message].Patterns;
            int next = c.Pattern + delta;
            if (next < 0 || next >= patterns.Count)
                return;
            (patterns[c.Pattern], patterns[next]) = (patterns[next], patterns[c.Pattern]);
            Rebuild(c.Message, next);
        }
        else
        {
            int next = c.Message + delta;
            if (next < 0 || next >= model.Messages.Count)
                return;
            (model.Messages[c.Message], model.Messages[next]) = (model.Messages[next], model.Messages[c.Message]);
            Rebuild(next, -1);
        }
    }
    private string BuildSource(bool validate = true)
    {
        Commit();
        model.BodyToken = bodyToken.Text;
        model.IdToken = idToken.Text;
        model.Trim = trim.Checked;
        return model.Apply(original, validate);
    }
    private void PaintSample(Action paintAction)
    {
        if (sample.IsDisposed)
            return;
        int start = sample.SelectionStart, length = sample.SelectionLength;
        SendMessage(sample.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);
        try
        {
            paintAction();
            sample.Select(Math.Min(start, sample.TextLength), Math.Min(length, Math.Max(0, sample.TextLength - start)));
        }
        finally
        {
            SendMessage(sample.Handle, 0x000B, (IntPtr)1, IntPtr.Zero);
            sample.Invalidate();
        }
    }
    private void ClearGroupHighlight()
    {
        highlightDebounce.Stop();
        highlightVersion++;
        highlightCancellation?.Cancel();
        PaintSample(() =>
        {
            sample.SelectAll();
            sample.SelectionBackColor = sample.BackColor;
        });
    }
    private async Task HighlightGroupAsync()
    {
        ClearGroupHighlight();
        if (current is not { Pattern: >= 0 } selected)
            return;
        var group = RegexGroupMap.At(RegexGroupMap.Build(edits["regex"].Text), edits["regex"].SelectionStart);
        if (group is null)
        {
            result.Text = "The cursor is not inside a supported capturing group.";
            return;
        }
        highlightCancellation = new CancellationTokenSource();
        var cancellation = highlightCancellation.Token;
        int version = highlightVersion;
        string draftSource = BuildSource(validate: false);
        string input = sample.Text;
        try
        {
            await highlightWorker.WaitAsync(cancellation);
            ParserResult evaluated;
            try
            {
                if (IsDisposed || version != highlightVersion || cancellation.IsCancellationRequested)
                    return;
                evaluated = await Task.Run(() => new ParserEvaluator(draftSource).Evaluate(input, true, cancellation), cancellation);
            }
            finally { highlightWorker.Release(); }
            if (IsDisposed || version != highlightVersion || cancellation.IsCancellationRequested)
                return;
            if (evaluated.UsedSubmessage != selected.Message || evaluated.UsedPattern != selected.Pattern)
            {
                result.Text = $"{evaluated.Route}\r\nThe selected pattern was not used for this log. {evaluated.Description}";
                return;
            }
            var captures = evaluated.Captures.Where(c => c.Stage == "Submessage" && c.Group == group.Number).ToArray();
            PaintSample(() =>
            {
                foreach (var capture in captures.Where(c => c.Length > 0))
                {
                    sample.Select(capture.Index, capture.Length);
                    sample.SelectionBackColor = Color.LightSkyBlue;
                }
            });
            result.Text = $"{evaluated.Route} — group {group.Number} ({group.Name})\r\n" +
                (captures.Length == 0 ? "The group did not capture anything in this log." : string.Join("; ", captures.Select(c => $"{c.Name}: position {c.Index}, length {c.Length}")));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            if (!IsDisposed && version == highlightVersion)
                result.Text = ex.Message;
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);
}
