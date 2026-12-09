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

/// <summary>Message painting, capture/token highlighting and caret-driven navigation.</summary>
internal sealed partial class MainWindow
{
    private void ScrollMessageTo(int offset, int length)
    {
        if (offset < 0 || offset + length > Message.Document.TextLength)
            return;
        Message.Select(offset, length);
        var loc = Message.Document.GetLocation(offset);
        Message.ScrollTo(loc.Line, loc.Column);
    }
    private void PaintJson(JsonExtractedToken? selected = null, JsonLeaf? selectedLeaf = null)
    {
        var spans = new List<Highlight>();
        if (CurrentJsonEvent is { } ev)
            foreach (var token in ev.Tokens)
                if (token.Found && token.ValueIndex >= 0 && token.ValueLength > 0)
                    spans.Add(new(token.ValueIndex, token.ValueLength, token.Index, token == selected));
        if (selectedLeaf is { ValueIndex: >= 0, ValueLength: > 0 })
            spans.Add(new(selectedLeaf.ValueIndex, selectedLeaf.ValueLength, 0, Selected: true));
        painter.Paint(Message, spans);
        int targetIndex = selected is { Found: true, ValueIndex: >= 0 } ? selected.ValueIndex
            : selectedLeaf is { ValueIndex: >= 0 } ? selectedLeaf.ValueIndex : -1;
        int targetLength = selected is { Found: true, ValueIndex: >= 0 } ? selected.ValueLength
            : selectedLeaf is { ValueIndex: >= 0 } ? selectedLeaf.ValueLength : 0;
        if (targetIndex >= 0)
            ScrollMessageTo(targetIndex, targetLength);
    }
    private void PaintStructured(StructuredExtractedToken? selected = null, StructuredLeaf? selectedLeaf = null)
    {
        var spans = new List<Highlight>();
        if (CurrentStructuredEvent is { } ev)
            foreach (var token in ev.Tokens)
                if (token.Found && token.ValueIndex >= 0 && token.ValueLength > 0)
                    spans.Add(new(token.ValueIndex, token.ValueLength, token.Index, token == selected));
        if (selectedLeaf is { ValueIndex: >= 0, ValueLength: > 0 })
            spans.Add(new(selectedLeaf.ValueIndex, selectedLeaf.ValueLength, 0, Selected: true));
        painter.Paint(Message, spans);
        int targetIndex = selected is { Found: true, ValueIndex: >= 0 } ? selected.ValueIndex
            : selectedLeaf is { ValueIndex: >= 0 } ? selectedLeaf.ValueIndex : -1;
        int targetLength = selected is { Found: true, ValueIndex: >= 0 } ? selected.ValueLength
            : selectedLeaf is { ValueIndex: >= 0 } ? selectedLeaf.ValueLength : 0;
        if (targetIndex >= 0)
            ScrollMessageTo(targetIndex, targetLength);
    }
    private void Paint(DebugRow? selected = null, int? group = null)
    {
        if (elementPreview is { IsPartial: true, PartialSpan: { } span })
        {
            painter.Paint(Message, [new Highlight(span.Index, span.Length, 1)]);
            return;
        }
        painter.Paint(Message, result?.Rows.Where(r => r.Success).Select(r => new Highlight(r.Index, r.Length, r.Group == 0 ? 4 : r.Group - 1, r == selected || r.Group == group)) ?? []);
        if (selected is { Success: true, Index: >= 0 })
            ScrollMessageTo(selected.Index, selected.Length);
    }
    private static string TruncatePreview(string? text, int max = 120) =>
        string.IsNullOrEmpty(text) ? "" : text.Length <= max ? text : text[..max] + "…";
    private static bool TryParsePropertyLine(string line, out string key, out string value)
    {
        key = "";
        value = "";
        string trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == '!')
            return false;
        int sep = -1;
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] == '\\' && i + 1 < trimmed.Length)
            {
                i++;
                continue;
            }
            if (trimmed[i] is '=' or ':')
            {
                sep = i;
                break;
            }
        }
        if (sep <= 0)
            return false;
        key = trimmed[..sep].Trim();
        value = trimmed[(sep + 1)..].Trim();
        return key.Length > 0;
    }
    private static List<string> ExtractExpressionIdentifiers(string rhs)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string trimmed = rhs.Trim();
        if (trimmed.Length > 0 && seen.Add(trimmed))
            names.Add(trimmed);
        bool inQuotes = false;
        int i = 0;
        while (i < trimmed.Length)
        {
            char c = trimmed[i];
            if (c == '\\' && inQuotes && i + 1 < trimmed.Length)
            {
                i += 2;
                continue;
            }
            if (c == '"')
            {
                inQuotes = !inQuotes;
                i++;
                continue;
            }
            if (!inQuotes && (char.IsLetter(c) || c == '_'))
            {
                int start = i;
                while (i < trimmed.Length && (char.IsLetterOrDigit(trimmed[i]) || trimmed[i] == '_'))
                    i++;
                string id = trimmed[start..i];
                if (!id.StartsWith("__", StringComparison.Ordinal) && seen.Add(id))
                    names.Add(id);
                continue;
            }
            i++;
        }
        return names;
    }
    private void HighlightPropertyInMessage()
    {
        if (loading || closing || tabs.SelectedIndex != 0 || Source.Document.TextLength == 0)
            return;
        int offset = Math.Clamp(Source.CaretOffset, 0, Source.Document.TextLength);
        var line = Source.Document.GetLineByOffset(offset);
        string lineText = Source.Document.GetText(line.Offset, line.Length);
        if (!TryParsePropertyLine(lineText, out string key, out string rhs))
            return;

        string family = ParserFamily;

        // 1. token[N].* property line
        if (key.StartsWith("token[", StringComparison.Ordinal))
        {
            int close = key.IndexOf(']');
            if (close > 6 && int.TryParse(key.AsSpan(6, close - 6), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int tokenIndex))
            {
                HighlightTokenByIndex(family, tokenIndex, key);
                return;
            }
        }

        // 2. event.*, submessage.*token, or severity.map.* referencing declared token name(s)
        if (key.StartsWith("event.", StringComparison.Ordinal) ||
            key is "submessage.token" or "submessage.messageid.token" ||
            key.StartsWith("conditionalmap.", StringComparison.Ordinal))
        {
            var candidates = ExtractExpressionIdentifiers(rhs);
            if (candidates.Count > 0)
                HighlightTokenByNames(family, candidates, key);
        }
    }
    private void HighlightTokenByIndex(string family, int tokenIndex, string propertyKey)
    {
        if (family == "JSON" && CurrentJsonEvent is { } jev)
        {
            var tok = jev.Tokens.FirstOrDefault(t => t.Index == tokenIndex);
            if (tok is null)
                return;
            if (tok.Found && tok.ValueIndex >= 0)
            {
                PaintJson(selected: tok);
                SetStatus($"{propertyKey} → token[{tok.Index}] {tok.Name} ({tok.Location}) = {TruncatePreview(tok.Value)}", "ok");
            }
            else
            {
                PaintJson();
                SetStatus($"{propertyKey} → token[{tok.Index}] {tok.Name} ({tok.Location}): not found in current Message.", "warn");
            }
            return;
        }
        if (IsStructuredFamily(family) && CurrentStructuredEvent is { } sev)
        {
            var tok = sev.Tokens.FirstOrDefault(t => t.Index == tokenIndex);
            if (tok is null)
                return;
            if (tok.Found && tok.ValueIndex >= 0)
            {
                PaintStructured(selected: tok);
                SetStatus($"{propertyKey} → token[{tok.Index}] {tok.Name} ({tok.Selector}) = {TruncatePreview(tok.Value)}", "ok");
            }
            else
            {
                PaintStructured();
                SetStatus($"{propertyKey} → token[{tok.Index}] {tok.Name} ({tok.Selector}): not found in current Message.", "warn");
            }
            return;
        }
        if (family == "Regex" && result is not null)
        {
            int groupNo = tokenIndex + 1;
            var row = result.Rows.FirstOrDefault(r => r.Group == groupNo && r.Success);
            if (row is not null)
            {
                Paint(selected: row, group: groupNo);
                SetStatus($"{propertyKey} → group {groupNo} = {TruncatePreview(row.Value)}", "ok");
            }
            else
            {
                Paint(group: groupNo);
                SetStatus($"{propertyKey} → group {groupNo}: no capture in current Message.", "warn");
            }
        }
    }
    private void HighlightTokenByNames(string family, IReadOnlyList<string> candidates, string propertyKey)
    {
        var candidateSet = new HashSet<string>(candidates, StringComparer.Ordinal);
        if (family == "JSON" && CurrentJsonEvent is { } jev)
        {
            var tok = jev.Tokens.LastOrDefault(t => candidateSet.Contains(t.Name) && t.Found && t.ValueIndex >= 0)
                ?? jev.Tokens.FirstOrDefault(t => candidateSet.Contains(t.Name));
            if (tok is null)
                return;
            if (tok.Found && tok.ValueIndex >= 0)
            {
                PaintJson(selected: tok);
                SetStatus($"{propertyKey} → token[{tok.Index}] {tok.Name} ({tok.Location}) = {TruncatePreview(tok.Value)}", "ok");
            }
            else
            {
                PaintJson();
                SetStatus($"{propertyKey} → token[{tok.Index}] {tok.Name} ({tok.Location}): not found in current Message.", "warn");
            }
            return;
        }
        if (IsStructuredFamily(family) && CurrentStructuredEvent is { } sev)
        {
            var tok = sev.Tokens.LastOrDefault(t => candidateSet.Contains(t.Name) && t.Found && t.ValueIndex >= 0)
                ?? sev.Tokens.FirstOrDefault(t => candidateSet.Contains(t.Name));
            if (tok is null)
                return;
            if (tok.Found && tok.ValueIndex >= 0)
            {
                PaintStructured(selected: tok);
                SetStatus($"{propertyKey} → token[{tok.Index}] {tok.Name} ({tok.Selector}) = {TruncatePreview(tok.Value)}", "ok");
            }
            else
            {
                PaintStructured();
                SetStatus($"{propertyKey} → token[{tok.Index}] {tok.Name} ({tok.Selector}): not found in current Message.", "warn");
            }
            return;
        }
        if (family == "Regex" && result is not null)
        {
            try
            {
                var doc = new PropertiesDocument(Source.Text);
                int count = int.TryParse(doc.Get("token.count"), out int n) ? Math.Clamp(n, 0, 5000) : 0;
                for (int i = 0; i < count; i++)
                {
                    string name = doc.Get($"token[{i}].name");
                    if (!candidateSet.Contains(name))
                        continue;
                    int groupNo = i + 1;
                    var row = result.Rows.FirstOrDefault(r => r.Group == groupNo && r.Success);
                    if (row is not null)
                    {
                        Paint(selected: row, group: groupNo);
                        SetStatus($"{propertyKey} → token[{i}] {name} = {TruncatePreview(row.Value)}", "ok");
                        return;
                    }
                }
            }
            catch (FormatException) { }
        }
    }
    private void HighlightGroup()
    {
        if (selectingElement || ParserFamily != "Regex")
            return;
        if ((tabs.SelectedIndex == 1 || elementPreview?.IsPartial == true) && elementResults.Count > 0)
        {
            int caret = Pattern.CaretOffset;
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
        if (result is null)
            return;
        int position = Pattern.CaretOffset;
        var group = RegexGroupMap.At(groups, position);
        Paint(group: group?.Number);
        if (group is null)
            return;
        var rows = result.Rows.Where(r => r.Group == group.Number && r.Success).ToArray();
        status.Text = rows.Length == 0 ? $"Group {group.Number}: no capture." : $"Group {group.Number}: {rows.Length} captures; " + string.Join(", ", rows.Take(12).Select(r => $"position {r.Index}, length {r.Length}"));
    }
    private void MoveCapture(int delta)
    {
        int count = captures.ItemCount;
        if (count > 0)
            captures.SelectedIndex = Math.Clamp(captures.SelectedIndex + delta, 0, count - 1);
    }
}
