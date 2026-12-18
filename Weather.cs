using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace Texticle;

internal enum Sky { Clear, Rain, Snow }

/// <summary>
/// Rain or snow drawn behind the text. Every drop is a Composition visual with looping key-frame animations, so the
/// weather runs on the compositor and costs the app nothing per frame. Depth comes from three layers that differ in size,
/// speed, brightness and softness; each drop starts part-way through its fall so the sky is full from the first frame.
/// </summary>
internal sealed class WeatherLayer
{
    private readonly FrameworkElement host;
    private readonly Compositor compositor;
    private readonly ContainerVisual root;
    private readonly Random random = new();
    private readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Sky sky;
    private bool lightPage;
    private Vector2 built;

    internal WeatherLayer(FrameworkElement host)
    {
        this.host = host;
        compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        root = compositor.CreateContainerVisual();
        root.RelativeSizeAdjustment = Vector2.One;
        // Drops start above and beside the page; only the page shows them.
        root.Clip = compositor.CreateInsetClip();
        ElementCompositionPreview.SetElementChildVisual(host, root);
        // Rebuild once the size settles rather than on every step of a resize.
        settle.Tick += (_, _) => { settle.Stop(); Build(); };
        host.SizeChanged += (_, _) => { if (sky != Sky.Clear) { settle.Stop(); settle.Start(); } };
    }

    internal void Show(Sky next, bool light)
    {
        if (next == sky && light == lightPage && built == host.ActualSize) return;
        sky = next; lightPage = light;
        Build();
    }

    private void Build()
    {
        root.Children.RemoveAll();
        built = host.ActualSize;
        if (sky == Sky.Clear || built.X < 10 || built.Y < 10) return;
        if (sky == Sky.Rain) Rain(); else Snow();
    }

    private float Between(float low, float high) => low + (float)random.NextDouble() * (high - low);

    /// <summary>Moves from start to end at a steady pace, forever, beginning <paramref name="phase"/> of the way along.</summary>
    private Vector3KeyFrameAnimation Fall(Vector3 start, Vector3 end, float seconds, float phase)
    {
        var linear = compositor.CreateLinearEasingFunction();
        var jump = compositor.CreateStepEasingFunction();
        var here = Vector3.Lerp(start, end, phase);
        var fall = compositor.CreateVector3KeyFrameAnimation();
        fall.Duration = TimeSpan.FromSeconds(seconds);
        fall.IterationBehavior = AnimationIterationBehavior.Forever;
        fall.InsertKeyFrame(0, here, linear);
        float bottom = Math.Max(0.0001f, 1 - phase);
        fall.InsertKeyFrame(bottom, end, linear);
        if (bottom < 0.9999f)
        {
            fall.InsertKeyFrame(Math.Min(0.9999f, bottom + 0.0001f), start, jump);
            fall.InsertKeyFrame(1, here, linear);
        }
        return fall;
    }

    // ---- Rain: slanted streaks with a bright head and a fading tail, and small splashes along the floor ----

    private void Rain()
    {
        var (width, height) = (built.X, built.Y);
        Color tone = lightPage ? Color.FromArgb(255, 70, 96, 132) : Color.FromArgb(255, 196, 214, 240);
        float area = width * height / (1100f * 700f);
        const float slant = 0.21f; // a light wind from the left
        foreach (var (count, length, thickness, speed, alpha) in new[]
        {
            (95, (34f, 58f), 1f, 760f, lightPage ? 0.26f : 0.22f),
            (60, (62f, 96f), 1.3f, 1150f, lightPage ? 0.4f : 0.36f),
            (26, (104f, 150f), 1.8f, 1650f, lightPage ? 0.55f : 0.52f)
        })
        {
            var streak = compositor.CreateLinearGradientBrush();
            streak.StartPoint = new Vector2(0.5f, 0); streak.EndPoint = new Vector2(0.5f, 1);
            streak.ColorStops.Add(compositor.CreateColorGradientStop(0, Color.FromArgb(0, tone.R, tone.G, tone.B)));
            streak.ColorStops.Add(compositor.CreateColorGradientStop(0.75f, Color.FromArgb((byte)(255 * alpha * 0.7f), tone.R, tone.G, tone.B)));
            streak.ColorStops.Add(compositor.CreateColorGradientStop(1, Color.FromArgb((byte)(255 * alpha), tone.R, tone.G, tone.B)));
            int drops = Math.Max(6, (int)(count * area));
            for (int i = 0; i < drops; i++)
            {
                float size = Between(length.Item1, length.Item2);
                var drop = compositor.CreateSpriteVisual();
                drop.Brush = streak;
                drop.Size = new Vector2(thickness, size);
                drop.Opacity = Between(0.55f, 1f);
                drop.RotationAngleInDegrees = -(float)(Math.Atan(slant) * 180 / Math.PI);
                drop.CenterPoint = new Vector3(thickness / 2, size, 0);
                // Streaks start above the view and to its left so the slant still covers every column.
                float x = Between(-height * slant, width);
                float travel = height + size * 2;
                float fallSpeed = speed * Between(0.85f, 1.15f);
                var start = new Vector3(x, -size * 1.5f, 0);
                var end = new Vector3(x + travel * slant, height + size * 0.5f, 0);
                drop.StartAnimation("Offset", Fall(start, end, travel / fallSpeed, Between(0, 1)));
                root.Children.InsertAtTop(drop);
            }
        }
        Splashes(tone, width, height, area);
    }

    private void Splashes(Color tone, float width, float height, float area)
    {
        var ring = compositor.CreateEllipseGeometry();
        ring.Radius = new Vector2(7, 2.2f);
        var brush = compositor.CreateColorBrush(Color.FromArgb((byte)(lightPage ? 150 : 120), tone.R, tone.G, tone.B));
        int count = Math.Max(4, (int)(22 * area));
        for (int i = 0; i < count; i++)
        {
            var shape = compositor.CreateSpriteShape(ring);
            shape.StrokeBrush = brush;
            shape.StrokeThickness = 0.8f;
            var splash = compositor.CreateShapeVisual();
            splash.Shapes.Add(shape);
            splash.Size = new Vector2(16, 6);
            splash.CenterPoint = new Vector3(8, 3, 0);
            splash.Offset = new Vector3(Between(0, width) - 8, height - Between(4, 46), 0);
            float seconds = Between(0.7f, 1.6f), at = Between(0, 1);
            var grow = compositor.CreateVector3KeyFrameAnimation();
            grow.Duration = TimeSpan.FromSeconds(seconds);
            grow.IterationBehavior = AnimationIterationBehavior.Forever;
            grow.DelayTime = TimeSpan.FromSeconds(seconds * at);
            grow.InsertKeyFrame(0, new Vector3(0.1f, 0.1f, 1));
            grow.InsertKeyFrame(0.45f, new Vector3(1.4f, 1.4f, 1));
            grow.InsertKeyFrame(1, new Vector3(1.4f, 1.4f, 1));
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = grow.Duration;
            fade.IterationBehavior = AnimationIterationBehavior.Forever;
            fade.DelayTime = grow.DelayTime;
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(0.08f, 1);
            fade.InsertKeyFrame(0.45f, 0);
            fade.InsertKeyFrame(1, 0);
            splash.Opacity = 0;
            splash.StartAnimation("Scale", grow);
            splash.StartAnimation("Opacity", fade);
            root.Children.InsertAtTop(splash);
        }
    }

    // ---- Snow: soft flakes that drift down, sway, and catch the wind at different depths ----

    private void Snow()
    {
        var (width, height) = (built.X, built.Y);
        Color tone = lightPage ? Color.FromArgb(255, 132, 152, 184) : Color.FromArgb(255, 246, 249, 255);
        float area = width * height / (1100f * 700f);
        foreach (var (count, size, speed, alpha, sway) in new[]
        {
            (120, (2f, 3.4f), 22f, lightPage ? 0.42f : 0.36f, 10f),
            (70, (3.6f, 5.6f), 38f, lightPage ? 0.6f : 0.55f, 18f),
            (26, (6.5f, 10f), 62f, lightPage ? 0.78f : 0.75f, 30f)
        })
        {
            var flake = compositor.CreateRadialGradientBrush();
            flake.ColorStops.Add(compositor.CreateColorGradientStop(0, Color.FromArgb((byte)(255 * alpha), tone.R, tone.G, tone.B)));
            flake.ColorStops.Add(compositor.CreateColorGradientStop(0.45f, Color.FromArgb((byte)(255 * alpha * 0.8f), tone.R, tone.G, tone.B)));
            flake.ColorStops.Add(compositor.CreateColorGradientStop(1, Color.FromArgb(0, tone.R, tone.G, tone.B)));
            int flakes = Math.Max(6, (int)(count * area));
            for (int i = 0; i < flakes; i++)
            {
                float diameter = Between(size.Item1, size.Item2);
                // The outer visual falls; the flake inside it sways from side to side.
                var path = compositor.CreateContainerVisual();
                var body = compositor.CreateSpriteVisual();
                body.Brush = flake;
                body.Size = new Vector2(diameter, diameter);
                body.Opacity = Between(0.6f, 1f);
                path.Children.InsertAtTop(body);
                float x = Between(-40, width + 40), drift = Between(-0.25f, 0.4f) * height;
                float fallSpeed = speed * Between(0.75f, 1.25f), travel = height + diameter * 4;
                path.StartAnimation("Offset", Fall(new Vector3(x, -diameter * 2, 0), new Vector3(x + drift, height + diameter * 2, 0), travel / fallSpeed, Between(0, 1)));
                var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0), new Vector2(0.55f, 1));
                var swing = compositor.CreateScalarKeyFrameAnimation();
                swing.Duration = TimeSpan.FromSeconds(Between(2.6f, 5.5f));
                swing.IterationBehavior = AnimationIterationBehavior.Forever;
                swing.Direction = AnimationDirection.Alternate;
                float reach = sway * Between(0.5f, 1f);
                swing.InsertKeyFrame(0, -reach);
                swing.InsertKeyFrame(1, reach, ease);
                swing.DelayTime = TimeSpan.FromSeconds(Between(0, 2.5f));
                body.StartAnimation("Offset.X", swing);
                root.Children.InsertAtTop(path);
            }
        }
    }
}
