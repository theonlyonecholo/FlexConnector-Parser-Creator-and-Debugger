using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace ParserDesigner.CrossPlatform;

/// <summary>Small layout helpers shared by native windows; no Windows-specific controls or APIs.</summary>
internal static class Ui
{
    public static readonly FontFamily Mono = OperatingSystem.IsWindows()
        ? new("Cascadia Mono,Consolas,DejaVu Sans Mono,Menlo,monospace")
        : new(Program.BundledFonts + "#Cascadia Mono");

    private static readonly Lazy<WindowIcon> AppIcon = new(() =>
    {
        using var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://ConnectorParserStudio.CrossPlatform/Assets/app-icon.png"));
        return new WindowIcon(stream);
    });

    public static string LocalDataPath(string fileName)
    {
        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
            baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(baseDir))
            baseDir = Path.GetTempPath();
        return Path.Combine(baseDir, "ConnectorParserStudio", fileName);
    }

    public static TextEditor Editor(string text = "", bool readOnly = false)
    {
        var editor = NewEditor(text, readOnly);
        Appearance.Use(editor, TemplatedControl.BackgroundProperty, Appearance.EditorBackground);
        Appearance.Use(editor, TemplatedControl.ForegroundProperty, Appearance.EditorForeground);
        Appearance.Use(editor, TemplatedControl.BorderBrushProperty, Appearance.EditorBorder);
        return editor;
    }

    private static TextEditor NewEditor(string text, bool readOnly) => new()
    {
        IsReadOnly = readOnly,
        WordWrap = true,
        ShowLineNumbers = false,
        // Logs and regexes are plain text. Link elements interfere with capture coloring.
        Options = new AvaloniaEdit.TextEditorOptions { EnableHyperlinks = false, EnableEmailHyperlinks = false },
        FontFamily = Mono,
        FontSize = 14,
        MinHeight = 60,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(8),
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        Document = NewDocument(text)
    };

    private static TextDocument NewDocument(string text)
    {
        var document = new TextDocument(text);
        document.UndoStack.SizeLimit = 100;
        return document;
    }

    public static TextEditor RegexEditor(string text = "", bool readOnly = false) => SyntaxEditor(text, readOnly, properties: false);
    public static TextEditor PropertiesEditor(string text = "", bool readOnly = false) => SyntaxEditor(text, readOnly, properties: true);

    private static TextEditor SyntaxEditor(string text, bool readOnly, bool properties)
    {
        var editor = Editor(text, readOnly);
        SyntaxColorizer.Attach(editor, properties);
        return editor;
    }

    public static TextBox Input(string text = "", string hint = "")
    {
        // Height and padding come from the density style for TextBox.field.
        var box = new TextBox { Text = text, MinWidth = 0, UndoLimit = 100, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        box.Classes.Add("field");
        Tip(box, hint);
        return box;
    }

    public static TextBlock Label(string text, double size = 13) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    public static Button Button(string text, Action action, string hint = "")
    {
        var button = new Button { Content = text, MaxWidth = 320, VerticalAlignment = VerticalAlignment.Center };
        button.Classes.Add("action");
        Icons.Decorate(button, text);
        button.Click += (_, _) => action();
        Tip(button, hint);
        return button;
    }
    public static Button AsyncButton(string text, Func<Task> action, string hint = "")
    {
        var button = new Button { Content = text, MaxWidth = 320, VerticalAlignment = VerticalAlignment.Center };
        button.Classes.Add("action");
        Icons.Decorate(button, text);
        button.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (TopLevel.GetTopLevel(button) is Window owner)
                    await Error(owner, ex);
            }
        };
        Tip(button, hint);
        return button;
    }
    public static void Tip(Control control, string text)
    {
        if (text.Length == 0)
            return;
        ToolTip.SetTip(control, text);
        Avalonia.Automation.AutomationProperties.SetHelpText(control, text);
    }
    public static WrapPanel Bar(params Control[] controls)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6) };
        // Apply the same spacing to controls inserted later (format symbols,
        // event-preview actions), not only those supplied at construction.
        panel.Children.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is null)
                return;
            foreach (Control control in e.NewItems)
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                control.Margin = new Thickness(0, 3, 8, 3);
            }
        };
        foreach (var control in controls)
            panel.Children.Add(control);
        return panel;
    }
    public static StackPanel Stack(params Control[] controls)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var control in controls)
            panel.Children.Add(control);
        return panel;
    }
    public static Grid Rows(string definitions, params Control[] children)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(definitions), RowSpacing = 6 };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetRow(children[i], i);
            grid.Children.Add(children[i]);
        }
        return grid;
    }
    public static Grid Columns(string definitions, params Control[] children)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(definitions), ColumnSpacing = 12 };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetColumn(children[i], i);
            grid.Children.Add(children[i]);
        }
        return grid;
    }
    public static Border Card(Control content)
    {
        var card = new Border { Child = content, Padding = new Thickness(12), CornerRadius = new CornerRadius(8) };
        Appearance.Use(card, Border.BackgroundProperty, Appearance.CardBackground);
        return card;
    }
    /// <summary>
    /// A captioned run of related commands (File, Parser, Testing) for a wrapping toolbar. The separator, caption and
    /// first command form one unit so a caption never wraps away from its commands; the toolbar keeps its row count.
    /// </summary>
    public static Control[] Group(string caption, bool separator, params Control[] commands)
    {
        var title = new TextBlock
        {
            Text = caption.ToUpperInvariant(),
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Appearance.Use(title, TextBlock.ForegroundProperty, Appearance.SectionText);
        var lead = new StackPanel { Orientation = Orientation.Horizontal };
        if (separator)
        {
            var rule = new Border { Width = 1, Margin = new Thickness(4, 4, 12, 4) };
            Appearance.Use(rule, Border.BackgroundProperty, Appearance.GroupBorder);
            lead.Children.Add(rule);
        }
        lead.Children.Add(title);
        if (commands.Length > 0)
            lead.Children.Add(commands[0]);
        Avalonia.Automation.AutomationProperties.SetName(lead, caption);
        return [lead, .. commands.Skip(1)];
    }
    public static void Setup(Window window, string title, double width = 1000, double height = 740)
    {
        window.Title = title;
        window.Icon = AppIcon.Value;
        window.Width = width;
        window.Height = height;
        window.MinWidth = Math.Min(width, 720);
        window.MinHeight = Math.Min(height, 500);
        Appearance.Use(window, TemplatedControl.BackgroundProperty, Appearance.WindowBackground);
        window.WindowStartupLocation = window is MainWindow ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        // A window closed right after opening (Esc, a quick Cancel) must not be measured again after disposal.
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        window.Opened += (_, _) =>
        {
            FitToWorkingArea(window);
            Dispatcher.UIThread.Post(() => { if (!closed) FitToWorkingArea(window); }, DispatcherPriority.Loaded);
        };
        if (window is not MainWindow)
        {
            window.KeyDown += (_, e) =>
            {
                if (!e.Handled && e.Key == Key.Escape)
                {
                    e.Handled = true;
                    window.Close();
                }
            };
        }
    }

    /// <summary>Clamps window size, minimums, and position into the active screen working area for small or scaled displays.</summary>
    internal static void FitToWorkingArea(Window window)
    {
        if (window.WindowState != WindowState.Normal)
            return;
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        if (screen is null)
            return;
        var area = screen.WorkingArea;
        if (area.Width <= 0 || area.Height <= 0)
            return;
        double scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        double workWidth = area.Width / scale;
        double workHeight = area.Height / scale;
        // Reserve room for native title bar and window frame so close/maximize controls stay reachable.
        double maxWidth = Math.Max(420, workWidth - 16);
        double maxHeight = Math.Max(320, workHeight - 38);

        if (window.MinWidth > maxWidth)
            window.MinWidth = maxWidth;
        if (window.MinHeight > maxHeight)
            window.MinHeight = maxHeight;
        if (window.Width > maxWidth)
            window.Width = maxWidth;
        if (window.Height > maxHeight)
            window.Height = maxHeight;

        int outerPxWidth = (int)Math.Ceiling((window.Width + 16) * scale);
        int outerPxHeight = (int)Math.Ceiling((window.Height + 44) * scale);
        int minX = area.X;
        int minY = area.Y;
        int maxX = Math.Max(minX, area.Right - outerPxWidth);
        int maxY = Math.Max(minY, area.Bottom - outerPxHeight);
        var current = window.Position;
        int clampedX = Math.Clamp(current.X, minX, maxX);
        int clampedY = Math.Clamp(current.Y, minY, maxY);
        if (clampedX != current.X || clampedY != current.Y)
            window.Position = new PixelPoint(clampedX, clampedY);
    }
    public static async Task<string?> Ask(Window owner, string title, string message, params string[] choices)
    {
        var dialog = new Window();
        Setup(dialog, title, 560, 260);
        var bar = Bar(choices.Select(choice => (Control)Button(choice, () => dialog.Close(choice))).ToArray());
        dialog.Content = new Border { Padding = new Thickness(20), Child = Rows("*,Auto", new ScrollViewer { Content = Label(message, 15) }, bar) };
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                dialog.Close(null);
            }
        };
        return await dialog.ShowDialog<string?>(owner);
    }
    public static async Task Error(Window owner, Exception error) => await Ask(owner, "Unable to complete action", error.Message, "Close");
    public static async Task Guard(Window owner, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { await Error(owner, ex); }
    }
    public static void Replace(TextEditor editor, string text)
    {
        // One undo unit; highlighting never alters the document.
        using (editor.Document.RunUpdate())
            editor.Document.Replace(0, editor.Document.TextLength, text);
    }
    public static void Reset(TextEditor editor, string text)
    {
        editor.Text = text;
        editor.Document.UndoStack.ClearAll();
    }
    public static Button Help(Window owner, string topic) => Help(owner, () => topic);
    public static Button Help(Window owner, Func<string> topicProvider) =>
        AsyncButton("Help (F1)", () => Guard(owner, () => new HelpDialog(topicProvider()).ShowDialog(owner)), "Search offline help for this editor.");
    public static void HelpKey(Window window, string topic) => HelpKey(window, () => topic);
    public static void HelpKey(Window window, Func<string> topicProvider)
    {
        window.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.F1)
            {
                e.Handled = true;
                await Guard(window, () => new HelpDialog(topicProvider()).ShowDialog(window));
            }
        };
    }
}

internal sealed record Highlight(int Index, int Length, int Color, bool Selected = false, string? Background = null);

/// <summary>Paints capture backgrounds without modifying text or undo history. Offsets are UTF-16.</summary>
internal sealed class CaptureHighlighter : DocumentColorizingTransformer
{
    private static readonly IBrush[] Palette = [Brush.Parse("#bbdefb"), Brush.Parse("#ffe0b2"), Brush.Parse("#e1bee7"), Brush.Parse("#c8e6c9"), Brush.Parse("#fff9c4"), Brush.Parse("#b2ebf2")];
    private static readonly IBrush SelectedBrush = Brush.Parse("#82b1ff");
    private static readonly ConcurrentDictionary<string, IBrush> CustomBrushes = new(StringComparer.Ordinal);
    private Highlight[] orderedSpans = [];
    public IReadOnlyList<Highlight> Spans
    {
        get => orderedSpans;
        set => orderedSpans = value.OrderBy(s => s.Selected).ToArray();
    }
    protected override void ColorizeLine(DocumentLine line)
    {
        foreach (var span in orderedSpans)
        {
            int start = Math.Max(line.Offset, span.Index), end = Math.Min(line.EndOffset, span.Index + span.Length);
            if (start < end)
            {
                IBrush brush = span.Selected
                    ? SelectedBrush
                    : span.Background is { } background
                        ? CustomBrushes.GetOrAdd(background, static hex => Brush.Parse(hex))
                        : Palette[Math.Abs(span.Color) % Palette.Length];
                ChangeLinePart(start, end, element =>
                {
                    element.TextRunProperties.SetBackgroundBrush(brush);
                    element.TextRunProperties.SetForegroundBrush(Appearance.HighlightText);
                });
            }
        }
    }
    public static CaptureHighlighter Attach(TextEditor editor)
    {
        var painter = new CaptureHighlighter();
        editor.TextArea.TextView.LineTransformers.Add(painter);
        return painter;
    }
    public void Paint(TextEditor editor, IEnumerable<Highlight> spans)
    {
        orderedSpans = spans.OrderBy(s => s.Selected).ToArray();
        editor.TextArea.TextView.Redraw();
    }
}
