using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Texticle;

internal sealed record EditorOptions(ElementTheme Theme, Color Accent, int Glass, string Family, int Size, bool Wrap, bool SpellCheck, bool LineNumbers,
    int Indent = 0, bool AutoIndent = true, bool AutoSave = false, bool RestoreSession = true,
    bool Preview = true, bool Hisashi = true, int Weight = 400, double LineHeight = 1.0, bool ScrollSync = true, bool HideMenus = true)
{
    internal const string DefaultFont = "Editor default";
    internal const int MinSize = 8, MaxSize = 72;
    internal static FontFamily Typeface(string family) => new(family == DefaultFont ? "Cascadia Mono, Consolas" : family);
}

public sealed partial class SettingsDialog : ContentDialog
{
    private readonly Action<EditorOptions> apply;
    private EditorOptions options;
    internal SettingsDialog(EditorOptions initial, bool glassAvailable, Action<EditorOptions> applyChanges)
    {
        apply = applyChanges;
        options = initial;
        InitializeComponent();
        ThemeChoice.SelectedIndex = (int)initial.Theme;
        Picker.Color = initial.Accent;
        GlassSlider.IsEnabled = glassAvailable;
        GlassSlider.Value = initial.Glass;
        FamilyChoice.ItemsSource = InstalledFonts.Families.Value;
        FamilyChoice.SelectedItem = initial.Family;
        if (FamilyChoice.SelectedIndex < 0) FamilyChoice.SelectedIndex = 0;
        SizeBox.Minimum = EditorOptions.MinSize; SizeBox.Maximum = EditorOptions.MaxSize; SizeBox.Value = initial.Size;
        WrapSwitch.IsOn = initial.Wrap;
        LineNumbersSwitch.IsOn = initial.LineNumbers;
        SpellSwitch.IsOn = initial.SpellCheck;
        IndentChoice.SelectedIndex = initial.Indent switch { 2 => 1, 4 => 2, 8 => 3, _ => 0 };
        AutoIndentSwitch.IsOn = initial.AutoIndent;
        AutoSaveSwitch.IsOn = initial.AutoSave;
        SessionSwitch.IsOn = initial.RestoreSession;
        PreviewSwitch.IsOn = initial.Preview;
        HisashiSwitch.IsOn = initial.Hisashi;
        HideMenusSwitch.IsOn = initial.HideMenus;
        HideMenusSwitch.IsEnabled = initial.Hisashi;
        ScrollSyncSwitch.IsOn = initial.ScrollSync;
        WeightChoice.SelectedIndex = initial.Weight switch { 300 => 0, 500 => 2, 600 => 3, _ => 1 };
        SpacingSlider.Value = initial.LineHeight;
        foreach (var (name, rgb) in new[] { ("Iris", 0x9F8EEF), ("Ocean", 0x3E87D8), ("Jade", 0x399E87),
            ("Amber", 0xCC923A), ("Coral", 0xD77778), ("Graphite", 0x84909C) })
        {
            var color = Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var button = new Button { Tag = color, Width = 26, Height = 26, MinWidth = 26, MinHeight = 26, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(color) };
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            button.Click += (_, _) => Picker.Color = color;
            Swatches.Children.Add(button);
        }
        RefreshPreview();
        ThemeChoice.SelectionChanged += (_, _) => Change(options with { Theme = (ElementTheme)ThemeChoice.SelectedIndex });
        Picker.ColorChanged += (_, e) => Change(options with { Accent = e.NewColor });
        GlassSlider.ValueChanged += (_, e) => Change(options with { Glass = (int)e.NewValue });
        FamilyChoice.SelectionChanged += (_, _) => { if (FamilyChoice.SelectedItem is string family) Change(options with { Family = family }); };
        SizeBox.ValueChanged += (_, e) =>
        {
            if (!double.IsFinite(e.NewValue)) { SizeBox.Value = options.Size; return; }
            int size = (int)Math.Round(e.NewValue);
            if (size != e.NewValue) SizeBox.Value = size;
            else Change(options with { Size = size });
        };
        WrapSwitch.Toggled += (_, _) => Change(options with { Wrap = WrapSwitch.IsOn });
        LineNumbersSwitch.Toggled += (_, _) => Change(options with { LineNumbers = LineNumbersSwitch.IsOn });
        SpellSwitch.Toggled += (_, _) => Change(options with { SpellCheck = SpellSwitch.IsOn });
        IndentChoice.SelectionChanged += (_, _) => Change(options with { Indent = IndentChoice.SelectedIndex switch { 1 => 2, 2 => 4, 3 => 8, _ => 0 } });
        AutoIndentSwitch.Toggled += (_, _) => Change(options with { AutoIndent = AutoIndentSwitch.IsOn });
        AutoSaveSwitch.Toggled += (_, _) => Change(options with { AutoSave = AutoSaveSwitch.IsOn });
        SessionSwitch.Toggled += (_, _) => Change(options with { RestoreSession = SessionSwitch.IsOn });
        PreviewSwitch.Toggled += (_, _) => Change(options with { Preview = PreviewSwitch.IsOn });
        HisashiSwitch.Toggled += (_, _) => { HideMenusSwitch.IsEnabled = HisashiSwitch.IsOn; Change(options with { Hisashi = HisashiSwitch.IsOn }); };
        HideMenusSwitch.Toggled += (_, _) => Change(options with { HideMenus = HideMenusSwitch.IsOn });
        ScrollSyncSwitch.Toggled += (_, _) => Change(options with { ScrollSync = ScrollSyncSwitch.IsOn });
        WeightChoice.SelectionChanged += (_, _) => Change(options with { Weight = WeightChoice.SelectedIndex switch { 0 => 300, 2 => 500, 3 => 600, _ => 400 } });
        SpacingSlider.ValueChanged += (_, e) => Change(options with { LineHeight = Math.Round(e.NewValue, 1) });
    }

    private void SectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (EditorPage == null) return;
        bool appearance = sender.SelectedItem == AppearanceTab;
        AppearancePage.Visibility = appearance ? Visibility.Visible : Visibility.Collapsed;
        EditorPage.Visibility = appearance ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OpenDefaultApps(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        DefaultAppsError.Visibility = Visibility.Collapsed;
        try
        {
            string uri = "ms-settings:defaultapps";
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                uri += "?registeredAppUser=com.fezcode.texticle";
            if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(uri)))
                DefaultAppsError.Visibility = Visibility.Visible;
        }
        catch (Exception)
        {
            DefaultAppsError.Visibility = Visibility.Visible;
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void Change(EditorOptions next)
    {
        if (next == options) return;
        options = next;
        apply(next);
        RequestedTheme = next.Theme;
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        var color = options.Accent;
        CurrentSwatch.Color = color;
        HexValue.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        foreach (Button button in Swatches.Children)
        {
            button.Content = Equals(button.Tag, color) ? new FontIcon { Glyph = "\uE73E", FontSize = 12,
                Foreground = new SolidColorBrush((color.R * 299 + color.G * 587 + color.B * 114) > 145000 ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White) } : null;
        }
        GlassValue.Text = $"{options.Glass}%";
        FontSample.FontFamily = EditorOptions.Typeface(options.Family);
        FontSample.FontSize = options.Size;
        FontSample.FontWeight = new Windows.UI.Text.FontWeight { Weight = (ushort)options.Weight };
        FontSample.LineHeight = options.Size * 1.33 * options.LineHeight;
        SpacingValue.Text = options.LineHeight.ToString("0.0×");
    }
}
