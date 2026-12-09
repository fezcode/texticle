using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace Texticle;

internal sealed record PreviewPalette(Brush Ink, Brush Muted, Brush Accent, Brush Fill, Brush Rule);

/// <summary>
/// Turns Markdown into native text controls. It is deliberately inert:
///   * there is no web view and no HTML engine, so raw HTML and scripts are shown as the characters they are;
///   * images are never fetched, from the network or from disk; only their alt text is shown;
///   * a link becomes clickable only when it is an absolute http, https or mailto address, and a click
///     only raises <see cref="openLink"/>, which asks the person before anything leaves the app;
///   * input size, nesting depth, element count and scanning work are all capped, so a hostile file
///     can make the preview stop early but cannot hang or exhaust the app.
/// </summary>
internal sealed class MarkdownPreview(PreviewPalette palette, Action<Uri> openLink)
{
    internal const int MaxCharacters = 400_000;
    private const int MaxDepth = 6, MaxElements = 4000, MaxInline = 20_000, MaxCloserDistance = 4000, MaxUrl = 2048;
    private const int MaxTableColumns = 24, MaxTableRows = 400, MaxCodeLines = 2000;
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    private long budget = 6_000_000;
    private int elements;

    internal bool Truncated { get; private set; }

    internal List<UIElement> Render(string text)
    {
        if (text.Length > MaxCharacters) { text = text[..MaxCharacters]; Truncated = true; }
        var output = new List<UIElement>();
        Blocks(text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", "").Split('\n'), output, 0);
        return output;
    }

    /// <summary>The only addresses a click may open. Everything else (file:, javascript:, app protocols, UNC paths) stays plain text.</summary>
    internal static Uri? SafeLink(string target)
    {
        target = target.Trim();
        if (target.Length == 0 || target.Length > MaxUrl) return null;
        foreach (char c in target) if (char.IsControl(c) || char.IsWhiteSpace(c)) return null;
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https" or "mailto")) return null;
        return uri.Scheme == "mailto" || uri.Host.Length > 0 ? uri : null;
    }

    // ---- Blocks ----

    private bool Spend(int amount = 1)
    {
        budget -= amount;
        if (budget > 0 && elements < MaxElements) return true;
        Truncated = true;
        return false;
    }

    private void Add(List<UIElement> output, FrameworkElement element, double top = 0, double bottom = 8)
    {
        elements++;
        element.Margin = new Thickness(0, top, 0, bottom);
        output.Add(element);
    }

    private static int Indent(string line)
    {
        int width = 0;
        foreach (char c in line)
        {
            if (c == ' ') width++;
            else if (c == '\t') width += 4 - width % 4;
            else break;
        }
        return width;
    }

    private static (char Mark, int Length)? Fence(string line)
    {
        var trimmed = line.AsSpan().TrimStart(' ');
        if (line.Length - trimmed.Length > 3 || trimmed.Length < 3 || trimmed[0] is not ('`' or '~')) return null;
        int count = 1;
        while (count < trimmed.Length && trimmed[count] == trimmed[0]) count++;
        return count >= 3 ? (trimmed[0], count) : null;
    }

    private static (int Level, string Text)? Heading(string line)
    {
        var trimmed = line.AsSpan().TrimStart(' ');
        if (line.Length - trimmed.Length > 3) return null;
        int level = 0;
        while (level < trimmed.Length && trimmed[level] == '#') level++;
        if (level is 0 or > 6 || level < trimmed.Length && trimmed[level] is not (' ' or '\t')) return null;
        return (level, trimmed[level..].Trim().TrimEnd('#').TrimEnd().ToString());
    }

    private static bool IsRule(string line)
    {
        char mark = '\0';
        int count = 0;
        foreach (char c in line)
        {
            if (c is ' ' or '\t') continue;
            if (c is not ('-' or '*' or '_') || mark != '\0' && c != mark) return false;
            mark = c; count++;
        }
        return count >= 3;
    }

    private sealed record Marker(int Indent, int ContentIndent, bool Ordered, string Label, string Content);

    private static Marker? ListMarker(string line)
    {
        int indent = Indent(line);
        var rest = line.AsSpan().TrimStart();
        if (rest.Length < 2) return null;
        int width;
        string label;
        bool ordered = false;
        if (rest[0] is '-' or '*' or '+') { width = 1; label = "•"; }
        else
        {
            int digits = 0;
            while (digits < rest.Length && digits < 9 && char.IsAsciiDigit(rest[digits])) digits++;
            if (digits == 0 || digits >= rest.Length || rest[digits] is not ('.' or ')')) return null;
            width = digits + 1; label = rest[..digits].ToString() + "."; ordered = true;
        }
        if (width >= rest.Length || rest[width] is not (' ' or '\t')) return null;
        return new(indent, indent + width + 1, ordered, label, rest[(width + 1)..].TrimStart().ToString());
    }

    private static bool IsQuote(string line)
    {
        var trimmed = line.AsSpan().TrimStart(' ');
        return line.Length - trimmed.Length <= 3 && trimmed.Length > 0 && trimmed[0] == '>';
    }

    private static List<string>? TableCells(string line)
    {
        if (!line.Contains('|')) return null;
        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        string body = line.Trim();
        for (int i = 0; i < body.Length; i++)
        {
            if (body[i] == '\\' && i + 1 < body.Length && body[i + 1] == '|') { cell.Append('|'); i++; }
            else if (body[i] == '|') { cells.Add(cell.ToString().Trim()); cell.Clear(); }
            else cell.Append(body[i]);
        }
        cells.Add(cell.ToString().Trim());
        if (body.StartsWith('|')) cells.RemoveAt(0);
        if (body.EndsWith('|') && cells.Count > 0) cells.RemoveAt(cells.Count - 1);
        return cells.Count is 0 or > MaxTableColumns ? null : cells;
    }

    private static List<TextAlignment>? TableAlignment(string line)
    {
        if (TableCells(line) is not { } cells) return null;
        var alignment = new List<TextAlignment>();
        foreach (string cell in cells)
        {
            string dashes = cell.Trim(':');
            if (dashes.Length == 0 || dashes.Any(c => c != '-')) return null;
            alignment.Add(cell.StartsWith(':') && cell.EndsWith(':') ? TextAlignment.Center : cell.EndsWith(':') ? TextAlignment.Right : TextAlignment.Left);
        }
        return alignment;
    }

    private bool StartsBlock(string[] lines, int at)
    {
        string line = lines[at];
        return Fence(line) != null || Heading(line) != null || IsRule(line) || IsQuote(line) || ListMarker(line) != null ||
            at + 1 < lines.Length && TableCells(line) != null && TableAlignment(lines[at + 1]) != null;
    }

    private void Blocks(string[] lines, List<UIElement> output, int depth)
    {
        int i = 0;
        while (i < lines.Length && Spend())
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) { i++; continue; }

            if (Fence(line) is { } fence)
            {
                var code = new List<string>();
                for (i++; i < lines.Length; i++)
                {
                    if (Fence(lines[i]) is { } close && close.Mark == fence.Mark && close.Length >= fence.Length &&
                        lines[i].AsSpan().Trim().Trim(fence.Mark).IsEmpty) { i++; break; }
                    if (code.Count < MaxCodeLines) code.Add(lines[i]); else Truncated = true;
                }
                Add(output, CodeBlock(string.Join('\n', code)), 2, 10);
                continue;
            }
            if (Heading(line) is { } heading) { Add(output, HeadingBlock(heading.Level, heading.Text), heading.Level <= 2 ? 10 : 6, 8); i++; continue; }
            if (IsRule(line)) { Add(output, new Border { Height = 1, Background = palette.Rule }, 6, 12); i++; continue; }

            if (IsQuote(line) && depth < MaxDepth)
            {
                var inner = new List<string>();
                for (; i < lines.Length && IsQuote(lines[i]); i++)
                {
                    string body = lines[i].TrimStart(' ')[1..];
                    inner.Add(body.StartsWith(' ') ? body[1..] : body);
                }
                var children = new List<UIElement>();
                Blocks(inner.ToArray(), children, depth + 1);
                var stack = new StackPanel();
                foreach (var child in children) stack.Children.Add(child);
                Add(output, new Border { BorderBrush = palette.Accent, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 4, 0, 0), Child = stack, Opacity = 0.9 }, 2, 10);
                continue;
            }

            if (ListMarker(line) is { } marker && depth < MaxDepth)
            {
                Add(output, List(lines, ref i, marker.Indent, depth), 0, 8);
                continue;
            }

            if (i + 1 < lines.Length && TableCells(line) is { } header && TableAlignment(lines[i + 1]) is { } alignment && alignment.Count == header.Count)
            {
                var rows = new List<List<string>> { header };
                for (i += 2; i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && TableCells(lines[i]) is { } row; i++)
                {
                    if (rows.Count <= MaxTableRows) rows.Add(row); else Truncated = true;
                }
                Add(output, Table(rows, alignment), 2, 12);
                continue;
            }

            // Paragraph, or a heading underlined with === or ---.
            var text = new System.Text.StringBuilder();
            int underline = 0;
            for (; i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]); i++)
            {
                string current = lines[i];
                if (text.Length > 0)
                {
                    string mark = current.Trim();
                    if (mark.Length > 0 && mark.All(c => c == '=')) { underline = 1; i++; break; }
                    if (mark.Length > 0 && mark.All(c => c == '-')) { underline = 2; i++; break; }
                    if (StartsBlock(lines, i)) break;
                    text.Append(current.EndsWith("  ") || current.EndsWith('\\') ? '\n' : ' ');
                }
                text.Append(current.Trim().TrimEnd('\\'));
            }
            string content = text.ToString();
            if (underline > 0) Add(output, HeadingBlock(underline, content.Replace('\n', ' ')), 10, 8);
            else Add(output, TextBlockFor(content, 14, 22), 0, 10);
        }
    }

    private FrameworkElement List(string[] lines, ref int i, int baseIndent, int depth)
    {
        var panel = new StackPanel { Spacing = 3 };
        StackPanel? lastBody = null;
        while (i < lines.Length && Spend())
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                // A blank line stays inside the list only when the list carries on after it.
                if (i + 1 < lines.Length && ListMarker(lines[i + 1]) is { } following && following.Indent >= baseIndent) { i++; continue; }
                break;
            }
            if (ListMarker(lines[i]) is not { } marker || marker.Indent < baseIndent) break;
            if (marker.Indent >= baseIndent + 2 && lastBody != null && depth < MaxDepth)
            {
                elements++;
                lastBody.Children.Add(List(lines, ref i, marker.Indent, depth + 1));
                continue;
            }
            var text = new System.Text.StringBuilder(marker.Content);
            for (i++; i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && ListMarker(lines[i]) == null &&
                Fence(lines[i]) == null && Heading(lines[i]) == null && !IsQuote(lines[i]); i++)
                text.Append(' ').Append(lines[i].Trim());

            string content = text.ToString(), label = marker.Label;
            if (content.Length >= 3 && content[0] == '[' && content[2] == ']' && content[1] is ' ' or 'x' or 'X' && (content.Length == 3 || content[3] == ' '))
            {
                label = content[1] == ' ' ? "☐" : "☑";
                content = content.Length > 4 ? content[4..] : "";
            }
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = marker.Ordered ? 22 : 14 });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = label, FontSize = 14, LineHeight = 22, Foreground = palette.Muted, HorizontalAlignment = HorizontalAlignment.Right });
            lastBody = new StackPanel { Spacing = 3 };
            lastBody.Children.Add(TextBlockFor(content, 14, 22));
            Grid.SetColumn(lastBody, 1);
            row.Children.Add(lastBody);
            elements++;
            panel.Children.Add(row);
        }
        return panel;
    }

    private FrameworkElement HeadingBlock(int level, string text)
    {
        double size = level switch { 1 => 24, 2 => 20, 3 => 17, 4 => 15, 5 => 14, _ => 13 };
        var block = TextBlockFor(text, size, size * 1.35);
        block.FontWeight = FontWeights.SemiBold;
        if (level > 2) return block;
        return new Border { BorderBrush = palette.Rule, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 5), Child = block };
    }

    private FrameworkElement CodeBlock(string code)
    {
        var text = new TextBlock { Text = code, FontFamily = Mono, FontSize = 13, LineHeight = 19, Foreground = palette.Ink, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.NoWrap };
        var scroll = new ScrollViewer { Content = text, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled, Padding = new Thickness(0, 0, 0, 12) };
        return new Border { Background = palette.Fill, BorderBrush = palette.Rule, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(11, 8, 11, 0), Child = scroll };
    }

    private FrameworkElement Table(List<List<string>> rows, List<TextAlignment> alignment)
    {
        var grid = new Grid { BorderBrush = palette.Rule, BorderThickness = new Thickness(1, 1, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        for (int c = 0; c < alignment.Count; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 420 });
        for (int r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < alignment.Count; c++)
            {
                if (!Spend()) return grid;
                var block = TextBlockFor(c < rows[r].Count ? rows[r][c] : "", 13, 19);
                block.TextAlignment = alignment[c];
                if (r == 0) block.FontWeight = FontWeights.SemiBold;
                var cell = new Border { BorderBrush = palette.Rule, BorderThickness = new Thickness(0, 0, 1, 1), Padding = new Thickness(9, 4, 9, 5), Child = block, Background = r == 0 ? palette.Fill : null };
                Grid.SetRow(cell, r); Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled, Padding = new Thickness(0, 0, 0, 12) };
    }

    // ---- Inline text ----

    private RichTextBlock TextBlockFor(string text, double size, double lineHeight)
    {
        var block = new RichTextBlock { FontSize = size, LineHeight = lineHeight, Foreground = palette.Ink, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var paragraph = new Paragraph();
        if (text.Length > MaxInline) { paragraph.Inlines.Add(new Run { Text = text }); Truncated = true; }
        else Inlines(text, paragraph.Inlines, 0, links: true);
        block.Blocks.Add(paragraph);
        return block;
    }

    private static bool Escapable(char c) => char.IsPunctuation(c) || char.IsSymbol(c);

    /// <summary>Finds the run of exactly <paramref name="count"/> marks that closes one opened before <paramref name="from"/>.</summary>
    private int Closer(string text, int from, char mark, int count)
    {
        int limit = Math.Min(text.Length, from + MaxCloserDistance);
        for (int i = from; i < limit; i++)
        {
            if (text[i] == '\\') { i++; continue; }
            if (text[i] != mark) continue;
            int run = 1;
            while (i + run < text.Length && text[i + run] == mark) run++;
            if (run == count && (mark == '`' || !char.IsWhiteSpace(text[i - 1])) &&
                (mark != '_' || i + run >= text.Length || !char.IsLetterOrDigit(text[i + run])))
            { budget -= i - from; return i; }
            i += run - 1;
        }
        budget -= limit - from;
        return -1;
    }

    private static int ClosingBracket(string text, int open, char left, char right)
    {
        int depth = 0, limit = Math.Min(text.Length, open + MaxCloserDistance);
        for (int i = open; i < limit; i++)
        {
            if (text[i] == '\\') { i++; continue; }
            if (text[i] == left) depth++;
            else if (text[i] == right && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>Reads "[label](target)" starting at the '['. The target loses an optional title and angle brackets.</summary>
    private static (string Label, string Target, int End)? Link(string text, int open)
    {
        int close = ClosingBracket(text, open, '[', ']');
        if (close < 0 || close + 1 >= text.Length || text[close + 1] != '(') return null;
        int end = ClosingBracket(text, close + 1, '(', ')');
        if (end < 0) return null;
        string target = text[(close + 2)..end].Trim();
        int space = target.IndexOfAny([' ', '\t', '\n']);
        if (space >= 0) target = target[..space];
        if (target.Length >= 2 && target[0] == '<' && target[^1] == '>') target = target[1..^1];
        return (text[(open + 1)..close], target, end);
    }

    private void Inlines(string text, InlineCollection target, int depth, bool links)
    {
        var plain = new System.Text.StringBuilder();
        void Flush()
        {
            if (plain.Length == 0) return;
            target.Add(new Run { Text = plain.ToString() });
            plain.Clear();
        }
        void Styled(string inner, Span span)
        {
            Flush();
            Inlines(inner, span.Inlines, depth + 1, links);
            target.Add(span);
        }
        void AddLink(string label, string address, bool literal)
        {
            Flush();
            if (links && SafeLink(address) is { } uri)
            {
                var link = new Hyperlink { Foreground = palette.Accent };
                if (literal) link.Inlines.Add(new Run { Text = label });
                else Inlines(label, link.Inlines, depth + 1, links: false);
                link.Click += (_, _) => openLink(uri);
                ToolTipService.SetToolTip(link, uri.AbsoluteUri);
                target.Add(link);
            }
            else if (literal) target.Add(new Run { Text = label });
            else Inlines(label, target, depth + 1, links: false);
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (budget <= 0 || depth > MaxDepth) { plain.Append(text, i, text.Length - i); Truncated |= budget <= 0; break; }
            budget--;
            if (c == '\n') { Flush(); target.Add(new LineBreak()); continue; }
            if (c == '\\' && i + 1 < text.Length && Escapable(text[i + 1])) { plain.Append(text[++i]); continue; }

            if (c == '`')
            {
                int count = 1;
                while (i + count < text.Length && text[i + count] == '`') count++;
                int close = Closer(text, i + count, '`', count);
                if (close > 0)
                {
                    Flush();
                    target.Add(new Run { Text = text[(i + count)..close].Trim(' '), FontFamily = Mono, Foreground = palette.Accent });
                    i = close + count - 1;
                    continue;
                }
                plain.Append('`', count); i += count - 1;
                continue;
            }

            if (c == '!' && i + 1 < text.Length && text[i + 1] == '[' && Link(text, i + 1) is { } image)
            {
                // Images are never loaded. Show what the author called it.
                Flush();
                target.Add(new Run { Text = image.Label.Length > 0 ? $"[image: {image.Label}]" : "[image]", Foreground = palette.Muted, FontStyle = FontStyle.Italic });
                i = image.End;
                continue;
            }
            if (c == '[' && Link(text, i) is { } link) { AddLink(link.Label, link.Target, literal: false); i = link.End; continue; }

            if (c == '<')
            {
                int close = text.IndexOf('>', i + 1, Math.Min(text.Length - i - 1, MaxUrl));
                if (close > i + 1 && SafeLink(text[(i + 1)..close]) != null) { AddLink(text[(i + 1)..close], text[(i + 1)..close], literal: true); i = close; continue; }
            }

            if (c == 'h' && (i == 0 || !char.IsLetterOrDigit(text[i - 1])) &&
                (string.CompareOrdinal(text, i, "http://", 0, 7) == 0 || string.CompareOrdinal(text, i, "https://", 0, 8) == 0))
            {
                int end = i;
                while (end < text.Length && end - i < MaxUrl && !char.IsWhiteSpace(text[end]) && text[end] is not ('<' or '>' or '"')) end++;
                while (end > i && text[end - 1] is '.' or ',' or ';' or ':' or '!' or '?' or ')' or '\'' or '*' or '_') end--;
                string address = text[i..end];
                if (SafeLink(address) != null) { AddLink(address, address, literal: true); i = end - 1; continue; }
            }

            if (c is '*' or '_' or '~')
            {
                int count = 1;
                while (i + count < text.Length && text[i + count] == c) count++;
                bool opens = i + count < text.Length && !char.IsWhiteSpace(text[i + count]) &&
                    (c != '_' || i == 0 || !char.IsLetterOrDigit(text[i - 1])) && (c == '~' ? count == 2 : count <= 3);
                int close = opens ? Closer(text, i + count, c, count) : -1;
                if (close > i + count)
                {
                    string inner = text[(i + count)..close];
                    if (c == '~') Styled(inner, new Span { TextDecorations = TextDecorations.Strikethrough });
                    else if (count == 1) Styled(inner, new Italic());
                    else if (count == 2) Styled(inner, new Bold());
                    else Styled(inner, new Bold { FontStyle = FontStyle.Italic });
                    i = close + count - 1;
                    continue;
                }
                plain.Append(c, count); i += count - 1;
                continue;
            }
            plain.Append(c);
        }
        Flush();
    }
}
