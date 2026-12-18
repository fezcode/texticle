using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Texticle;

public sealed partial class MainWindow
{
    // ---- Rich text documents ----

    private readonly Dictionary<(VirtualKey Key, VirtualKeyModifiers Modifiers), Func<Task>> richShortcuts = [];
    private readonly HashSet<(VirtualKey Key, VirtualKeyModifiers Modifiers)> plainShortcuts = [];
    private readonly List<MenuFlyoutItemBase> plainItems = [];
    private readonly List<(ToggleButton Button, Func<ITextSelection, bool> IsOn)> formatToggles = [];
    private readonly List<Button> swatches = [];
    private readonly Border colourMark = new() { Width = 15, Height = 3, CornerRadius = new CornerRadius(1) };
    private ComboBox richFont = null!, richSize = null!;
    private bool syncingBar, richCommands;

    private static readonly (string Name, int? Colour)[] RichColours =
    [
        ("Automatic", null), ("Black", 0x000000), ("Gray", 0x6B7280), ("White", 0xFFFFFF), ("Red", 0xC62828), ("Orange", 0xD9730D),
        ("Yellow", 0xB58900), ("Green", 0x2E7D32), ("Teal", 0x00796B), ("Blue", 0x1565C0), ("Purple", 0x6A3FB5), ("Pink", 0xC2185B)
    ];

    /// <summary>New rich text uses the editor font and size from Settings.</summary>
    private byte[] NewRtf(string text) =>
        RtfFile.FromPlain(text, fontName == EditorOptions.DefaultFont ? "Cascadia Mono" : fontName, fontSize * 0.75);

    private void NewRichDocument()
    {
        var blank = documents.Count == 1 && ActiveDocument.FilePath == null && !ActiveDocument.IsDirty && ActiveDocument.Rich == null ? ActiveDocument : null;
        NewDocument(disk: new DiskText("", DocumentText.Ansi, "", NewRtf(""))).Hash = null;
        if (blank != null) documents.Remove(blank);
    }

    private RichSurface CreateRich(EditorDocument doc, byte[] rtf, bool dirty = false, double zoom = 1)
    {
        var surface = new RichSurface(rtf, PageIsDark, dirty) { Zoom = zoom };
        bool Shown() => displayed == doc && doc.Editor == surface;
        surface.Loaded += () =>
        {
            if (doc.Editor != surface) return;
            if (!dirty) doc.Losses = surface.Losses();
            if (!Shown()) return;
            Analyze(); SyncFormatBar(); PreviewMatch();
        };
        surface.Changed += () =>
        {
            if (doc.Editor != surface) return;
            DocumentChanged(doc);
            if (displayed == doc) SyncFormatBar();
        };
        surface.Failed += () =>
        {
            if (doc.Editor != surface) return;
            // Never leave a half-read document open for editing: show the source instead.
            Fill(doc, new DiskText(System.Text.Encoding.Latin1.GetString(rtf), System.Text.Encoding.Latin1, doc.Hash ?? ""));
            doc.Notify();
            Note("This file’s formatting couldn’t be read, so it is shown as source");
        };
        surface.Box.SelectionChanged += (_, _) =>
        {
            if (!Shown() || !surface.Ready) return;
            CaretMoved(surface);
            SyncFormatBar();
        };
        surface.Box.AddHandler(UIElement.TappedEvent, new TappedEventHandler(async (_, e) =>
        {
            if (!Shown() || HeldModifiers() != VirtualKeyModifiers.Control || surface.LinkAt(e.GetPosition(surface.Box)) is not { } address) return;
            e.Handled = true;
            if (MarkdownPreview.SafeLink(address) is { } uri) await Run(() => OpenLink(uri));
            else Note("Only web and mail links can be opened");
        }), true);
        return surface;
    }

    /// <summary>The control cannot change theme without rewriting the document's formatting, so each page is made again.</summary>
    private void RebuildRichPages()
    {
        foreach (var doc in documents)
        {
            if (doc.Rich is not { } rich || rich.IsDark == PageIsDark) continue;
            bool focused = rich.Box.FocusState != FocusState.Unfocused;
            int start = rich.SelectionStart, length = rich.SelectionLength;
            var page = CreateRich(doc, rich.Save(), rich.IsDirty, rich.Zoom);
            page.Loaded += () => { page.Select(start, length); if (focused && displayed == doc) FocusEditor(); };
            Attach(doc, page);
        }
    }

    private void ConfigureRich(IEnumerable<IList<MenuFlyoutItemBase>> plainOnly)
    {
        void Mark(IList<MenuFlyoutItemBase> items)
        {
            foreach (var item in items)
            {
                if (item is MenuFlyoutSubItem sub) Mark(sub.Items);
                else if (item is MenuFlyoutItem) plainItems.Add(item);
            }
        }
        foreach (var menu in plainOnly) Mark(menu);
        const VirtualKeyModifiers ctrl = VirtualKeyModifiers.Control, shift = VirtualKeyModifiers.Shift, alt = VirtualKeyModifiers.Menu;
        foreach (var key in new[] { (VirtualKey.D, ctrl), (VirtualKey.Up, alt), (VirtualKey.Down, alt), (VirtualKey.K, ctrl | shift), (VirtualKey.J, ctrl),
            (VirtualKey.Enter, ctrl), (VirtualKey.Enter, ctrl | shift), ((VirtualKey)221, ctrl), ((VirtualKey)219, ctrl), ((VirtualKey)191, ctrl),
            ((VirtualKey)192, ctrl), (VirtualKey.K, ctrl), (VirtualKey.Number1, ctrl), (VirtualKey.Number2, ctrl), (VirtualKey.Number3, ctrl) })
            plainShortcuts.Add(key);
        BuildFormatBar();
    }

    private void UpdateStatusButtons() => IndentButton.Visibility = EncodingButton.Visibility = EolButton.Visibility =
        displayed?.Rich != null || Root.ActualWidth is > 0 and < 560 ? Visibility.Collapsed : Visibility.Visible;

    private void ShowRichCommands(RichSurface? rich)
    {
        FormatBar.Visibility = rich != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatusButtons();
        SyncFormatBar();
        if (richCommands == (rich != null)) return;
        richCommands = rich != null;
        foreach (var item in plainItems) item.IsEnabled = !richCommands;
        wrapItem.IsEnabled = lineNumbersItem.IsEnabled = previewItem.IsEnabled = !richCommands;
        PublishMenus();
    }

    // ---- Formatting bar ----

    private void Format(Action<RichSurface> change)
    {
        if (displayed?.Rich is not { Ready: true } rich) return;
        rich.Group(() => change(rich));
        SyncFormatBar();
        FocusEditor();
    }

    private static FormatEffect Flip(FormatEffect now) => now == FormatEffect.On ? FormatEffect.Off : FormatEffect.On;

    private void BuildFormatBar()
    {
        static void Name(FrameworkElement element, string name, string shortcut = "")
        {
            AutomationProperties.SetName(element, name);
            ToolTipService.SetToolTip(element, shortcut.Length > 0 ? $"{name} ({shortcut})" : name);
        }
        void Rule() => FormatItems.Children.Add(new Border { Width = 1, Height = 18, Margin = new Thickness(4, 0, 4, 0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(90, 140, 140, 160)) });
        void Toggle(object content, string name, string shortcut, Func<ITextSelection, bool> isOn, Action<RichSurface> act)
        {
            var button = new ToggleButton { Content = content, Style = (Style)Root.Resources["OptionToggle"],
                BorderThickness = new Thickness(0) };
            Name(button, name, shortcut);
            button.Click += (_, _) => Format(act);
            formatToggles.Add((button, isOn));
            FormatItems.Children.Add(button);
        }
        // The stock pressed colours assume an accent fill; use the same fill as the open tab.
        foreach (string theme in new[] { "Light", "Default", "HighContrast" })
        {
            var colours = (ResourceDictionary)Root.Resources.ThemeDictionaries[theme];
            var pressed = new ResourceDictionary();
            foreach (string state in new[] { "Checked", "CheckedPointerOver", "CheckedPressed" })
            {
                pressed["ToggleButtonBackground" + state] = colours["SelectedTabFill"];
                pressed["ToggleButtonForeground" + state] = colours["PageInk"];
            }
            FormatItems.Resources.ThemeDictionaries[theme] = pressed;
        }

        static TextBlock Letter(string text) => new() { Text = text, FontSize = 14 };
        static FontIcon Icon(string glyph) => new() { Glyph = glyph, FontSize = 14 };

        Action<RichSurface> bold = r => r.Selection.CharacterFormat.Bold = Flip(r.Selection.CharacterFormat.Bold);
        Action<RichSurface> italic = r => r.Selection.CharacterFormat.Italic = Flip(r.Selection.CharacterFormat.Italic);
        Action<RichSurface> strike = r => r.Selection.CharacterFormat.Strikethrough = Flip(r.Selection.CharacterFormat.Strikethrough);
        Action<RichSurface> underline = r => r.Selection.CharacterFormat.Underline =
            r.Selection.CharacterFormat.Underline is UnderlineType.None or UnderlineType.Undefined ? UnderlineType.Single : UnderlineType.None;
        Func<Task> Key(Action<RichSurface> act) => () => { Format(act); return Task.CompletedTask; };
        const VirtualKeyModifiers ctrl = VirtualKeyModifiers.Control, ctrlShift = ctrl | VirtualKeyModifiers.Shift;
        richShortcuts[(VirtualKey.B, ctrl)] = richShortcuts[(VirtualKey.B, ctrlShift)] = Key(bold);
        richShortcuts[(VirtualKey.I, ctrl)] = Key(italic);
        richShortcuts[(VirtualKey.U, ctrl)] = Key(underline);
        richShortcuts[(VirtualKey.V, ctrlShift)] = () => displayed?.Rich?.PastePlain() ?? Task.CompletedTask;

        ComboBox Choice(string name, double width, Action<RichSurface, string> act)
        {
            var box = new ComboBox { Width = width, Height = 28, MinHeight = 0, Padding = new Thickness(8, 0, 0, 2), FontSize = 13, MaxDropDownHeight = 420 };
            Name(box, name);
            box.SelectionChanged += (_, _) => { if (!syncingBar && box.SelectedItem is string value) Format(r => act(r, value)); };
            FormatItems.Children.Add(box);
            return box;
        }
        richFont = Choice("Font", 168, (r, value) => r.Selection.CharacterFormat.Name = value);
        richFont.ItemsSource = InstalledFonts.Families.Value.Skip(1).ToArray();
        richSize = Choice("Font size", 68, (r, value) => r.Selection.CharacterFormat.Size = float.Parse(value, CultureInfo.InvariantCulture));
        richSize.ItemsSource = new[] { "8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "36", "48", "72" };
        Rule();
        var letter = Letter("B"); letter.FontWeight = FontWeights.Bold;
        Toggle(letter, "Bold", "Ctrl+B", s => s.CharacterFormat.Bold == FormatEffect.On, bold);
        letter = Letter("I"); letter.FontStyle = Windows.UI.Text.FontStyle.Italic;
        Toggle(letter, "Italic", "Ctrl+I", s => s.CharacterFormat.Italic == FormatEffect.On, italic);
        letter = Letter("U"); letter.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
        Toggle(letter, "Underline", "Ctrl+U", s => s.CharacterFormat.Underline is not (UnderlineType.None or UnderlineType.Undefined), underline);
        letter = Letter("S"); letter.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        Toggle(letter, "Strikethrough", "", s => s.CharacterFormat.Strikethrough == FormatEffect.On, strike);

        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 6, ItemWidth = 32, ItemHeight = 32 };
        var palette = new Flyout { Content = grid, Placement = FlyoutPlacementMode.Bottom };
        foreach (var (name, colour) in RichColours)
        {
            var swatch = new Button { Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(12), Tag = colour };
            if (colour == null) swatch.Content = new TextBlock { Text = "A", FontSize = 12 };
            Name(swatch, name);
            swatch.Click += (_, _) => { palette.Hide(); Format(r => r.SetColour(colour)); };
            swatches.Add(swatch);
            grid.Children.Add(swatch);
        }
        palette.Opening += (_, _) =>
        {
            if (displayed?.Rich is not { } rich) return;
            foreach (var swatch in swatches)
                if (swatch.Tag is int colour) swatch.Background = new SolidColorBrush(rich.Display(colour));
        };
        var mark = new StackPanel { Children = { new TextBlock { Text = "A", FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center }, colourMark } };
        var colourButton = new Button { Content = mark, Style = (Style)Root.Resources["QuietButton"], Flyout = palette };
        Name(colourButton, "Text color");
        FormatItems.Children.Add(colourButton);
        Rule();
        foreach (var (glyph, name, side) in new[] { ("\uE8E4", "Align left", ParagraphAlignment.Left), ("\uE8E3", "Center", ParagraphAlignment.Center), ("\uE8E2", "Align right", ParagraphAlignment.Right) })
            Toggle(Icon(glyph), name, "", s => s.ParagraphFormat.Alignment == side, r => r.Selection.ParagraphFormat.Alignment = side);
        Rule();
        Toggle(Icon("\uE8FD"), "Bulleted list", "", s => s.ParagraphFormat.ListType == MarkerType.Bullet, r => r.ToggleList(MarkerType.Bullet));
        Toggle(Letter("1."), "Numbered list", "", s => s.ParagraphFormat.ListType == MarkerType.Arabic, r => r.ToggleList(MarkerType.Arabic));
    }

    /// <summary>Shows the formatting at the caret. A mixed selection leaves the font or size empty.</summary>
    private void SyncFormatBar()
    {
        if (displayed?.Rich is not { Ready: true } rich) return;
        syncingBar = true;
        try
        {
            var selection = rich.Selection;
            var format = selection.CharacterFormat;
            foreach (var (button, isOn) in formatToggles) button.IsChecked = isOn(selection);
            static void Show(ComboBox box, string value)
            {
                // The placeholder carries a font or size the list does not have.
                box.PlaceholderText = value;
                int at = Array.FindIndex((string[])box.ItemsSource, i => i.Equals(value, StringComparison.OrdinalIgnoreCase));
                if (box.SelectedIndex != at) box.SelectedIndex = at;
            }
            Show(richFont, format.Name);
            Show(richSize, format.Size > 0 ? format.Size.ToString("0.#", CultureInfo.InvariantCulture) : "");
            var colour = format.ForegroundColor;
            colourMark.Background = new SolidColorBrush(colour == TextConstants.AutoColor || colour == TextConstants.UndefinedColor ? rich.Display(null) : colour);
        }
        finally { syncingBar = false; }
    }
}
