using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Texticle;

public sealed partial class MainWindow
{
    private bool searchOpen;
    private TextBox? matchEditor;
    private int matchStart, matchLength;
    private StringComparison Comparison => CaseButton.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private void ShowSearch(bool replace)
    {
        var selected = ActiveDocument.Editor.SelectedText;
        if (selected.Length > 0 && !selected.Contains('\r') && !selected.Contains('\n')) Query.Text = selected;
        searchOpen = true;
        SetPanel(SearchPanel, true);
        SetPanel(ReplaceRow, replace);
        Query.Focus(FocusState.Programmatic);
        Query.SelectAll();
        PreviewMatch();
    }

    private void HideSearch()
    {
        searchOpen = false;
        ClearMatch();
        SetPanel(SearchPanel, false);
        FocusEditor();
    }

    private void ClearMatch()
    {
        if (matchEditor is not { } editor) return;
        matchEditor = null;
        editor.ClearValue(TextBox.SelectionHighlightColorProperty);
        editor.ClearValue(TextBox.SelectionHighlightColorWhenNotFocusedProperty);
        if (editor.SelectionStart == matchStart && editor.SelectionLength == matchLength)
            editor.Select(matchStart, 0);
    }

    private void PreviewMatch()
    {
        if (!searchOpen || displayed == null) return;
        if (Query.Text.Length == 0) { ClearMatch(); UpdateMatches(); }
        else FindMatch(false, true);
    }

    private void UpdateMatches()
    {
        if (displayed == null || !searchOpen) return;
        string query = Query.Text, text = displayed.Editor.Text;
        if (query.Length == 0) { SearchMessage.Text = "Enter text to find."; return; }
        int offset = 0, count = 0, current = 0;
        while ((offset = text.IndexOf(query, offset, Comparison)) >= 0)
        {
            count++;
            if (matchEditor == displayed.Editor && offset == matchStart) current = count;
            offset += query.Length;
        }
        SearchMessage.Text = current > 0 ? $"Match {current:N0} of {count:N0}" :
            count == 0 ? "No matches" : $"{count:N0} {(count == 1 ? "match" : "matches")}";
    }

    private bool FindMatch(bool backwards, bool fromStart = false)
    {
        string query = Query.Text;
        if (query.Length == 0) { ShowSearch(false); return false; }
        if (!searchOpen) { searchOpen = true; SetPanel(SearchPanel, true); SetPanel(ReplaceRow, false); }
        var editor = ActiveDocument.Editor;
        string text = editor.Text;
        int start = editor.SelectionStart, at;
        if (backwards)
        {
            at = start > 0 ? text.AsSpan(0, start).LastIndexOf(query.AsSpan(), Comparison) : -1;
            if (at < 0) at = text.LastIndexOf(query, Comparison);
        }
        else
        {
            at = text.IndexOf(query, fromStart ? start : Math.Min(text.Length, start + editor.SelectionLength), Comparison);
            if (at < 0) at = text.IndexOf(query, Comparison);
        }
        if (at < 0) { ClearMatch(); UpdateMatches(); return false; }
        matchEditor = editor;
        matchStart = at;
        matchLength = query.Length;
        ApplyMatchBrush(editor);
        editor.Select(at, query.Length);
        RevealMatch(editor, at, query.Length);
        UpdateMatches();
        return true;
    }

    private void ApplyMatchBrush(TextBox editor)
    {
        string theme = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast ? "HighContrast" :
            Root.ActualTheme == ElementTheme.Light ? "Light" : "Default";
        var palette = (ResourceDictionary)Root.Resources.ThemeDictionaries[theme];
        var brush = (SolidColorBrush)palette["FindHighlight"];
        editor.SelectionHighlightColor = brush;
        editor.SelectionHighlightColorWhenNotFocused = brush;
    }

    private static void RevealMatch(TextBox editor, int start, int length)
    {
        editor.UpdateLayout();
        if (VisualTreeHelper.GetChildrenCount(editor) == 0 ||
            VisualTreeHelper.GetChild(editor, 0) is not FrameworkElement template ||
            template.FindName("ContentElement") is not ScrollViewer scroll) return;
        var first = editor.GetRectFromCharacterIndex(start, false);
        var last = editor.GetRectFromCharacterIndex(start + length - 1, true);
        double left = Math.Min(first.X, last.X), right = Math.Max(first.X, last.X);
        double? x = null, y = null;
        if (left < scroll.HorizontalOffset || right > scroll.HorizontalOffset + scroll.ViewportWidth)
            x = Math.Clamp(left - 12, 0, scroll.ScrollableWidth);
        if (first.Top < scroll.VerticalOffset || last.Bottom > scroll.VerticalOffset + scroll.ViewportHeight)
            y = Math.Clamp(first.Top - scroll.ViewportHeight / 3, 0, scroll.ScrollableHeight);
        if (x.HasValue || y.HasValue) scroll.ChangeView(x, y, null, disableAnimation: true);
    }

    private void ReplaceClick(object sender, RoutedEventArgs e)
    {
        if (Query.Text.Length == 0) return;
        if (!string.Equals(ActiveDocument.Editor.SelectedText, Query.Text, Comparison))
        { FindMatch(false, true); return; }
        var editor = ActiveDocument.Editor;
        var end = editor.SelectionStart + Replacement.Text.Length;
        editor.SelectedText = Replacement.Text;
        editor.Select(end, 0);
        FindMatch(false); UpdateMatches();
    }

    private void ReplaceAllClick(object sender, RoutedEventArgs e)
    {
        if (Query.Text.Length == 0) return;
        var editor = ActiveDocument.Editor;
        string original = editor.Text;
        string changed = original.Replace(Query.Text, Replacement.Text, Comparison);
        if (original == changed) return;
        int caret = editor.SelectionStart;
        editor.SelectAll(); editor.SelectedText = changed;
        SelectText(Math.Min(caret, changed.Length), 0);
        UpdateMatches();
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => FindMatch(true);
    private void NextClick(object sender, RoutedEventArgs e) => FindMatch(false);
    private void HideSearchClick(object sender, RoutedEventArgs e) => HideSearch();
    private void CaseClick(object sender, RoutedEventArgs e) => PreviewMatch();
    private void QueryChanged(object sender, TextChangedEventArgs e) => PreviewMatch();
    private void QueryKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
            FindMatch(shift.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down));
        }
    }
}
