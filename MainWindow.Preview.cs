using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Texticle;

/// <summary>A drag handle that shows the left-right resize cursor.</summary>
public sealed partial class Splitter : Grid
{
    public Splitter() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
}

public sealed partial class MainWindow
{
    // ---- Markdown preview ----

    private bool previewWanted = true;
    private ToggleMenuFlyoutItem previewItem = null!;
    private readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private static bool IsMarkdown(EditorDocument doc) => doc.Rich == null &&
        Path.GetExtension(doc.FilePath ?? "").ToLowerInvariant() is ".md" or ".markdown" or ".mdown" or ".mkd";

    private Brush ThemeBrush(string key)
    {
        string theme = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast ? "HighContrast" :
            Root.ActualTheme == ElementTheme.Light ? "Light" : "Default";
        return (Brush)((ResourceDictionary)Root.Resources.ThemeDictionaries[theme])[key];
    }

    private void SetPreview(bool on)
    {
        previewItem.IsChecked = previewWanted = on;
        UpdatePreviewLayout();
        SavePreferences();
        if (on && displayed is { } doc && !IsMarkdown(doc)) Note("The preview appears for Markdown (.md) files");
    }

    /// <summary>Shows the preview beside a Markdown document when it is wanted and there is room for it.</summary>
    private void UpdatePreviewLayout()
    {
        bool markdown = displayed is { } doc && IsMarkdown(doc);
        PreviewButton.Visibility = markdown ? Visibility.Visible : Visibility.Collapsed;
        bool show = markdown && previewWanted && displayed is { ShowStartSurface: false } && Root.ActualWidth >= 700;
        if (show == (PreviewPane.Visibility == Visibility.Visible)) return;
        PreviewPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PreviewColumn.Width = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        if (show) RenderPreview();
        else { previewTimer.Stop(); PreviewBody.Children.Clear(); }
    }

    private void QueuePreview()
    {
        if (PreviewPane.Visibility != Visibility.Visible) return;
        previewTimer.Stop(); previewTimer.Start();
    }

    private void RenderPreview()
    {
        previewTimer.Stop();
        if (displayed is not { } doc || PreviewPane.Visibility != Visibility.Visible) return;
        var palette = new PreviewPalette(ThemeBrush("PageInk"), ThemeBrush("MutedInk"), ThemeBrush("AccentInk"), ThemeBrush("KeyFill"), ThemeBrush("Rule"));
        var preview = new MarkdownPreview(palette, uri => _ = Run(() => OpenLink(uri)));
        var blocks = preview.Render(doc.Editor.Text);
        PreviewBody.Children.Clear();
        foreach (var block in blocks) PreviewBody.Children.Add(block);
        if (preview.Truncated)
            PreviewBody.Children.Add(new TextBlock { Text = "The preview stops here: the rest of this document is too large or too deeply nested to show.",
                FontSize = 12, Foreground = palette.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
    }

    /// <summary>A link in the preview never opens by itself: show where it goes and let the person decide.</summary>
    private async Task OpenLink(Uri uri)
    {
        if (MarkdownPreview.SafeLink(uri.AbsoluteUri) is not { } safe) return;
        string address = safe.GetComponents(UriComponents.AbsoluteUri, UriFormat.UriEscaped);
        string place = safe.Scheme == "mailto" ? "your mail app" : safe.IdnHost;
        var body = new StackPanel { Spacing = 8, MaxWidth = 420 };
        body.Children.Add(new TextBlock { Text = $"This link leaves Texticle and opens {place}.", TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = address, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxLines = 8, TextTrimming = TextTrimming.CharacterEllipsis });
        var dialog = Dialog("Open this link?", body, "Open");
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await Windows.System.Launcher.LaunchUriAsync(safe);
    }

    private void PreviewClick(object sender, RoutedEventArgs e) => SetPreview(!previewWanted);

    // ---- Sidebar width ----

    private const double DefaultSidebarWidth = 220;
    private double sidebarWidth = DefaultSidebarWidth, gripOrigin, gripWidth;
    private bool gripping;

    private void GripPressed(object sender, PointerRoutedEventArgs e)
    {
        gripping = SidebarGrip.CapturePointer(e.Pointer);
        gripOrigin = e.GetCurrentPoint(Root).Position.X;
        gripWidth = Sidebar.ActualWidth;
        e.Handled = true;
    }

    private void GripMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!gripping) return;
        double width = gripWidth + e.GetCurrentPoint(Root).Position.X - gripOrigin;
        Sidebar.Width = sidebarWidth = Math.Clamp(width, 150, Math.Max(150, Root.ActualWidth - 320));
    }

    private void GripReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!gripping) return;
        gripping = false;
        SidebarGrip.ReleasePointerCapture(e.Pointer);
        SavePreferences();
    }

    private void GripLost(object sender, PointerRoutedEventArgs e) => gripping = false;

    private void GripDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        Sidebar.Width = sidebarWidth = DefaultSidebarWidth;
        SavePreferences();
    }
}
