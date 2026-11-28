using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Texticle;

internal sealed record EditorOptions(ElementTheme Theme, Color Accent, int Glass, string Family, int Size, bool Wrap, bool SpellCheck, bool LineNumbers)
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
        foreach (var (name, rgb) in new[] { ("Iris", 0x9F8EEF), ("Ocean", 0x3E87D8), ("Jade", 0x399E87),
            ("Amber", 0xCC923A), ("Coral", 0xD77778), ("Graphite", 0x84909C) })
        {
            var color = Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var button = new Button { Tag = color, Width = 32, Height = 32, MinWidth = 32, MinHeight = 32, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(color) };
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
            button.Content = Equals(button.Tag, color) ? new FontIcon { Glyph = "\uE73E", FontSize = 14,
                Foreground = new SolidColorBrush((color.R * 299 + color.G * 587 + color.B * 114) > 145000 ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White) } : null;
        }
        GlassValue.Text = $"{options.Glass}%";
        FontSample.FontFamily = EditorOptions.Typeface(options.Family);
        FontSample.FontSize = options.Size;
    }
}
