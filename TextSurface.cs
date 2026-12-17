using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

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
}

public sealed class PlainSurface(TextBox box) : TextSurface
{
    internal TextBox Box { get; } = box;
    internal override Control Input => Box;
    internal override FrameworkElement View => Box;
    internal override string Text => Box.Text;
    internal override int SelectionStart => Box.SelectionStart;
    internal override int SelectionLength => Box.SelectionLength;
    internal override bool CanUndo => Box.CanUndo;
    internal override bool CanRedo => Box.CanRedo;
    internal override void Undo() => Box.Undo();
    internal override void Redo() => Box.Redo();
    internal override void Cut() => Box.CutSelectionToClipboard();
    internal override void Copy() => Box.CopySelectionToClipboard();
    internal override void Paste() => Box.PasteFromClipboard();
    internal override void Select(int start, int length) => Box.Select(start, length);
    internal override void SelectAll() => Box.SelectAll();
    internal override void Replace(int start, int length, string replacement)
    {
        Box.Select(start, length);
        Box.SelectedText = replacement;
    }

    internal override void SetHighlight(SolidColorBrush? focused, SolidColorBrush? unfocused)
    {
        if (focused == null) Box.ClearValue(TextBox.SelectionHighlightColorProperty);
        else Box.SelectionHighlightColor = focused;
        if (unfocused == null) Box.ClearValue(TextBox.SelectionHighlightColorWhenNotFocusedProperty);
        else Box.SelectionHighlightColorWhenNotFocused = unfocused;
    }
}
