using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Texticle;

/// <summary>
/// The icon row beside the window buttons, laid out as in Nocturnote: find | paper, preview, rain, snow | about, settings | new, open, save.
/// The outlines are Lucide icons (ISC licence), drawn as strokes on a 24-unit grid.
/// </summary>
public sealed partial class MainWindow
{
    private static class Lucide
    {
        internal const string Search = "M3 11a8 8 0 1 0 16 0a8 8 0 1 0 -16 0 M21 21 16.7 16.7";
        internal const string Paper = "M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z M14 2v4a2 2 0 0 0 2 2h4 M10 9H8 M16 13H8 M16 17H8";
        internal const string Columns = "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M12 3v18";
        internal const string Rain = "M4 14.899A7 7 0 1 1 15.71 8h1.79a4.5 4.5 0 0 1 2.5 8.242 M16 14v6 M8 14v6 M12 16v6";
        internal const string Snow = "M2 12h20 M12 2v20 M20 16l-4-4 4-4 M4 8l4 4-4 4 M16 4l-4 4-4-4 M8 20l4-4 4 4";
        internal const string Info = "M2 12a10 10 0 1 0 20 0a10 10 0 1 0 -20 0 M12 16v-4 M12 8h.01";
        internal const string Settings = "M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z M9 12a3 3 0 1 0 6 0a3 3 0 1 0 -6 0";
        internal const string FilePlus = "M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z M14 2v4a2 2 0 0 0 2 2h4 M9 15h6 M12 18v-6";
        internal const string Open = "M6 14l1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2";
        internal const string Save = "M15.2 3a2 2 0 0 1 1.4.6l3.8 3.8a2 2 0 0 1 .6 1.4V19a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M17 21v-7a1 1 0 0 0-1-1H8a1 1 0 0 0-1 1v7 M7 3v4a1 1 0 0 0 1 1h7";
    }

    private readonly List<(Button Button, Func<bool> IsOn)> toolToggles = [];
    private readonly List<(FrameworkElement Part, double MinimumWidth)> toolParts = [];

    private static Viewbox Outline(string data)
    {
        var path = new Path
        {
            Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data),
            StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        return new Viewbox { Width = 17, Height = 17, Child = new Canvas { Width = 24, Height = 24, Children = { path } } };
    }

    private void BuildToolbar()
    {
        void Group(double minimumWidth, params FrameworkElement[] items)
        {
            if (TitleTools.Children.Count > 0)
            {
                var rule = new Border { Width = 1, Height = 16, Margin = new Thickness(7, 0, 7, 0) };
                TitleTools.Children.Add(rule);
                toolParts.Add((rule, minimumWidth));
            }
            foreach (var item in items) { TitleTools.Children.Add(item); toolParts.Add((item, minimumWidth)); }
        }
        Button Tool(string icon, string name, string shortcut, Func<Task> act, Func<bool>? isOn = null)
        {
            var button = new Button { Content = Outline(icon), Style = (Style)Root.Resources["QuietButton"], Width = 34, Height = 30, Margin = new Thickness(1, 0, 1, 0) };
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, shortcut.Length > 0 ? $"{name} ({shortcut})" : name);
            button.Click += async (_, _) => await Run(act);
            if (isOn != null) toolToggles.Add((button, isOn));
            return button;
        }
        static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };

        Group(0, Tool(Lucide.Search, "Find", "Ctrl+F", Sync(() => { if (searchOpen) HideSearch(); else ShowSearch(false); }), () => searchOpen));
        Group(860,
            Tool(Lucide.Paper, "Notepad paper", "", Sync(() => SetNotepad(!notepad)), () => notepad),
            Tool(Lucide.Columns, "Markdown preview", "Ctrl+Shift+V", Sync(() => SetPreview(!previewWanted)), () => previewWanted),
            Tool(Lucide.Rain, "Rain", "", Sync(() => SetSky(sky == Sky.Rain ? Sky.Clear : Sky.Rain)), () => sky == Sky.Rain),
            Tool(Lucide.Snow, "Snow", "", Sync(() => SetSky(sky == Sky.Snow ? Sky.Clear : Sky.Snow)), () => sky == Sky.Snow));
        Group(0, Tool(Lucide.Info, "About Texticle", "", ShowAbout), Tool(Lucide.Settings, "Settings", "Ctrl+,", ShowSettings));
        Group(680,
            Tool(Lucide.FilePlus, "New document", "Ctrl+N", Sync(() => NewDocument())),
            Tool(Lucide.Open, "Open file", "Ctrl+O", PickFiles),
            Tool(Lucide.Save, "Save", "Ctrl+S", () => Save(ActiveDocument)));
        Root.SizeChanged += (_, _) => FitToolbar();
        RefreshToolbar();
    }

    /// <summary>A narrow window keeps find, about and settings; the other groups return as it widens.</summary>
    private void FitToolbar()
    {
        double width = Root.ActualWidth;
        foreach (var (part, minimum) in toolParts) part.Visibility = width >= minimum ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A tool that is on shows the app colour behind its icon, as in Nocturnote.</summary>
    private void RefreshToolbar()
    {
        if (TitleTools.Children.Count == 0) return;
        foreach (var child in TitleTools.Children)
            if (child is Border rule) rule.Background = ChromeBrush("Rule");
        foreach (var button in TitleTools.Children.OfType<Button>())
        {
            bool on = toolToggles.FirstOrDefault(t => t.Button == button).IsOn?.Invoke() == true;
            button.Background = on ? ChromeBrush("KeyFill") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            if (button.Content is Viewbox { Child: Canvas { Children: [Path path] } })
                path.Stroke = ChromeBrush(on ? "AccentInk" : "MutedInk");
        }
    }

    /// <summary>A colour for the title bar, which follows the window's theme rather than the page's.</summary>
    private Brush ChromeBrush(string key)
    {
        string theme = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast ? "HighContrast" :
            Root.ActualTheme == ElementTheme.Light ? "Light" : "Default";
        return (Brush)((ResourceDictionary)Root.Resources.ThemeDictionaries[theme])[key];
    }

    private async Task ShowAbout()
    {
        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";
        var body = new StackPanel { Spacing = 8, MaxWidth = 380 };
        body.Children.Add(new TextBlock { Text = $"Version {version}", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        body.Children.Add(new TextBlock { Text = "A quiet text editor for notes, Markdown, rich text, and folders full of plain text.", TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "Made by Fezcode. Released under the MIT License. Icons from Lucide.", TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("MutedInk") });
        var dialog = Dialog("Texticle", body, "Open the project page", close: "Close");
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await OpenLink(new Uri("https://github.com/fezcode/Texticle"));
        FocusEditor();
    }
}
