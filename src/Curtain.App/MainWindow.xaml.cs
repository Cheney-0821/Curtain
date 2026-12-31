using Curtain.App.Interop;
using Curtain.App.Localization;
using Curtain.App.Services;
using Curtain.App.Controls;
using Curtain.Core.Geometry;
using Curtain.Core.Protection;
using Curtain.Core.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace Curtain.App;

public sealed partial class MainWindow : Window
{
    private const int DefaultWindowWidth = 840, DefaultWindowHeight = 720;
    private const int MinimumWindowWidth = 700, MinimumWindowHeight = 600;
    private readonly System.Collections.ObjectModel.ObservableCollection<ProtectedApplicationItem> _applications = new();
    private readonly CurtainManager _manager;
    private readonly ScreenPrivacyManager _screenPrivacy;
    private readonly IdleProtectionMonitor _idleMonitor;
    private bool _automaticScreenProtectionActive;
    private IReadOnlyList<ScreenRect> _connectedDisplays = [];
    private readonly Dictionary<string, string?> _displayNames = new(StringComparer.OrdinalIgnoreCase);
    private bool _idleDisplayUnavailable;
    private const int PrivacyHotkeyId = 0x4353;
    private readonly GlobalHotkey _privacyHotkey;
    private PrivacyMouseHook? _privacyMouseHook;
    private readonly WindowPicker _picker;
    private ProtectedAppRuleAutoBinder? _appRuleBinder;
#if DEBUG || CURTAIN_TEST_SETTINGS
    private readonly CurtainUserSettingsStore _settingsStore;
#else
    private readonly CurtainUserSettingsStore _settingsStore;
#endif
    private readonly WindowMessageHost _messageHost;
    private readonly GlobalHotkey _hotkey;
    private readonly TrayIcon _tray;
    private CurtainUserSettings _settings;
    private readonly LocalUpdateService _updateService = new();
    private readonly BackgroundUpdateService _backgroundUpdates;
    private readonly DispatcherQueueTimer _autoUpdateTimer;
    private readonly CancellationTokenSource _updateShutdown = new();
    private bool _updateInProgress;
    private bool _automaticUpdateInProgress;
    private bool _loadingSettings = true;
    private bool _allowClose;
    private bool _disposed;
    private WindowProtectionControl? _globalProtection;
    private DispatcherQueueTimer? _protectionSaveTimer;
    private string? _pendingProtectionOperationId;
    private CurtainSession? _regionEditor;
    private ContentDialog? _applicationSettingsDialog;

    public MainWindow()
    {
#if DEBUG || CURTAIN_TEST_SETTINGS
        string? testDataDirectory = Environment.GetEnvironmentVariable("CURTAIN_TEST_SETTINGS_DIR");
        if (string.IsNullOrWhiteSpace(testDataDirectory))
            testDataDirectory = Path.Combine(AppContext.BaseDirectory, "test-settings");
        _settingsStore = new CurtainUserSettingsStore(testDataDirectory);
#else
        _settingsStore = new CurtainUserSettingsStore();
#endif
        var loaded = _settingsStore.Load();
        _settings = loaded.Settings;
        CurtainDiagnostics.SetEnabled(_settings.DiagnosticsEnabled);
#if DEBUG || CURTAIN_TEST_SETTINGS
        CurtainDiagnostics.Initialize(testDataDirectory);
#else
        CurtainDiagnostics.Initialize();
#endif
        InitializeComponent();
        CurtainDiagnostics.Write("settings.load.completed", stage: "settings-store",
            reasonCode: loaded.RecoveredFromInvalidFile ? "RecoveredOrDefault" : "Success");
        CurtainRuntimeStatus.SetSettingsLoadState(loaded.RecoveredFromInvalidFile ? "RecoveredOrDefault" : "ValidOrDefault");
        CurtainRuntimeStatus.SetAutoProtection(_settings.AutoProtection.Enabled,
            _settings.AutoProtection.IdleMinutes, _settings.AutoProtection.Scope.ToString(), active: false);
        CurtainRuntimeStatus.SetStartupRegistrationState(_settings.StartWithWindows ? "EnabledInSettings" : "DisabledInSettings");
        LocalizationService.SetLanguage(_settings.Language);
        InitializeLocalizedControls();
        UpdateWindowTitle();
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Curtain.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        UpdateAppVersion();
        SystemBackdrop = new MicaBackdrop();

        _backgroundUpdates = new BackgroundUpdateService(_updateService);
        _autoUpdateTimer = DispatcherQueue.CreateTimer();
        _autoUpdateTimer.IsRepeating = false;
        _autoUpdateTimer.Tick += OnAutoUpdateTimer;

        nint handle = WindowNative.GetWindowHandle(this);
        _manager = new(DispatcherQueue);
        _screenPrivacy = new(DispatcherQueue);
        _screenPrivacy.ResumeRequested += OnResumeScreenRequested;
        WindowList.ItemsSource = _applications;
        _manager.CollectionChanged += UpdateSummary;
        _manager.Notice += OnNotice;
        _manager.ProtectionMenuRequested += OnProtectionMenuRequested;
        _manager.ClearRegionsChanged += OnClearRegionsChanged;
        InitializeGlobalProtection();
        _appRuleBinder = new ProtectedAppRuleAutoBinder(
            DispatcherQueue,
            new ProtectedAppRuleStore(CurtainDiagnostics.DataDirectory),
            (hwnd, rule, operationId) =>
                _manager.Attach(hwnd, initiallyClosed: _settings.ShouldProtectOnLaunch(rule), operationId: operationId, rule: rule,
                    regionSlot: GetRegionSlot(hwnd, rule)),
            () => _manager.Windows.Select(item => (nint)item.Session.Target.Identity.Handle).ToArray());
        _appRuleBinder.RulesChanged += UpdateSummary;

        var pickerHitTest = new WindowSelectionHitTest(handle);
        _picker = new(_manager, DispatcherQueue, pickerHitTest);
        _picker.PreviewChanged += OnPickerPreviewChanged;
        _picker.Finished += OnPickFinished;
        _picker.HandoffCompleted += OnPickerHandoffCompleted;
        _messageHost = new(handle, pickerHitTest.HandleMessage);
        _messageHost.Message += OnWindowMessage;
        _messageHost.AfterMessage += OnAfterWindowMessage;
        ResizeInitialWindow(handle);
        _privacyHotkey = new(handle, PrivacyHotkeyId);
        _privacyHotkey.Pressed += OnPrivacyHotkey;
        _hotkey = new(handle);
        _hotkey.Pressed += StartPickerFromHotkey;
        _tray = new(handle)
        {
            AllProtectionEnabled = () => _manager.Windows.Count > 0 && _manager.Windows.All(item => item.Session.Target.IsClosed)
        };
        _tray.OpenRequested += ShowFromTray;
        _tray.ToggleProtectionRequested += ToggleAllProtection;
        _tray.ExitRequested += ExitCurtain;
        LocalizationService.LanguageChanged += OnLanguageChanged;

        AppWindow.Closing += OnWindowClosing;
        Closed += OnWindowClosed;

        try { RefreshScreenTargets(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            CurtainDiagnostics.WriteException("fullscreen.displays.enumeration-failed", ex, stage: "startup");
        }
        UpdateLocalizedScopeItems();
        ApplySettingsToControls();
        Localized.RefreshAll();
        RefreshLocalizedOptionControls();
        _globalProtection?.RefreshLanguage();
        _loadingSettings = false;
        ApplyHotkey();
        ApplyPrivacyHotkey();
        ApplyPrivacyMouseButton();
        // Upgrade from a development path to Velopack's stable launcher on first installed start.
        if (_settings.StartWithWindows)
        {
            string? startupError = StartupRegistration.SetEnabled(true, CurtainDiagnostics.NewOperationId());
            if (startupError is not null) Localized.SetText(SettingsStatusText, startupError);
        }
        if (loaded.RecoveredFromInvalidFile)
        {
            Localized.SetText(SettingsStatusText, "SettingsReadFailed");
            SaveSettings();
        }
        _appRuleBinder.Start();
        Navigation.SelectedItem = HomeItem;
        UpdateSummary();
        SaveSettings(); // Rewrite any older settings without session-only window rules.
        if (_backgroundUpdates.ReadyVersion is { } ready)
            MarkUpdateReady(ready);
        StartAutomaticUpdateTimer(initial: true);
        _idleMonitor = new(DispatcherQueue, () => _settings.AutoProtection,
            () => _automaticScreenProtectionActive, ActivateIdleProtection, RefreshScreenTargets);
        DiagnosticsPageControl.Configure(_settings.DiagnosticsEnabled, _settings.IncludeRawEtw,
            (enabled, includeRawEtw) =>
            {
                var previous = _settings;
                string operationId = CurtainDiagnostics.NewOperationId();
                _settings = _settings with { DiagnosticsEnabled = enabled, IncludeRawEtw = includeRawEtw };
                if (enabled) CurtainDiagnostics.SetEnabled(true);
                if (!SaveSettings(operationId))
                {
                    _settings = previous;
                    CurtainDiagnostics.SetEnabled(previous.DiagnosticsEnabled);
                    return false;
                }
                if (previous.DiagnosticsEnabled != enabled)
                    CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
                        stage: "Diagnostics.Enabled", reasonCode: enabled ? "Enabled" : "Disabled");
                if (previous.IncludeRawEtw != includeRawEtw)
                    CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
                        stage: "Diagnostics.IncludeRawEtw", reasonCode: includeRawEtw ? "Enabled" : "Disabled");
                if (!enabled) CurtainDiagnostics.SetEnabled(false);
                return true;
            });
        if (!_privacyHotkey.IsRegistered)
            Localized.SetText(SettingsStatusText, "PrivacyHotkeyUnavailable");
    }

    internal void StartHidden() => AppWindow.Hide();

    internal void ShowFromTray()
    {
        if (_disposed) return;
        AppWindow.Show();
        if (NativeMethods.IsIconic(WindowNative.GetWindowHandle(this)))
            NativeMethods.ShowWindow(WindowNative.GetWindowHandle(this), NativeMethods.SW_RESTORE);
        Activate();
    }

    private void OnWindowMessage(uint message, nint wParam, nint lParam)
    {
        if (message == 0x0011) _allowClose = true; // WM_QUERYENDSESSION
        else if (message == 0x0016 && wParam == 0) _allowClose = false; // WM_ENDSESSION cancelled
        if (_privacyHotkey.HandleMessage(message, wParam)) return;
        if (_hotkey.HandleMessage(message, wParam)) return;
        if (DispatchWindowShortcut(message, wParam, lParam)) return;
        if (_tray.HandleMessage(message, wParam, lParam)) return;
    }

    private void ResizeInitialWindow(nint hwnd)
    {
        double scale = Math.Max(96u, NativeMethods.GetDpiForWindow(hwnd)) / 96d;
        int width = (int)Math.Ceiling(DefaultWindowWidth * scale);
        int height = (int)Math.Ceiling(DefaultWindowHeight * scale);
        var workArea = NativeMethods.GetMonitorBounds(hwnd, default).Work;
        if (!workArea.IsValid)
        {
            AppWindow.Resize(new global::Windows.Graphics.SizeInt32(width, height));
            return;
        }
        width = Math.Min(width, workArea.Width);
        height = Math.Min(height, workArea.Height);
        AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(
            workArea.Left + (workArea.Width - width) / 2,
            workArea.Top + (workArea.Height - height) / 2, width, height));
    }

    private void OnAfterWindowMessage(uint message, nint wParam, nint lParam)
    {
        if (message == 0x0024 && lParam != 0) // WM_GETMINMAXINFO, after Windows sets its defaults.
        {
            nint hwnd = WindowNative.GetWindowHandle(this);
            double scale = Math.Max(96u, NativeMethods.GetDpiForWindow(hwnd)) / 96d;
            var workArea = NativeMethods.GetMonitorBounds(hwnd, default).Work;
            int width = (int)Math.Ceiling(MinimumWindowWidth * scale);
            int height = (int)Math.Ceiling(MinimumWindowHeight * scale);
            System.Runtime.InteropServices.Marshal.WriteInt32(lParam, 24, workArea.IsValid ? Math.Min(width, workArea.Width) : width);
            System.Runtime.InteropServices.Marshal.WriteInt32(lParam, 28, workArea.IsValid ? Math.Min(height, workArea.Height) : height);
        }
        else if (message == 0x0214 && lParam != 0) // WM_SIZING
        {
            var bounds = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMethods.Rect>(lParam);
            int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
            int edge = (int)wParam;
            // Keep settings usable in both landscape and moderately tall layouts.
            if (width > height * 2) height = (int)Math.Ceiling(width / 2d);
            if (width < height * 0.8) width = (int)Math.Ceiling(height * 0.8);
            if (edge is 1 or 4 or 7) bounds.Left = bounds.Right - width;
            else bounds.Right = bounds.Left + width;
            if (edge is 3 or 4 or 5) bounds.Top = bounds.Bottom - height;
            else bounds.Bottom = bounds.Top + height;
            System.Runtime.InteropServices.Marshal.StructureToPtr(bounds, lParam, false);
        }
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        string section = (args.SelectedItem as NavigationViewItem)?.Tag as string ?? "home";
        HomePage.Visibility = section == "home" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = section == "settings" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLanguageChanged()
    {
        if (_disposed) return;
        Localized.RefreshAll();
        _globalProtection?.RefreshLanguage();
        RefreshLocalizedOptionControls();
        UpdateWindowTitle();
        UpdateAppVersion();
        UpdateLocalizedScopeItems();
        _tray.RefreshLocalization();
        _screenPrivacy.RefreshLocalization();
        UpdateScreenButtons();
        UpdateSummary();
        UpdateHotkeyStatus();
        RefreshPrivacyHotkeyStatus();
    }

    private void InitializeLocalizedControls()
    {
        Localized.SetContent(HomeItem, "NavigationHome");
        Localized.SetContent(SettingsItem, "NavigationSettings");
        Localized.SetText(HomeTitleText, "HomeTitle");
        Localized.SetText(AddWindowTitleText, "AddWindowTitle");
        Localized.SetContent(PickButton, "AddWindowButton");
        Localized.SetAutomationName(PickButton, "AddWindowButton");
        ScreenPrivacyButton.Content = LocalizationService.Get("ProtectScreenButton");
        Localized.SetAutomationName(ScreenPrivacyButton, "ProtectScreenButton");
        Localized.SetText(CandidateText, "PickerHelp");
        Localized.SetTitle(BulkActionsItem, "BulkActions");
        Localized.SetContent(ProtectAllMenuItem, "ProtectAll");
        Localized.SetContent(PauseAllMenuItem, "PauseAll");
        Localized.SetText(EmptyText, "EmptyWindows");
        Localized.SetText(SettingsTitleText, "SettingsTitle");
        Localized.SetText(GeneralTitleText, "GeneralTitle");
        Localized.SetText(StartupLabelText, "StartupHeader");
        Localized.SetAutomationName(StartupSwitch, "StartupHeader");
        Localized.SetText(AutoUpdateLabelText, "AutoUpdateHeader");
        Localized.SetAutomationName(AutoUpdateCheck, "AutoUpdateHeader");
        Localized.SetText(LanguageLabelText, "LanguageHeader");
        Localized.SetAutomationName(LanguageCombo, "LanguageHeader");
        SetComboItemContent(LanguageCombo, "LanguageSystem", "LanguageEnglish", "LanguageChinese");
        Localized.SetText(AutoProtectionTitleText, "AutoProtectionTitle");
        Localized.SetText(LaunchProtectionTitle, "ProtectOnLaunch");
        Localized.SetText(LaunchProtectionHint, "GlobalProtectOnLaunchHint");
        Localized.SetAutomationName(LaunchProtectionSwitch, "ProtectOnLaunch");
        Localized.SetAutomationName(IdleProtectSwitch, "EnableIdleProtection");
        Localized.SetText(IdleMinutesLabelText, "IdleDurationHeader");
        Localized.SetAutomationName(IdleMinutesCombo, "IdleDurationHeader");
        SetComboItemContent(IdleMinutesCombo, "IdleSecond10", "IdleSecond30", "IdleMinute1", "IdleMinute2", "IdleMinute3", "IdleMinute5", "IdleMinute10");
        Localized.SetText(AutoProtectionScopeLabelText, "AutoProtectionScopeLabel");
        Localized.SetAutomationName(IdleScopeCombo, "AutoProtectionScopeLabel");
        Localized.SetText(PrivacyHotkeyLabelText, "PrivacyHotkeyHeader");
        Localized.SetText(PrivacyMouseLabelText, "PrivacyMouseHeader");
        Localized.SetText(PrivacyMouseHintText, "PrivacyMouseHint");
        Localized.SetAutomationName(PrivacyMouseCombo, "PrivacyMouseHeader");
        SetComboItemContent(PrivacyMouseCombo, "PrivacyMouseOff", "PrivacyMouseBack", "PrivacyMouseForward");
        Localized.SetText(HotkeyEnabledLabelText, "EnableHotkeyHeader");
        Localized.SetText(AboutDescriptionText, "AboutDescription");
        Localized.SetText(UpdatesTitleText, "UpdatesTitle");
        Localized.SetContent(UpdateActionButton, "CheckUpdates");
        Localized.SetText(UpdateStatusText, "UpdateLatest");
        InitializeSettingDescriptions();
    }

    private static void SetComboItemContent(ComboBox comboBox, params string[] keys)
    {
        var items = comboBox.Items.OfType<ComboBoxItem>().ToArray();
        for (int index = 0; index < Math.Min(items.Length, keys.Length); index++)
            Localized.SetContent(items[index], keys[index]);
    }

    private void RefreshLocalizedOptionControls()
    {
        SetComboItemContent(LanguageCombo, "LanguageSystem", "LanguageEnglish", "LanguageChinese");
        SetComboItemContent(IdleMinutesCombo, "IdleSecond10", "IdleSecond30", "IdleMinute1", "IdleMinute2", "IdleMinute3", "IdleMinute5", "IdleMinute10");

        string on = LocalizationService.Get("ToggleOn");
        string off = LocalizationService.Get("ToggleOff");
        StartupSwitch.OnContent = on;
        StartupSwitch.OffContent = off;
        IdleProtectSwitch.OnContent = on;
        IdleProtectSwitch.OffContent = off;
        LaunchProtectionSwitch.OnContent = on;
        LaunchProtectionSwitch.OffContent = off;

        bool wasLoading = _loadingSettings;
        _loadingSettings = true;
        RefreshSelectedComboBox(LanguageCombo);
        RefreshSelectedComboBox(IdleMinutesCombo);
        _loadingSettings = wasLoading;
    }

    private static void RefreshSelectedComboBox(ComboBox comboBox)
    {
        object? selectedItem = comboBox.SelectedItem;
        if (selectedItem is null) return;
        comboBox.SelectedItem = null;
        comboBox.SelectedItem = selectedItem;
    }

    private void OnRemoveButtonLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not Button button) return;
        Localized.SetContent(button, "RemoveProtection");
        Localized.SetAutomationName(button, "RemoveProtection");
    }

    private void OnCustomizeButtonLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not Button button) return;
        Localized.SetContent(button, "CustomizeApplication");
        Localized.SetAutomationName(button, "CustomizeApplication");
    }

    private void OnApplicationRowPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (!_disposed && (uint)args.Index < (uint)_applications.Count)
            _applications[args.Index].LoadIcon();
    }

    private void UpdateWindowTitle() => Title = LocalizationService.Get("WindowTitle");

    private void UpdateAppVersion()
    {
        string version = _updateService.InstalledVersion;
#if DEBUG
        version = LocalizationService.Get("DevelopmentBuild");
#else
        if (version == "开发版") version = LocalizationService.Get("DevelopmentBuild");
#endif
        Localized.SetText(AppVersionText, "AppVersion", version);
    }

    private void UpdateLocalizedScopeItems()
    {
        bool wasLoading = _loadingSettings;
        _loadingSettings = true;
        ScreenProtectionTarget? selected = _settings.AutoProtection.Scope == AutoProtectionScope.AddedWindows
            ? null : _settings.AutoProtection.DisplayTarget ?? new();
        var choices = GetScreenTargets(selected).Prepend(new ScreenTargetOption(
            LocalizationService.Get("ScopeAddedWindows"), null))
            .Select(choice => new ComboBoxItem { Content = choice.Label, Tag = choice }).ToArray();
        IdleScopeCombo.ItemsSource = choices;
        IdleScopeCombo.SelectedItem = choices.First(item => SameScreenTarget(((ScreenTargetOption)item.Tag).Target, selected));
        _loadingSettings = wasLoading;
    }

    private sealed record ScreenTargetOption(string Label, ScreenProtectionTarget? Target, bool Available = true);

    private IEnumerable<ScreenTargetOption> GetScreenTargets(ScreenProtectionTarget? selected)
    {
        yield return new(LocalizationService.Get("ScopeAllDisplays"), new());
        yield return new(LocalizationService.Get("ScopePrimaryDisplay"), new(PrimaryOnly: true));
        foreach (var display in _connectedDisplays.Where(d => d.DeviceId is not null &&
                     (!d.IsPrimary || string.Equals(d.DeviceId, selected?.DisplayId, StringComparison.OrdinalIgnoreCase)))
                     .OrderBy(d => d.Number))
        {
            string? name = _displayNames.GetValueOrDefault(display.DeviceId!) ?? display.DeviceName;
            string label = display.Number > 0
                ? string.IsNullOrWhiteSpace(name)
                    ? LocalizationService.Get("ScopeDisplayNumber", display.Number)
                    : LocalizationService.Get("ScopeNamedDisplay", display.Number, name)
                : name ?? LocalizationService.Get("ScopeSelectedDisplay");
            yield return new(label, new(DisplayId: display.DeviceId, DisplayLabel: label));
        }
        if (selected is { DisplayId: { Length: > 0 } id } && !_connectedDisplays.Any(d =>
                string.Equals(d.DeviceId, id, StringComparison.OrdinalIgnoreCase)))
            yield return new(LocalizationService.Get("ScopeDisplayOffline",
                selected.DisplayLabel ?? LocalizationService.Get("ScopeSelectedDisplay")), selected, Available: false);
    }

    private static bool SameScreenTarget(ScreenProtectionTarget? a, ScreenProtectionTarget? b) =>
        a?.PrimaryOnly == b?.PrimaryOnly && string.Equals(a?.DisplayId, b?.DisplayId, StringComparison.OrdinalIgnoreCase);

    private void RefreshScreenTargets()
    {
        var displays = PrivacyNative.Displays();
        if (!_connectedDisplays.SequenceEqual(displays))
        {
            _connectedDisplays = displays;
            UpdateLocalizedScopeItems();
            foreach (var display in displays)
                if (display.DeviceId is { } id && _displayNames.TryAdd(id, null)) _ = LoadDisplayNameAsync(id);
        }
        bool hadCoverage = _screenPrivacy.HasOverlays;
        _screenPrivacy.RefreshDisplays(displays);
        if (_screenPrivacy.IsActive && hadCoverage && !_screenPrivacy.HasOverlays)
            OnNotice("ScopeDisplayUnavailable");
    }

    private async Task LoadDisplayNameAsync(string id)
    {
        try
        {
            var monitor = await global::Windows.Devices.Display.DisplayMonitor.FromInterfaceIdAsync(id);
            if (_disposed || string.IsNullOrWhiteSpace(monitor?.DisplayName)) return;
            _displayNames[id] = monitor.DisplayName;
            UpdateLocalizedScopeItems();
            UpdateScreenButtons();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // The GDI name remains available if the monitor disconnected during the lookup.
        }
    }

    private void OnScreenPrivacyScopesOpening(object sender, object args)
    {
        ScreenPrivacyScopes.Items.Clear();
        foreach (var option in GetScreenTargets(_settings.ManualScreenTarget))
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = option.Label, GroupName = "ScreenProtectionTargets",
                IsChecked = SameScreenTarget(option.Target, _settings.ManualScreenTarget), IsEnabled = option.Available
            };
            item.Click += (_, _) =>
            {
                var previous = _settings;
                _settings = _settings with { ManualScreenTarget = option.Target! };
                if (!SaveSettings()) _settings = previous;
                UpdateScreenButtons();
            };
            ScreenPrivacyScopes.Items.Add(item);
        }
    }

    private void OnPickerPreviewChanged(LocalizationMessage message) =>
        Localized.SetText(CandidateText, message.Key, message.Arguments);

    private void OnPickClick(object sender, RoutedEventArgs e) => StartPicker();

    private void StartPicker()
    {
        if (_picker.IsActive || _applicationSettingsDialog is not null) return;
        CancelRegionEditor();
        string operationId = CurtainDiagnostics.NewOperationId();
        CurtainDiagnostics.Write("ui.command.started", operationId: operationId,
            stage: "add-window", reasonCode: "StartPicker");
        try
        {
            _picker.Start(operationId);
            CandidateText.Visibility = Visibility.Visible;
            PickButton.IsEnabled = false;
            Localized.SetContent(PickButton, "PickerInProgress");
            UpdateSummary();
            CurtainDiagnostics.Write("ui.command.completed", operationId: operationId,
                stage: "add-window", reasonCode: "PickerStarted");
        }
        catch (Exception ex)
        {
            CurtainDiagnostics.WriteException("ui.command.failed", ex, operationId: operationId,
                stage: "add-window", reasonCode: "PickerStartFailed");
            OnNotice("UnableStartPicker");
        }
    }

    private void StartPickerFromHotkey()
    {
        if (_editingHotkey) _captureRegisteredHotkey?.Invoke(_settings.Hotkey);
        else if (!_screenPrivacy.IsActive) StartPicker();
    }

    private CurtainSession? OnPickFinished(nint target, LocalizationMessage message)
    {
        CandidateText.Visibility = Visibility.Collapsed;
        PickButton.IsEnabled = true;
        Localized.SetContent(PickButton, "AddWindowButton");
        Localized.SetText(CandidateText, message.Key, message.Arguments);
        CurtainSession? session = null;
        if (target != nint.Zero)
        {
            try
            {
                var existing = _appRuleBinder?.FindRememberedRule(target);
                var item = _manager.Attach(target, operationId: _picker.OperationId, rule: existing,
                    regionSlot: existing is null ? -1 : GetRegionSlot(target, existing));
                ProtectedAppRule? rule = _appRuleBinder?.RememberSelectedWindow(target, item.Session.CustomProtection,
                    _picker.OperationId, item.Session.SessionId);
                if (rule is not null && item.Session.RememberedRuleId != rule.RuleId)
                    item.Session.AssociateRememberedRule(rule, GetRegionSlot(target, rule));
                else if (rule is null && existing is null) OnNotice("WindowAddedNotRemembered");
                session = item.Session;
            }
            catch (InvalidOperationException ex)
            {
                CurtainDiagnostics.WriteException("window.attach.ui-failed", ex,
                    operationId: _picker.OperationId, stage: "picker-result", reasonCode: "SelectionRejected",
                    hwnd: target.ToInt64());
                OnNotice("WindowNotSelectable");
            }
            catch (Exception ex)
            {
                CurtainDiagnostics.WriteException("window.attach.ui-failed", ex,
                    operationId: _picker.OperationId, stage: "picker-result", reasonCode: "WindowNotAdded",
                    hwnd: target.ToInt64());
                OnNotice("WindowNotAdded");
            }
        }
        else if (message.Key == "PickerAlreadyAdded") OnNotice("PickerAlreadyAdded");
        UpdateSummary();
        return session;
    }

    private void OnPickerHandoffCompleted() => UpdateSummary();

    private int GetRegionSlot(nint handle, ProtectedAppRule rule)
    {
        string windowClass = NativeMethods.ClassOf(handle);
        var used = WindowsOfType(rule.RuleId, windowClass).Select(session => session.RegionSlot).ToHashSet();
        return (rule.ClearLayouts ?? []).Where(layout => string.Equals(
                layout.WindowClass, windowClass, StringComparison.OrdinalIgnoreCase))
            .Select(layout => layout.Slot).Order()
            .Concat((rule.WindowShortcuts ?? []).Where(shortcut => string.Equals(
                shortcut.WindowClass, windowClass, StringComparison.OrdinalIgnoreCase)).Select(shortcut => shortcut.Slot).Order())
            .Concat(Enumerable.Range(0, WindowClearLayout.MaxLayouts))
            .FirstOrDefault(slot => !used.Contains(slot), -1);
    }

    private IEnumerable<CurtainSession> WindowsOfType(Guid ruleId, string windowClass) =>
        _manager.Windows.Select(item => item.Session).Where(session => !session.IsDestroyed &&
            session.RememberedRuleId == ruleId && string.Equals(session.Target.Identity.ClassName,
                windowClass, StringComparison.OrdinalIgnoreCase));

    private void OnClearRegionsChanged(CurtainSession session)
    {
        if (session.RememberedRuleId is not { } id)
        {
            OnNotice("ClearRegionSaveFailed");
            return;
        }
        bool ambiguous = WindowsOfType(id, session.Target.Identity.ClassName).Skip(1).Any();
        if (_appRuleBinder?.SaveClearLayout(session, session.CaptureClearLayout(ambiguous)) != true)
            OnNotice("ClearRegionSaveFailed");
    }

    private void UpdateSummary()
    {
        if (_disposed) return;
        _appRuleBinder?.RefreshBindings();
        var rules = (_appRuleBinder?.Rules ?? []).ToDictionary(rule => "rule:" + rule.RuleId.ToString("N"));
        RefreshWindowShortcuts(rules.Values);
        var groups = _manager.Windows.GroupBy(item => item.Session.RememberedRuleId is { } ruleId
                ? "rule:" + ruleId.ToString("N")
                : ApplicationIdentityReader.TryRead((nint)item.Session.Target.Identity.Handle).Identity?.StableKey
                    ?? "window:" + item.Session.Target.Identity.Handle, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var keys = rules.Keys.Concat(groups.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var old in _applications.ToArray())
            if (!keys.Contains(old.Key))
            {
                old.Dispose();
                _applications.Remove(old);
            }
        foreach (var key in keys)
        {
            var rule = rules.GetValueOrDefault(key);
            var members = groups.GetValueOrDefault(key) ?? [];
            var existing = _applications.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
            if (existing is null) _applications.Add(new(key, members, rule, _manager.ProtectionDefaults));
            else existing.Update(members, rule, _manager.ProtectionDefaults);
        }
        Localized.SetText(CountText, "ApplicationCount", _applications.Count);
        bool hasWindows = _manager.Windows.Count > 0;
        ProtectAllMenuItem.IsEnabled = hasWindows && !_picker.IsActive;
        PauseAllMenuItem.IsEnabled = hasWindows && !_picker.IsActive;
        WindowList.IsHitTestVisible = !_picker.IsActive;
        PickButton.IsEnabled = !_picker.IsActive;
        EmptyText.Visibility = _applications.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnNotice(string key)
    {
        if (_disposed || key is "TargetClosedWindowRemoved" or "MoveNotSupported") return;
        ProtectionWarning.Message = LocalizationService.Get(key);
        ProtectionWarning.Visibility = Visibility.Visible;
        ProtectionWarning.IsOpen = true;
    }

    private void OnProtectionWarningClosed(InfoBar sender, InfoBarClosedEventArgs args) =>
        sender.Visibility = Visibility.Collapsed;

    private void OnScreenPrivacyClick(SplitButton sender, SplitButtonClickEventArgs e) => ToggleManualScreen();
    private void OnResumeScreenRequested() => ResumeScreen();

    private void OnPrivacyHotkey()
    {
        if (_editingHotkey) { _captureRegisteredHotkey?.Invoke(_settings.PrivacyHotkey); return; }
        TogglePrivacyProtection("Hotkey");
    }

    private void TogglePrivacyProtection(string inputSource)
    {
        if (_disposed || _editingHotkey) return;
        CurtainDiagnostics.Write("fullscreen.toggle.requested", stage: "input-dispatch", reasonCode: inputSource);
        if (_screenPrivacy.IsActive) { ResumeScreen(); return; }
        ToggleManualScreen();
    }

    private void ToggleManualScreen()
    {
        if (_screenPrivacy.IsActive) { ResumeScreen(); return; }
        try
        {
            CancelRegionEditor();
            _picker.Cancel();
            if (!EnableScreenProtection(_settings.ManualScreenTarget)) OnNotice("ScopeDisplayUnavailable");
            UpdateScreenButtons();
        }
        catch (Exception ex)
        {
            CurtainDiagnostics.WriteException("ui.command.failed", ex,
                stage: "manual-fullscreen-protection", reasonCode: "EnableFailed");
            OnNotice("UnableEnableScreen");
        }
    }
    private void ResumeScreen()
    {
        if (_automaticScreenProtectionActive)
        {
            _automaticScreenProtectionActive = false;
            _idleMonitor.ResetAfterResume();
            CurtainRuntimeStatus.SetAutoProtection(_settings.AutoProtection.Enabled,
                _settings.AutoProtection.IdleMinutes, _settings.AutoProtection.Scope.ToString(), active: false);
            CurtainDiagnostics.Write("idle.protection.resumed", stage: "idle-resume",
                reasonCode: nameof(AutoProtectionScope.AllDisplays));
        }
        if (_screenPrivacy.IsActive) _screenPrivacy.Disable();
        UpdateScreenButtons();
    }
    private bool ActivateIdleProtection(AutoProtectionScope scope)
    {
        if (_screenPrivacy.IsActive || !_settings.AutoProtection.Enabled) return false;
        if (scope == AutoProtectionScope.AddedWindows && !_manager.HasWindows) return false;
        try
        {
            CancelRegionEditor();
            _picker.Cancel();
            if (scope == AutoProtectionScope.AddedWindows)
                _manager.SetAllClosed(true);
            else
            {
                var target = _settings.AutoProtection.DisplayTarget ?? new();
                if (!_connectedDisplays.Any(d => target.Includes(d.IsPrimary, d.DeviceId)))
                {
                    if (!_idleDisplayUnavailable) OnNotice("ScopeDisplayUnavailable");
                    _idleDisplayUnavailable = true;
                    return false;
                }
                if (!EnableScreenProtection(target, animate: false)) return false;
                _automaticScreenProtectionActive = true;
                UpdateScreenButtons();
            }
            _idleDisplayUnavailable = false;
            CurtainRuntimeStatus.SetAutoProtection(_settings.AutoProtection.Enabled,
                _settings.AutoProtection.IdleMinutes, scope.ToString(), active: _automaticScreenProtectionActive);
            CurtainDiagnostics.Write("idle.protection.activated", stage: "idle-activation", reasonCode: scope.ToString());
            return true;
        }
        catch (Exception ex)
        {
            CurtainDiagnostics.WriteException("idle.protection.activation-failed", ex,
                stage: "idle-activation", reasonCode: "ProtectionStartFailed");
            OnNotice("AutoProtectionStartFailed");
            return false;
        }
    }
    private void UpdateScreenButtons()
    {
        _manager.SetTemporaryRevealSuspended(_screenPrivacy.IsActive);
        string label = LocalizationService.Get(_screenPrivacy.IsActive ? "RestoreScreenButton" : "ProtectScreenButton");
        ScreenPrivacyButton.Content = label;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ScreenPrivacyButton, label);
        var option = GetScreenTargets(_settings.ManualScreenTarget).FirstOrDefault(choice =>
            SameScreenTarget(choice.Target, _settings.ManualScreenTarget));
        ToolTipService.SetToolTip(ScreenPrivacyButton, _screenPrivacy.IsActive ? label : option?.Label);
    }

    private bool EnableScreenProtection(ScreenProtectionTarget target, bool animate = true)
    {
        _manager.SetTemporaryRevealSuspended(true);
        try { return _screenPrivacy.Enable(target, animate); }
        finally { _manager.SetTemporaryRevealSuspended(_screenPrivacy.IsActive); }
    }

    private void OnLaunchProtectionToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || LaunchProtectionSwitch.IsOn == _settings.ProtectOnLaunch) return;
        var previous = _settings;
        _settings = previous with { ProtectOnLaunch = LaunchProtectionSwitch.IsOn };
        string operationId = CurtainDiagnostics.NewOperationId();
        if (!SaveSettings(operationId))
        {
            _settings = previous;
            LaunchProtectionSwitch.IsOn = previous.ProtectOnLaunch;
            return;
        }
        CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
            stage: "ProtectOnLaunch", reasonCode: _settings.ProtectOnLaunch ? "Enabled" : "Disabled");
    }

    private void OnAutoProtectionChanged(object sender, RoutedEventArgs e) => SaveAutoProtectionFromControls();
    private void OnAutoProtectionScopeChanged(object sender, SelectionChangedEventArgs e) => SaveAutoProtectionFromControls();
    private void SaveAutoProtectionFromControls()
    {
        if (_loadingSettings || IdleMinutesCombo.SelectedValue is null ||
            IdleScopeCombo.SelectedItem is not ComboBoxItem { Tag: ScreenTargetOption option }) return;
        if (!int.TryParse(IdleMinutesCombo.SelectedValue.ToString(), out int seconds)) return;
        var auto = new AutoProtectionSettings(IdleProtectSwitch.IsOn, seconds / 60d,
            option.Target is null ? AutoProtectionScope.AddedWindows : AutoProtectionScope.AllDisplays,
            option.Target);
        var old = _settings;
        _settings = _settings with { AutoProtection = auto };
        string operationId = CurtainDiagnostics.NewOperationId();
        if (!SaveSettings(operationId)) { _settings = old; ApplyAutoProtectionControls(); return; }
        LegacyThreeMinutes.Visibility = seconds == 180 ? Visibility.Visible : Visibility.Collapsed;
        if (old.AutoProtection.Enabled != auto.Enabled)
            CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
                stage: "AutoProtection.Enabled", reasonCode: auto.Enabled ? "Enabled" : "Disabled");
        if (old.AutoProtection.IdleMinutes != auto.IdleMinutes)
            CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
                stage: "AutoProtection.IdleMinutes", reasonCode: "Updated",
                metricName: "IdleThresholdSeconds", metricValue: seconds);
        if (old.AutoProtection.Scope != auto.Scope)
            CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
                stage: "AutoProtection.Scope", reasonCode: auto.Scope.ToString());
        CurtainRuntimeStatus.SetAutoProtection(auto.Enabled, auto.IdleMinutes, auto.Scope.ToString(), _automaticScreenProtectionActive);
        _idleDisplayUnavailable = false;
        if (_automaticScreenProtectionActive && (!auto.Enabled || auto.Scope != AutoProtectionScope.AllDisplays ||
            !SameScreenTarget(old.AutoProtection.DisplayTarget ?? new(), auto.DisplayTarget ?? new())))
            ResumeScreen();
        UpdateAutoProtectionEnabledControls();
    }
    private void ApplyAutoProtectionControls()
    {
        bool wasLoading = _loadingSettings;
        _loadingSettings = true;
        IdleProtectSwitch.IsOn = _settings.AutoProtection.Enabled;
        LegacyThreeMinutes.Visibility = _settings.AutoProtection.IdleMinutes == 3 ? Visibility.Visible : Visibility.Collapsed;
        IdleMinutesCombo.SelectedItem = IdleMinutesCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
            int.TryParse(i.Tag?.ToString(), out int v) && v == _settings.AutoProtection.IdleMinutes * 60);
        UpdateLocalizedScopeItems();
        _loadingSettings = wasLoading;
        UpdateAutoProtectionEnabledControls();
    }
    private void UpdateAutoProtectionEnabledControls()
    {
        IdleMinutesCombo.IsEnabled = IdleProtectSwitch.IsOn;
        IdleScopeCombo.IsEnabled = IdleProtectSwitch.IsOn;
    }

    private void OnProtectAll(object sender, RoutedEventArgs e) => _manager.SetAllClosed(true);
    private void OnPauseAll(object sender, RoutedEventArgs e) => _manager.SetAllClosed(false);
    private void ToggleAllProtection()
    {
        if (_manager.Windows.Count == 0) { ShowFromTray(); return; }
        bool allEnabled = _manager.Windows.All(item => item.Session.Target.IsClosed);
        _manager.SetAllClosed(!allEnabled);
    }

    private void InitializeGlobalProtection()
    {
        var title = new TextBlock
        {
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            Margin = new Thickness(0, 0, 0, 2)
        };
        Localized.SetText(title, "DefaultWindowProtection");
        _manager.SetProtectionDefaults(_settings.WindowProtection);
        _globalProtection = new WindowProtectionControl(_settings.WindowProtection);
        _protectionSaveTimer = DispatcherQueue.CreateTimer();
        _protectionSaveTimer.IsRepeating = false;
        _protectionSaveTimer.Interval = TimeSpan.FromMilliseconds(300);
        _protectionSaveTimer.Tick += (_, _) =>
        {
            string? operationId = _pendingProtectionOperationId;
            _pendingProtectionOperationId = null;
            SaveSettings(operationId);
        };
        _globalProtection.Changed += value =>
        {
            WindowProtectionSettings previous = _settings.WindowProtection;
            string operationId = _pendingProtectionOperationId ??= CurtainDiagnostics.NewOperationId();
            _settings = _settings with { WindowProtection = value };
            if (previous.BlurAmount != value.BlurAmount)
                CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
                    stage: "WindowProtection.BlurAmount", reasonCode: "Updated",
                    metricName: "BlurAmount", metricValue: value.BlurAmount);
            if (previous.AllowClickThrough != value.AllowClickThrough)
                CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
                    stage: "WindowProtection.AllowClickThrough",
                    reasonCode: value.AllowClickThrough ? "Enabled" : "Disabled",
                    metricName: "AllowClickThrough", metricValue: value.AllowClickThrough ? 1 : 0);
            _manager.SetProtectionDefaults(value);
            _protectionSaveTimer.Stop();
            _protectionSaveTimer.Start();
        };
        GlobalProtectionHost.Children.Insert(0, title);
        int index = 1;
        foreach (var card in _globalProtection.TakeSettingsCards())
            GlobalProtectionHost.Children.Insert(index++, card);
    }

    private void ConfigureApplicationProtection(ProtectedApplicationItem app, WindowProtectionSettings? value)
    {
        string operationId = CurtainDiagnostics.NewOperationId();
        var sessions = app.Members.Select(member => member.Session).Where(session => !session.IsDestroyed).ToArray();
        if (sessions.Length == 0)
        {
            if (app.RuleId is not { } ruleId ||
                _appRuleBinder?.UpdateRule(ruleId, rule => rule with { CustomProtection = value }) != true)
                OnNotice("SettingsSaveFailed");
            UpdateSummary();
            return;
        }
        foreach (var session in sessions)
            session.ConfigureWindowProtection(value, operationId);
        _manager.RefreshHoverTimer();
        _appRuleBinder?.UpdateWindowProtection((nint)sessions[0].Target.Identity.Handle, value,
            operationId, sessions[0].SessionId);
    }

    private async void OnCustomizeApplicationClick(object sender, RoutedEventArgs args)
    {
        if (_disposed || _picker.IsActive || _editingHotkey || _applicationSettingsDialog is not null ||
            sender is not Button { Tag: ProtectedApplicationItem app } || !app.CanCustomize) return;
        while (await ShowApplicationSettingsAsync(app) is { } editShortcut)
        {
            await editShortcut();
            if (_disposed || _picker.IsActive || !_applications.Contains(app) || !app.CanCustomize) break;
        }
    }

    private async Task<Func<Task>?> ShowApplicationSettingsAsync(ProtectedApplicationItem app)
    {
        if (_disposed || _applicationSettingsDialog is not null) return null;
        var settings = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 16, 0) };
        var rootSize = Content.XamlRoot.Size;
        var scroll = new ScrollViewer
        {
            Width = Math.Clamp(rootSize.Width - 112, 320, 540),
            MaxHeight = Math.Clamp(rootSize.Height - 228, 140, 424),
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = settings
        };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = app.Title,
            Tag = app,
            Content = scroll,
            CloseButtonText = LocalizationService.Get("WorkingDone")
        };
        dialog.Resources["ContentDialogMaxWidth"] = 600d;
        dialog.Resources["ContentDialogPadding"] = new Thickness(20, 12, 20, 12);
        var hideScrollBar = DispatcherQueue.CreateTimer();
        hideScrollBar.IsRepeating = false;
        hideScrollBar.Interval = TimeSpan.FromSeconds(1);
        hideScrollBar.Tick += (_, _) => scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        scroll.ViewChanged += (_, _) =>
        {
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            hideScrollBar.Start();
        };
        void AddCard(CommunityToolkit.WinUI.Controls.SettingsCard card)
        {
            card.MinHeight = 52;
            card.Padding = new Thickness(12, 6, 12, 6);
            card.Resources["SettingsCardWrapThreshold"] = 0d;
            card.Resources["SettingsCardWrapNoIconThreshold"] = 0d;
            settings.Children.Add(card);
        }
        Func<Task>? editShortcut = null;
        CurtainSession? drawTarget = null;
        var follow = new CheckBox { MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Right };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(follow, LocalizationService.Get("FollowGlobalProtection"));
        var followCard = new CommunityToolkit.WinUI.Controls.SettingsCard
        {
            Header = LocalizationService.Get("FollowGlobalProtection"),
            Description = LocalizationService.Get("FollowGlobalDescription"),
            HeaderIcon = new FontIcon { Glyph = "\uE71B", FontSize = 20 }, Content = follow
        };
        var editor = new WindowProtectionControl(app.ProtectionOptions);
        var editorCards = editor.TakeSettingsCards();
        var emojiCard = CreateEmojiPanelCard(app, out var refreshEmojiCard);
        var protectOnLaunch = new ToggleSwitch
        {
            MinWidth = 0, OnContent = LocalizationService.Get("ToggleOn"),
            OffContent = LocalizationService.Get("ToggleOff")
        };
        Localized.SetAutomationName(protectOnLaunch, "ProtectOnLaunch");
        var shortcutCard = CreateWindowShortcutCard(app, edit =>
        {
            editShortcut = edit;
            dialog.Hide();
        }, out var refreshShortcutCard);
        bool applying = false;
        void Refresh()
        {
            if (applying) return;
            applying = true;
            try
            {
                bool usesGlobal = app.UsesGlobal;
                follow.IsChecked = usesGlobal;
                editor.SetSettings(app.ProtectionOptions);
                follow.IsEnabled = app.CanCustomize;
                editor.SetEditable(app.CanCustomize && !usesGlobal);
                refreshEmojiCard();
                protectOnLaunch.IsEnabled = app.Rule is not null && !_settings.ProtectOnLaunch;
                protectOnLaunch.IsOn = app.Rule is { } rule && _settings.ShouldProtectOnLaunch(rule);
                refreshShortcutCard();
            }
            finally { applying = false; }
        }
        void ConfigureFollow()
        {
            if (applying) return;
            applying = true;
            try
            {
                ConfigureApplicationProtection(app, follow.IsChecked == true ? null : app.ProtectionOptions);
            }
            finally { applying = false; }
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(_applicationSettingsDialog, dialog)) Refresh();
            });
        }
        follow.Checked += (_, _) => ConfigureFollow();
        follow.Unchecked += (_, _) => ConfigureFollow();
        editor.Changed += value =>
        {
            if (!applying && !app.UsesGlobal)
            {
                ConfigureApplicationProtection(app, value);
            }
        };
        System.ComponentModel.PropertyChangedEventHandler changed = (_, e) =>
        { if (e.PropertyName is nameof(ProtectedApplicationItem.ProtectionOptions)) Refresh(); };
        app.PropertyChanged += changed;
        AddCard(followCard);
        foreach (var card in editorCards) AddCard(card);
        AddCard(CreateClearRegionCard(app, session =>
        {
            drawTarget = session;
            dialog.Hide();
        }));
        AddCard(emojiCard);
        protectOnLaunch.Toggled += (_, _) =>
        {
            if (applying || _settings.ProtectOnLaunch || app.RuleId is not { } ruleId) return;
            bool enabled = protectOnLaunch.IsOn;
            if (_appRuleBinder?.UpdateRule(ruleId, rule => rule with { ProtectOnLaunch = enabled }) != true)
            {
                Refresh();
                OnNotice("SettingsSaveFailed");
                return;
            }
            CurtainDiagnostics.Write("settings.preference.changed", stage: "Application.ProtectOnLaunch",
                reasonCode: enabled ? "Enabled" : "Disabled", ruleId: ruleId.ToString("N"));
            UpdateSummary();
        };
        AddCard(new CommunityToolkit.WinUI.Controls.SettingsCard
        {
            Header = LocalizationService.Get("ProtectOnLaunch"),
            Description = LocalizationService.Get(_settings.ProtectOnLaunch ? "GlobalLaunchProtectionActive" : "ProtectOnLaunchHint"),
            HeaderIcon = new FontIcon { Glyph = "\uE7E8", FontSize = 20 },
            Content = protectOnLaunch
        });
        AddCard(shortcutCard);
        dialog.Opened += (_, _) => CurtainDiagnostics.Write("ui.application-settings.opened",
            stage: "application-settings", ruleId: app.RuleId?.ToString("N"));
        _applicationSettingsDialog = dialog;
        try
        {
            Refresh();
            await dialog.ShowAsync();
        }
        finally
        {
            hideScrollBar.Stop();
            app.PropertyChanged -= changed;
            _applicationSettingsDialog = null;
        }
        if (_disposed || !_applications.Contains(app)) return null;
        if (drawTarget is { IsDestroyed: false }) StartRegionEditor(drawTarget);
        return editShortcut;
    }

    private CommunityToolkit.WinUI.Controls.SettingsCard CreateEmojiPanelCard(ProtectedApplicationItem app,
        out Action refresh)
    {
        var toggle = new ToggleSwitch { MinWidth = 0 };
        var header = new TextBlock();
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap };
        Localized.SetText(header, "KeepEmojiPanelClear");
        Localized.SetText(hint, "KeepEmojiPanelClearHint");
        Localized.SetAutomationName(toggle, "KeepEmojiPanelClear");
        var card = new CommunityToolkit.WinUI.Controls.SettingsCard
        {
            Header = header, Description = hint, Content = toggle,
            HeaderIcon = new FontIcon { Glyph = "\uE76E", FontSize = 20 }
        };
        bool applying = false;
        void RefreshCard()
        {
            applying = true;
            try
            {
                var rule = app.Rule;
                bool supported = app.Members.Any(item => item.Session.EmojiPanelProfile != EmojiPanelKind.None);
                card.Visibility = supported || (!app.HasWindows && rule is not null &&
                    (rule.KeepEmojiPanelClear is not null ||
                     EmojiPanelRule.SupportsProcess(System.IO.Path.GetFileNameWithoutExtension(rule.Identity.ExecutablePath))))
                    ? Visibility.Visible : Visibility.Collapsed;
                toggle.IsEnabled = rule is not null;
                toggle.IsOn = rule?.KeepEmojiPanelClear == true;
                toggle.OnContent = LocalizationService.Get("ToggleOn");
                toggle.OffContent = LocalizationService.Get("ToggleOff");
            }
            finally { applying = false; }
        }
        toggle.Toggled += (_, _) =>
        {
            if (applying || app.RuleId is not { } ruleId) return;
            bool enabled = toggle.IsOn;
            if (_appRuleBinder?.UpdateRule(ruleId, rule => rule with { KeepEmojiPanelClear = enabled }) != true)
            {
                CurtainDiagnostics.Write("settings.emoji-panel.changed", CurtainDiagnosticLevel.Warning,
                    stage: "save", reasonCode: "SaveFailed", ruleId: ruleId.ToString("N"));
                RefreshCard();
                OnNotice("SettingsSaveFailed");
                return;
            }
            CurtainDiagnostics.Write("settings.emoji-panel.changed", stage: "save",
                reasonCode: enabled ? "Enabled" : "Disabled", ruleId: ruleId.ToString("N"));
            foreach (var item in app.Members.ToArray()) item.Session.SetEmojiPanelClear(enabled);
            UpdateSummary();
        };
        refresh = RefreshCard;
        return card;
    }

    private CommunityToolkit.WinUI.Controls.SettingsCard CreateClearRegionCard(ProtectedApplicationItem app,
        Action<CurtainSession> select)
    {
        var button = new Button();
        button.SetBinding(Control.IsEnabledProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = app, Path = new PropertyPath(nameof(ProtectedApplicationItem.HasWindows))
        });
        Localized.SetContent(button, "ClearRegionEdit");
        var header = new TextBlock();
        var description = new TextBlock { TextWrapping = TextWrapping.Wrap };
        Localized.SetText(header, "ClearRegionHeader");
        Localized.SetText(description, "ClearRegionHint");
        var card = new CommunityToolkit.WinUI.Controls.SettingsCard
        {
            HeaderIcon = new FontIcon { Glyph = "\uE7A8", FontSize = 20 },
            Header = header,
            Description = description,
            Content = button
        };
        button.Click += (_, _) => SelectApplicationWindow(button, app, select);
        return card;
    }

    private void SelectApplicationWindow(Button button, ProtectedApplicationItem app, Action<CurtainSession> select)
    {
        var sessions = app.Members.Select(member => member.Session).Where(session => !session.IsDestroyed).ToArray();
        if (sessions.Length == 1)
        {
            select(sessions[0]);
            return;
        }
        var menu = new MenuFlyout();
        for (int index = 0; index < sessions.Length; index++)
        {
            CurtainSession session = sessions[index];
            var option = new MenuFlyoutItem
            {
                Text = LocalizationService.Get("ClearRegionWindowOption", index + 1, WindowChoiceTitle(session))
            };
            option.Click += (_, _) => DispatcherQueue.TryEnqueue(() => select(session));
            menu.Items.Add(option);
        }
        if (menu.Items.Count > 0) menu.ShowAt(button);
    }

    private static string WindowChoiceTitle(CurtainSession session)
    {
        string title = NativeMethods.TitleOf((nint)session.Target.Identity.Handle);
        return string.IsNullOrWhiteSpace(title) ? session.Item.Title : title;
    }

    private void OnProtectionMenuRequested(CurtainSession session, PixelPoint point, nint pinHandle)
    {
        if (_disposed || _picker.IsActive || _screenPrivacy.IsActive) return;
        var app = _applications.FirstOrDefault(item => item.Members.Contains(session.Item));
        if (app is null) return;
        session.ShowProtectionMenu(point, pinHandle, () => StartRegionEditor(session),
            value =>
            {
                if (!session.IsDestroyed) ConfigureApplicationProtection(app, value);
            },
            () =>
            {
                if (session.IsDestroyed) return;
                RemoveApplicationProtection(app);
            });
    }

    private void StartRegionEditor(CurtainSession session)
    {
        if (_picker.IsActive || _screenPrivacy.IsActive) return;
        CancelRegionEditor();
        _regionEditor = session;
        if (session.BeginClearRegionEdit(_ =>
        {
            if (_regionEditor == session) _regionEditor = null;
        })) return;
        _regionEditor = null;
        OnNotice("ClearRegionUnavailable");
    }

    private void CancelRegionEditor()
    {
        var session = _regionEditor;
        _regionEditor = null;
        session?.CancelClearRegionEdit();
    }

    private void OnRowDetach(object sender, RoutedEventArgs e)
    {
        if (_picker.IsActive || (sender as FrameworkElement)?.Tag is not ProtectedApplicationItem app) return;
        RemoveApplicationProtection(app);
    }

    private void RemoveApplicationProtection(ProtectedApplicationItem app)
    {
        if (app.RuleId is { } ruleId && _appRuleBinder?.RemoveRule(ruleId) != true)
        {
            OnNotice("RemoveApplicationProtectionFailed");
            return;
        }
        if (_applicationSettingsDialog is { } dialog && ReferenceEquals(dialog.Tag, app)) dialog.Hide();
        foreach (var item in app.Members.ToArray()) _manager.Detach(item);
        UpdateSummary();
    }

    private void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || LanguageCombo.SelectedValue is not string selected) return;
        var previous = _settings;
        string operationId = CurtainDiagnostics.NewOperationId();
        _settings = _settings with { Language = AppLanguage.Normalize(selected) };
        if (!SaveSettings(operationId))
        {
            _settings = previous;
            _loadingSettings = true;
            LanguageCombo.SelectedValue = previous.Language;
            _loadingSettings = false;
            return;
        }
        CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
            stage: "Language", reasonCode: _settings.Language);
        LocalizationService.SetLanguage(_settings.Language);
    }

    private void OnAutoUpdateToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        var before = _settings;
        string operationId = CurtainDiagnostics.NewOperationId();
        _settings = _settings with { AutoDownloadUpdates = (AutoUpdateCheck.IsChecked == true) };
        if (!SaveSettings(operationId))
        {
            _settings = before;
            _loadingSettings = true;
            AutoUpdateCheck.IsChecked = before.AutoDownloadUpdates;
            _loadingSettings = false;
            return;
        }
        CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
            stage: "AutoDownloadUpdates", reasonCode: _settings.AutoDownloadUpdates ? "Enabled" : "Disabled");
        StartAutomaticUpdateTimer(initial: true);
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        bool enabled = StartupSwitch.IsOn;
        string operationId = CurtainDiagnostics.NewOperationId();
        string? error = StartupRegistration.SetEnabled(enabled, operationId);
        if (error is not null)
        {
            CurtainRuntimeStatus.SetStartupRegistrationState("Failed");
            _loadingSettings = true;
            StartupSwitch.IsOn = _settings.StartWithWindows;
            _loadingSettings = false;
            Localized.SetText(SettingsStatusText, error);
            return;
        }
        var previous = _settings;
        _settings = _settings with { StartWithWindows = enabled };
        if (!SaveSettings(operationId))
        {
            string? rollbackError = StartupRegistration.SetEnabled(previous.StartWithWindows, operationId);
            _settings = previous;
            _loadingSettings = true;
            StartupSwitch.IsOn = previous.StartWithWindows;
            _loadingSettings = false;
            if (rollbackError is not null) Localized.SetText(SettingsStatusText, "StartupRollbackFailure");
            return;
        }
        CurtainDiagnostics.Write("settings.preference.changed", operationId: operationId,
            stage: "StartWithWindows", reasonCode: enabled ? "Enabled" : "Disabled");
        Localized.SetText(SettingsStatusText, enabled ? "StartupEnabled" : "StartupDisabled");
        CurtainRuntimeStatus.SetStartupRegistrationState(enabled ? "EnabledBackgroundArgument" : "Disabled");
    }

    private void ApplySettingsToControls()
    {
        StartupSwitch.IsOn = _settings.StartWithWindows;
        LaunchProtectionSwitch.IsOn = _settings.ProtectOnLaunch;
        AutoUpdateCheck.IsChecked = _settings.AutoDownloadUpdates;
        ApplyAutoProtectionControls();
        RefreshHotkeyKeycaps();
        LanguageCombo.SelectedValue = _settings.Language;
        PrivacyMouseCombo.SelectedIndex = (int)_settings.PrivacyMouseButton;
    }

    private void ApplyHotkey()
    {
        _hotkey.Apply(_settings.Hotkey);
        UpdateHotkeyStatus();
    }

    private void UpdateHotkeyStatus()
    {
        RefreshHotkeyKeycaps();
        bool registered = _hotkey.IsRegistered;
        HotkeyStatusText.Visibility = registered || !_settings.Hotkey.Enabled ? Visibility.Collapsed : Visibility.Visible;
        if (!_settings.Hotkey.Enabled) Localized.SetText(HotkeyStatusText, "HotkeyDisabled");
        else if (registered) Localized.SetText(HotkeyStatusText, "HotkeyCurrent", DescribeHotkey(_settings.Hotkey));
        else if (_hotkey.LastError == NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED)
            Localized.SetText(HotkeyStatusText, "HotkeyAlreadyRegistered", DescribeHotkey(_settings.Hotkey));
        else Localized.SetText(HotkeyStatusText, "HotkeyRegistrationFailed",
            DescribeHotkey(_settings.Hotkey), _hotkey.LastError);
    }

    private static string DescribeHotkey(GlobalHotkeySettings hotkey)
    {
        var parts = new List<string>();
        if ((hotkey.Modifiers & HotkeyModifier.Windows) != 0) parts.Add("Win");
        if ((hotkey.Modifiers & HotkeyModifier.Control) != 0) parts.Add("Ctrl");
        if ((hotkey.Modifiers & HotkeyModifier.Shift) != 0) parts.Add("Shift");
        if ((hotkey.Modifiers & HotkeyModifier.Alt) != 0) parts.Add("Alt");
        string key = KeyName(hotkey.VirtualKey);
        parts.Add(key);
        return string.Join("+", parts);
    }

    private bool SaveSettings(string? operationId = null)
    {
        if (operationId is null && _pendingProtectionOperationId is { } pendingOperationId)
        {
            operationId = pendingOperationId;
            _pendingProtectionOperationId = null;
            _protectionSaveTimer?.Stop();
        }
        operationId ??= CurtainDiagnostics.NewOperationId();
        try
        {
            CurtainDiagnostics.Write("settings.save.started", operationId: operationId,
                stage: "settings-store", reasonCode: "Started");
            _settingsStore.Save(_settings, (stage, errorCode) =>
                CurtainDiagnostics.Write(errorCode == 0 ? "settings.store.stage" : "settings.store.failed",
                    errorCode == 0 ? CurtainDiagnosticLevel.Information : CurtainDiagnosticLevel.Warning,
                    operationId: operationId, stage: stage,
                    reasonCode: errorCode == 0 ? "Success" : "Failed", errorCode: errorCode));
            CurtainDiagnostics.Write("settings.save.completed", operationId: operationId,
                stage: "settings-store", reasonCode: "Success");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            CurtainDiagnostics.WriteException("settings.save.failed", ex, operationId: operationId,
                stage: "settings-store", reasonCode: "SettingsSaveFailed");
            Localized.SetText(SettingsStatusText, "SettingsSaveFailed"); return false;
        }
    }

    // Automatic checks run silently. An explicit click is always needed to install.
    private void StartAutomaticUpdateTimer(bool initial)
    {
        _autoUpdateTimer.Stop();
        if (_disposed || !_settings.AutoDownloadUpdates || !_backgroundUpdates.IsInstalled) return;
        _autoUpdateTimer.Interval = initial ? TimeSpan.FromMinutes(2) : TimeSpan.FromHours(24);
        _autoUpdateTimer.Start();
    }

    private async void OnAutoUpdateTimer(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        try
        {
            if (!_disposed && _settings.AutoDownloadUpdates)
            {
                _automaticUpdateInProgress = true;
                RefreshUpdateActionButton();
                var result = await _backgroundUpdates.CheckAndDownloadAsync(percent =>
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_disposed) return;
                        Localized.SetContent(UpdateActionButton, "InstallUpdate");
                        UpdateActionButton.IsEnabled = false;
                        UpdateProgress.Visibility = Visibility.Visible;
                        UpdateProgress.Value = percent;
                        Localized.SetText(UpdateStatusText, "DownloadingPercent", percent);
                    });
                },
                    cancellationToken: _updateShutdown.Token,
                    updateFound: QueueUpdateDownloading);
                if (!_disposed && result.Kind == UpdateScanKind.Ready)
                    MarkUpdateReady(result.Version);
                else if (!_disposed && result.Kind == UpdateScanKind.UpToDate)
                    Localized.SetText(UpdateStatusText, "UpdateLatest");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Background network errors must not interrupt the user's work.
            CurtainDiagnostics.WriteException("update.background.failed", ex,
                stage: "automatic-update", reasonCode: "BackgroundUpdateFailed");
        }
        finally
        {
            if (!_disposed)
            {
                _automaticUpdateInProgress = false;
                UpdateProgress.Visibility = Visibility.Collapsed;
                RefreshUpdateActionButton();
            }
            StartAutomaticUpdateTimer(initial: false);
        }
    }

    private void MarkUpdateReady(string? version)
    {
        Localized.SetContent(UpdateActionButton, "InstallUpdate");
        UpdateActionButton.IsEnabled = !_updateInProgress && !_automaticUpdateInProgress;
        UpdateProgress.Visibility = Visibility.Collapsed;
        Localized.SetText(UpdateStatusText, "UpdateReady", version ?? string.Empty);
    }

    private void QueueUpdateDownloading()
    {
        DispatcherQueue.TryEnqueue(MarkUpdateDownloading);
    }

    private void MarkUpdateDownloading()
    {
        if (_disposed) return;
        Localized.SetContent(UpdateActionButton, "InstallUpdate");
        UpdateActionButton.IsEnabled = false;
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        Localized.SetText(UpdateStatusText, "UpdateDownloading");
    }

    private void RefreshUpdateActionButton()
    {
        bool ready = _backgroundUpdates.ReadyVersion is not null;
        Localized.SetContent(UpdateActionButton, ready ? "InstallUpdate" : "CheckUpdates");
        UpdateActionButton.IsEnabled = !_updateInProgress && !_automaticUpdateInProgress;
    }

    private async void OnUpdateActionClick(object sender, RoutedEventArgs e)
    {
        if (_updateInProgress || _disposed) return;
        if (_backgroundUpdates.ReadyVersion is not null)
        {
            await InstallReadyUpdateAsync();
            return;
        }

        _updateInProgress = true;
        UpdateActionButton.IsEnabled = false;
        try
        {
            Localized.SetText(UpdateStatusText, "UpdateChecking");
            if (!_backgroundUpdates.IsInstalled)
            {
                Localized.SetText(UpdateStatusText, "UpdateNotInstalled");
                return;
            }

            UpdateProgress.Value = 0;
            var result = await _backgroundUpdates.CheckAndDownloadAsync(percent =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_disposed) return;
                    Localized.SetContent(UpdateActionButton, "InstallUpdate");
                    UpdateActionButton.IsEnabled = false;
                    UpdateProgress.Visibility = Visibility.Visible;
                    UpdateProgress.Value = percent;
                    Localized.SetText(UpdateStatusText, "DownloadingPercent", percent);
                });
            }, _updateShutdown.Token, QueueUpdateDownloading);
            if (_disposed) return;
            switch (result.Kind)
            {
                case UpdateScanKind.Ready: MarkUpdateReady(result.Version); break;
                case UpdateScanKind.Busy: Localized.SetText(UpdateStatusText, "UpdateBusy"); break;
                case UpdateScanKind.NotInstalled: Localized.SetText(UpdateStatusText, "UpdateNotInstalled"); break;
                default: Localized.SetText(UpdateStatusText, "UpdateLatest"); break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_disposed) Localized.SetText(UpdateStatusText, "UpdateCheckFailed"); }
        finally
        {
            _updateInProgress = false;
            if (!_disposed)
            {
                UpdateProgress.Visibility = Visibility.Collapsed;
                RefreshUpdateActionButton();
            }
        }
    }

    private async Task InstallReadyUpdateAsync()
    {
        if (_disposed || _updateInProgress) return;
        string? ready = _backgroundUpdates.ReadyVersion;
        if (ready is null)
        {
            RefreshUpdateActionButton();
            Localized.SetText(UpdateStatusText, "UpdateMissing");
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = LocalizationService.Get("InstallUpdateTitle", ready),
            Content = LocalizationService.Get("InstallUpdateConfirm"),
            PrimaryButtonText = LocalizationService.Get("InstallAndRestart"),
            CloseButtonText = LocalizationService.Get("Later"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _disposed) return;
        try
        {
            if (!_backgroundUpdates.BeginApplyPending())
            {
                Localized.SetText(UpdateStatusText, "UpdateInvalid");
                RefreshUpdateActionButton();
                return;
            }
            ExitCurtain();
        }
        catch (Exception) { if (!_disposed) Localized.SetText(UpdateStatusText, "UpdateInstallFailed"); }
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;
        args.Cancel = true;
        AppWindow.Hide();
    }

    private void ExitCurtain()
    {
        CurtainDiagnostics.Write("app.exit.requested", stage: "tray-command", reasonCode: "UserRequested");
        _allowClose = true;
        Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        DisposeServices();
        Application.Current.Exit();
    }

    private void DisposeServices()
    {
        if (_disposed) return;
        if (_protectionSaveTimer?.IsRunning == true)
        {
            _protectionSaveTimer.Stop();
            string? operationId = _pendingProtectionOperationId;
            _pendingProtectionOperationId = null;
            SaveSettings(operationId);
        }
        _disposed = true;
        _applicationSettingsDialog?.Hide();
        if (_appRuleBinder is not null) _appRuleBinder.RulesChanged -= UpdateSummary;
        _appRuleBinder?.Dispose();
        _appRuleBinder = null;
        foreach (var app in _applications) app.Dispose();
        _manager.ClearRegionsChanged -= OnClearRegionsChanged;
        DiagnosticsPageControl.Dispose();
        CurtainDiagnostics.Write("app.stopping", stage: "window-closed", reasonCode: "NormalExit");
        _autoUpdateTimer.Stop();
        _autoUpdateTimer.Tick -= OnAutoUpdateTimer;
        _idleMonitor.Dispose();
        _privacyMouseHook?.Dispose();
        _privacyMouseHook = null;
        _privacyHotkey.Pressed -= OnPrivacyHotkey;
        _privacyHotkey.Dispose();
        _screenPrivacy.ResumeRequested -= OnResumeScreenRequested;
        _screenPrivacy.Dispose();
        _updateShutdown.Cancel();
        // A running download observes cancellation; don't dispose the CTS mid-await.
        AppWindow.Closing -= OnWindowClosing;
        _picker.Finished -= OnPickFinished;
        _picker.HandoffCompleted -= OnPickerHandoffCompleted;
        _picker.Dispose();
        ClearWindowShortcuts();
        _hotkey.Pressed -= StartPickerFromHotkey;
        _hotkey.Dispose();
        _tray.OpenRequested -= ShowFromTray;
        _tray.ToggleProtectionRequested -= ToggleAllProtection;
        _tray.ExitRequested -= ExitCurtain;
        _tray.Dispose();
        _messageHost.Message -= OnWindowMessage;
        _messageHost.Dispose();
        _manager.CollectionChanged -= UpdateSummary;
        _manager.Notice -= OnNotice;
        _manager.ProtectionMenuRequested -= OnProtectionMenuRequested;
        _manager.Dispose();
        CurtainDiagnostics.Write("app.cleanup.completed", stage: "services-disposed", reasonCode: "Success");
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        App.OnMainWindowClosed(this);
    }
}
