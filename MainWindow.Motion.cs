using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Numerics;
using Windows.UI.ViewManagement;

namespace Texticle;

public sealed partial class MainWindow
{
    private readonly UISettings systemSettings = new();
    private readonly Dictionary<FrameworkElement, Storyboard> motion = [];
    private void InstallPressMotion()
    {
        ButtonBase? pressed = null;
        void Release()
        {
            if (pressed != null) pressed.Scale = Vector3.One;
            pressed = null;
        }
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            Release();
            if (!systemSettings.AnimationsEnabled) return;
            var node = e.OriginalSource as DependencyObject;
            while (node != null && node is not ButtonBase) node = VisualTreeHelper.GetParent(node);
            if (node is not ButtonBase button) return;
            pressed = button;
            button.CenterPoint = new Vector3((float)button.ActualWidth / 2, (float)button.ActualHeight / 2, 0);
            button.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(100) };
            button.Scale = new Vector3(0.96f, 0.96f, 1);
        }), true);
        Root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Release()), true);
        Root.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => Release()), true);
    }

    private void EnterWindow()
    {
        if (!systemSettings.AnimationsEnabled) return;
        var board = new Storyboard();
        AddTrack(board, Chrome, "Opacity", 0, 1, 180);
        var lift = new TranslateTransform();
        Page.RenderTransform = lift;
        AddTrack(board, lift, "Y", 9, 0, 260);
        AddTrack(board, Page, "Opacity", 0.1, 1, 230);
        board.Completed += (_, _) => board.Stop();
        board.Begin();
    }
    private void ToggleSidebar()
    {
        sidebarWanted = focusMode || !sidebarWanted;
        focusMode = false;
        LayoutMode(true);
    }
    private void ToggleFocus()
    {
        focusMode = !focusMode;
        LayoutMode(true);
        FocusEditor();
    }
    private void LayoutMode(bool animate)
    {
        SetPanel(Sidebar, sidebarWanted && !focusMode, animate, slideWidth: sidebarWidth);
        SetPanel(PageHeading, !focusMode, animate);
        ToolTipService.SetToolTip(FocusButton, focusMode ? "Leave focus mode (F11)" : "Focus mode (F11)");
    }

    private static void AddTrack(Storyboard board, DependencyObject target, string property, double from, double to, int milliseconds, bool layout = false)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds)),
            EnableDependentAnimation = layout, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        board.Children.Add(animation);
    }

    private void SetPanel(FrameworkElement panel, bool visible, bool animate = true, double slideWidth = 0)
    {
        var target = visible ? Visibility.Visible : Visibility.Collapsed;
        bool reversing = motion.Remove(panel, out var old);
        if (!reversing && panel.Visibility == target) return;
        double opacity = panel.Visibility == Visibility.Collapsed ? 0 : panel.Opacity;
        double width = panel.Visibility == Visibility.Collapsed ? 0 : panel.ActualWidth;
        old?.Stop();
        void Finish()
        {
            panel.Visibility = target;
            panel.Opacity = 1;
            panel.IsHitTestVisible = visible;
            if (slideWidth > 0) panel.Width = slideWidth;
        }
        if (!animate || !systemSettings.AnimationsEnabled || !Root.IsLoaded) { Finish(); return; }
        panel.Visibility = Visibility.Visible;
        panel.IsHitTestVisible = visible;
        var board = new Storyboard();
        AddTrack(board, panel, "Opacity", opacity, visible ? 1 : 0, visible ? 160 : 105);
        if (slideWidth > 0) AddTrack(board, panel, "Width", width, visible ? slideWidth : 0, 190, true);
        else
        {
            var transform = new TranslateTransform();
            panel.RenderTransform = transform;
            AddTrack(board, transform, "Y", visible ? -5 : 0, visible ? 0 : -5, 145);
        }
        motion[panel] = board;
        board.Completed += (_, _) =>
        {
            if (!motion.TryGetValue(panel, out var latest) || latest != board) return;
            motion.Remove(panel);
            board.Stop(); Finish();
        };
        board.Begin();
    }

    private Storyboard? documentMotion;
    private void RevealDocument()
    {
        documentMotion?.Stop();
        if (!Root.IsLoaded || !systemSettings.AnimationsEnabled) return;
        var transform = new TranslateTransform();
        EditorHost.RenderTransform = transform;
        var board = new Storyboard();
        AddTrack(board, transform, "Y", 7, 0, 175);
        AddTrack(board, EditorHost, "Opacity", 0.45, 1, 145);
        documentMotion = board;
        board.Begin();
    }
}
