using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Curtain.App.Controls;

// Small drawer charts that grow from their baseline whenever new figures arrive.
public abstract class GrowingChart : Canvas
{
    protected static readonly SolidColorBrush Accent = new(Color.FromArgb(255, 226, 83, 27));
    protected static readonly SolidColorBrush Quiet = new(Color.FromArgb(255, 231, 231, 228));
    protected static readonly SolidColorBrush Ink = new(Color.FromArgb(255, 24, 24, 27));
    protected static readonly SolidColorBrush Faint = new(Color.FromArgb(255, 148, 148, 154));
    private readonly DispatcherQueueTimer _timer;
    private readonly Stopwatch _clock = new();
    protected double Progress { get; private set; } = 1;

    protected GrowingChart()
    {
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.Tick += (_, _) =>
        {
            Progress = Math.Min(1, _clock.Elapsed.TotalMilliseconds / 760);
            Draw();
            if (Progress >= 1) _timer.Stop();
        };
        SizeChanged += (_, _) => Draw();
        Unloaded += (_, _) => _timer.Stop();
    }

    protected void Replay(bool animate)
    {
        _timer.Stop();
        Progress = animate && new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled ? 0 : 1;
        if (Progress < 1)
        {
            _clock.Restart();
            _timer.Start();
        }
        Draw();
    }

    protected abstract void Draw();

    protected static double EaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    protected static TextBlock Caption(string text, Brush brush) =>
        new() { Text = text, FontSize = 11, Foreground = brush, IsHitTestVisible = false };

    protected static void Place(TextBlock text, double centerX, double top)
    {
        text.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(text, centerX - text.DesiredSize.Width / 2);
        SetTop(text, top);
    }
}

// Average tokens for each weekday. The busiest weekday carries the accent color.
public sealed class WeekdayRhythmChart : GrowingChart
{
    private readonly List<(Border Bar, TextBlock Value, TextBlock Day, double Share)> _bars = [];

    public void Show(IReadOnlyList<double> averages, IReadOnlyList<string> days, IReadOnlyList<string> values, bool animate)
    {
        Children.Clear();
        _bars.Clear();
        double peak = averages.DefaultIfEmpty(0).Max();
        for (int i = 0; i < averages.Count; i++)
        {
            bool busiest = peak > 0 && averages[i] == peak;
            var bar = new Border { CornerRadius = new(5), Background = busiest ? Accent : Quiet };
            var value = Caption(values[i], busiest ? Ink : Faint);
            if (busiest) value.FontWeight = FontWeights.SemiBold;
            var day = Caption(days[i], Faint);
            Children.Add(bar);
            Children.Add(value);
            Children.Add(day);
            _bars.Add((bar, value, day, peak == 0 ? 0 : averages[i] / peak));
        }
        Replay(animate);
    }

    protected override void Draw()
    {
        double w = ActualWidth, h = ActualHeight;
        if (_bars.Count == 0 || w <= 0 || h <= 0) return;
        const double dayRow = 20, valueRow = 18;
        double column = w / _bars.Count, area = h - dayRow - valueRow;
        for (int i = 0; i < _bars.Count; i++)
        {
            var (bar, value, day, share) = _bars[i];
            double grow = EaseOut(Progress * 1.5 - i * .07);
            double height = Math.Max(4, area * share * grow);
            double center = (i + .5) * column, baseline = valueRow + area;
            bar.Width = column * .62;
            bar.Height = height;
            SetLeft(bar, center - bar.Width / 2);
            SetTop(bar, baseline - height);
            Place(value, center, baseline - height - valueRow + 2);
            value.Opacity = grow;
            Place(day, center, h - dayRow + 5);
        }
    }
}

// Weekly totals as a smooth line with a soft fill, ending in a marker for the current week.
public sealed class WeeklyTrendChart : GrowingChart
{
    private readonly Path _area = new();
    private readonly Path _line = new() { Stroke = Accent, StrokeThickness = 2.2, StrokeLineJoin = PenLineJoin.Round };
    private readonly Ellipse _marker = new() { Width = 10, Height = 10, Stroke = Accent, StrokeThickness = 2.2,
        Fill = new SolidColorBrush(Microsoft.UI.Colors.White) };
    private readonly Rectangle _baseline = new() { Height = 1, Fill = Quiet };
    private readonly TextBlock _start = Caption("", Faint), _end = Caption("", Faint);
    private IReadOnlyList<long> _values = [];

    public WeeklyTrendChart()
    {
        var fill = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1) };
        fill.GradientStops.Add(new GradientStop { Color = Color.FromArgb(70, 226, 83, 27), Offset = 0 });
        fill.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 226, 83, 27), Offset = 1 });
        _area.Fill = fill;
        foreach (UIElement part in new UIElement[] { _baseline, _area, _line, _marker, _start, _end }) Children.Add(part);
    }

    public void Show(IReadOnlyList<long> totals, string start, string end, bool animate)
    {
        _values = totals;
        _start.Text = start;
        _end.Text = end;
        Replay(animate);
    }

    protected override void Draw()
    {
        double w = ActualWidth, h = ActualHeight;
        if (_values.Count == 0 || w <= 0 || h <= 0) return;
        const double labelRow = 20, inset = 6;
        double baseline = h - labelRow, top = 8, peak = Math.Max(1, _values.Max());
        double grow = EaseOut(Progress);
        var points = _values.Select((value, i) => new Point(
            inset + (_values.Count == 1 ? (w - 2 * inset) / 2 : i * (w - 2 * inset) / (_values.Count - 1)),
            baseline - (baseline - top) * value / peak * grow)).ToList();
        _line.Data = Curve(points, null, top, baseline);
        _area.Data = Curve(points, baseline, top, baseline);
        SetLeft(_marker, points[^1].X - _marker.Width / 2);
        SetTop(_marker, points[^1].Y - _marker.Height / 2);
        _baseline.Width = w;
        SetTop(_baseline, baseline);
        _start.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        _end.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(_start, 0);
        SetLeft(_end, w - _end.DesiredSize.Width);
        SetTop(_start, baseline + 5);
        SetTop(_end, baseline + 5);
    }

    // Catmull-Rom through every week, with control points kept inside the plot so the curve never dips below zero.
    private static PathGeometry Curve(List<Point> p, double? floor, double top, double bottom)
    {
        var figure = new PathFigure { StartPoint = p[0], IsClosed = floor.HasValue, IsFilled = floor.HasValue };
        double Clamp(double y) => Math.Clamp(y, top, bottom);
        for (int i = 0; i < p.Count - 1; i++)
        {
            Point a = p[Math.Max(0, i - 1)], b = p[i], c = p[i + 1], d = p[Math.Min(p.Count - 1, i + 2)];
            figure.Segments.Add(new BezierSegment
            {
                Point1 = new(b.X + (c.X - a.X) / 6, Clamp(b.Y + (c.Y - a.Y) / 6)),
                Point2 = new(c.X - (d.X - b.X) / 6, Clamp(c.Y - (d.Y - b.Y) / 6)),
                Point3 = c
            });
        }
        if (floor is double y)
        {
            figure.Segments.Add(new LineSegment { Point = new(p[^1].X, y) });
            figure.Segments.Add(new LineSegment { Point = new(p[0].X, y) });
        }
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }
}
