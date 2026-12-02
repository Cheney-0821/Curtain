using System.Globalization;
using Curtain.App.Controls;
using Curtain.App.Localization;
using Curtain.App.Services;
using Curtain.Core.Rendering;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Curtain.App.Windows;

public sealed partial class ScreenSaverWindow
{
    private const int OverviewWeeks = 52, DetailWeeks = 26;
    // Codex reports account-wide history. Claude Code has no history endpoint, so its calendar comes from local logs.
    private static readonly ClaudeTokenHistory ClaudeHistory = new(ClientFolder("CLAUDE_CONFIG_DIR", ".claude", "projects"),
        Path.Combine(CurtainDiagnostics.DataDirectory, "claude-activity.json"));
    private static Task<CodexActivity>? _activityRequest;
    private static long _nextActivity;
    private static CodexActivity _activity = new();
    private static Task<IReadOnlyDictionary<DateOnly, long>?>? _claudeRequest;
    private static long _nextClaude;
    private static IReadOnlyDictionary<DateOnly, long>? _claudeDays;
    private static bool _claudeRead, _showClaude, _sourceChosen;
    private object? _displayed;
    private bool _displayedClaude, _activityDirty = true;
    private DateOnly _chartDay;
    private string _chartLanguage = "";

    private static string L(string key, params object?[] args) => LocalizationService.Get(key, args);
    private static IReadOnlyDictionary<DateOnly, long>? CurrentDays => _showClaude ? _claudeDays : _activity.Days;

    private void UpdateActivity(DateOnly today, CultureInfo culture)
    {
        if (_activityRequest is { IsCompleted: true } ready)
        {
            _activity = ready.IsCompletedSuccessfully ? ready.Result : new();
            _activityRequest = null;
        }
        if (_activityRequest is null && Environment.TickCount64 >= _nextActivity)
        {
            _nextActivity = Environment.TickCount64 + 300000;
            _activityRequest = Task.Run(ClientQuotaReader.ActivityAsync);
        }
        if (_claudeRequest is { IsCompleted: true } scan)
        {
            if (scan.IsCompletedSuccessfully) _claudeDays = scan.Result;
            _claudeRequest = null;
            _claudeRead = true;
        }
        if (_claudeRequest is null && Environment.TickCount64 >= _nextClaude)
        {
            _nextClaude = Environment.TickCount64 + 300000;
            _claudeRequest = Task.Run(ClaudeHistory.Read);
        }
        // Until someone picks a source, prefer the account-wide Codex calendar and fall back to Claude Code.
        if (!_sourceChosen) _showClaude = _activity.Days is null && _claudeDays is not null;
        ActivityEmpty.Text = L(_showClaude
            ? _claudeRead ? "ScreenSaverNoData" : "SaverClaudeScanning"
            : _activityRequest is null ? "ScreenSaverNoData" : "ScreenSaverQuotaLoading");
        object? data = _showClaude ? _claudeDays : _activity;
        if (!_activityDirty && ReferenceEquals(_displayed, data) && _displayedClaude == _showClaude &&
            _chartDay == today && _chartLanguage == culture.Name) return;
        _activityDirty = false;
        _displayed = data; _displayedClaude = _showClaude; _chartDay = today; _chartLanguage = culture.Name;
        ActivityTitle.Text = L("SaverTokenActivity");
        ShowActivityTab.Content = L("SaverTokenActivity");
        ShowStorageTab.Content = L("SaverStorageTab");
        ActivityRange.Text = L("SaverLastWeeks", OverviewWeeks);
        ActivityOpen.Content = L("SaverViewActivity");
        ShowGrid.Content = L("SaverGrid");
        OverviewHint.Text = DetailHint.Text = L(_showClaude ? "SaverClaudeSource" : "SaverHoverDay");
        OverviewLegend.Content = TokenActivityChart.Legend(L("SaverLess"), L("SaverMore"));
        DetailLegend.Content = TokenActivityChart.Legend(L("SaverLess"), L("SaverMore"));
        AutomationProperties.SetName(CloseDetails, L("SaverCloseDetails"));
        Segment(ShowCodexActivity, !_showClaude);
        Segment(ShowClaudeActivity, _showClaude);
        Segment(DrawerCodex, !_showClaude);
        Segment(DrawerClaude, _showClaude);

        var days = CurrentDays;
        bool hasDays = days is not null;
        ActivityEmpty.Visibility = hasDays ? Visibility.Collapsed : Visibility.Visible;
        OverviewHost.Height = hasDays ? 178 : 72;
        OverviewFooter.Visibility = SummaryStrip.Visibility = hasDays ? Visibility.Visible : Visibility.Collapsed;
        OverviewChart.ShowDays(days, today, OverviewWeeks, culture);
        if (_showClaude && days is not null)
        {
            var summary = DailySummary.Measure(days, today);
            Stats(SummaryStrip, culture,
                (L("SaverLocalLifetime"), TokenFormat.Compact(summary.Total, culture), null),
                (L("SaverPeak"), TokenFormat.Compact(summary.Peak, culture), null),
                (L("SaverActiveDays"), Days(summary.ActiveDays), null),
                (L("SaverLongestStreak"), Days(summary.LongestStreak), null),
                (L("SaverCurrentStreak"), Days(summary.CurrentStreak), null));
        }
        else Stats(SummaryStrip, culture,
            (L("SaverLifetime"), Tokens(_activity.Total, culture), null),
            (L("SaverPeak"), Tokens(_activity.Peak, culture), null),
            (L("SaverLongestTask"), _activity.LongestTurnSeconds is long seconds ? L("SaverDuration", seconds / 3600, seconds / 60 % 60) : null, null),
            (L("SaverLongestStreak"), Days(_activity.LongestStreak), null),
            (L("SaverCurrentStreak"), Days(_activity.CurrentStreak), null));
        // The drawer stays open without data: its storage tab does not depend on the calendar.
        if (Drawer.IsPaneOpen) FillDrawer(animate: false);
    }

    private void ChooseCodex(object sender, RoutedEventArgs args) => ChooseSource(claude: false);
    private void ChooseClaude(object sender, RoutedEventArgs args) => ChooseSource(claude: true);
    private void ChooseSource(bool claude)
    {
        _sourceChosen = true;
        if (_showClaude == claude) return;
        _showClaude = claude;
        _activityDirty = true;
        var culture = CultureInfo.GetCultureInfo(_chartLanguage);
        UpdateActivity(_chartDay, culture);
        UpdateStorage(culture);
    }

    private static string? Tokens(long? count, CultureInfo culture) => count is long value ? TokenFormat.Compact(value, culture) : null;
    private static string? Days(long? count) => count is long value ? L("SaverDays", value) : null;

    // Label above, figure below. The first figure carries the accent, as the headline number of the row.
    private void Stats(Grid strip, CultureInfo culture, params (string Label, string? Value, string? Note)[] stats)
    {
        strip.Children.Clear();
        strip.ColumnDefinitions.Clear();
        var muted = (Brush)Dashboard.Resources["Muted"];
        for (int i = 0; i < stats.Length; i++)
        {
            strip.ColumnDefinitions.Add(new());
            var group = new StackPanel { Spacing = 6 };
            group.Children.Add(new TextBlock { Text = stats[i].Label, Style = (Style)Dashboard.Resources["Caption"] });
            var value = new TextBlock { FontFamily = (FontFamily)Dashboard.Resources["Display"], FontSize = 26,
                FontWeight = FontWeights.SemiBold, Foreground = (Brush)Dashboard.Resources[i == 0 ? "Accent" : "Ink"] };
            FigureText.Set(value, stats[i].Value ?? "—", 14, muted);
            if (stats[i].Note is string note)
                value.Inlines.Add(new Run { Text = "  " + note, FontSize = 12, Foreground = (Brush)Dashboard.Resources["Faint"] });
            group.Children.Add(value);
            Grid.SetColumn(group, i);
            strip.Children.Add(group);
        }
    }

    private void FillDrawer(bool animate)
    {
        var days = CurrentDays;
        // Without a calendar the tab keeps its size and says why it is empty.
        ActivityDetails.Opacity = days is null ? 0 : 1;
        ActivityDetails.IsHitTestVisible = days is not null;
        ActivityDetailsEmpty.Text = ActivityEmpty.Text;
        ActivityDetailsEmpty.Visibility = days is null ? Visibility.Visible : Visibility.Collapsed;
        if (days is null)
        {
            _drawerRange = "";
            DrawerHeading();
            return;
        }
        var culture = CultureInfo.GetCultureInfo(_chartLanguage);
        var window = ActivityWindow.Measure(days, _chartDay, DetailWeeks);
        // Codex reports its own streaks; local Claude Code streaks come from the same calendar shown here.
        long? longest = _activity.LongestStreak, current = _activity.CurrentStreak;
        if (_showClaude)
        {
            var local = DailySummary.Measure(days, _chartDay);
            (longest, current) = (local.LongestStreak, local.CurrentStreak);
        }
        string Short(DateOnly date) => date.ToString(culture.TwoLetterISOLanguageName == "zh" ? "M" : "MMM d", culture);
        _drawerRange = window.First.ToString("d", culture) + "  –  " + _chartDay.ToString("d", culture);
        DrawerHeading();
        DrawerWeeks.Text = L("SaverLastWeeks", DetailWeeks);
        Stats(DrawerStats, culture,
            (L("SaverWindowTotal", DetailWeeks), TokenFormat.Compact(window.Total, culture), null),
            (L("SaverBusiestDay"), window.BusiestDay is null ? null : TokenFormat.Compact(window.BusiestTokens, culture, brief: true),
                window.BusiestDay is { } busiest ? Short(busiest) : null),
            (L("SaverLongestStreak"), Days(longest), null),
            (L("SaverCurrentStreak"), Days(current), null));
        DetailChart.ShowDays(days, _chartDay, DetailWeeks, culture);

        var weekdays = Enumerable.Range(1, 7).Select(day => (DayOfWeek)(day % 7)).ToArray();
        RhythmTitle.Text = L("SaverWeekdayRhythm");
        RhythmUnit.Text = L("SaverDailyAverage");
        RhythmChart.Show(window.WeekdayAverages, weekdays.Select(culture.DateTimeFormat.GetAbbreviatedDayName).ToArray(),
            window.WeekdayAverages.Select(average => TokenFormat.Compact((long)Math.Round(average), culture, brief: true)).ToArray(), animate);
        double peak = window.WeekdayAverages.Max();
        RhythmNote.Text = peak > 0
            ? L("SaverBusiestWeekday", culture.DateTimeFormat.GetDayName(weekdays[window.WeekdayAverages.ToList().IndexOf(peak)])) : "";

        TrendTitle.Text = L("SaverWeeklyTrend");
        TrendBadge.Text = L("SaverWeeklyAverage", TokenFormat.Compact(window.Total / DetailWeeks, culture, brief: true));
        TrendChart.Show(window.WeeklyTotals, Short(window.First), Short(_chartDay), animate);
        TrendNote.Text = L("SaverBestWeek", TokenFormat.Compact(window.WeeklyTotals.Max(), culture, brief: true));
    }

    private void DashboardSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Drawer is not null) Drawer.OpenPaneLength = Math.Min(args.NewSize.Width,
            Math.Max(420, args.NewSize.Width * 0.46));
    }
    private void OpenDrawer(object sender, RoutedEventArgs args) => ShowActivityDrawer();
    private void OpenChart(object sender, TappedRoutedEventArgs args) => ShowActivityDrawer();
    private void ShowActivityDrawer()
    {
        ShowDrawerTab(storage: false, animate: false);
        FillDrawer(animate: true);
        DetailChart.SetElevated(false, false);
        Drawer.IsPaneOpen = true;
        SetChartDepth(true);
    }
    private void CloseDrawer(object sender, RoutedEventArgs args) => Drawer.IsPaneOpen = false;
    private void DrawerClosed(SplitView sender, object args) => DetailChart.SetElevated(false, false);
    private void ChooseDepth(object sender, RoutedEventArgs args) => SetChartDepth(true);
    private void ChooseGrid(object sender, RoutedEventArgs args) => SetChartDepth(false);

    private void SetChartDepth(bool elevated)
    {
        Segment(ShowDepth, elevated);
        Segment(ShowGrid, !elevated);
        DetailChart.SetElevated(elevated, true);
    }

    // A segmented control: the chosen option is a raised white chip on the gray track.
    private void Segment(Button button, bool selected)
    {
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Background = selected ? new SolidColorBrush(Microsoft.UI.Colors.White) : clear;
        button.BorderBrush = selected ? (Brush)Dashboard.Resources["Line"] : clear;
        button.Foreground = (Brush)Dashboard.Resources[selected ? "Ink" : "Muted"];
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }
}
