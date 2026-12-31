using CommunityToolkit.WinUI.Controls;
using Curtain.App.Interop;
using Curtain.App.Localization;
using Curtain.App.Services;
using Curtain.Core.Protection;
using Curtain.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace Curtain.App;

public sealed partial class MainWindow
{
    private readonly record struct WindowShortcutSlot(Guid RuleId, string WindowClass, int Slot)
    {
        internal static WindowShortcutSlot From(Guid ruleId, string windowClass, int slot) =>
            new(ruleId, windowClass.ToUpperInvariant(), slot);
    }

    private readonly Dictionary<CurtainSession, (int Id, GlobalHotkey Registration)> _windowShortcuts = [];
    private readonly Dictionary<WindowShortcutSlot, (string SessionId, bool Selected)> _windowShortcutTargets = [];

    private static WindowShortcutSlot? GetWindowShortcutSlot(CurtainSession session) =>
        session.RememberedRuleId is { } ruleId && session.RegionSlot >= 0
            ? WindowShortcutSlot.From(ruleId, session.Target.Identity.ClassName, session.RegionSlot) : null;

    private bool WindowShortcutInUse(GlobalHotkeySettings keys, WindowShortcutSlot? except = null)
    {
        foreach (var rule in _appRuleBinder?.Rules ?? [])
        {
            foreach (var shortcut in rule.WindowShortcuts ?? [])
            {
                if (!CurtainUserSettingsStore.IsSameShortcut(keys, shortcut.Keys)) continue;
                if (except is not { } target || rule.RuleId != target.RuleId) return true;
                if (shortcut.Matches(target.WindowClass, target.Slot)) continue;
                // Explicit reassignment can reclaim a closed window's shortcut within the same app.
                if (WindowsOfType(rule.RuleId, shortcut.WindowClass).Any(s => s.RegionSlot == shortcut.Slot))
                    return true;
            }
        }
        return false;
    }

    private void RefreshWindowShortcuts(IEnumerable<ProtectedAppRule> rules)
    {
        var saved = rules.Where(rule => rule.Enabled).SelectMany(rule => (rule.WindowShortcuts ?? [])
            .Select(shortcut => (Slot: WindowShortcutSlot.From(rule.RuleId, shortcut.WindowClass, shortcut.Slot), Shortcut: shortcut)))
            .ToDictionary(entry => entry.Slot, entry => entry.Shortcut);
        var liveSessions = _manager.Windows.Where(item => !item.Session.IsDestroyed)
            .Select(item => item.Session.SessionId).ToHashSet();
        foreach (var (slot, target) in _windowShortcutTargets.ToArray())
            if (!saved.ContainsKey(slot) || !liveSessions.Contains(target.SessionId))
                _windowShortcutTargets.Remove(slot);

        var desired = new Dictionary<CurtainSession, (WindowShortcutSlot Slot, WindowProtectionShortcut Shortcut)>();
        foreach (var item in _manager.Windows)
        {
            var session = item.Session;
            if (session.IsDestroyed || GetWindowShortcutSlot(session) is not { } slot ||
                !saved.TryGetValue(slot, out var shortcut)) continue;
            var target = _windowShortcutTargets.GetValueOrDefault(slot);
            if (target.SessionId is not null && target.SessionId != session.SessionId) continue;
            // With several indistinguishable windows, a saved slot needs the user's selection.
            if (!target.Selected && (shortcut.RequiresConfirmation ||
                    WindowsOfType(slot.RuleId, slot.WindowClass).Skip(1).Any())) continue;
            desired.Add(session, (slot, shortcut));
        }

        foreach (var session in _windowShortcuts.Keys.Where(session => !desired.ContainsKey(session)).ToArray())
            RemoveWindowShortcutRegistration(session);
        foreach (var (session, (slot, shortcut)) in desired)
        {
            var registration = GetWindowShortcutRegistration(session);
            if (registration is null) continue;
            bool current = registration.IsRegistered && registration.Settings == shortcut.Keys;
            int previousError = registration.LastError;
            if (registration.Apply(shortcut.Keys))
            {
                _windowShortcutTargets.TryAdd(slot, (session.SessionId, false));
                if (!current) WriteWindowShortcutDiagnostic(session, "registration", "Registered");
            }
            else if (previousError != registration.LastError)
                WriteWindowShortcutDiagnostic(session, "registration", "RegistrationFailed", registration.LastError);
        }
    }

    private GlobalHotkey? GetWindowShortcutRegistration(CurtainSession session)
    {
        if (_windowShortcuts.TryGetValue(session, out var current)) return current.Registration;
        var usedIds = _windowShortcuts.Values.Select(entry => entry.Id).ToHashSet();
        int id = 0x1000;
        while (id < 0x4000 && usedIds.Contains(id)) id += 2;
        if (id >= 0x4000) return null;
        var registration = new GlobalHotkey(WindowNative.GetWindowHandle(this), id, alternateId: id + 1);
        registration.Pressed += () =>
        {
            if (_editingHotkey)
            {
                if (registration.Settings is { } keys) _captureRegisteredHotkey?.Invoke(keys);
                return;
            }
            bool applicable = !_disposed && !_picker.IsActive && _regionEditor is null && !_screenPrivacy.IsActive &&
                session.CanToggleFromShortcut;
            WriteWindowShortcutDiagnostic(session, "invoke", applicable
                ? (session.Target.IsClosed ? "RequestedOpen" : "RequestedClose") : "Unavailable");
            if (applicable) session.Toggle();
        };
        _windowShortcuts.Add(session, (id, registration));
        return registration;
    }

    private void RemoveWindowShortcutRegistration(CurtainSession session)
    {
        if (!_windowShortcuts.Remove(session, out var entry)) return;
        bool registered = entry.Registration.IsRegistered;
        entry.Registration.Dispose();
        if (registered) WriteWindowShortcutDiagnostic(session, "registration", "Unregistered");
    }

    private static void WriteWindowShortcutDiagnostic(CurtainSession session, string stage, string result, int error = 0) =>
        CurtainDiagnostics.Write("window.shortcut.result",
            error == 0 ? CurtainDiagnosticLevel.Information : CurtainDiagnosticLevel.Warning,
            operationId: session.OperationId, stage: stage, reasonCode: result,
            hwnd: session.Target.Identity.Handle, errorCode: error, sessionId: session.SessionId, ruleId: session.RuleId);

    private bool DispatchWindowShortcut(uint message, nint id, nint keyData)
    {
        if (message != NativeMethods.WM_HOTKEY) return false;
        uint chord = unchecked((uint)keyData.ToInt64());
        foreach (var entry in _windowShortcuts.Values)
            if (entry.Registration.Settings is { } keys && keys.VirtualKey == (chord >> 16) &&
                keys.Modifiers == (chord & 0xF) && entry.Registration.HandleMessage(message, id)) return true;
        return false;
    }

    private void ClearWindowShortcuts()
    {
        foreach (var entry in _windowShortcuts.Values) entry.Registration.Dispose();
        _windowShortcuts.Clear();
        _windowShortcutTargets.Clear();
    }

    private SettingsCard CreateWindowShortcutCard(ProtectedApplicationItem app, Action<Func<Task>> select, out Action refresh)
    {
        var button = new Button();
        var header = new TextBlock();
        var description = new TextBlock { TextWrapping = TextWrapping.Wrap };
        Localized.SetText(header, "WindowProtectionHotkey");
        var card = new SettingsCard
        {
            HeaderIcon = new FontIcon { Glyph = "\uE765", FontSize = 20 },
            Header = header, Description = description, Content = button
        };
        refresh = () =>
        {
            var session = app.Members.Length == 1 ? app.Members[0].Session : null;
            var shortcut = session is null ? SavedShortcut(app) : FindWindowShortcut(app.Rule, session);
            bool active = session is not null && _windowShortcuts.TryGetValue(session, out var entry) &&
                entry.Registration.IsRegistered;
            Localized.SetText(description, session is not null && shortcut is not null && !active
                ? "WindowProtectionHotkeyConfirm" : "WindowProtectionHotkeyHint");
            if (shortcut is not null) button.Content = CreateKeycaps(shortcut.Keys);
            else Localized.SetContent(button, app.Members.Length > 1 ? "WindowProtectionHotkeyChoose" : "WindowProtectionHotkeyEdit");
            Localized.SetAutomationName(button, app.Members.Length > 1 ? "WindowProtectionHotkeyChoose" : "WindowProtectionHotkeyEdit");
            button.IsEnabled = shortcut is not null && !app.HasWindows ||
                app.Members.Any(item => GetWindowShortcutSlot(item.Session).HasValue && !item.Session.IsDestroyed);
        };
        button.Click += (_, _) =>
        {
            if (SavedShortcut(app) is { } saved)
                select(() => EditSavedShortcutAsync(app, saved));
            else if (app.HasWindows)
                SelectApplicationWindow(button, app, session => select(() => EditWindowShortcutAsync(app, session)));
        };
        return card;
    }

    private static WindowProtectionShortcut? SavedShortcut(ProtectedApplicationItem app) =>
        !app.HasWindows && app.Rule?.WindowShortcuts is [var saved] ? saved : null;

    private Task EditSavedShortcutAsync(ProtectedApplicationItem app, WindowProtectionShortcut saved)
    {
        if (app.RuleId is not { } ruleId) return Task.CompletedTask;
        var slot = WindowShortcutSlot.From(ruleId, saved.WindowClass, saved.Slot);
        return CaptureProtectionShortcutAsync(LocalizationService.Get("WindowProtectionHotkeyPrompt", app.Title),
            saved.Keys, null, proposed =>
            {
                if (_appRuleBinder is null || SavedShortcut(app) != saved)
                    return LocalizationService.Get("WindowProtectionHotkeyUnavailable");
                if (proposed == saved.Keys) return null;
                if (proposed is not null && ConflictsWithShortcut(proposed, slot))
                    return LocalizationService.Get("WindowProtectionHotkeyDuplicate");

                using var probe = new GlobalHotkey(WindowNative.GetWindowHandle(this), 0x4354);
                if (proposed is not null && !probe.Apply(proposed))
                    return LocalizationService.Get("HotkeyRegistrationFailed", DescribeHotkey(proposed), probe.LastError);
                if (!_appRuleBinder.UpdateRule(ruleId, rule => rule with
                    { WindowShortcuts = proposed is null ? [] : [saved with { Keys = proposed }] }))
                    return LocalizationService.Get("SettingsSaveFailed");
                UpdateSummary();
                return null;
            });
    }

    private bool ConflictsWithShortcut(GlobalHotkeySettings proposed, WindowShortcutSlot slot) =>
        CurtainUserSettingsStore.IsSameShortcut(proposed, _settings.Hotkey) ||
        CurtainUserSettingsStore.IsSameShortcut(proposed, _settings.PrivacyHotkey) || WindowShortcutInUse(proposed, slot);

    private static WindowProtectionShortcut? FindWindowShortcut(ProtectedAppRule? rule, CurtainSession session) =>
        rule?.WindowShortcuts?.FirstOrDefault(shortcut => shortcut.Matches(session.Target.Identity.ClassName, session.RegionSlot));

    private Task EditWindowShortcutAsync(ProtectedApplicationItem app, CurtainSession session)
    {
        if (GetWindowShortcutSlot(session) is not { } slot || !session.CanToggleFromShortcut)
        {
            OnNotice("WindowProtectionHotkeyUnavailable");
            return Task.CompletedTask;
        }
        return CaptureProtectionShortcutAsync(LocalizationService.Get("WindowProtectionHotkeyPrompt", WindowChoiceTitle(session)),
            FindWindowShortcut(app.Rule, session)?.Keys, null, proposed => SaveWindowShortcut(session, slot, proposed));
    }

    private string? SaveWindowShortcut(CurtainSession session, WindowShortcutSlot slot, GlobalHotkeySettings? proposed)
    {
        var binder = _appRuleBinder;
        if (binder is null || !session.CanToggleFromShortcut || GetWindowShortcutSlot(session) != slot)
        {
            WriteWindowShortcutDiagnostic(session, "save", "Unavailable");
            return LocalizationService.Get("WindowProtectionHotkeyUnavailable");
        }
        if (proposed is not null && ConflictsWithShortcut(proposed, slot))
        {
            WriteWindowShortcutDiagnostic(session, "save", "Duplicate");
            return LocalizationService.Get("WindowProtectionHotkeyDuplicate");
        }

        var registration = GetWindowShortcutRegistration(session);
        if (registration is null) return LocalizationService.Get("WindowProtectionHotkeyUnavailable");
        bool ambiguous = WindowsOfType(slot.RuleId, slot.WindowClass).Skip(1).Any();
        string windowClass = session.Target.Identity.ClassName;
        if (!registration.TryApply(proposed ?? new GlobalHotkeySettings(Enabled: false), () =>
            binder.UpdateRule(slot.RuleId, rule =>
            {
                var shortcuts = (rule.WindowShortcuts ?? []).Where(shortcut =>
                    !shortcut.Matches(windowClass, slot.Slot) &&
                    (proposed is null || !CurtainUserSettingsStore.IsSameShortcut(proposed, shortcut.Keys))).ToList();
                if (proposed is not null)
                    shortcuts.Add(new(windowClass, slot.Slot, proposed, ambiguous ||
                        FindWindowShortcut(rule, session)?.RequiresConfirmation == true));
                return rule with { WindowShortcuts = shortcuts };
            })))
        {
            WriteWindowShortcutDiagnostic(session, "save", registration.LastError == 0 ? "SaveFailed" : "RegistrationFailed",
                registration.LastError);
            return proposed is not null && registration.LastError != 0
                ? LocalizationService.Get("HotkeyRegistrationFailed", DescribeHotkey(proposed), registration.LastError)
                : LocalizationService.Get("SettingsSaveFailed");
        }
        WriteWindowShortcutDiagnostic(session, "save", proposed is null ? "Cleared" : "Saved");
        if (proposed is not null) _windowShortcutTargets[slot] = (session.SessionId, true);
        else _windowShortcutTargets.Remove(slot);
        UpdateSummary();
        return null;
    }
}
