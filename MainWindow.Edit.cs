using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.UI;

namespace Texticle;

public sealed partial class MainWindow
{
    private enum Fallback { Word, Document }

    private int indentWidth;
    private bool autoIndent = true;
    private TextSurface Editor => ActiveDocument.Editor;
    private int TabWidth => indentWidth == 0 ? 4 : indentWidth;
    private string IndentUnit => indentWidth == 0 ? "\t" : new string(' ', indentWidth);

    // ---- Plumbing: every edit goes through the selection so it lands on the undo stack as one step ----

    private void Apply(int start, int length, string replacement, int selectStart, int selectLength)
    {
        var editor = Editor;
        if (length != replacement.Length || !editor.Text.AsSpan(start, length).SequenceEqual(replacement))
        {
            editor.Replace(start, length, replacement);
        }
        editor.Select(selectStart, selectLength);
        RevealRange(editor, selectStart, selectLength);
    }

    /// <summary>The whole lines the selection touches. A selection that ends at a line start does not include that line.</summary>
    private (string Text, int Start, int End) LineBlock()
    {
        var editor = Editor;
        string text = editor.Text;
        int from = editor.SelectionStart, to = from + editor.SelectionLength;
        if (to > from && text[to - 1] == '\r') to--;
        int start = from == 0 ? 0 : text.LastIndexOf('\r', from - 1) + 1;
        int end = text.IndexOf('\r', to);
        return (text, start, end < 0 ? text.Length : end);
    }

    /// <summary>Changes the selected lines, or the whole document when nothing is selected.</summary>
    private void Lines(Func<string, string> change, string verb)
    {
        var editor = Editor;
        int caret = editor.SelectionStart;
        bool whole = editor.SelectionLength == 0;
        var (text, start, end) = whole ? (editor.Text, 0, editor.Text.Length) : LineBlock();
        string before = text[start..end], after = change(before);
        int count = before.Count(c => c == '\r') + 1, removed = count - (after.Count(c => c == '\r') + 1);
        if (before == after) { Note(verb == "Checked" ? "Nothing to remove" : "Nothing to change"); return; }
        if (whole) Apply(start, end - start, after, Math.Min(caret, after.Length), 0);
        else Apply(start, end - start, after, start, after.Length);
        Note(removed > 0 ? $"Removed {removed:N0} {(removed == 1 ? "line" : "lines")}" :
            verb == "Checked" ? "Lines updated" : $"{verb} {count:N0} {(count == 1 ? "line" : "lines")}");
    }

    /// <summary>Changes the lines under the selection and keeps the caret where it was in the text.</summary>
    private void LinesInPlace(Func<string, string> change)
    {
        var editor = Editor;
        int caret = editor.SelectionStart;
        bool single = editor.SelectionLength == 0;
        var (text, start, end) = LineBlock();
        string before = text[start..end], after = change(before);
        if (single) Apply(start, end - start, after, Math.Clamp(caret + after.Length - before.Length, start, start + after.Length), 0);
        else Apply(start, end - start, after, start, after.Length);
    }

    private void Selection(Func<string, string> change, Fallback fallback)
    {
        var editor = Editor;
        string text = editor.Text;
        int start = editor.SelectionStart, length = editor.SelectionLength, caret = start;
        bool whole = false;
        if (length == 0)
        {
            if (fallback == Fallback.Word) { var word = TextTools.WordAt(text, start); start = word.Start; length = word.End - word.Start; }
            else { start = 0; length = text.Length; whole = true; }
            if (length == 0) { Note("Select some text first"); return; }
        }
        string after = change(text.Substring(start, length));
        if (editor is RichSurface rich && after.Length == length)
        {
            rich.Recase(start, after);
            rich.Select(start, length);
            return;
        }
        if (whole) Apply(start, length, after, Math.Min(caret, after.Length), 0);
        else Apply(start, length, after, start, after.Length);
    }

    private void InsertText(string value)
    {
        var editor = Editor;
        int start = editor.SelectionStart;
        value = TextTools.Normalize(value);
        Apply(start, editor.SelectionLength, value, start + value.Length, 0);
    }

    private static void RevealRange(TextSurface surface, int start, int length)
    {
        if (surface is RichSurface rich) { rich.Reveal(); return; }
        var editor = ((PlainSurface)surface).Box;
        editor.UpdateLayout();
        if (VisualTreeHelper.GetChildrenCount(editor) == 0 ||
            VisualTreeHelper.GetChild(editor, 0) is not FrameworkElement template ||
            template.FindName("ContentElement") is not ScrollViewer scroll || scroll.ViewportHeight <= 0) return;
        string text = editor.Text;
        Rect At(int index)
        {
            if (text.Length == 0) return new Rect(0, 0, 0, editor.FontSize * 1.35);
            if (index < text.Length) return editor.GetRectFromCharacterIndex(index, false);
            var last = editor.GetRectFromCharacterIndex(text.Length - 1, true);
            return text[^1] == '\r' ? new Rect(0, last.Bottom, 0, last.Height) : last;
        }
        Rect first = At(start), caret = At(start + length);
        double top = Math.Min(first.Top, caret.Top), bottom = Math.Max(first.Bottom, caret.Bottom);
        if (bottom - top > scroll.ViewportHeight) bottom = top + first.Height;
        double? x = null, y = null;
        if (top < scroll.VerticalOffset) y = Math.Max(0, top - 24);
        else if (bottom > scroll.VerticalOffset + scroll.ViewportHeight) y = Math.Min(scroll.ScrollableHeight, bottom - scroll.ViewportHeight + 24);
        if (caret.X < scroll.HorizontalOffset || caret.X > scroll.HorizontalOffset + scroll.ViewportWidth - 8)
            x = Math.Clamp(caret.X - 48, 0, scroll.ScrollableWidth);
        if (x.HasValue || y.HasValue) scroll.ChangeView(x, y, null, disableAnimation: true);
    }

    // ---- Selection colour ----

    private Color SelectionColor()
    {
        // A mid-tone of the app colour: solid enough to read against the glass, dark enough for the white selected text.
        double light = (accent.R * 299 + accent.G * 587 + accent.B * 114) / 255000.0;
        return light > 0.46 ? Shade(accent, 0, 0.46 / light) : light < 0.3 ? Shade(accent, 255, 0.7 / (1 - light)) : accent;
    }

    private void ApplySelectionBrush(TextSurface editor)
    {
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
        {
            editor.SetHighlight(null, null);
            return;
        }
        var color = SelectionColor();
        editor.SetHighlight(new SolidColorBrush(color), new SolidColorBrush(Color.FromArgb(170, color.R, color.G, color.B)));
    }

    // ---- Keys ----

    private void TabKey(bool outdent)
    {
        var editor = Editor;
        if (displayed is { ShowStartSurface: true }) BeginWriting();
        if (editor is RichSurface rich) { if (!outdent) rich.Type("\t"); return; }
        string text = editor.Text;
        int start = editor.SelectionStart, length = editor.SelectionLength;
        if (outdent) { OutdentLines(); return; }
        if (text.AsSpan(start, length).Contains('\r')) { IndentLines(); return; }
        string unit = "\t";
        if (indentWidth > 0)
        {
            int lineStart = start == 0 ? 0 : text.LastIndexOf('\r', start - 1) + 1;
            unit = new string(' ', indentWidth - (start - lineStart) % indentWidth);
        }
        Apply(start, length, unit, start + unit.Length, 0);
    }

    private static bool ContinuesLists(EditorDocument doc) =>
        Path.GetExtension(doc.FilePath ?? "").ToLowerInvariant() is "" or ".md" or ".markdown" or ".txt" or ".text";

    /// <summary>Enter keeps the indentation of the current line and continues a list. False leaves the key to the text box.</summary>
    private bool SmartEnter(EditorDocument doc)
    {
        var editor = doc.Editor;
        string text = editor.Text;
        int start = editor.SelectionStart, length = editor.SelectionLength;
        int lineStart = start == 0 ? 0 : text.LastIndexOf('\r', start - 1) + 1;
        string before = text[lineStart..start];
        string insert = "\r" + before[..TextTools.IndentLength(before)];
        if (length == 0 && ContinuesLists(doc))
        {
            var (isList, next) = TextTools.ContinueList(before);
            bool atEnd = start == text.Length || text[start] == '\r';
            if (isList && next == null && atEnd) { Apply(lineStart, start - lineStart, "", lineStart, 0); return true; }
            if (isList && next != null) insert = "\r" + next;
        }
        if (insert.Length == 1) return false;
        Apply(start, length, insert, start + insert.Length, 0);
        return true;
    }

    // ---- Line commands ----

    private void Duplicate()
    {
        var editor = Editor;
        int start = editor.SelectionStart, length = editor.SelectionLength;
        if (length > 0)
        {
            string selected = editor.Text.Substring(start, length);
            Apply(start + length, 0, selected, start + length, length);
            return;
        }
        var block = LineBlock();
        string line = block.Text[block.Start..block.End];
        Apply(block.End, 0, "\r" + line, start + line.Length + 1, 0);
    }

    private void MoveLines(int direction)
    {
        var editor = Editor;
        int selectStart = editor.SelectionStart, selectLength = editor.SelectionLength;
        var (text, start, end) = LineBlock();
        string block = text[start..end];
        if (direction < 0)
        {
            if (start == 0) return;
            int above = start == 1 ? 0 : text.LastIndexOf('\r', start - 2) + 1;
            string previous = text[above..(start - 1)];
            Apply(above, end - above, block + "\r" + previous, selectStart - previous.Length - 1, selectLength);
        }
        else
        {
            if (end == text.Length) return;
            int below = text.IndexOf('\r', end + 1);
            if (below < 0) below = text.Length;
            string next = text[(end + 1)..below];
            Apply(start, below - start, next + "\r" + block, selectStart + next.Length + 1, selectLength);
        }
    }

    private void DeleteLines()
    {
        var (text, start, end) = LineBlock();
        if (end < text.Length) Apply(start, end - start + 1, "", start, 0);
        else if (start > 0) Apply(start - 1, end - start + 1, "", start >= 2 ? text.LastIndexOf('\r', start - 2) + 1 : 0, 0);
        else Apply(0, text.Length, "", 0, 0);
    }

    private void JoinLines()
    {
        var (text, start, end) = LineBlock();
        bool single = !text.AsSpan(start, end - start).Contains('\r');
        if (single)
        {
            if (end == text.Length) return;
            end = text.IndexOf('\r', end + 1);
            if (end < 0) end = text.Length;
        }
        string joined = TextTools.JoinLines(text[start..end]);
        if (single) Apply(start, end - start, joined, Math.Min(Editor.SelectionStart, start + joined.Length), 0);
        else Apply(start, end - start, joined, start, joined.Length);
    }

    private void InsertLine(bool above)
    {
        var (text, start, end) = LineBlock();
        int lineStart = above || end == 0 ? start : text.LastIndexOf('\r', end - 1) + 1;
        int lineEnd = text.IndexOf('\r', lineStart);
        string line = text[lineStart..(lineEnd < 0 ? text.Length : lineEnd)];
        string indent = autoIndent ? line[..TextTools.IndentLength(line)] : "";
        if (above) Apply(start, 0, indent + "\r", start + indent.Length, 0);
        else Apply(end, 0, "\r" + indent, end + 1 + indent.Length, 0);
    }

    private void SelectLines()
    {
        var (text, start, end) = LineBlock();
        int stop = Math.Min(text.Length, end + 1);
        Editor.Select(start, stop - start);
    }

    private void SelectWord()
    {
        var editor = Editor;
        var (start, end) = TextTools.WordAt(editor.Text, editor.SelectionStart + editor.SelectionLength);
        if (end > start) editor.Select(start, end - start);
    }

    private void IndentLines() => LinesInPlace(t => TextTools.Indent(t, IndentUnit));
    private void OutdentLines() => LinesInPlace(t => TextTools.Outdent(t, TabWidth));

    private void ToggleComment()
    {
        var (open, close) = TextTools.CommentMarks(ActiveDocument.FilePath);
        LinesInPlace(t => TextTools.ToggleComment(t, open, close));
    }

    private void GoToBracket()
    {
        var editor = Editor;
        int at = TextTools.MatchingBracket(editor.Text, editor.SelectionStart);
        if (at < 0) { Note("No matching bracket"); return; }
        editor.Select(at, 0);
        RevealRange(editor, at, 0);
    }

    // ---- Markdown and wrapping ----

    private void ToggleWrap(string open, string close)
    {
        var editor = Editor;
        string text = editor.Text;
        int start = editor.SelectionStart, length = editor.SelectionLength;
        string selected = text.Substring(start, length);
        if (editor is RichSurface rich)
        {
            // Two insertions leave the formatting between them alone.
            rich.Group(() => { rich.Replace(start + length, 0, close); rich.Replace(start, 0, open); });
            rich.Select(start + open.Length, length);
            return;
        }
        if (length >= open.Length + close.Length && length > 0 && selected.StartsWith(open, StringComparison.Ordinal) && selected.EndsWith(close, StringComparison.Ordinal))
        {
            string inner = selected[open.Length..^close.Length];
            Apply(start, length, inner, start, inner.Length);
        }
        else if (start >= open.Length && start + length + close.Length <= text.Length &&
            text.AsSpan(start - open.Length, open.Length).SequenceEqual(open) && text.AsSpan(start + length, close.Length).SequenceEqual(close))
            Apply(start - open.Length, length + open.Length + close.Length, selected, start - open.Length, length);
        else Apply(start, length, open + selected + close, start + open.Length, length);
    }

    private void InsertLink()
    {
        var editor = Editor;
        int start = editor.SelectionStart, length = editor.SelectionLength;
        string selected = editor.Text.Substring(start, length);
        if (Uri.TryCreate(selected.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "file")
            Apply(start, length, $"[]({selected.Trim()})", start + 1, 0);
        else Apply(start, length, $"[{selected}](url)", start + selected.Length + 3, 3);
    }

    private void CodeBlock()
    {
        var (text, start, end) = LineBlock();
        string block = text[start..end];
        Apply(start, end - start, "```\r" + block + "\r```", start + 3, 0);
    }

    private static void CopyText(string value)
    {
        var package = new DataPackage();
        package.SetText(value);
        Clipboard.SetContent(package);
    }
}
