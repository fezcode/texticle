using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Windows.UI;

namespace Texticle;

public sealed partial class MainWindow
{
    // ---- Typography ----

    private int fontWeight = 400;
    private double lineHeight = 1.0;

    /// <summary>Keys the rich text control uses for formatting (alignment, spacing, lists, scripts, caps, size), which plain text must not get.</summary>
    private static readonly HashSet<(VirtualKey, VirtualKeyModifiers)> RichEditFormatting =
    [
        (VirtualKey.E, VirtualKeyModifiers.Control), (VirtualKey.R, VirtualKeyModifiers.Control), (VirtualKey.L, VirtualKeyModifiers.Control),
        (VirtualKey.J, VirtualKeyModifiers.Control), (VirtualKey.Number1, VirtualKeyModifiers.Control), (VirtualKey.Number2, VirtualKeyModifiers.Control),
        (VirtualKey.Number5, VirtualKeyModifiers.Control), (VirtualKey.Number0, VirtualKeyModifiers.Control), ((VirtualKey)187, VirtualKeyModifiers.Control),
        ((VirtualKey)187, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift), (VirtualKey.L, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift),
        (VirtualKey.A, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift), ((VirtualKey)188, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift),
        ((VirtualKey)190, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift), ((VirtualKey)219, VirtualKeyModifiers.Control),
        ((VirtualKey)221, VirtualKeyModifiers.Control), (VirtualKey.Space, VirtualKeyModifiers.Control)
    ];
    private readonly Dictionary<(VirtualKey, VirtualKeyModifiers), Func<Task>> windowCommands = [];

    private Color PageInk() => notepad ? Color.FromArgb(255, 43, 47, 54) : ((SolidColorBrush)ThemeBrush("PageInk")).Color;

    /// <summary>Rich text pages and colours follow the page, which notepad paper turns light.</summary>
    private bool PageIsDark => Desk.ActualTheme != ElementTheme.Light;

    // ---- Notepad paper ----

    private bool notepad;
    private ToggleMenuFlyoutItem notepadItem = null!, rainItem = null!, snowItem = null!;
    private static readonly SolidColorBrush RuleBrush = new(Color.FromArgb(255, 205, 221, 238));

    private void SetNotepad(bool on)
    {
        notepadItem.IsChecked = notepad = on;
        Desk.RequestedTheme = on ? ElementTheme.Light : ElementTheme.Default;
        Paper.Visibility = MarginRule.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) Rules.Children.Clear();
        PageChanged();
        RefreshToolbar();
        SavePreferences();
    }

    /// <summary>Everything drawn from the page's colours follows a change of theme or paper.</summary>
    private void PageChanged()
    {
        RebuildRichPages();
        ApplyEditorOptions();
        RenderPreview();
        ShowWeather();
    }

    // ---- Weather ----

    private Sky sky;
    private WeatherLayer? weather;

    private void SetSky(Sky next)
    {
        sky = next;
        rainItem.IsChecked = sky == Sky.Rain;
        snowItem.IsChecked = sky == Sky.Snow;
        ShowWeather();
        RefreshToolbar();
        if (sky != Sky.Clear && !systemSettings.AnimationsEnabled) Note("Turn on animation effects in Windows to see the weather");
        SavePreferences();
        PublishMenus();
    }

    private void ShowWeather()
    {
        weather ??= new WeatherLayer(Weather);
        weather.Show(systemSettings.AnimationsEnabled ? sky : Sky.Clear, !PageIsDark);
    }

    // ---- Wash: the window's colour gradient, dithered so it has no bands ----

    private Color washStart, washEnd;
    private readonly DispatcherTimer washTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private (int Width, int Height) washSize;

    private void SetWash(Color start, Color end)
    {
        washStart = start; washEnd = end;
        washSize = default;
        QueueWash();
    }

    private void QueueWash() { washTimer.Stop(); washTimer.Start(); }

    private async void DrawWash()
    {
        washTimer.Stop();
        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        int width = (int)Math.Ceiling(Root.ActualWidth * scale), height = (int)Math.Ceiling(Root.ActualHeight * scale);
        if (width < 2 || height < 2 || (width, height) == washSize) return;
        washSize = (width, height);
        Color start = washStart, end = washEnd;
        // Worked out away from the window's thread, so a resize never stutters.
        byte[] pixels = await Task.Run(() => WashPixels(width, height, start, end));
        if (washSize != (width, height)) return;
        var bitmap = new WriteableBitmap(width, height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
        bitmap.Invalidate();
        Wash.Source = bitmap;
    }

    private static byte[] WashPixels(int width, int height, Color washStart, Color washEnd)
    {
        byte[] pixels = new byte[width * height * 4];
        // The same gradient the window had: start colour at the top left, clear at 53%, end colour at the bottom right
        // (from (0,0) to (1,0.85) in the window's box). Each pixel gets a little noise before rounding, which hides the steps.
        const float ex = 1f, ey = 0.85f, length = ex * ex + ey * ey;
        Parallel.For(0, height, y =>
        {
            var noise = new Random(y * 7919 + 17);
            float v = (float)y / (height - 1);
            for (int x = 0; x < width; x++)
            {
                float u = (float)x / (width - 1);
                float t = Math.Clamp((u * ex + v * ey) / length, 0, 1);
                Color c = t < 0.53f ? washStart : washEnd;
                float a = t < 0.53f ? (1 - t / 0.53f) * washStart.A : (t - 0.53f) / 0.47f * washEnd.A;
                float dither = (float)(noise.NextDouble() + noise.NextDouble()) - 1;
                float alpha = Math.Clamp(a + dither, 0, 255);
                int at = (y * width + x) * 4;
                pixels[at] = (byte)Math.Clamp(Math.Round(c.B * alpha / 255 + dither), 0, alpha);
                pixels[at + 1] = (byte)Math.Clamp(Math.Round(c.G * alpha / 255 + dither), 0, alpha);
                pixels[at + 2] = (byte)Math.Clamp(Math.Round(c.R * alpha / 255 + dither), 0, alpha);
                pixels[at + 3] = (byte)Math.Round(alpha);
            }
        });
        return pixels;
    }

    // ---- Scroll sync between Markdown and its preview ----

    private bool scrollSync = true, followingScroll;

    private void FollowEditorScroll()
    {
        if (!scrollSync || followingScroll || PreviewPane.Visibility != Visibility.Visible || gutterScroll is not { ScrollableHeight: > 0 } source) return;
        followingScroll = true;
        PreviewScroll.ChangeView(null, source.VerticalOffset / source.ScrollableHeight * PreviewScroll.ScrollableHeight, null, true);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => followingScroll = false);
    }

    private void FollowPreviewScroll()
    {
        if (!scrollSync || followingScroll || gutterScroll is not { } editor || PreviewScroll.ScrollableHeight <= 0) return;
        followingScroll = true;
        editor.ChangeView(null, PreviewScroll.VerticalOffset / PreviewScroll.ScrollableHeight * editor.ScrollableHeight, null, true);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => followingScroll = false);
    }

    // ---- Menu bar: in Hisashi or in the window, and Alt on its own to show or hide it ----

    private bool hideMenusForHisashi = true, menuBarShown = true, hisashiConnected, altAlone;

    private bool MenusInWindow => !(hisashiMenus && hideMenusForHisashi && hisashiConnected);

    private void UpdateMenuBar() => Menus.Visibility = MenusInWindow && menuBarShown ? Visibility.Visible : Visibility.Collapsed;

    private void ConfigureAtmosphere()
    {
        washTimer.Tick += (_, _) => DrawWash();
        Root.SizeChanged += (_, _) => QueueWash();
        PreviewScroll.ViewChanged += (_, _) => FollowPreviewScroll();
        // Seen before shortcuts run, so Alt+Z and the like are never mistaken for Alt on its own.
        Root.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
            altAlone = e.Key == VirtualKey.Menu && !e.KeyStatus.WasKeyDown ? true : e.Key == VirtualKey.Menu && altAlone), true);
        Root.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key != VirtualKey.Menu || !altAlone) return;
            altAlone = false;
            // Only when the menus live in the window; while Hisashi shows them, Alt does nothing here.
            if (!MenusInWindow) return;
            menuBarShown = !menuBarShown;
            UpdateMenuBar();
            SavePreferences();
        }), true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => altAlone = false), true);

        // Ctrl + wheel zooms the text, Ctrl + middle click resets it. Wheel steps are summed so a precise touchpad
        // zooms one step per notch's worth of travel rather than once per tiny event.
        int wheelTravel = 0;
        Root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if ((e.KeyModifiers & Windows.System.VirtualKeyModifiers.Control) == 0) { wheelTravel = 0; return; }
            var point = e.GetCurrentPoint(Root);
            if (point.Properties.IsHorizontalMouseWheel) return;
            e.Handled = true;
            wheelTravel += point.Properties.MouseWheelDelta;
            while (Math.Abs(wheelTravel) >= 120)
            {
                int step = Math.Sign(wheelTravel);
                wheelTravel -= step * 120;
                Zoom(step);
            }
        }), true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if ((e.KeyModifiers & Windows.System.VirtualKeyModifiers.Control) == 0) return;
            if (!e.GetCurrentPoint(Root).Properties.IsMiddleButtonPressed) return;
            e.Handled = true;
            Zoom(0);
        }), true);
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) altAlone = false; };
    }
}
