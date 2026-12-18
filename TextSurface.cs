using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.UI;

namespace Texticle;

/// <summary>What a tab edits with. Offsets count characters in <see cref="Text"/>, whose lines end in '\r'.</summary>
public abstract class TextSurface
{
    internal abstract Control Input { get; }
    /// <summary>What goes into the window: the input itself, or a frame around it.</summary>
    internal abstract FrameworkElement View { get; }
    internal abstract string Text { get; }
    internal abstract int SelectionStart { get; }
    internal abstract int SelectionLength { get; }
    internal string SelectedText => Text.Substring(SelectionStart, SelectionLength);
    internal abstract bool CanUndo { get; }
    internal abstract bool CanRedo { get; }
    internal abstract void Undo();
    internal abstract void Redo();
    internal abstract void Cut();
    internal abstract void Copy();
    internal abstract void Paste();
    internal abstract void Select(int start, int length);
    internal abstract void SelectAll();
    /// <summary>Replaces a range as one undo step.</summary>
    internal abstract void Replace(int start, int length, string replacement);
    internal abstract void SetHighlight(SolidColorBrush? focused, SolidColorBrush? unfocused);
    internal bool Focus(FocusState state) => Input.Focus(state);

    /// <summary>The scroll viewer inside a text control's template.</summary>
    internal static ScrollViewer? ScrollerOf(Control box)
    {
        box.ApplyTemplate();
        return VisualTreeHelper.GetChildrenCount(box) > 0 && VisualTreeHelper.GetChild(box, 0) is FrameworkElement template
            ? template.FindName("ContentElement") as ScrollViewer : null;
    }
}

/// <summary>
/// Plain text, edited in the rich text control so lines can be spaced. One font, size, weight and spacing cover the whole
/// document; formatting never gets in, and only text goes to and from the clipboard.
/// </summary>
public sealed class PlainSurface : TextSurface
{
    private string? text;
    private float spacing = 1;
    private bool grouping;

    internal RichEditBox Box { get; }
    internal event Action? Changed;

    internal PlainSurface()
    {
        Box = new RichEditBox
        {
            AcceptsReturn = true, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
            BorderThickness = new Thickness(0), Padding = new Thickness(0, 3, 18, 0),
            DisabledFormattingAccelerators = DisabledFormattingAccelerators.All,
            ClipboardCopyFormat = RichEditClipboardFormat.PlainText,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            SelectionFlyout = null
        };
        var transparent = new SolidColorBrush(Colors.Transparent);
        foreach (string key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            Box.Resources[key] = transparent;
        Box.Background = Box.BorderBrush = transparent;
        ScrollViewer.SetVerticalScrollBarVisibility(Box, ScrollBarVisibility.Auto);
        Box.Document.UndoLimit = 1000;
        Box.TextChanging += (_, _) => text = null;
        Box.TextChanged += (_, _) => { text = null; Changed?.Invoke(); };
        Box.Paste += async (_, e) => { e.Handled = true; await PasteText(); };
        // The clipboard gets the real characters, not the stand-ins the editor holds.
        Box.CopyingToClipboard += (_, e) => { e.Handled = true; Copy(); };
        Box.CuttingToClipboard += (_, e) => { e.Handled = true; Cut(); };
    }

    private RichEditTextDocument Document => Box.Document;

    /// <summary>Replaces the whole text, as a fresh document with nothing to undo.</summary>
    internal void Load(string value)
    {
        Document.SetText(TextSetOptions.None, value);
        Document.GetRange(0, int.MaxValue).ParagraphFormat.SetLineSpacing(LineSpacingRule.Multiple, spacing);
        Document.ClearUndoRedoHistory();
        Document.Selection.SetRange(0, 0);
        text = null;
    }

    /// <summary>Sets the look of every character. Changing the control's font resets the text to it, which is what plain text wants.</summary>
    internal void Style(FontFamily family, double size, Windows.UI.Text.FontWeight weight, double lineHeight, Color ink)
    {
        if (Box.FontFamily?.Source != family.Source) Box.FontFamily = family;
        if (Box.FontSize != size) Box.FontSize = size;
        if (Box.FontWeight.Weight != weight.Weight) Box.FontWeight = weight;
        // A theme change leaves the text black, so the colour is always set here.
        Box.Foreground = new SolidColorBrush(ink);
        float next = (float)Math.Clamp(lineHeight, 1, 3);
        var paragraph = Document.GetDefaultParagraphFormat();
        paragraph.SetLineSpacing(LineSpacingRule.Multiple, next);
        Document.SetDefaultParagraphFormat(paragraph);
        if (next != spacing)
        {
            spacing = next;
            Document.GetRange(0, int.MaxValue).ParagraphFormat.SetLineSpacing(LineSpacingRule.Multiple, spacing);
        }
    }

    internal override Control Input => Box;
    internal override FrameworkElement View => Box;

    internal override string Text
    {
        get
        {
            if (text != null) return text;
            Document.GetText(TextGetOptions.None, out string value);
            // The control always ends with a paragraph mark that is not part of the text.
            return text = value.EndsWith('\r') ? value[..^1] : value;
        }
    }

    internal override int SelectionStart => Math.Min(Document.Selection.StartPosition, Text.Length);
    internal override int SelectionLength => Math.Min(Document.Selection.EndPosition, Text.Length) - SelectionStart;
    internal override bool CanUndo => Document.CanUndo();
    internal override bool CanRedo => Document.CanRedo();
    internal override void Undo() { Document.Undo(); Edited(); }
    internal override void Redo() { Document.Redo(); Edited(); }
    internal override void Cut()
    {
        if (SelectionLength == 0 || !CopySelection()) return;
        Replace(SelectionStart, SelectionLength, "");
    }

    internal override void Copy() { if (SelectionLength > 0) CopySelection(); }

    private bool CopySelection()
    {
        var package = new DataPackage();
        package.SetText(DocumentText.Unshield(SelectedText).Replace("\r", "\r\n"));
        // Another program can hold the clipboard; then nothing is copied and nothing is cut.
        try { Clipboard.SetContent(package); return true; }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { return false; }
    }
    internal override async void Paste() => await PasteText();
    internal override void Select(int start, int length) => Document.Selection.SetRange(start, start + length);
    internal override void SelectAll() => Document.Selection.SetRange(0, Text.Length);

    private async Task PasteText()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) return;
            string value = DocumentText.Shield(TextTools.Normalize(await content.GetTextAsync()));
            Group(() => { Document.Selection.SetText(TextSetOptions.None, value); Document.Selection.Collapse(false); });
        }
        // Another program can hold the clipboard or withdraw its data.
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
    }

    internal override void Replace(int start, int length, string replacement)
    {
        Document.GetRange(start, start + length).SetText(TextSetOptions.None, DocumentText.Shield(replacement));
        Edited();
    }

    internal void Group(Action edits)
    {
        bool outer = grouping;
        grouping = true;
        Document.BeginUndoGroup();
        try { edits(); }
        finally { Document.EndUndoGroup(); grouping = outer; Edited(); }
    }

    // The control does not always report changes made from code.
    private void Edited()
    {
        text = null;
        if (!grouping) Changed?.Invoke();
    }

    /// <summary>Types at the caret, as a key press would, so it joins the undo step of the typing around it.</summary>
    internal void Type(string value) { Document.Selection.TypeText(DocumentText.Shield(value)); Edited(); }

    internal void Reveal() => Document.Selection.ScrollIntoView(PointOptions.None);

    /// <summary>Where a character sits in the scrolled content, the same place whatever the scroll position.</summary>
    internal Rect CharacterRect(int index)
    {
        Document.GetRange(index, index).GetRect(PointOptions.None, out var rect, out _);
        return rect;
    }

    internal override void SetHighlight(SolidColorBrush? focused, SolidColorBrush? unfocused)
    {
        if (focused == null) Box.ClearValue(RichEditBox.SelectionHighlightColorProperty);
        else Box.SelectionHighlightColor = focused;
        if (unfocused == null) Box.ClearValue(RichEditBox.SelectionHighlightColorWhenNotFocusedProperty);
        else Box.SelectionHighlightColorWhenNotFocused = unfocused;
    }
}
