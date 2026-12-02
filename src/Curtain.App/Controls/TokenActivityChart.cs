using System.Diagnostics;
using System.Globalization;
using Curtain.App.Localization;
using Curtain.Core.Rendering;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace Curtain.App.Controls;

// A dot calendar that rises into shaded cylinders. Both poses place the same day cells, so switching is one
// continuous motion: the floor tilts first, then columns grow week by week from the oldest week to today.
// Color and height encode the square root of each day's share of the window's peak.
public sealed class TokenActivityChart : Canvas
{
    // Raised-pose geometry in units of the cell pitch: weeks run down-right and weekdays run up-right.
    private const double WeekX = 1.1, WeekY = .5, DayX = .92, DayY = -.4, Tallest = 8.5;
    private const double DayGutter = 36, MonthGutter = 22, EdgeGutter = 48;
    private sealed record Cell(int Week, int Row, double Level, Grid Shape, Ellipse Top, Rectangle Side, Ellipse Floor);
    private sealed record Label(TextBlock Text, int Week, int Row);

    private static readonly Color[] Levels =
        [Rgb(236, 236, 233), Rgb(252, 217, 198), Rgb(249, 180, 150), Rgb(242, 137, 93), Rgb(229, 94, 44), Rgb(202, 64, 16)];
    private static readonly SolidColorBrush[] Tops = Levels.Select(color => new SolidColorBrush(color)).ToArray();
    private static readonly Brush[] Sides = Levels.Select(Side).ToArray();
    private static readonly SolidColorBrush Outline = new(Rgb(24, 24, 27));
    private static readonly SolidColorBrush LabelInk = new(Rgb(148, 148, 154));
    private static readonly SolidColorBrush TipMuted = new(Rgb(161, 161, 170));

    private readonly List<Cell> _cells = [];
    private readonly List<Label> _labels = [];
    private readonly Border _tip;
    private readonly TextBlock _tipDate = new() { FontSize = 12, Foreground = TipMuted };
    private readonly TextBlock _tipValue = new() { FontSize = 20, FontWeight = FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
    private readonly TextBlock _tipExact = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Rgb(128, 128, 136)) };
    private readonly DispatcherQueueTimer _animation;
    private readonly Stopwatch _elapsed = new();
    private IReadOnlyDictionary<DateOnly, long>? _data;
    private DateOnly _today;
    private int _weeks;
    private string _language = "";
    private double _pose, _from, _target, _duration;
    private Cell? _hover;

    public TokenActivityChart()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var tipBody = new StackPanel { Spacing = 1 };
        tipBody.Children.Add(_tipDate);
        tipBody.Children.Add(_tipValue);
        tipBody.Children.Add(_tipExact);
        _tip = new Border { Background = Outline, CornerRadius = new(10), Padding = new(12, 8, 14, 9),
            IsHitTestVisible = false, Visibility = Visibility.Collapsed, Child = tipBody };
        _animation = DispatcherQueue.CreateTimer();
        _animation.Interval = TimeSpan.FromMilliseconds(16);
        _animation.Tick += (_, _) =>
        {
            double t = _duration <= 0 ? 1 : Math.Min(1, _elapsed.Elapsed.TotalMilliseconds / _duration);
            _pose = _from + (_target - _from) * t;
            LayoutCells();
            if (t >= 1) _animation.Stop();
        };
        Unloaded += (_, _) => _animation.Stop();
        SizeChanged += (_, _) => LayoutCells();
        PointerExited += (_, _) => Hover(null, null);
    }

    public void ShowDays(IReadOnlyDictionary<DateOnly, long>? data, DateOnly today, int weeks, CultureInfo culture)
    {
        if (ReferenceEquals(data, _data) && today == _today && weeks == _weeks && culture.Name == _language) return;
        _data = data; _today = today; _weeks = weeks; _language = culture.Name;
        Children.Clear();
        _cells.Clear();
        _labels.Clear();
        _hover = null;
        _tip.Visibility = Visibility.Collapsed;
        if (data is null) return;
        var first = ActivityWindow.FirstDay(today, weeks);
        long peak = data.Where(pair => pair.Key >= first && pair.Key <= today)
            .Select(pair => pair.Value).DefaultIfEmpty(0).Max();
        for (int week = 0; week < weeks; week++)
        for (int row = 0; row < 7; row++)
        {
            var date = first.AddDays(week * 7 + row);
            if (date > today) continue;
            long? count = data.TryGetValue(date, out long value) ? value : null;
            double level = peak == 0 || count is not > 0 ? 0 : Math.Sqrt(count.Value / (double)peak);
            int index = level == 0 ? 0 : Math.Clamp((int)Math.Ceiling(level * (Levels.Length - 1)), 1, Levels.Length - 1);
            var top = new Ellipse { Fill = Tops[index], VerticalAlignment = VerticalAlignment.Top, StrokeThickness = 1.6 };
            var side = new Rectangle { Fill = Sides[index] };
            var floor = new Ellipse { Fill = Sides[index], VerticalAlignment = VerticalAlignment.Bottom };
            var shape = new Grid();
            shape.Children.Add(floor);
            shape.Children.Add(side);
            shape.Children.Add(top);
            var cell = new Cell(week, row, level, shape, top, side, floor);
            string day = date.ToString("ddd", culture) + "  " + date.ToString("M", culture);
            shape.PointerEntered += (_, args) => Hover(cell, args, day, count);
            shape.PointerMoved += (_, args) => MoveTip(args);
            shape.PointerExited += (_, _) => Hover(null, null);
            // Painter's order for the raised pose: cells nearer the bottom of the floor are in front.
            SetZIndex(shape, (int)Math.Round((week * WeekY + row * DayY) * 100) + 1000);
            Children.Add(shape);
            _cells.Add(cell);
        }
        foreach (int row in new[] { 0, 2, 4 })
            AddLabel(culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((row + 1) % 7)), -1, row);
        for (int week = 0; week <= weeks - 2; week++)
        {
            var monday = first.AddDays(7 * week);
            // The first column is labeled only when the next month label is at least two columns away.
            if (monday.Day <= 7 || (week == 0 && monday.AddDays(7).Month == monday.Month))
                AddLabel(monday.ToString("MMM", culture), week, -1);
        }
        Children.Add(_tip);
        SetZIndex(_tip, 100000);
        LayoutCells();
    }

    internal void SetElevated(bool value, bool animate)
    {
        _animation.Stop();
        _target = value ? 1 : 0;
        Hover(null, null);
        if (!animate || !new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            _pose = _target;
            LayoutCells();
            return;
        }
        _from = _pose;
        _duration = (value ? 1300 : 820) * Math.Abs(_target - _from);
        _elapsed.Restart();
        _animation.Start();
    }

    internal static StackPanel Legend(string less, string more)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = less, FontSize = 12, Foreground = LabelInk, Margin = new(0, 0, 4, 0) });
        foreach (var brush in Tops)
            panel.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = brush, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = more, FontSize = 12, Foreground = LabelInk, Margin = new(4, 0, 0, 0) });
        return panel;
    }

    private void AddLabel(string text, int week, int row)
    {
        var label = new TextBlock { Text = text, FontSize = 11.5, Foreground = LabelInk, IsHitTestVisible = false };
        Children.Add(label);
        _labels.Add(new(label, week, row));
    }

    private void LayoutCells()
    {
        double w = ActualWidth, h = ActualHeight;
        if (_cells.Count == 0 || w <= 0 || h <= 0) return;
        double tilt = InOut(Math.Clamp(_pose / .42, 0, 1));
        double Mix(double flat, double raised) => flat + (raised - flat) * tilt;

        double step = Math.Min((w - DayGutter) / _weeks, (h - MonthGutter) / 7);
        double left = DayGutter + (w - DayGutter - step * _weeks) / 2;
        double top = MonthGutter + (h - MonthGutter - step * 7) / 2;
        double dot = step * .74;

        double spanX = (_weeks - 1) * WeekX + 6 * DayX, spanY = (_weeks - 1) * WeekY - 6 * DayY + Tallest;
        double unit = Math.Min((w - EdgeGutter) / (spanX + 1), h / (spanY + 1.6));
        double originX = EdgeGutter + (w - EdgeGutter - spanX * unit) / 2;
        double originY = (h - spanY * unit) / 2 + (Tallest - 6 * DayY) * unit;

        double width = Mix(dot, unit * .8), cap = Mix(dot, unit * .4);
        foreach (var cell in _cells)
        {
            double x = Mix(left + (cell.Week + .5) * step, originX + (cell.Week * WeekX + cell.Row * DayX) * unit);
            double y = Mix(top + (cell.Row + .5) * step, originY + (cell.Week * WeekY + cell.Row * DayY) * unit);
            double bar = cell.Level * Tallest * unit * Rise(cell.Week);
            SetLeft(cell.Shape, x - width / 2);
            SetTop(cell.Shape, y - cap / 2 - bar);
            cell.Shape.Width = width;
            cell.Shape.Height = cap + bar;
            cell.Top.Height = cell.Floor.Height = cap;
            cell.Side.Margin = new(0, cap / 2, 0, cap / 2);
            cell.Side.Opacity = cell.Floor.Opacity = tilt;
        }
        foreach (var label in _labels)
        {
            label.Text.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            var size = label.Text.DesiredSize;
            if (label.Row >= 0)
            {
                SetLeft(label.Text, left - 10 - size.Width);
                SetTop(label.Text, top + (label.Row + .5) * step - size.Height / 2);
                label.Text.Opacity = 1 - tilt;
                continue;
            }
            // Month names glide from the top row to the front edge of the raised floor.
            double edgeX = originX + (label.Week * WeekX - 1.6 * DayX) * unit;
            double edgeY = originY + (label.Week * WeekY - 1.6 * DayY) * unit;
            SetLeft(label.Text, Mix(left + label.Week * step + (step - dot) / 2, edgeX - size.Width));
            SetTop(label.Text, Mix(top - MonthGutter + 1, edgeY - size.Height / 2));
        }
    }

    // Each week starts later than the one before it, so the columns rise as a wave toward today.
    private double Rise(int week)
    {
        double t = Math.Clamp((_pose - .3 - .45 * week / Math.Max(1.0, _weeks - 1)) / .25, 0, 1);
        const double overshoot = 1.15;
        return 1 + (overshoot + 1) * Math.Pow(t - 1, 3) + overshoot * Math.Pow(t - 1, 2);
    }

    private static double InOut(double t) => t < .5 ? 4 * t * t * t : 1 - Math.Pow(2 - 2 * t, 3) / 2;

    private void Hover(Cell? cell, PointerRoutedEventArgs? args, string day = "", long? count = null)
    {
        if (_hover is not null) _hover.Top.Stroke = null;
        _hover = cell;
        if (cell is null || args is null)
        {
            _tip.Visibility = Visibility.Collapsed;
            return;
        }
        cell.Top.Stroke = Outline;
        var culture = CultureInfo.GetCultureInfo(_language);
        _tipDate.Text = day;
        if (count is long tokens)
        {
            FigureText.Set(_tipValue, TokenFormat.Compact(tokens, culture) + " Token", 12, TipMuted);
            _tipExact.Text = tokens.ToString("N0", culture);
            _tipExact.Visibility = tokens >= 1000 ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            _tipValue.Text = LocalizationService.Get("ScreenSaverNoData");
            _tipExact.Visibility = Visibility.Collapsed;
        }
        _tip.Visibility = Visibility.Visible;
        MoveTip(args);
    }

    private void MoveTip(PointerRoutedEventArgs args)
    {
        if (_tip.Visibility != Visibility.Visible) return;
        var p = args.GetCurrentPoint(this).Position;
        _tip.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        var size = _tip.DesiredSize;
        SetLeft(_tip, Math.Clamp(p.X - size.Width / 2, 0, Math.Max(0, ActualWidth - size.Width)));
        SetTop(_tip, p.Y - size.Height - 14 >= 0 ? p.Y - size.Height - 14 : p.Y + 20);
    }

    // Columns are lit from the left, so the visible side darkens toward the right edge.
    private static Brush Side(Color color)
    {
        var brush = new LinearGradientBrush { StartPoint = new(0, .5), EndPoint = new(1, .5) };
        brush.GradientStops.Add(new GradientStop { Color = Shade(color, 1.06), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Shade(color, .9), Offset = .55 });
        brush.GradientStops.Add(new GradientStop { Color = Shade(color, .74), Offset = 1 });
        return brush;
    }

    private static Color Shade(Color c, double f) => f <= 1
        ? Rgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f))
        : Rgb((byte)(c.R + (255 - c.R) * (f - 1)), (byte)(c.G + (255 - c.G) * (f - 1)), (byte)(c.B + (255 - c.B) * (f - 1)));

    private static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);
}
