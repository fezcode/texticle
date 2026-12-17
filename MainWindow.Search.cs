using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Texticle;

public sealed partial class MainWindow
{
    private bool searchOpen;
    private TextSurface? matchEditor;
    private int matchStart, matchLength;
    private readonly List<(int Start, int Length)> hits = [];
    private string? searchError;
    private bool UsesRegex => RegexButton.IsChecked == true;

    private void ShowSearch(bool replace)
    {
        var selected = ActiveDocument.Editor.SelectedText;
        if (selected.Length > 0 && !selected.Contains('\r') && !selected.Contains('\n'))
            Query.Text = UsesRegex ? Regex.Escape(selected) : selected;
        searchOpen = true;
        SetPanel(SearchPanel, true);
        SetPanel(ReplaceRow, replace);
        Query.Focus(FocusState.Programmatic);
        Query.SelectAll();
        PreviewMatch();
    }

    private void FindSelection()
    {
        var editor = ActiveDocument.Editor;
        if (editor.SelectionLength == 0) SelectWord();
        string selected = editor.SelectedText;
        if (selected.Length == 0 || selected.Contains('\r')) { ShowSearch(false); return; }
        Query.Text = UsesRegex ? Regex.Escape(selected) : selected;
        FindMatch(false);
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
        ApplySelectionBrush(editor);
        if (editor.SelectionStart == matchStart && editor.SelectionLength == matchLength)
            editor.Select(matchStart, 0);
    }

    private void PreviewMatch()
    {
        if (!searchOpen || displayed == null) return;
        if (Query.Text.Length == 0) { ClearMatch(); UpdateMatches(); }
        else FindMatch(false, true);
    }

    /// <summary>The query as a pattern. Lines end in '\r' in the editor, so the search runs on a copy that uses '\n' to keep ^ and $ working.</summary>
    private Regex? SearchPattern()
    {
        searchError = null;
        string query = Query.Text;
        if (query.Length == 0) return null;
        string pattern = UsesRegex ? query : Regex.Escape(query);
        if (WordButton.IsChecked == true) pattern = $@"(?<!\w)(?:{pattern})(?!\w)";
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (CaseButton.IsChecked != true) options |= RegexOptions.IgnoreCase;
        try { return new Regex(pattern, options, TimeSpan.FromSeconds(2)); }
        catch (ArgumentException) { searchError = "Invalid pattern"; return null; }
    }

    private static string SearchText(TextSurface editor) => editor.Text.Replace('\r', '\n');

    private void FindHits()
    {
        hits.Clear();
        if (displayed == null || SearchPattern() is not { } pattern) return;
        try
        {
            for (var match = pattern.Match(SearchText(displayed.Editor)); match.Success; match = match.NextMatch())
                if (match.Length > 0) hits.Add((match.Index, match.Length));
        }
        catch (RegexMatchTimeoutException) { hits.Clear(); searchError = "Pattern is too slow"; }
    }

    private void UpdateMatches()
    {
        if (displayed == null || !searchOpen) return;
        FindHits();
        ShowMatchCount();
    }

    private void ShowMatchCount()
    {
        if (Query.Text.Length == 0) { SearchMessage.Text = ""; return; }
        if (searchError != null) { SearchMessage.Text = searchError; return; }
        int current = matchEditor == displayed?.Editor ? hits.IndexOf((matchStart, matchLength)) + 1 : 0;
        SearchMessage.Text = current > 0 ? $"{current:N0} of {hits.Count:N0}" :
            hits.Count == 0 ? "No matches" : $"{hits.Count:N0} {(hits.Count == 1 ? "match" : "matches")}";
    }

    private bool FindMatch(bool backwards, bool fromStart = false)
    {
        if (Query.Text.Length == 0) { ShowSearch(false); return false; }
        if (!searchOpen) { searchOpen = true; SetPanel(SearchPanel, true); SetPanel(ReplaceRow, false); }
        var editor = ActiveDocument.Editor;
        FindHits();
        if (hits.Count == 0) { ClearMatch(); ShowMatchCount(); return false; }
        int caret = editor.SelectionStart;
        (int Start, int Length) hit;
        if (backwards)
        {
            int at = hits.FindLastIndex(h => h.Start < caret);
            hit = hits[at < 0 ? hits.Count - 1 : at];
        }
        else
        {
            int from = fromStart ? caret : caret + editor.SelectionLength;
            int at = hits.FindIndex(h => h.Start >= from);
            hit = hits[at < 0 ? 0 : at];
        }
        matchEditor = editor;
        matchStart = hit.Start;
        matchLength = hit.Length;
        ApplyMatchBrush(editor);
        editor.Select(hit.Start, hit.Length);
        RevealMatch(editor, hit.Start, hit.Length);
        ShowMatchCount();
        return true;
    }

    private void ApplyMatchBrush(TextSurface editor)
    {
        string theme = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast ? "HighContrast" :
            Root.ActualTheme == ElementTheme.Light ? "Light" : "Default";
        var palette = (ResourceDictionary)Root.Resources.ThemeDictionaries[theme];
        var brush = (SolidColorBrush)palette["FindHighlight"];
        editor.SetHighlight(brush, brush);
    }

    private static void RevealMatch(TextSurface surface, int start, int length)
    {
        if (surface is RichSurface rich) { rich.Reveal(); return; }
        var editor = ((PlainSurface)surface).Box;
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

    /// <summary>In pattern mode the replacement understands $1 groups and \n, \t escapes; otherwise it is used as typed.</summary>
    private string ReplacementFor(Match match)
    {
        if (!UsesRegex) return Replacement.Text;
        string template = Replacement.Text;
        try { template = Regex.Unescape(template); } catch (ArgumentException) { }
        return TextTools.Normalize(match.Result(template));
    }

    private void ReplaceClick(object sender, RoutedEventArgs e)
    {
        if (Query.Text.Length == 0 || busy) return;
        var editor = ActiveDocument.Editor;
        FindHits();
        int start = editor.SelectionStart, length = editor.SelectionLength;
        if (!hits.Contains((start, length)) || SearchPattern() is not { } pattern) { FindMatch(false, true); return; }
        var match = pattern.Match(SearchText(editor), start);
        if (!match.Success || match.Index != start || match.Length != length) { FindMatch(false, true); return; }
        string replacement = ReplacementFor(match);
        if (editor is RichSurface && !RichSurface.CanReplace(match.Value)) { Note("A match across lines or cells can’t be replaced here"); return; }
        editor.Replace(start, length, replacement);
        editor.Select(start + replacement.Length, 0);
        if (!FindMatch(false)) UpdateMatches();
    }

    private void ReplaceAllClick(object sender, RoutedEventArgs e)
    {
        if (Query.Text.Length == 0 || busy || SearchPattern() is not { } pattern) { ShowMatchCount(); return; }
        var editor = ActiveDocument.Editor;
        string original = SearchText(editor);
        int count = 0;
        string changed;
        if (editor is RichSurface rich) { ReplaceAllRich(rich, pattern, original); return; }
        try
        {
            changed = pattern.Replace(original, match =>
            {
                if (match.Length == 0) return "";
                count++;
                return ReplacementFor(match);
            });
        }
        catch (RegexMatchTimeoutException) { SearchMessage.Text = "Pattern is too slow"; return; }
        changed = TextTools.Normalize(changed);
        if (count == 0 || changed == editor.Text) { UpdateMatches(); return; }
        int caret = editor.SelectionStart;
        ClearMatch();
        editor.Replace(0, editor.Text.Length, changed);
        SelectText(Math.Min(caret, changed.Length), 0);
        UpdateMatches();
        Note($"Replaced {count:N0} {(count == 1 ? "match" : "matches")}");
    }

    /// <summary>Replaces each match on its own, last to first, so the formatting around them stays.</summary>
    private void ReplaceAllRich(RichSurface rich, Regex pattern, string original)
    {
        List<(int Start, int Length, string Text)> changes = [];
        int skipped = 0;
        try
        {
            for (var match = pattern.Match(original); match.Success; match = match.NextMatch())
            {
                if (match.Length == 0) continue;
                if (RichSurface.CanReplace(match.Value)) changes.Add((match.Index, match.Length, ReplacementFor(match)));
                else skipped++;
            }
        }
        catch (RegexMatchTimeoutException) { SearchMessage.Text = "Pattern is too slow"; return; }
        int caret = rich.SelectionStart;
        ClearMatch();
        if (changes.Count > 0)
            rich.Group(() => { for (int i = changes.Count - 1; i >= 0; i--) rich.Replace(changes[i].Start, changes[i].Length, changes[i].Text); });
        SelectText(Math.Min(caret, rich.Text.Length), 0);
        UpdateMatches();
        if (changes.Count + skipped > 0)
            Note($"Replaced {changes.Count:N0} {(changes.Count == 1 ? "match" : "matches")}{(skipped > 0 ? $"; left {skipped:N0} that cross lines or cells" : "")}");
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => FindMatch(true);
    private void NextClick(object sender, RoutedEventArgs e) => FindMatch(false);
    private void HideSearchClick(object sender, RoutedEventArgs e) => HideSearch();
    private void SearchOptionClick(object sender, RoutedEventArgs e) => PreviewMatch();
    private void QueryChanged(object sender, TextChangedEventArgs e) => PreviewMatch();

    private bool SearchOptionKey(KeyRoutedEventArgs e)
    {
        if (HeldModifiers() != VirtualKeyModifiers.Menu) return false;
        ToggleButton? option = e.Key switch { VirtualKey.C => CaseButton, VirtualKey.W => WordButton, VirtualKey.R => RegexButton, _ => null };
        if (option == null) return false;
        option.IsChecked = option.IsChecked != true;
        PreviewMatch();
        return true;
    }

    private void QueryKey(object sender, KeyRoutedEventArgs e)
    {
        if (SearchOptionKey(e)) e.Handled = true;
        else if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            FindMatch(HeldModifiers() == VirtualKeyModifiers.Shift);
        }
    }

    private void ReplacementKey(object sender, KeyRoutedEventArgs e)
    {
        if (SearchOptionKey(e)) e.Handled = true;
        else if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (HeldModifiers() == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu)) ReplaceAllClick(sender, e);
            else ReplaceClick(sender, e);
        }
    }
}
