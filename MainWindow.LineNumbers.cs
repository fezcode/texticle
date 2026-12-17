using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Texticle;

public sealed partial class MainWindow
{
    private ScrollViewer? gutterScroll;
    private int indexedLength;
    private bool gutterDrawQueued;

    private void UpdateGutter()
    {
        if (!showLineNumbers || displayed is not { ShowStartSurface: false } doc || doc.Editor is not PlainSurface { Box: var box })
        {
            Gutter.Visibility = Visibility.Collapsed;
            SetGutterScroll(null);
            return;
        }

        Gutter.Visibility = Visibility.Visible;
        GutterMeasure.FontSize = Math.Max(10, box.FontSize * 0.8);
        GutterMeasure.Text = new string('0', Math.Max(2, lines.Count.ToString().Length));
        box.ApplyTemplate();
        if (VisualTreeHelper.GetChildrenCount(box) > 0 &&
            VisualTreeHelper.GetChild(box, 0) is FrameworkElement template)
            SetGutterScroll(template.FindName("ContentElement") as ScrollViewer);
        QueueGutterDraw();
    }

    private void SetGutterScroll(ScrollViewer? scroll)
    {
        if (scroll == gutterScroll) return;
        if (gutterScroll != null)
        {
            gutterScroll.ViewChanged -= GutterScrolled;
            gutterScroll.SizeChanged -= GutterSizeChanged;
        }
        gutterScroll = scroll;
        if (scroll != null)
        {
            scroll.ViewChanged += GutterScrolled;
            scroll.SizeChanged += GutterSizeChanged;
        }
    }

    private void GutterScrolled(object? sender, ScrollViewerViewChangedEventArgs e) => QueueGutterDraw();
    private void GutterSizeChanged(object sender, SizeChangedEventArgs e) => QueueGutterDraw();

    private void QueueGutterDraw()
    {
        if (gutterScroll == null || gutterDrawQueued) return;
        gutterDrawQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            gutterDrawQueued = false;
            DrawGutter();
        });
    }

    private void DrawGutter()
    {
        if (gutterScroll is not { } scroll || displayed?.Editor is not PlainSurface { Box: var box } || indexedLength < 0 ||
            scroll.ViewportHeight <= 0 || GutterRows.ActualWidth <= 0) return;

        double top = scroll.VerticalOffset;
        double padding = scroll.Padding.Top;
        double bottom = Math.Min(GutterRows.ActualHeight, scroll.ViewportHeight + padding);
        GutterRows.Clip.Rect = new Rect(0, padding, GutterRows.ActualWidth, Math.Max(0, bottom - padding));

        Rect LineRect(int line)
        {
            int start = lines[line];
            if (start < indexedLength) return box.GetRectFromCharacterIndex(start, false);
            // The end-of-text caret has no character rectangle. A final newline creates an empty row.
            if (indexedLength == 0) return new Rect(0, 0, 0, GutterMeasure.ActualHeight);
            var end = box.GetRectFromCharacterIndex(indexedLength - 1, false);
            return new Rect(0, end.Bottom, 0, end.Height);
        }

        int first = 0, limit = lines.Count;
        while (first < limit)
        {
            int middle = first + (limit - first) / 2;
            if (LineRect(middle).Bottom <= top) first = middle + 1;
            else limit = middle;
        }

        int used = 0;
        for (int line = first; line < lines.Count; line++)
        {
            var rect = LineRect(line);
            double y = padding + rect.Top - top;
            if (y >= bottom) break;
            if (used == GutterRows.Children.Count)
                GutterRows.Children.Add(new TextBlock { Style = (Style)Gutter.Resources["LineNumberStyle"] });
            var label = (TextBlock)GutterRows.Children[used++];
            label.Text = (line + 1).ToString();
            label.Width = GutterRows.ActualWidth;
            label.FontSize = GutterMeasure.FontSize;
            label.Opacity = line == currentLine ? 1 : 0.62;
            label.FontWeight = line == currentLine ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            Canvas.SetTop(label, y + (rect.Height - GutterMeasure.ActualHeight) / 2);
        }
        while (GutterRows.Children.Count > used) GutterRows.Children.RemoveAt(GutterRows.Children.Count - 1);
    }
}
