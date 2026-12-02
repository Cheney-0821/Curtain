using System.Globalization;
using Curtain.App.Controls;
using Curtain.App.Interop;
using Curtain.App.Localization;
using Curtain.App.Services;
using Curtain.Core.Rendering;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using WinRT.Interop;

namespace Curtain.App.Windows;

public sealed partial class ScreenSaverWindow : Window
{
    private static readonly LocalTokenUsage Claude = new(ClientFolder("CLAUDE_CONFIG_DIR", ".claude", "projects"), false);
    private static readonly LocalTokenUsage Codex = new(ClientFolder("CODEX_HOME", ".codex", "sessions"), true);
    private static readonly QuotaPoll ClaudeQuota = new("claude", ClientQuotaReader.ClaudeAsync);
    private static readonly QuotaPoll CodexQuota = new("codex", ClientQuotaReader.CodexAsync);
    // All displays are on the UI thread and share one background scan.
    private static Task<(long? Claude, long? Codex)>? _usage;
    private static DateOnly _usageDay;
    private static long _nextScan;
    private readonly DispatcherQueueTimer _timer;
    private readonly QuotaCard _claudeShort, _claudeWeek, _codexShort, _codexWeek;
    private string _cardLayout = "";
    private Storyboard? _reveal;
    private DateOnly _shownDay;
    internal nint Handle { get; }

    internal ScreenSaverWindow(string profileName)
    {
        InitializeComponent();
        Profile.Visibility = string.IsNullOrWhiteSpace(profileName) ? Visibility.Collapsed : Visibility.Visible;
        if (Profile.Visibility == Visibility.Visible)
        {
            var name = new StringInfo(profileName.Trim());
            Initials.Text = name.SubstringByTextElements(0, Math.Min(2, name.LengthInTextElements)).ToUpperInvariant();
            ProfileNameText.Text = profileName;
        }
        // Cards are ordered by client so each product's short and weekly windows sit side by side.
        _claudeShort = Card("ClaudeShort", "Accent");
        _claudeWeek = Card("ClaudeWeek", "Accent");
        _codexShort = Card("CodexShort", "Graphite");
        _codexWeek = Card("CodexWeek", "Graphite");
        _claudeShort.Name.Text = _claudeWeek.Name.Text = "Claude Code";
        Handle = WindowNative.GetWindowHandle(this);
        NativeMethods.RemoveWindowChrome(Handle);
        NativeMethods.TrySetCornerPreference(Handle, NativeMethods.DWMWCP_DONOTROUND);
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += OnTick;
        AppWindow.Closing += (_, args) => args.Cancel = _timer.IsRunning;

        QuotaCard Card(string id, string color)
        {
            var card = new QuotaCard(id, (Brush)Dashboard.Resources[color], Dashboard.Resources);
            QuotaSection.Children.Add(card.Root);
            return card;
        }
    }

    // CODEX_HOME and CLAUDE_CONFIG_DIR move a client's data folder; otherwise it is in the current user's profile.
    private static string ClientRoot(string variable, string defaultFolder)
    {
        string? root = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(root)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), defaultFolder)
            : Environment.ExpandEnvironmentVariables(root.Trim().Trim('"'));
    }

    private static string ClientFolder(string variable, string defaultFolder, string child) =>
        Path.Combine(ClientRoot(variable, defaultFolder), child);

    internal void SetVisible(bool visible)
    {
        if (visible)
        {
            UpdateDashboard();
            Reveal();
            AppWindow.Show(activateWindow: false);
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            Drawer.IsPaneOpen = false;
            AppWindow.Hide();
        }
    }

    // The page settles in from top to bottom each time the saver appears.
    private void Reveal()
    {
        _reveal?.Stop();
        _reveal = null;
        if (!new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var board = new Storyboard();
        FrameworkElement[] parts = [HeaderRow, HeroRow, QuotaSection, ActivityCard];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].RenderTransform is not TranslateTransform shift) parts[i].RenderTransform = shift = new();
            var delay = TimeSpan.FromMilliseconds(90 * i);
            board.Children.Add(Track(parts[i], "Opacity", 0, 1, delay, 520));
            board.Children.Add(Track(shift, "Y", 26, 0, delay, 760));
        }
        board.Begin();
        _reveal = board;

        static DoubleAnimationUsingKeyFrames Track(DependencyObject target, string property, double from, double to,
            TimeSpan delay, double milliseconds)
        {
            var track = new DoubleAnimationUsingKeyFrames();
            track.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = from });
            track.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(delay), Value = from });
            track.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(delay + TimeSpan.FromMilliseconds(milliseconds)), Value = to,
                EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 }
            });
            Storyboard.SetTarget(track, target);
            Storyboard.SetTargetProperty(track, property);
            return track;
        }
    }

    private void OnTick(DispatcherQueueTimer sender, object args) => UpdateDashboard();

    private void UpdateDashboard()
    {
        var now = DateTime.Now;
        var day = DateOnly.FromDateTime(now);
        var culture = CultureInfo.GetCultureInfo(LocalizationService.EffectiveLanguage);
        DateText.Text = now.ToString("D", culture);
        ClockText.Text = now.ToString("HH:mm", culture);
        DailyTitle.Text = LocalizationService.Get("ScreenSaverDailyOutput");
        UpdateActivity(day, culture);
        UpdateStorage(culture);
        UpdateQuota(DateTimeOffset.Now, culture);
        if (_shownDay != day)
        {
            _shownDay = day;
            TodayBlock.Visibility = Visibility.Collapsed;
        }
        if ((_usage is null || _usage.IsCompleted) && (_usageDay != day || Environment.TickCount64 >= _nextScan))
        {
            _usageDay = day;
            _nextScan = Environment.TickCount64 + 60000;
            _usage = Task.Run(() => (Claude.Read(day), Codex.Read(day)));
        }
        if (_usageDay == day && _usage is { IsCompletedSuccessfully: true })
        {
            var (claude, codex) = _usage.Result;
            ClaudeText.Text = "Claude Code  " + (claude?.ToString("N0", culture) ?? "—");
            CodexText.Text = "Codex  " + (codex?.ToString("N0", culture) ?? "—");
            DailyTotal.Text = claude is null && codex is null ? "—" : ((claude ?? 0) + (codex ?? 0)).ToString("N0", culture);
            TodayBlock.Visibility = Visibility.Visible;
        }
        else if (_usage is { IsFaulted: true }) TodayBlock.Visibility = Visibility.Collapsed;
    }

    private void UpdateQuota(DateTimeOffset now, CultureInfo culture)
    {
        ClaudeQuota.Tick(now);
        CodexQuota.Tick(now);
        var claude = ClaudeQuota.Current;
        var codex = CodexQuota.Current;
        string codexName = codex.PlanName is { } plan ? $"Codex · {plan}" : "Codex";
        _codexShort.Name.Text = _codexWeek.Name.Text = CodexPlanOnlyText.Text = codexName;
        string shortLabel = LocalizationService.Get("ScreenSaverFiveHours"), weekLabel = LocalizationService.Get("ScreenSaverSevenDays");
        bool claudeShort = _claudeShort.Show(claude.FiveHours, now, shortLabel, culture);
        bool claudeWeek = _claudeWeek.Show(claude.SevenDays, now, weekLabel, culture);
        bool codexShort = _codexShort.Show(codex.FiveHours, now, shortLabel, culture);
        bool codexWeek = _codexWeek.Show(codex.SevenDays, now, weekLabel, culture);
        // A client still answering its first query keeps a placeholder in its place, so the row does not jump.
        string loading = LocalizationService.Get("ScreenSaverQuotaLoading");
        if (!claudeShort && !claudeWeek && ClaudeQuota.Loading(now)) _claudeWeek.ShowLoading(loading);
        if (!codexShort && !codexWeek && CodexQuota.Loading(now)) _codexWeek.ShowLoading(loading);
        CodexPlanOnly.Visibility = codex.PlanName is not null && !codexShort && !codexWeek ? Visibility.Visible : Visibility.Collapsed;

        var shown = new[] { _claudeShort, _claudeWeek, _codexShort, _codexWeek }.Where(card => card.IsShown).ToArray();
        QuotaSection.Visibility = shown.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        string layout = string.Join(",", shown.Select(card => card.Id));
        if (layout == _cardLayout) return;
        _cardLayout = layout;
        // One or two cards keep a half-width column instead of stretching across the page.
        QuotaSection.ColumnDefinitions.Clear();
        for (int i = 0; i < Math.Max(2, shown.Length); i++) QuotaSection.ColumnDefinitions.Add(new());
        for (int i = 0; i < shown.Length; i++) Grid.SetColumn(shown[i].Root, i);
    }

    private sealed class QuotaCard
    {
        private readonly TextBlock _window, _percent, _reset;
        private readonly ColumnDefinition _used = new(), _rest = new();
        private readonly Brush _ink, _warning, _muted, _faint;
        internal string Id { get; }
        internal Border Root { get; }
        internal TextBlock Name { get; }
        internal bool IsShown => Root.Visibility == Visibility.Visible;

        internal QuotaCard(string id, Brush color, ResourceDictionary resources)
        {
            Id = id;
            _ink = (Brush)resources["Ink"];
            _warning = (Brush)resources["Warning"];
            _muted = (Brush)resources["Muted"];
            _faint = (Brush)resources["Faint"];
            Name = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = _ink, VerticalAlignment = VerticalAlignment.Center };
            _window = new TextBlock { Style = (Style)resources["Caption"], HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center };
            _percent = new TextBlock { FontFamily = (FontFamily)resources["Display"], FontSize = 42, FontWeight = FontWeights.SemiBold,
                TextLineBounds = TextLineBounds.Tight, Margin = new(0, 20, 0, 0) };
            _reset = new TextBlock { Style = (Style)resources["Note"], Margin = new(0, 12, 0, 0) };
            AutomationProperties.SetAutomationId(_percent, id + "Percent");
            AutomationProperties.SetAutomationId(_reset, id + "Reset");

            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            title.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = color, VerticalAlignment = VerticalAlignment.Center });
            title.Children.Add(Name);
            var head = new Grid();
            head.Children.Add(title);
            head.Children.Add(_window);
            var track = new Grid { Height = 6, CornerRadius = new(3), Background = (Brush)resources["Track"], Margin = new(0, 16, 0, 0) };
            track.ColumnDefinitions.Add(_used);
            track.ColumnDefinitions.Add(_rest);
            track.Children.Add(new Border { Background = color, CornerRadius = new(3) });
            var body = new StackPanel();
            foreach (var part in new UIElement[] { head, _percent, track, _reset }) body.Children.Add(part);
            Root = new Border { Style = (Style)resources["Card"], Child = body, Visibility = Visibility.Collapsed };
        }

        internal bool Show(QuotaWindow? window, DateTimeOffset now, string label, CultureInfo culture)
        {
            if (window is null || window.UsedAt(now) is not { } used)
            {
                Root.Visibility = Visibility.Collapsed;
                return false;
            }
            Appear();
            _window.Text = label;
            FigureText.Set(_percent, used.ToString("0.##", culture) + "%", 22, _muted);
            _percent.Foreground = used >= 80 ? _warning : _ink;
            _used.Width = new(used, GridUnitType.Star);
            _rest.Width = new(100 - used, GridUnitType.Star);
            _reset.Visibility = window.ResetsAt.HasValue ? Visibility.Visible : Visibility.Collapsed;
            if (window.ResetsAt is { } reset)
                _reset.Text = LocalizationService.Get("ScreenSaverQuotaReset",
                    reset.LocalDateTime.ToString("M", culture) + " " + reset.LocalDateTime.ToString("HH:mm", culture));
            return true;
        }

        internal void ShowLoading(string text)
        {
            Appear();
            _window.Text = text;
            FigureText.Set(_percent, "—", 22, _muted);
            _percent.Foreground = _faint;
            _used.Width = new(0, GridUnitType.Star);
            _rest.Width = new(1, GridUnitType.Star);
            _reset.Visibility = Visibility.Collapsed;
        }

        // A card that comes into view fades in rather than popping into the row.
        private void Appear()
        {
            if (Root.Visibility == Visibility.Visible) return;
            Root.Visibility = Visibility.Visible;
            if (!new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
            var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(380),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(fade, Root);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var board = new Storyboard();
            board.Children.Add(fade);
            board.Begin();
        }
    }

    // Accessed on the shared UI dispatcher. Query once per client across all displays. The last reading stays on
    // screen while a new query runs and is kept on disk, so cards appear at once instead of when the slowest
    // client answers. Claude Code needs several seconds to start for each query; Codex answers in about one.
    private sealed class QuotaPoll(string client, Func<Task<PlanQuota>> read)
    {
        private static readonly string CachePath = Path.Combine(CurtainDiagnostics.DataDirectory, "quota-cache.json");
        private static Dictionary<string, QuotaCache.Entry>? _cache;
        private Task<PlanQuota>? _pending;
        private DateTimeOffset _next, _started, _readAt;
        private bool _restored;
        internal PlanQuota Current { get; private set; } = new();

        internal bool Loading(DateTimeOffset now) =>
            _pending is not null && !HasWindows(Current) && now - _started >= TimeSpan.FromSeconds(0.8);

        internal void Tick(DateTimeOffset now)
        {
            if (!_restored)
            {
                _restored = true;
                _cache ??= QuotaCache.Load(CachePath);
                if (_cache.TryGetValue(client, out var saved)) (Current, _readAt) = (saved.Quota, saved.ReadAt);
            }
            if (_pending is { IsCompleted: true } task)
            {
                _pending = null;
                var reading = task.IsCompletedSuccessfully ? task.Result : new();
                // An empty answer can be a timeout. A recent reading stays until an hour has passed without data.
                if (HasWindows(reading) || now - _readAt > TimeSpan.FromHours(1))
                {
                    (Current, _readAt) = (reading, now);
                    _cache![client] = new(reading, now);
                    QuotaCache.Save(CachePath, _cache);
                }
                foreach (var window in new[] { Current.FiveHours, Current.SevenDays })
                    if (window?.ResetsAt is { } reset && reset > now && reset < _next) _next = reset;
            }
            if (_pending is null && now >= _next)
            {
                _next = now.AddMinutes(5);
                _started = now;
                _pending = Task.Run(read);
            }
        }

        private static bool HasWindows(PlanQuota quota) => quota.FiveHours is not null || quota.SevenDays is not null;
    }
}
