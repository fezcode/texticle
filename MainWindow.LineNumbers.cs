using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;
using Windows.Foundation;

namespace Texticle;

public sealed partial class MainWindow
{
    private ScrollViewer? gutterScroll;
    private int indexedLength;
    private bool gutterDrawQueued;

    /// <summary>Follows the scrolling of the plain text on show, for line numbers, ruled paper and the preview.</summary>
    private void UpdateGutter()
    {
        var plain = displayed is { ShowStartSurface: false, Editor: PlainSurface surface } ? surface : null;
        Gutter.Visibility = showLineNumbers && plain != null ? Visibility.Visible : Visibility.Collapsed;
        SetGutterScroll(plain == null ? null : TextSurface.ScrollerOf(plain.Box));
        if (plain != null)
        {
            GutterMeasure.FontSize = Math.Max(10, fontSize * 0.8);
            GutterMeasure.Text = new string('0', Math.Max(2, lines.Count.ToString().Length));
        }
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

    private void GutterScrolled(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        QueueGutterDraw();
        FollowEditorScroll();
    }

    private void GutterSizeChanged(object sender, SizeChangedEventArgs e) => QueueGutterDraw();

    private void QueueGutterDraw()
    {
        if (gutterDrawQueued) return;
        gutterDrawQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            gutterDrawQueued = false;
            DrawGutter();
        });
    }

    private void DrawGutter()
    {
        bool numbers = Gutter.Visibility == Visibility.Visible, ruled = notepad;
        if (gutterScroll is not { } scroll || displayed?.Editor is not PlainSurface plain || indexedLength < 0 || scroll.ViewportHeight <= 0 ||
            (numbers ? GutterRows.ActualWidth <= 0 : !ruled))
        {
            if (!ruled || gutterScroll == null) Rules.Children.Clear();
            return;
        }

        double top = scroll.VerticalOffset;
        double padding = scroll.Padding.Top;
        double bottom = scroll.ViewportHeight + padding;
        if (numbers) GutterRows.Clip.Rect = new Rect(0, padding, GutterRows.ActualWidth, Math.Max(0, Math.Min(GutterRows.ActualHeight, bottom) - padding));

        Rect LineRect(int line)
        {
            int start = lines[line];
            if (start < indexedLength) return plain.CharacterRect(start);
            // The end-of-text caret has no character of its own. A final newline creates an empty row.
            if (indexedLength == 0) return plain.CharacterRect(0);
            var end = plain.CharacterRect(indexedLength - 1);
            return text(indexedLength - 1) == '\r' ? new Rect(0, end.Bottom, 0, end.Height) : end;
        }
        char text(int index) => plain.Text[index];

        int first = 0, limit = lines.Count;
        while (first < limit)
        {
            int middle = first + (limit - first) / 2;
            if (LineRect(middle).Bottom <= top) first = middle + 1;
            else limit = middle;
        }
        first = Math.Max(0, first - 1);

        int used = 0, ruleCount = 0;
        double pitch = 0, lastBottom = double.NaN;
        void Rule(double y)
        {
            if (y < padding - 1 || y > bottom) return;
            if (ruleCount == Rules.Children.Count) Rules.Children.Add(new Rectangle { Height = 1, Fill = RuleBrush });
            var rule = (Rectangle)Rules.Children[ruleCount++];
            rule.Width = Rules.ActualWidth;
            Canvas.SetTop(rule, Math.Round(y));
        }
        for (int line = first; line < lines.Count; line++)
        {
            var rect = LineRect(line);
            double y = padding + rect.Top - top;
            if (y >= bottom) break;
            pitch = rect.Height;
            if (ruled)
            {
                // A wrapped line takes several rows of the same height; rule each of them.
                double next = line + 1 < lines.Count ? padding + LineRect(line + 1).Top - top : y + rect.Height;
                int rows = Math.Max(1, (int)Math.Round((next - y) / Math.Max(1, rect.Height)));
                for (int row = 1; row <= rows; row++) Rule(y + row * rect.Height - 1);
                lastBottom = y + rows * rect.Height;
            }
            if (!numbers || y + rect.Height < padding) continue;
            if (used == GutterRows.Children.Count)
                GutterRows.Children.Add(new TextBlock { Style = (Style)Gutter.Resources["LineNumberStyle"] });
            var label = (TextBlock)GutterRows.Children[used++];
            label.Text = (line + 1).ToString();
            label.Width = GutterRows.ActualWidth;
            label.FontSize = GutterMeasure.FontSize;
            label.Opacity = line == currentLine ? 1 : 0.62;
            label.FontWeight = line == currentLine ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            // Line spacing is shared above and below the text, so the number sits in the middle of the row.
            Canvas.SetTop(label, y + (rect.Height - GutterMeasure.ActualHeight) / 2);
        }
        // Paper keeps its lines below the end of the text.
        if (ruled && pitch > 0)
            for (double y = double.IsNaN(lastBottom) ? padding + pitch : lastBottom + pitch; y <= bottom + pitch; y += pitch) Rule(y - 1);
        while (GutterRows.Children.Count > used) GutterRows.Children.RemoveAt(GutterRows.Children.Count - 1);
        while (Rules.Children.Count > ruleCount) Rules.Children.RemoveAt(Rules.Children.Count - 1);
    }
}
