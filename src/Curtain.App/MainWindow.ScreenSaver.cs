using System.Globalization;
using CommunityToolkit.WinUI.Controls;
using Curtain.App.Localization;
using Curtain.Core.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Curtain.App;

public sealed partial class MainWindow
{
    private readonly ScreenSaverScheduleClock _scheduleClock = new();
    private DispatcherQueueTimer? _scheduleTimer;

    private void StartScheduleTimer()
    {
        _scheduleTimer = DispatcherQueue.CreateTimer();
        _scheduleTimer.Interval = TimeSpan.FromSeconds(2);
        _scheduleTimer.Tick += (_, _) =>
        {
            if (_scheduleClock.TakeDue(_settings.ScreenSaverSchedules, DateTime.Now) is null ||
                _screenPrivacy.IsActive || _idleScope.HasValue) return;
            StartManualScreen(useScreenSaver: true);
        };
        _scheduleTimer.Start();
    }

    private void OnSaverStyleChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_loadingSettings || SaverStyleCombo.SelectedIndex < 0) return;
        var previous = _settings;
        _settings = _settings with { UseScreenSaver = SaverStyleCombo.SelectedIndex == 1 };
        if (SaveSettings()) return;
        _settings = previous;
        _loadingSettings = true;
        SaverStyleCombo.SelectedIndex = previous.UseScreenSaver ? 1 : 0;
        _loadingSettings = false;
    }

    private void OnSaverNameChanged(object sender, RoutedEventArgs args)
    {
        string name = SaverNameBox.Text.Trim();
        if (_loadingSettings || name == _settings.ScreenSaverName) return;
        var previous = _settings;
        _settings = _settings with { ScreenSaverName = name };
        if (SaveSettings()) _screenPrivacy.ScreenSaverName = name;
        else { _settings = previous; SaverNameBox.Text = previous.ScreenSaverName ?? ""; }
    }

    private static DayOfWeek[] WeekDays => [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday,
        DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    private void RefreshScheduleRows()
    {
        ScheduleRows.Children.Clear();
        var dates = CultureInfo.GetCultureInfo(LocalizationService.EffectiveLanguage).DateTimeFormat;
        foreach (var plan in _settings.ScreenSaverSchedules.OrderBy(s => s.MinuteOfDay))
        {
            var toggle = new ToggleSwitch { IsOn = plan.Enabled, OnContent = "", OffContent = "", MinWidth = 0 };
            AutomationProperties.SetName(toggle, plan.Name);
            toggle.Toggled += (_, _) => SaveSchedule(plan with { Enabled = toggle.IsOn });
            var edit = new Button { Content = LocalizationService.Get("ScreenSaverEdit") };
            edit.Click += async (_, _) => await EditScheduleAsync(plan);
            var remove = new Button { Content = LocalizationService.Get("ScreenSaverRemove") };
            remove.Click += (_, _) => SaveSchedules(_settings.ScreenSaverSchedules.Where(s => s.Id != plan.Id).ToArray());
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            buttons.Children.Add(toggle);
            buttons.Children.Add(edit);
            buttons.Children.Add(remove);
            var days = string.Join(" · ", WeekDays.Where(plan.Includes).Select(dates.GetAbbreviatedDayName));
            ScheduleRows.Children.Add(new SettingsCard
            {
                Header = plan.Name,
                Description = $"{plan.MinuteOfDay / 60:D2}:{plan.MinuteOfDay % 60:D2}    {days}",
                Content = buttons
            });
        }
    }

    private async void OnAddSchedule(object sender, RoutedEventArgs args) => await EditScheduleAsync(null);

    private async Task EditScheduleAsync(ScreenSaverSchedule? plan)
    {
        var dates = CultureInfo.GetCultureInfo(LocalizationService.EffectiveLanguage).DateTimeFormat;
        var name = new TextBox { Header = LocalizationService.Get("ScreenSaverName"), MaxLength = 80,
            Text = plan?.Name ?? LocalizationService.Get("ScreenSaverTitle") };
        var time = new TimePicker { Header = LocalizationService.Get("ScreenSaverTime"), ClockIdentifier = "24HourClock",
            Time = TimeSpan.FromMinutes(plan?.MinuteOfDay ?? 9 * 60) };
        var checks = new List<(DayOfWeek Day, CheckBox Box)>();
        var days = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 100, ItemHeight = 36,
            MaximumRowsOrColumns = 3 };
        foreach (var day in WeekDays)
        {
            var box = new CheckBox { Content = dates.GetAbbreviatedDayName(day),
                IsChecked = plan?.Includes(day) ?? day is not (DayOfWeek.Saturday or DayOfWeek.Sunday) };
            AutomationProperties.SetName(box, dates.GetDayName(day));
            checks.Add((day, box));
            days.Children.Add(box);
        }
        var fields = new StackPanel { Spacing = 10 };
        fields.Children.Add(name);
        fields.Children.Add(time);
        fields.Children.Add(new TextBlock { Text = LocalizationService.Get("ScreenSaverRepeat") });
        fields.Children.Add(days);
        var dialog = new ContentDialog
        {
            XamlRoot = PageHost.XamlRoot, Title = LocalizationService.Get(plan is null ? "ScreenSaverAdd" : "ScreenSaverEdit"),
            Content = fields, PrimaryButtonText = LocalizationService.Get("ScreenSaverSave"),
            CloseButtonText = LocalizationService.Get("ScreenSaverCancel")
        };
        void Validate() => dialog.IsPrimaryButtonEnabled =
            !string.IsNullOrWhiteSpace(name.Text) && checks.Any(c => c.Box.IsChecked == true);
        name.TextChanged += (_, _) => Validate();
        foreach (var (_, box) in checks)
        {
            box.Checked += (_, _) => Validate();
            box.Unchecked += (_, _) => Validate();
        }
        Validate();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _disposed) return;
        int mask = checks.Where(c => c.Box.IsChecked == true).Sum(c => 1 << (int)c.Day);
        SaveSchedule(new(plan?.Id ?? Guid.NewGuid(), name.Text.Trim(), mask, (int)time.Time.TotalMinutes, plan?.Enabled ?? true));
    }

    private void SaveSchedule(ScreenSaverSchedule plan) =>
        SaveSchedules(_settings.ScreenSaverSchedules.Where(s => s.Id != plan.Id).Append(plan).ToArray());

    private void SaveSchedules(ScreenSaverSchedule[] plans)
    {
        var previous = _settings;
        _settings = _settings with { ScreenSaverSchedules = plans };
        if (!SaveSettings()) _settings = previous;
        RefreshScheduleRows();
    }
}
