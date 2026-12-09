using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using ParserCore;

namespace ParserDesigner.CrossPlatform;

internal sealed class SyntaxColorizer(TextEditor editor, bool properties) : DocumentColorizingTransformer
{
    private static readonly IBrush[] Groups = new[] { "#174d91", "#a23754", "#007267", "#6544a2", "#975000", "#006085" }.Select(Brush.Parse).ToArray();
    private static readonly IBrush[] Elements = new[] { "#287133", "#855014", "#00676d", "#742aa5", "#9d3440" }.Select(Brush.Parse).ToArray();
    private static readonly IBrush[] DarkGroups = new[] { "#86baff", "#ff9cb0", "#71d9c8", "#c5a5ff", "#ffbc79", "#83d7f0" }.Select(Brush.Parse).ToArray();
    private static readonly IBrush[] DarkElements = new[] { "#88cf8b", "#ffbe7a", "#72dadd", "#d4a0ff", "#ff9da7" }.Select(Brush.Parse).ToArray();
    internal bool Enabled { get; set; } = true;
    private TextDocument? lastDocument;
    private ITextSourceVersion? version;
    private IReadOnlyList<SyntaxSpan> spans = [];

    protected override void ColorizeLine(DocumentLine line)
    {
        if (!Enabled)
            return;
        var document = editor.Document;
        if (document != lastDocument || document.Version != version)
        {
            lastDocument = document;
            version = document.Version;
            spans = properties ? EditorSyntax.Properties(document.Text) : EditorSyntax.Regex(document.Text);
        }
        // The spans are sorted and do not overlap. Start at the first one touching this line.
        int lo = 0, hi = spans.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (spans[mid].Start + spans[mid].Length <= line.Offset)
                lo = mid + 1;
            else
                hi = mid;
        }
        for (int i = lo; i < spans.Count && spans[i].Start < line.EndOffset; i++)
        {
            var span = spans[i];
            bool dark = editor.ActualThemeVariant == ThemeVariant.Dark;
            var brush = span.Kind == SyntaxKind.Group
                ? (dark ? DarkGroups : Groups)[span.Color % Groups.Length]
                : (dark ? DarkElements : Elements)[(int)span.Kind];
            ChangeLinePart(Math.Max(line.Offset, span.Start), Math.Min(line.EndOffset, span.Start + span.Length),
                part => part.TextRunProperties.SetForegroundBrush(brush));
        }
    }

    internal static void Attach(TextEditor editor, bool properties)
    {
        editor.TextArea.TextView.LineTransformers.Add(new SyntaxColorizer(editor, properties));
        // A delimiter or continuation can change coloring beyond the edited line.
        editor.TextChanged += (_, _) => editor.TextArea.TextView.Redraw();
        editor.ActualThemeVariantChanged += (_, _) => editor.TextArea.TextView.Redraw();
    }
}
