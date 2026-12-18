using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.UI;

namespace Texticle;

/// <summary>
/// Edits an RTF document. The control rewrites the whole document's formatting when its theme, font or foreground changes,
/// so those are fixed when it is made, the document loads only once it is in the window, and a theme change needs a new surface.
/// On a dark page colours are lightened for display; <see cref="Save"/> and copying give back the document's own.
/// </summary>
public sealed partial class RichSurface : TextSurface
{
    // Stands in for automatic text, which the control always draws black.
    private const int Ink = 0xF3F2FC;
    // Reading a colour back from the control can be one step off.
    private static readonly int[] InkShades = [Ink, Ink - 1];
    private const char Mask = '\u200B';
    [GeneratedRegex("\uFDDF?HYPERLINK\\s\"[^\"\r]*\"")] private static partial Regex LinkAddress();

    private byte[] source;
    private readonly bool dark;
    private bool dirty;
    private readonly Dictionary<int, int> originals = [];
    private readonly Dictionary<(int Colour, bool Fill), int> shownAs = [];
    private readonly Canvas frame = new();
    private double zoom = 1;
    private string? text;
    private string clean = "";
    private int missingPictures;
    private bool pasting, grouping;

    internal RichEditBox Box { get; }
    internal bool Ready { get; private set; }
    internal bool IsDark => dark;
    internal bool IsDirty => dirty;
    /// <summary>Counts changes, so a save can tell whether more arrived while it was writing.</summary>
    internal int Version { get; private set; }
    internal event Action? Loaded, Changed;
    internal event Action? Failed;

    internal RichSurface(byte[] source, bool dark, bool dirty = false)
    {
        this.source = source; this.dark = dark; this.dirty = dirty;
        Box = new RichEditBox
        {
            RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
            AcceptsReturn = true, IsTextPredictionEnabled = false, BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 3, 18, 0), TextWrapping = TextWrapping.Wrap,
            ClipboardCopyFormat = RichEditClipboardFormat.AllFormats,
            // Bold, italic and underline run through the app's own commands.
            DisabledFormattingAccelerators = DisabledFormattingAccelerators.All
        };
        var transparent = new SolidColorBrush(Colors.Transparent);
        foreach (string key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            Box.Resources[key] = transparent;
        Box.Background = Box.BorderBrush = transparent;
        ScrollViewer.SetVerticalScrollBarVisibility(Box, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(Box, ScrollBarVisibility.Disabled);
        frame.Children.Add(Box);
        frame.SizeChanged += (_, _) => Fit();
        Box.Loaded += BoxLoaded;
        Box.TextChanging += (_, _) => text = null;
        Box.TextChanged += (_, _) => ContentChanged();
        Box.Paste += (_, e) => { if (dark && !pasting) { e.Handled = true; Paste(); } };
        Box.CopyingToClipboard += (_, e) => { if (dark) { e.Handled = true; Copy(); } };
        Box.CuttingToClipboard += (_, e) => { if (dark) { e.Handled = true; Cut(); } };
    }

    private RichEditTextDocument Document => Box.Document;

    private void BoxLoaded(object sender, RoutedEventArgs e)
    {
        Box.Loaded -= BoxLoaded;
        try
        {
            Document.UndoLimit = 0;
            Load(ForDisplay(source));
            BrightenLinks();
            Document.UndoLimit = 200;
            Document.ClearUndoRedoHistory();
            Document.Selection.SetRange(0, 0);
            text = null;
            clean = Output();
            missingPictures = Math.Max(0, RtfFile.Pictures(Encoding.Latin1.GetString(source)) - RtfFile.Pictures(clean));
            Ready = true;
            Loaded?.Invoke();
        }
        catch (Exception) { Failed?.Invoke(); }
    }

    private void Load(byte[] bytes)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = stream.AsStreamForWrite()) { writer.Write(bytes); writer.Flush(); stream.Seek(0); Document.LoadFromStream(TextSetOptions.FormatRtf, stream); }
    }

    private void ContentChanged()
    {
        text = null;
        // The control also reports its own loading and layout; only a real difference makes a document unsaved.
        if (!Ready || !dirty && Output() == clean) return;
        dirty = true;
        Version++;
        Changed?.Invoke();
    }

    private string Output()
    {
        using var stream = new InMemoryRandomAccessStream();
        Document.SaveToStream(TextGetOptions.FormatRtf, stream);
        stream.Seek(0);
        using var reader = new MemoryStream();
        using var input = stream.AsStreamForRead();
        input.CopyTo(reader);
        return Encoding.Latin1.GetString(reader.ToArray());
    }

    /// <summary>The document as a file. An unchanged one is byte for byte what was opened.</summary>
    internal byte[] Save() => !Ready || !dirty ? source :
        Encoding.Latin1.GetBytes(RtfFile.Finish(Output(), Encoding.Latin1.GetString(source), originals, dark ? Ink : null));

    /// <summary>Records a finished save. Edits made while it was writing keep the document unsaved.</summary>
    internal void MarkSaved(int version)
    {
        if (!dirty || version != Version) return;
        source = Save();
        clean = Output();
        dirty = false;
    }

    internal List<string> Losses()
    {
        var losses = RtfFile.Losses(source);
        if (missingPictures > 0) losses.Insert(0, "pictures in a format it can’t show");
        return losses;
    }

    // ---- Display colours ----

    private static int Rgb(Color c) => c.R << 16 | c.G << 8 | c.B;
    private static Color FromRgb(int rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>Keeps a colour's hue and moves its lightness so text stays bright and highlights stay dark on a dark page.</summary>
    internal static int OnDark(int rgb, bool fill)
    {
        double r = (rgb >> 16 & 255) / 255.0, g = (rgb >> 8 & 255) / 255.0, b = (rgb & 255) / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), light = (max + min) / 2, span = max - min;
        double target = fill ? light <= 0.24 ? light : 0.24 - (light - 0.24) / 0.76 * 0.06
            : light >= 0.66 ? light : 0.66 + (0.66 - light) / 0.66 * 0.28;
        double saturation = span == 0 ? 0 : span / (1 - Math.Abs(2 * light - 1));
        double reach = saturation * (1 - Math.Abs(2 * target - 1));
        int Channel(double value) => (int)Math.Round(255 * Math.Clamp(target + (span == 0 ? 0 : ((value - min) / span - 0.5) * reach), 0, 1));
        return Channel(r) << 16 | Channel(g) << 8 | Channel(b);
    }

    private int Shown(int colour, bool fill)
    {
        if (!dark) return colour;
        if (shownAs.TryGetValue((colour, fill), out int shown)) return shown;
        shown = OnDark(colour, fill);
        // Two colours must never share a display colour, or saving could not tell them apart.
        while (shown == Ink || originals.TryGetValue(shown, out int other) && other != colour)
            shown = ((shown & 255) > 0 ? shown - 1 : shown + 0x1FF) & 0xFFFFFF;
        originals[shown] = colour;
        return shownAs[(colour, fill)] = shown;
    }

    private IEnumerable<ITextRange> Runs(int start, int end)
    {
        while (start < end)
        {
            var run = Document.GetRange(start, start);
            if (run.MoveEnd(TextRangeUnit.CharacterFormat, 1) == 0 || run.EndPosition <= start) yield break;
            if (run.EndPosition > end) run.EndPosition = end;
            start = run.EndPosition;
            yield return run;
        }
    }

    private byte[] ForDisplay(byte[] rtf) => dark
        ? Encoding.Latin1.GetBytes(RtfFile.Recolour(Encoding.Latin1.GetString(rtf), c => Shown(c, false), c => Shown(c, true), Ink)) : rtf;

    // A link without a colour of its own is painted dark blue. Only a colour set on the whole link changes that.
    private void BrightenLinks()
    {
        if (!dark) return;
        Document.GetText(TextGetOptions.None, out string value);
        foreach (Match match in LinkAddress().Matches(value).Take(500))
        {
            var link = Document.GetRange(match.Index + match.Length, match.Index + match.Length + 1);
            if (link.CharacterFormat.LinkType != LinkType.FriendlyLinkName || !InkShades.Contains(Rgb(link.CharacterFormat.ForegroundColor))) continue;
            link.Expand(TextRangeUnit.Link);
            link.CharacterFormat.ForegroundColor = FromRgb(Shown(0x0000FF, false));
        }
    }

    /// <summary>The colour this page shows for one of the document's colours.</summary>
    internal Color Display(int? colour) => FromRgb(colour is { } rgb ? dark ? OnDark(rgb, false) : rgb : dark ? Ink : 0);

    // ---- Text and selection ----

    internal override Control Input => Box;
    internal override FrameworkElement View => frame;

    internal override string Text
    {
        get
        {
            if (text != null) return text;
            if (!Ready) return "";
            Document.GetText(TextGetOptions.None, out string value);
            // The control always ends with a paragraph mark that is not part of the document.
            if (value.EndsWith('\r')) value = value[..^1];
            // A link's address is hidden text. Blank it, keeping its length, so it is neither found nor counted.
            return text = LinkAddress().Replace(value, m =>
                Document.GetRange(m.Index, m.Index + m.Length).CharacterFormat.Hidden == FormatEffect.On ? new string(Mask, m.Length) : m.Value);
        }
    }

    internal string VisibleText => Visible(Text);
    internal static string Visible(string value) => value.Replace(Mask.ToString(), "").Replace("\uFFFC", "");

    /// <summary>The text for a plain file: table cells become tabs, and pictures and link addresses go.</summary>
    internal string PlainText => VisibleText.Replace("\uFFF9\r", "").Replace("\a\uFFFB", "").Replace('\a', '\t').Replace('\v', '\r').Replace('\f', '\r');

    internal override int SelectionStart => Math.Min(Document.Selection.StartPosition, Text.Length);
    internal override int SelectionLength => Math.Min(Document.Selection.EndPosition, Text.Length) - SelectionStart;
    internal override bool CanUndo => Document.CanUndo();
    internal override bool CanRedo => Document.CanRedo();
    internal override void Undo() => Document.Undo();
    internal override void Redo() => Document.Redo();
    internal override void SelectAll() => Document.Selection.SetRange(0, Text.Length);
    internal override void Select(int start, int length) => Document.Selection.SetRange(start, start + length);
    internal void Reveal() => Document.Selection.ScrollIntoView(PointOptions.None);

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
        if (!grouping) ContentChanged();
    }

    internal override void Replace(int start, int length, string replacement)
    {
        // SetText takes the formatting of the first character it replaces.
        Document.GetRange(start, start + length).SetText(TextSetOptions.None, replacement);
        Edited();
    }

    /// <summary>Replaces same-length text piece by piece, so each run keeps its own formatting.</summary>
    internal void Recase(int start, string after)
    {
        string before = Text.Substring(start, after.Length);
        Group(() =>
        {
            foreach (var run in Runs(start, start + after.Length).ToList())
                for (int i = run.StartPosition - start, end = run.EndPosition - start; i < end; i++)
                {
                    if (before[i] == after[i]) continue;
                    int from = i;
                    while (i < end && before[i] != after[i]) i++;
                    Document.GetRange(start + from, start + i).SetText(TextSetOptions.None, after[from..i]);
                }
        });
    }

    internal static bool CanReplace(string match) => match.AsSpan().IndexOfAny("\n\a\uFFF9\uFFFB\uFFFC\u200B") < 0;

    internal void Type(string value) { Document.Selection.TypeText(value); Edited(); }

    internal override void SetHighlight(SolidColorBrush? focused, SolidColorBrush? unfocused)
    {
        if (focused == null) Box.ClearValue(RichEditBox.SelectionHighlightColorProperty);
        else Box.SelectionHighlightColor = focused;
        if (unfocused == null) Box.ClearValue(RichEditBox.SelectionHighlightColorWhenNotFocusedProperty);
        else Box.SelectionHighlightColorWhenNotFocused = unfocused;
    }

    // ---- Clipboard ----

    internal override void Copy()
    {
        var selection = Document.Selection;
        if (selection.Length == 0) return;
        if (!dark) { selection.Copy(); return; }
        selection.GetText(TextGetOptions.FormatRtf, out string rtf);
        selection.GetText(TextGetOptions.UseCrlf | TextGetOptions.NoHidden, out string plain);
        var package = new DataPackage();
        package.SetRtf(RtfFile.Finish(rtf, "", originals, Ink));
        package.SetText(plain);
        Clipboard.SetContent(package);
    }

    internal override void Cut()
    {
        if (Document.Selection.Length == 0) return;
        if (!dark) { Document.Selection.Cut(); return; }
        Copy();
        Document.Selection.SetText(TextSetOptions.None, "");
        Edited();
    }

    internal override async void Paste()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (dark && content.Contains(StandardDataFormats.Rtf))
            {
                byte[] rtf = Encoding.Latin1.GetBytes(await content.GetRtfAsync());
                Group(() =>
                {
                    Document.Selection.SetText(TextSetOptions.FormatRtf, Encoding.Latin1.GetString(ForDisplay(rtf)));
                    Document.Selection.Collapse(false);
                });
                return;
            }
        }
        // Another program can hold the clipboard or withdraw its data; the control then pastes what it can.
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or UnauthorizedAccessException) { }
        // Pasting from code raises the control's Paste event as well.
        pasting = true;
        try { Document.Selection.Paste(0); }
        finally { pasting = false; Edited(); }
    }

    internal async Task PastePlain()
    {
        var content = Clipboard.GetContent();
        if (content.Contains(StandardDataFormats.Text)) Type(TextTools.Normalize(await content.GetTextAsync()));
    }

    // ---- Formatting ----

    internal ITextSelection Selection => Document.Selection;

    internal void SetColour(int? colour) => Selection.CharacterFormat.ForegroundColor =
        colour is { } rgb ? FromRgb(Shown(rgb, false)) : dark ? FromRgb(Ink) : TextConstants.AutoColor;

    internal void ToggleList(MarkerType type)
    {
        var format = Selection.ParagraphFormat;
        if (format.ListType == type) { format.ListType = MarkerType.None; format.SetIndents(0, 0, 0); return; }
        format.ListType = type;
        format.ListStyle = type == MarkerType.Bullet ? MarkerStyle.Undefined : MarkerStyle.Period;
        format.ListStart = 1;
        format.ListTab = 18;
        format.SetIndents(-18, 36, 0);
    }

    /// <summary>The address of the link at a point in the control, if there is one.</summary>
    internal string? LinkAt(Windows.Foundation.Point point)
    {
        var range = Document.GetRangeFromPoint(point, PointOptions.ClientCoordinates);
        range.Expand(TextRangeUnit.Link);
        string link = range.Link.Trim('"');
        return link.Length > 0 ? link : null;
    }

    // ---- Zoom: the view is scaled, the document is not touched ----

    internal double Zoom
    {
        get => zoom;
        set
        {
            zoom = Math.Clamp(value, 0.5, 4);
            Box.RenderTransform = zoom == 1 ? null : new ScaleTransform { ScaleX = zoom, ScaleY = zoom };
            Fit();
        }
    }

    private void Fit()
    {
        Box.Width = Math.Max(0, frame.ActualWidth / zoom);
        Box.Height = Math.Max(0, frame.ActualHeight / zoom);
    }
}
