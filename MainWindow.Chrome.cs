using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WinRT.Interop;

namespace Texticle;

internal sealed class StudioAcrylic : SystemBackdrop
{
    private DesktopAcrylicController? controller;
    private int transparency = 65;
    private Color tint = Color.FromArgb(255, 38, 40, 55);
    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        controller = new DesktopAcrylicController();
        controller.SetSystemBackdropConfiguration(GetDefaultSystemBackdropConfiguration(target, root));
        controller.AddSystemBackdropTarget(target);
        ApplyTheme(root.Content is FrameworkElement { ActualTheme: ElementTheme.Dark }, transparency, tint);
    }
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        if (controller != null && root?.Content is FrameworkElement content)
            ApplyTheme(content.ActualTheme == ElementTheme.Dark, transparency, tint);
    }
    internal void ApplyTheme(bool dark, int amount, Color color)
    {
        transparency = amount;
        tint = color;
        if (controller == null) return;
        controller.TintColor = controller.FallbackColor = color;
        float clarity = transparency / 100f;
        controller.TintOpacity = 1f - clarity * 0.94f;
        controller.LuminosityOpacity = 1f - clarity * (dark ? 0.6f : 0.48f);
    }
    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        controller?.RemoveSystemBackdropTarget(target);
        controller?.Dispose(); controller = null;
        base.OnTargetDisconnected(target);
    }
}

public sealed partial class MainWindow
{
    private StudioAcrylic? acrylic;
    private int glassAmount = 65;
    private OverlappedPresenter Frame => (OverlappedPresenter)AppWindow.Presenter;
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nuint parameter, nint coordinates);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);

    private void ConfigureChrome()
    {
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Texticle.ico"));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragSurface);
        // The title is centred on the window; keep it clear of whichever side is wider.
        void FitTitle()
        {
            double side = Math.Max(Brand.ActualWidth + Brand.Margin.Left + Brand.Margin.Right + Menus.ActualWidth, CaptionArea.ActualWidth);
            ChromeTitle.MaxWidth = Math.Max(0, Chrome.ActualWidth - 2 * (side + 12));
        }
        Chrome.SizeChanged += (_, _) => FitTitle();
        Brand.SizeChanged += (_, _) => FitTitle();
        Menus.SizeChanged += (_, _) => FitTitle();
        CaptionArea.SizeChanged += (_, _) => FitTitle();
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        Frame.PreferredMinimumWidth = 490;
        Frame.PreferredMinimumHeight = 370;
        int rounded = 2;
        DwmSetWindowAttribute(WindowNative.GetWindowHandle(this), 33, ref rounded, sizeof(int));
        if (DesktopAcrylicController.IsSupported()) SystemBackdrop = acrylic = new StudioAcrylic();
        AppWindow.Changed += (_, _) => UpdateCaption();
        UpdateCaption();
    }

    private void UpdateGlass()
    {
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        var tint = Shade(accent, dark ? (byte)23 : (byte)248, dark ? 0.21 : 0.14);
        if (acrylic != null) acrylic.ApplyTheme(dark, glassAmount, tint);
        else Root.Background = new SolidColorBrush(tint);
    }
    private void UpdateCaption()
    {
        bool maximized = Frame.State == OverlappedPresenterState.Maximized;
        MaximizeGlyph.Glyph = maximized ? "\uE923" : "\uE922";
        string label = maximized ? "Restore" : "Maximize";
        AutomationProperties.SetName(MaximizeButton, label);
        ToolTipService.SetToolTip(MaximizeButton, label);
    }
    private void ToggleMaximized() { if (Frame.State == OverlappedPresenterState.Maximized) Frame.Restore(); else Frame.Maximize(); }
    private void MinimizeClick(object sender, RoutedEventArgs e) => Frame.Minimize();
    private void MaximizeClick(object sender, RoutedEventArgs e) => ToggleMaximized();
    private void CloseWindowClick(object sender, RoutedEventArgs e) => RequestWindowClose();
    private void RequestWindowClose() => SendMessageW(WindowNative.GetWindowHandle(this), 0x0010, 0, 0);
}
