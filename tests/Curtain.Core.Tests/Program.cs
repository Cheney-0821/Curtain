using Curtain.Core;
using Curtain.Core.Geometry;
using Curtain.Core.Updates;
using Curtain.Core.Rendering;
using Curtain.Core.Sessions;
using Curtain.Core.Selection;
using Curtain.Core.Settings;
using Curtain.Core.Protection;

int passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception($"FAIL: {name}");
    Console.WriteLine($"PASS: {name}");
    passed++;
}

var bounds = new PixelRect(-1200, 20, -200, 820);
Check(bounds.Width == 1000 && bounds.Height == 800, "negative-coordinate secondary monitor");
var pin = PinPlacement.Calculate(bounds);
Check(pin.Left >= bounds.Left && pin.Right <= bounds.Right && pin.Top >= bounds.Top && pin.Bottom <= bounds.Bottom,
    "pin inside target frame");
Check(PinPlacement.Calculate(new PixelRect(0, 0, 18, 12)).Width == 18,
    "small target clamps pin width");
Check(!new PixelRect(9, 9, 4, 4).IsValid, "invalid rectangle rejected");
ClearAreaTests.Run(Check);
Check(PrivacyProfile.Locked.BlockPointer && !PrivacyProfile.Working.BlockPointer,
    "pointer policy independent of visual opacity");
try
{
    new PrivacyProfile(101, true).Validate();
    throw new Exception("FAIL: invalid opacity was accepted");
}
catch (ArgumentOutOfRangeException) { Check(true, "opacity validation"); }

string hash = new('a', 64);
var release = new ReleaseManifest(1, "0.2.0", "beta", "https://updates.example.com/curtain/0.2.0.exe",
    hash, 100_000, "key-2026", "not-yet-a-real-signature");
Check(release.Validate("updates.example.com").Count == 0, "release metadata format");
var malicious = release with { AssetUrl = "https://evil.example.com/payload.exe" };
Check(malicious.Validate("updates.example.com").Count > 0, "untrusted download host rejected");
var downgrade = release with { AssetUrl = "http://updates.example.com/payload.exe" };
Check(downgrade.Validate("updates.example.com").Count > 0, "non-HTTPS rejected");
var badhash = release with { Sha256 = "bad" };
Check(badhash.Validate("updates.example.com").Count > 0, "malformed hash rejected");
bool defaultOpacityUnchanged = Enumerable.Range(0, 256).All(alpha =>
    OverlayFadeCurve.VisibleAlpha(alpha, 1) == (byte)Math.Clamp(alpha, 1, 255));
Check(defaultOpacityUnchanged, "full frost preserves every existing visible alpha value");
Check(OverlayFadeCurve.VisibleAlpha(255, 0.75) == 191 &&
      OverlayFadeCurve.VisibleAlpha(255, 0.5) == 128 &&
      OverlayFadeCurve.VisibleAlpha(255, 0) == 1,
    "frost opacity scales visible coverage while retaining nonzero input-blocking alpha");
Check(OverlayFadeCurve.VisibleAlpha(0, 0.75) == 1 &&
      OverlayFadeCurve.VisibleAlpha(255, 0.75) == 191,
    "custom opacity keeps a nonzero first frame and the configured endpoint");
Check(OverlayFadeCurve.VisibleAlpha(OverlayFadeCurve.Sample(0, 255, 90, 180), 0.5) == 64 &&
      OverlayFadeCurve.VisibleAlpha(OverlayFadeCurve.Sample(255, 0, 90, 180), 0.5) == 64,
    "custom frost uses the same opacity on matching reveal and cover fade phases");

// Pure curve checks cover pre-first-Tick reversals without claiming HWND/UI validation.
Check(OverlayFadeCurve.DurationFor(0, 255) == 180.0 &&
      OverlayFadeCurve.Sample(0, 255, 0, 180) == 0 &&
      OverlayFadeCurve.Sample(0, 255, 180, 180) == 255,
    "normal overlay fade keeps 180 ms endpoints");
Check(OverlayFadeCurve.Sample(0, 255, 90, 180) == 127.5 &&
      OverlayFadeCurve.Sample(255, 0, 90, 180) == 127.5,
    "overlay fade midpoint and easing symmetry");
Check(OverlayFadeCurve.NearlyTransparent(OverlayFadeCurve.Sample(0, 255, 4, 180)) &&
      OverlayFadeCurve.NearlyTransparent(OverlayFadeCurve.Sample(0, 255, 10, 180)),
    "closing before first Tick can hide an almost-invisible overlay immediately");
Check(!OverlayFadeCurve.NearlyTransparent(OverlayFadeCurve.Sample(0, 255, 30, 180)) &&
      OverlayFadeCurve.DurationFor(OverlayFadeCurve.Sample(0, 255, 30, 180), 0) < 30,
    "pre-Tick late reversal samples elapsed time and shortens remaining fade");
double halfFade = OverlayFadeCurve.Sample(0, 255, 90, 180);
double reverseDuration = OverlayFadeCurve.DurationFor(halfFade, 0);
Check(reverseDuration == 90 &&
      OverlayFadeCurve.Sample(halfFade, 0, 0, reverseDuration) == halfFade &&
      OverlayFadeCurve.Sample(halfFade, 0, reverseDuration, reverseDuration) == 0,
    "halfway reversal is continuous and finishes over remaining distance");
Check(OverlayFadeCurve.Sample(20, 0, 1000, OverlayFadeCurve.DurationFor(20, 0)) == 0 &&
      OverlayFadeCurve.Sample(20, 255, -5, OverlayFadeCurve.DurationFor(20, 255)) == 20 &&
      OverlayFadeCurve.Sample(0, 0, 0, 0) == 0,
    "fade clamps late and early timestamps and handles zero distance");

var clearAcrylic = AcrylicToneProfile.FromStrength(45);
var strongerAcrylic = AcrylicToneProfile.FromStrength(88);
var strongestAcrylic = AcrylicToneProfile.FromStrength(98);
Check(clearAcrylic.TintOpacity < strongerAcrylic.TintOpacity &&
      strongerAcrylic.TintOpacity < strongestAcrylic.TintOpacity,
    "acrylic tint increases monotonically with strength");
Check(AcrylicToneProfile.FromStrength(-1) == clearAcrylic &&
      AcrylicToneProfile.FromStrength(999) == strongestAcrylic,
    "acrylic settings clamp outside slider range");
Check(strongestAcrylic.TintOpacity <= 1.0f &&
      clearAcrylic.LuminosityOpacity >= 0.0f &&
      clearAcrylic.LuminosityOpacity <= 1.0f,
    "acrylic controller parameters within unit interval");
var monitor = new PixelRect(0, 0, 1920, 1080);
var work = new PixelRect(0, 0, 1920, 1040);
var ordinary = new PixelRect(400, 200, 1000, 800);
var dock = PinPlacement.Calculate(ordinary, work, monitor, 96, false);
Check(!dock.IsInside && dock.Bounds == new PixelRect(664, 168, 736, 194),
    "handle centered outside ordinary window with six pixel host gap");
var stacked = PinPlacement.Calculate(ordinary, work, monitor, 96, false, outsideOccupied: true);
Check(stacked.IsInside && stacked.Bounds == new PixelRect(664, 200, 736, 226) &&
      PinPlacement.RevealBounds(stacked, ordinary, work, 96) == new PixelRect(400, 200, 1000, 210),
    "stacked window clips the handle at its own edge and reveals across the full top");
var edgeSpanning = ordinary with { Left = -120, Top = -4 };
var edgePin = PinPlacement.Calculate(edgeSpanning, work, monitor, 144, false);
Check(edgePin.Bounds.Top == work.Top &&
      PinPlacement.RevealBounds(edgePin, edgeSpanning, work, 144) == new PixelRect(0, 0, 1000, 15),
    "reveal strip scales with DPI and is clipped to the visible part of the window");
Check(!PinPlacement.RevealBounds(dock, ordinary, work, 96).IsValid,
    "an outward window handle needs no reveal edge");
var atTop = PinPlacement.Calculate(ordinary with { Top = 0 }, work, monitor, 96, false);
Check(atTop.IsInside && atTop.Bounds.Top == 0, "top edge falls back inside work area");
var maximized = PinPlacement.Calculate(new PixelRect(-8, -8, 1928, 1048), work, monitor, 96, true);
Check(maximized.IsInside && maximized.Bounds.Top >= work.Top && maximized.Bounds.Right <= work.Right,
    "maximized handle stays reachable in work area");
var fullScreen = PinPlacement.Calculate(monitor, work, monitor, 96, false);
Check(fullScreen.IsFullScreen && fullScreen.IsInside && fullScreen.Bounds.Top == 0,
    "full screen handle uses inward placement");
var negativeMonitor = new PixelRect(-1920, -100, 0, 980);
var negativeDock = PinPlacement.Calculate(bounds, negativeMonitor, negativeMonitor, 96, false);
Check(!negativeDock.IsInside && negativeDock.Bounds.Left == -736 && negativeDock.Bounds.Top == -12,
    "negative screen coordinates preserve outside center");
var scaled = PinPlacement.Calculate(ordinary, work, monitor, 144, false);
Check(scaled.Bounds.Width == 108 && scaled.Bounds.Height == 39 && scaled.Bounds.Bottom == 191,
    "150 percent dpi scales hit area and gap");
var tiny = PinPlacement.Calculate(new PixelRect(0, 0, 18, 12), work, monitor, 96, false);
Check(tiny.IsInside && tiny.Bounds == new PixelRect(0, 0, 18, 12),
    "tiny target clamps handle dimensions and position");
var moved = PinPlacement.Calculate(new PixelRect(500, 300, 1100, 900), work, monitor, 96, false);
Check(moved.Bounds.Left - dock.Bounds.Left == 100 && moved.Bounds.Top - dock.Bounds.Top == 100,
    "handle follows target translation");
var resized = PinPlacement.Calculate(ordinary with { Right = 1200 }, work, monitor, 96, false);
Check(resized.Bounds.Left == dock.Bounds.Left + 100 && resized.Bounds.Top == dock.Bounds.Top,
    "handle recenters after horizontal resize");
Check(PinPlacement.Calculate(ordinary, work, monitor, 96, false) == dock,
    "restored ordinary position returns handle outside");
var registry = new TargetRegistry();
var idA = new WindowIdentity(101, 7, 9, "TestWindow", 1000);
var a = registry.Attach(idA);
var b = registry.Attach(idA with { Handle = 102 });
var c = registry.Attach(new WindowIdentity(103, 8, 10, "Browser", 2000));
Check(registry.Targets.Count == 3 && registry.Targets.All(t => t.IsClosed), "three independent sessions initially closed");
Check(ReferenceEquals(a, registry.Attach(idA)) && registry.Targets.Count == 3, "duplicate hwnd reuses existing session");
a.SetClosed(false);
Check(!a.IsClosed && b.IsClosed && c.IsClosed, "same process windows have independent curtain state");
b.SetSuspended(true);
Check(b.IsSuspended && !a.IsSuspended && b.IsClosed, "minimize suspends one target without losing closed state");
registry.SetAllClosed(false);
Check(registry.Targets.All(t => !t.IsClosed), "open all changes every registered session");
registry.SetAllClosed(true);
Check(registry.Targets.All(t => t.IsClosed) && b.IsSuspended, "close all preserves suspension state");
Check(registry.Remove(c) && registry.Targets.Count == 2 && a.IsClosed && b.IsClosed, "detach leaves other targets intact");
var replacement = registry.Attach(idA with { ProcessId = 99, ProcessStartTicks = 5000 });
Check(!ReferenceEquals(replacement, a) && registry.Targets.Count == 2, "hwnd reused by different process replaces stale identity");
Check(!registry.Remove(a) && registry.Targets.Contains(replacement), "late stale cleanup cannot remove new session");
var changedClass = registry.Attach(replacement.Identity with { ClassName = "NewWindow" });
Check(!ReferenceEquals(changedClass, replacement), "class change invalidates same hwnd identity");
var restarted = registry.Attach(changedClass.Identity with { ProcessStartTicks = 6000 });
Check(!ReferenceEquals(restarted, changedClass), "recycled pid with new process start invalidates identity");
Check(registry.Remove(restarted) && registry.Remove(b) && registry.Targets.Count == 0, "all resources can be removed from model");

var gesture = new DragGesture(new PixelPoint(30, 40), new PixelRect(-500, 100, 100, 700), 2, 3);
Check(gesture.Move(new PixelPoint(32, 43)) is null && !gesture.IsDragging, "press jitter within system thresholds is a click");
Check(gesture.Move(new PixelPoint(33, 40)) == new PixelRect(-497, 100, 103, 700), "horizontal threshold starts physical coordinate drag");
Check(gesture.Move(new PixelPoint(-20, -10)) == new PixelRect(-550, 50, 50, 650), "drag uses original rect and absolute screen delta");
gesture.End();
Check(!gesture.IsActive && !gesture.IsDragging && gesture.Move(new PixelPoint(500, 500)) is null, "release or lost capture ends further movement");
var vertical = new DragGesture(new PixelPoint(0, 0), ordinary, 4, 4);
Check(vertical.Move(new PixelPoint(0, 5)) == new PixelRect(400, 205, 1000, 805), "vertical threshold starts drag independently");
var reachable = DragGesture.KeepReachable(new PixelRect(-2500, -500, -1900, 100), negativeMonitor, 64, 32);
Check(reachable.Left == -2456 && reachable.Top == -100 && reachable.Width == 600, "offscreen drag retains reachable strip on negative monitor");
var bottomDrag = DragGesture.KeepReachable(new PixelRect(2200, 1200, 2800, 1800), work, 64, 32);
Check(bottomDrag.Left == 1856 && bottomDrag.Top == 1008, "drag clamps right and bottom reachability");
Check(DragGesture.CanMove(ordinary, work, monitor, false, 96), "ordinary window can drag");
Check(!DragGesture.CanMove(monitor, work, monitor, false, 96) &&
      !DragGesture.CanMove(ordinary, work, monitor, true, 96), "maximized and full screen do not partially move");
Check(!DragGesture.CanMove(new PixelRect(0, 0, 960, 1040), work, monitor, false, 96), "half screen snap is conservatively refused");
Check(SelectionOutline.StrokePixels(96) == 2 && SelectionOutline.StrokePixels(120) == 3 &&
      SelectionOutline.StrokePixels(144) == 3, "outline thickness scales at 100 125 150 percent dpi");
Check(SelectionOutline.StrokePixels(0) == 2, "outline unknown dpi falls back to 96");
Check(SelectionOutline.IsBorderPixel(0, 20, 100, 100, 2) &&
      SelectionOutline.IsBorderPixel(99, 20, 100, 100, 2) &&
      !SelectionOutline.IsBorderPixel(50, 50, 100, 100, 2), "outline is only border with transparent interior");
Check(!SelectionOutline.IsBorderPixel(-1, 0, 100, 100, 2), "outline excludes out of bounds pixels");

var gate = new SelectionInputGate();
Check(gate.Handle(0x201, true) == new SelectionMouseResult(true, SelectionOutcome.None), "selection consumes left down without binding early");
Check(gate.Handle(0x200, true).Suppress == false && gate.HasHeldButton, "selection passes movement and retains down state");
Check(gate.Handle(0x202, true) == new SelectionMouseResult(true, SelectionOutcome.Confirm) && !gate.HasHeldButton,
    "selection consumes matching left up and confirms once");
Check(!gate.Handle(0x202, true).Suppress, "selection does not consume unmatched button release");
Check(gate.Handle(0x204, true).Suppress && gate.Handle(0x205, true).Outcome == SelectionOutcome.Cancel,
    "right down and up are swallowed before cancel");
gate.Handle(0x201, true);
Check(gate.Handle(0x202, false) == new SelectionMouseResult(true, SelectionOutcome.None), "cancel drains held left release without confirmation");
Check(!gate.Handle(0x201, false).Suppress && !gate.Handle(0x20A, true).Suppress,
    "inactive selector and unrelated wheel are not intercepted");
gate.Handle(0x201, true); gate.Handle(0x204, true);
Check(gate.Handle(0x202, true).Outcome == SelectionOutcome.None && gate.HasHeldButton,
    "right button held prevents accidental left confirmation");
Check(gate.Handle(0x205, true).Outcome == SelectionOutcome.Cancel && !gate.HasHeldButton,
    "mixed button cancellation drains both buttons");
var threadChanged = registry.Attach(idA with { ThreadId = 100 });
var threadReused = registry.Attach(threadChanged.Identity with { ThreadId = 101 });
Check(!ReferenceEquals(threadChanged, threadReused) && !registry.Remove(threadChanged),
    "window thread identity change protects new session from stale cleanup");
var rawFrame = new PixelRect(-508, 92, 108, 708);
var visibleFrame = new PixelRect(-500, 100, 100, 700);
var translatedFrame = DragGesture.TranslateVisibleBounds(rawFrame, visibleFrame, new PixelRect(-608, 292, 8, 908));
Check(translatedFrame == new PixelRect(-600, 300, 0, 900),
    "batched drag preserves raw to DWM frame offsets at negative coordinates");
Check(translatedFrame.Width == visibleFrame.Width && translatedFrame.Height == visibleFrame.Height,
    "drag translation keeps visible size rather than copying invisible frame margins");
Check(DragGesture.TranslateVisibleBounds(rawFrame, visibleFrame, rawFrame) == visibleFrame,
    "zero drag delta leaves DWM visible geometry unchanged");

string settingsDirectory = Path.Combine(Path.GetTempPath(), $"Curtain-settings-test-{Guid.NewGuid():N}");
try
{
    var settingsStore = new CurtainUserSettingsStore(settingsDirectory);
    var defaults = settingsStore.Load();
    Check(!defaults.RecoveredFromInvalidFile && !defaults.Settings.StartWithWindows && defaults.Settings.Hotkey.Enabled &&
          defaults.Settings.Hotkey.VirtualKey == 0x53 && defaults.Settings.Hotkey.Modifiers == HotkeyModifier.Alt && defaults.Settings.AutoDownloadUpdates,
        "first-run preferences default to disabled startup, Alt+S picker, and automatic update downloads");
    Check(defaults.Settings.BlurPreset == OverlayBlurPreset.Standard && defaults.Settings.Language == AppLanguage.System,
        "blur and language preferences default to Standard and System");
    Check(OverlayBlurPreset.Amount(OverlayBlurPreset.Light) == 2.0f &&
          OverlayBlurPreset.Amount(OverlayBlurPreset.Standard) == 5.0f &&
          OverlayBlurPreset.Amount(OverlayBlurPreset.Strong) == 9.0f,
        "blur presets map to the required Gaussian amounts");
    Check(CurtainUserSettingsStore.IsValidHotkey(defaults.Settings.Hotkey), "default global hotkey is valid");
    Check(!CurtainUserSettingsStore.IsValidHotkey(new GlobalHotkeySettings(true, 0, 0x78)),
        "global hotkey requires a modifier and a supported key");
    Check(CurtainUserSettingsStore.IsValidHotkey(new GlobalHotkeySettings(true, HotkeyModifier.Windows, 0x78)),
        "global hotkey supports the Windows key modifier");
    var settings = defaults.Settings with
    {
        StartWithWindows = true,
        AutoDownloadUpdates = false,
        BlurPreset = OverlayBlurPreset.Strong,
        Language = AppLanguage.English,
        Hotkey = new GlobalHotkeySettings(true, HotkeyModifier.Control | HotkeyModifier.Shift, 0x77)
    };
    settingsStore.Save(settings);
    var saved = settingsStore.Load();
    string json = File.ReadAllText(Path.Combine(settingsDirectory, "settings.json"));
    Check(saved.Settings.StartWithWindows && !saved.Settings.AutoDownloadUpdates && saved.Settings.Hotkey.VirtualKey == 0x77 &&
          saved.Settings.BlurPreset == OverlayBlurPreset.Strong && saved.Settings.Language == AppLanguage.English,
        "user preferences, including blur and language, survive reload");
    Check(!json.Contains("Private Canary Chat Title", StringComparison.Ordinal) &&
          !json.Contains("WindowHandle", StringComparison.OrdinalIgnoreCase) &&
          !json.Contains("ProcessId", StringComparison.OrdinalIgnoreCase) &&
          !json.Contains("SavedTargets", StringComparison.Ordinal) &&
          !json.Contains("WindowClass", StringComparison.Ordinal) &&
          !json.Contains("MinimizeToTray", StringComparison.Ordinal),
        "settings contain no window identity or tray behavior fields");
    settingsStore.Save(settings with { Hotkey = settings.Hotkey with { Enabled = false } });
    Check(settingsStore.Load().Settings.Hotkey is { Enabled: true, VirtualKey: 0x77 },
        "picker shortcut stays enabled while saving its custom combination");
    File.WriteAllText(Path.Combine(settingsDirectory, "settings.json"),
        "{\"SchemaVersion\":1,\"Hotkey\":{\"Enabled\":false,\"Modifiers\":6,\"VirtualKey\":119}}");
    var oldDisabledShortcut = settingsStore.Load();
    Check(!oldDisabledShortcut.RecoveredFromInvalidFile &&
          oldDisabledShortcut.Settings.Hotkey is { Enabled: true, Modifiers: 6, VirtualKey: 119 },
        "legacy disabled picker shortcut becomes enabled without replacing its custom combination");
    File.WriteAllText(Path.Combine(settingsDirectory, "settings.json"),
        "{\"SchemaVersion\":1,\"StartWithWindows\":false,\"Hotkey\":{\"Enabled\":true,\"Modifiers\":6,\"VirtualKey\":120}}");
    var legacySettings = settingsStore.Load();
    Check(!legacySettings.RecoveredFromInvalidFile && legacySettings.Settings.AutoDownloadUpdates &&
          legacySettings.Settings.BlurPreset == OverlayBlurPreset.Standard && legacySettings.Settings.Language == AppLanguage.System,
        "legacy settings without new preferences retain compatible defaults");
    File.WriteAllText(Path.Combine(settingsDirectory, "settings.json"),
        "{\"SchemaVersion\":1,\"StartWithWindows\":true,\"AutoDownloadUpdates\":false,\"Hotkey\":{\"Enabled\":true,\"Modifiers\":6,\"VirtualKey\":120},\"AutoProtection\":{\"Enabled\":true,\"IdleMinutes\":5,\"Scope\":1},\"BlurPreset\":\"Ultra\",\"Language\":\"fr-FR\"}");
    var normalizedSettings = settingsStore.Load();
    Check(!normalizedSettings.RecoveredFromInvalidFile && normalizedSettings.Settings.StartWithWindows &&
          !normalizedSettings.Settings.AutoDownloadUpdates && normalizedSettings.Settings.AutoProtection.Enabled &&
          normalizedSettings.Settings.AutoProtection.Scope == AutoProtectionScope.AllDisplays &&
          normalizedSettings.Settings.BlurPreset == OverlayBlurPreset.Standard && normalizedSettings.Settings.Language == AppLanguage.System,
        "invalid blur or language preferences normalize without resetting other settings");
    File.WriteAllText(Path.Combine(settingsDirectory, "settings.json"), "{ invalid json");
    var recovered = settingsStore.Load();
    Check(recovered.RecoveredFromInvalidFile && !recovered.Settings.StartWithWindows,
        "invalid settings recover to safe defaults without restoring stale windows");
}
finally
{
    if (Directory.Exists(settingsDirectory)) Directory.Delete(settingsDirectory, true);
}


// B3.8: keep the old settings schema compatible and validate idle options.
var autoDefaults = new CurtainUserSettingsStore(Path.Combine(Path.GetTempPath(), "curtain-b38-default-" + Guid.NewGuid().ToString("N"))).Load().Settings.AutoProtection;
Check(!autoDefaults.Enabled && autoDefaults.IdleMinutes == 2 && autoDefaults.Scope == AutoProtectionScope.AddedWindows,
    "idle protection opt-in defaults");
var b38Directory = Path.Combine(Path.GetTempPath(), "curtain-b38-settings-" + Guid.NewGuid().ToString("N"));
try
{
    var b38Store = new CurtainUserSettingsStore(b38Directory);
    Check(b38Store.Load().Settings.DiagnosticsEnabled && b38Store.Load().Settings.IncludeRawEtw,
        "new profiles enable local diagnostics and raw trace attachment by default");
    Check(b38Store.Load().Settings.WindowProtection is { BlurAmount: 10, AllowClickThrough: false },
        "a fresh settings directory defaults to medium blur with click-through off");
    b38Store.Save(new CurtainUserSettings { DiagnosticsEnabled = false, IncludeRawEtw = false });
    Check(!b38Store.Load().Settings.DiagnosticsEnabled && !b38Store.Load().Settings.IncludeRawEtw,
        "diagnostic opt-out survives the actual settings store");
    File.WriteAllText(Path.Combine(b38Directory, "settings.json"), "{}");
    Check(b38Store.Load().Settings.DiagnosticsEnabled && b38Store.Load().Settings.IncludeRawEtw,
        "legacy settings without diagnostic preferences use enabled defaults");
    var custom = new CurtainUserSettings { AutoProtection = new AutoProtectionSettings(true, 5, AutoProtectionScope.AllDisplays) };
    foreach (int seconds in new[] { 10, 30, 60, 120, 180, 300, 600 })
    {
        var timing = custom.AutoProtection with { IdleMinutes = seconds / 60d };
        b38Store.Save(custom with { AutoProtection = timing });
        var restored = b38Store.Load().Settings.AutoProtection;
        var cooldown = new IdleProtectionRearm();
        cooldown.Resume(0);
        Check(restored == timing && TimeSpan.FromMinutes(restored.IdleMinutes) == TimeSpan.FromSeconds(seconds)
            && !cooldown.AllowsActivation(seconds * 1000 - 1, restored.IdleMinutes)
            && cooldown.AllowsActivation(seconds * 1000, restored.IdleMinutes), $"idle threshold {seconds}s");
    }
    b38Store.Save(custom);
    Check(b38Store.Load().Settings.AutoProtection == custom.AutoProtection, "idle protection preferences roundtrip");
    Check(b38Store.Load().Settings.ManualScreenTarget.Includes(false, null),
        "older profiles default to manually protecting all displays");
    var secondary = new ScreenProtectionTarget(DisplayId: "monitor-b", DisplayLabel: "Display 2");
    var primary = new ScreenProtectionTarget(PrimaryOnly: true);
    b38Store.Save(custom with
    {
        ManualScreenTarget = secondary,
        AutoProtection = custom.AutoProtection with { DisplayTarget = primary }
    });
    var displaySettings = b38Store.Load().Settings;
    Check(displaySettings.ManualScreenTarget == secondary && displaySettings.AutoProtection.DisplayTarget == primary,
        "independent manual and idle display selections survive settings reload");
    Check(secondary.Includes(false, "MONITOR-B") && !secondary.Includes(true, "monitor-a") &&
          !secondary.Includes(false, "same-display-number") && !secondary.Includes(false, null),
        "specific display identity matches without falling back when disconnected");
    Check(primary.Includes(true, "monitor-a") && !primary.Includes(false, "monitor-b"),
        "primary display selection follows the current Windows primary role");
    b38Store.Save(custom with { WindowProtection = new WindowProtectionSettings(20, true, 0.87) });
    Check(b38Store.Load().Settings.WindowProtection is { BlurAmount: 20, AllowClickThrough: true, GentleAmount: 0.87 },
        "saved blur, click-through, and fine adjustment override first-run defaults");
    b38Store.Save(custom with { PrivacyHotkey = new GlobalHotkeySettings(true, HotkeyModifier.Alt, 0x42) });
    Check(b38Store.Load().Settings.PrivacyHotkey.VirtualKey == 0x42,
        "privacy shortcut persists through the actual settings store");
    try { b38Store.Save(custom with { PrivacyHotkey = custom.Hotkey });
        throw new Exception("FAIL: duplicate shortcuts accepted"); }
    catch (ArgumentException) { Check(true, "settings store rejects duplicate picker and privacy shortcuts"); }

    try { b38Store.Save(custom with { AutoProtection = new AutoProtectionSettings(true, -1, AutoProtectionScope.AllDisplays) });
        throw new Exception("FAIL: invalid idle minutes"); }
    catch (ArgumentException) { Check(true, "invalid idle period rejected"); }
}
finally { if (Directory.Exists(b38Directory)) Directory.Delete(b38Directory, true); }

// The three-node selector has a saved light preference and two fixed stronger levels.
var lightPreference = WindowBlurScale.Normalize(new WindowProtectionSettings(1.37));
Check(lightPreference.BlurAmount == 1.37 && lightPreference.GentleAmount == 1.37,
    "light selection remembers its fine value");
var mediumPreference = WindowBlurScale.Normalize(lightPreference with { BlurAmount = 10 });
var strongPreference = WindowBlurScale.Normalize(mediumPreference with { BlurAmount = 20 });
Check(mediumPreference.GentleAmount == 1.37 && strongPreference.GentleAmount == 1.37,
    "medium and strong selections preserve saved light value");
Check(WindowBlurScale.Normalize(strongPreference with { BlurAmount = strongPreference.GentleAmount }) == lightPreference,
    "returning to light restores the user's fine preference");
Check(WindowBlurScale.Normalize(5) == 10 && WindowBlurScale.Normalize(15) == 20,
    "legacy intermediate blur values migrate to discrete levels");
Check(WindowBlurScale.Normalize(new WindowProtectionSettings(20, false, double.NaN)).GentleAmount == 1.5,
    "invalid saved light preference falls back safely");
var customPreference = new WindowProtectionSettings(10, true, 0.84);
Check(WindowBlurScale.Resolve(strongPreference, customPreference) == customPreference &&
    WindowBlurScale.Resolve(strongPreference, null) == strongPreference,
    "window overrides and restored inheritance retain their own light preferences");
var profileJson = System.Text.Json.JsonSerializer.Serialize(strongPreference);
Check(System.Text.Json.JsonSerializer.Deserialize<WindowProtectionSettings>(profileJson) == strongPreference,
    "light preference survives serialized strong selection");
Check(WindowBlurScale.Normalize(double.NaN) == 20 && WindowBlurScale.Normalize(-1) == 0,
    "invalid blur values normalized safely");
var hoverDefaults = mediumPreference with { HoverReveal = HoverRevealMode.Pointer, HoverRadius = 144 };
Check(WindowBlurScale.Normalize(hoverDefaults) == hoverDefaults &&
    WindowBlurScale.Resolve(hoverDefaults, customPreference) == customPreference &&
    WindowBlurScale.Resolve(hoverDefaults, null) == hoverDefaults,
    "hover mode and radius follow global protection unless the application overrides them");
var previousProfile = System.Text.Json.JsonSerializer.Deserialize<WindowProtectionSettings>(
    """{"BlurAmount":10,"AllowClickThrough":false,"GentleAmount":1.5}""")!;
Check(previousProfile.HoverReveal == HoverRevealMode.Off &&
    previousProfile.HoverRadius == WindowProtectionSettings.DefaultHoverRadius &&
    WindowBlurScale.Normalize(previousProfile with { HoverReveal = (HoverRevealMode)7 }).HoverReveal == HoverRevealMode.Off,
    "older profiles and unknown hover modes preserve the safe defaults");
Check(WindowBlurScale.Normalize(hoverDefaults with { HoverRadius = -1 }).HoverRadius ==
      WindowProtectionSettings.MinimumHoverRadius &&
      WindowBlurScale.Normalize(hoverDefaults with { HoverRadius = int.MaxValue }).HoverRadius ==
      WindowProtectionSettings.MaximumHoverRadius,
    "saved hover radius stays within the slider limits");
var hover = new HoverRevealState();
var cursor = new PixelPoint(80, 40);
Check(hover.Update(cursor, true), "first valid hover begins reveal without a dwell");
Check(!hover.Update(null, true) && hover.Update(cursor, true),
    "occlusion or leaving restores blur and re-entry can reveal immediately");
Check(!hover.Update(cursor, false) && hover.Update(cursor, true),
    "full-screen protection suspends transient reveal until eligible again");
hover.Reset(cursor);
Check(!hover.Update(cursor, true) && hover.Update(new PixelPoint(81, 40), true),
    "closing covers the stationary pointer and a movement inside can reveal immediately");
var typing = new HoverTypingState();
var editorBounds = new PixelRect(-600, 100, 100, 650);
var editingPointer = new PixelPoint(-380, 484);
var insertionPoint = new PixelPoint(-355, 486);
var clickedInput = new PixelPoint(-162, 530);
typing.NoteKeyboardInput(editingPointer, 100);
Check(typing.Sample(editingPointer, editorBounds, insertionPoint, clickedInput, false, 100) ==
    (insertionPoint, HoverTypingSource.Caret), "typing follows a native caret immediately");
typing.Reset();
typing.NoteKeyboardInput(editingPointer, 200);
Check(typing.Sample(editingPointer, editorBounds, null, clickedInput, true, 200) ==
    (clickedInput, HoverTypingSource.InputAnchor), "a custom-drawn caret uses the last clicked input position instead of the IME window");
typing.NoteKeyboardInput(editingPointer, 310);
Check(typing.Sample(editingPointer, editorBounds, null, clickedInput, false, 330) ==
    (clickedInput, HoverTypingSource.InputAnchor), "committing a candidate keeps the actual input anchor");
var wrapped = new PixelPoint(-532, 522);
Check(typing.Sample(editingPointer, editorBounds, wrapped, clickedInput, false, 450) ==
    (wrapped, HoverTypingSource.Caret), "a new caret line can replace the previous IME anchor");
Check(typing.Sample(new PixelPoint(-379, 484), editorBounds, wrapped, clickedInput, true, 460) is null,
    "moving the mouse hands back control even while the caret and IME remain active");
Check(typing.Sample(editingPointer, editorBounds, null, clickedInput, false, 3000) ==
    (wrapped, HoverTypingSource.Held), "pausing to read keeps the last confirmed text position");
Check(typing.Sample(editingPointer, new(0, 0, 100, 100), wrapped, clickedInput, true, 460) is null,
    "a pointer outside the protected window cannot retain the typing reveal");
typing.Reset();
Check(typing.Sample(editingPointer, editorBounds, wrapped, clickedInput, true, 460) is null,
    "a focus or protection reset discards the previous typing position");
typing.NoteKeyboardInput(editingPointer, 100);
Check(typing.Sample(editingPointer, editorBounds, null, null, false, 2000) is null,
    "keyboard activity without any editable position does not pin the reveal indefinitely");
Check(typing.Sample(editingPointer, editorBounds, null, null, true, 2100) ==
    (editingPointer, HoverTypingSource.Held) &&
    typing.Sample(editingPointer, editorBounds, null, null, false, 4000) ==
    (editingPointer, HoverTypingSource.Held), "an IME transition can hold an existing reveal without choosing its position");
var chatFrame = new PixelRect(1981, 397, 2896, 1057);
var emojiPanel = new PixelRect(2087, 514, 2601, 1028);
Check(EmojiPanelRule.IdentifyTarget("Weixin", "Qt51514QWindowIcon") == EmojiPanelKind.WeChat &&
    EmojiPanelRule.IdentifyTarget("WXWork", "WeWorkWindow") == EmojiPanelKind.WeCom &&
    EmojiPanelRule.IdentifyTarget("Other", "Qt51514QWindowIcon") == EmojiPanelKind.None &&
    EmojiPanelRule.IdentifyTarget("Weixin", "Qt51514QWindowToolSaveBits") == EmojiPanelKind.None,
    "emoji exception is offered for known chat window families");
Check(EmojiPanelRule.IsWeChatPanelBounds(chatFrame, emojiPanel, 96) &&
    EmojiPanelRule.IsWeChatPanelBounds(new(0, 0, 1372, 990), new(159, 176, 930, 947), 144) &&
    !EmojiPanelRule.IsWeChatPanelBounds(chatFrame, new(2087, 872, 2439, 1008), 96) &&
    !EmojiPanelRule.IsWeChatPanelBounds(chatFrame, new(2087, 214, 2601, 728), 96),
    "WeChat panel footprint accepts DPI scaling and rejects other same-class tools");
Check(CurtainUserSettingsStore.IsValidHotkey(new GlobalHotkeySettings(true, HotkeyModifier.Windows | HotkeyModifier.Alt, 0x20)),
    "keyboard editor accepts Windows Alt Space");
Check(!CurtainUserSettingsStore.IsValidHotkey(new GlobalHotkeySettings(true, HotkeyModifier.Control, 0x7B)),
    "keyboard editor still excludes debugger-reserved F12");
var legacyHotkeys = System.Text.Json.JsonSerializer.Deserialize<CurtainUserSettings>("{}");
Check(legacyHotkeys!.PrivacyHotkey.VirtualKey == 0x28 && legacyHotkeys.PrivacyHotkey.Modifiers == HotkeyModifier.Control,
    "missing privacy shortcut uses new Ctrl Down default");
Check(CurtainUserSettingsStore.IsValidHotkey(legacyHotkeys.PrivacyHotkey), "arrow-key privacy default is valid");
var explicitlySavedLegacy = System.Text.Json.JsonSerializer.Deserialize<CurtainUserSettings>(
    "{\"Hotkey\":{\"Enabled\":true,\"Modifiers\":6,\"VirtualKey\":120},\"PrivacyHotkey\":{\"Enabled\":true,\"Modifiers\":6,\"VirtualKey\":121}}");
Check(explicitlySavedLegacy!.Hotkey.VirtualKey == 0x78 && explicitlySavedLegacy.PrivacyHotkey.VirtualKey == 0x79 &&
      explicitlySavedLegacy.PrivacyHotkey.Modifiers == (HotkeyModifier.Control | HotkeyModifier.Shift),
    "explicitly saved old shortcuts remain unchanged");
Check(!CurtainUserSettingsStore.IsSameShortcut(new GlobalHotkeySettings(true, HotkeyModifier.Control, 0x41),
    new GlobalHotkeySettings(true, HotkeyModifier.Alt, 0x41)), "same key with different modifiers is a distinct shortcut");
Check(CurtainUserSettingsStore.IsSameShortcut(new GlobalHotkeySettings(false, HotkeyModifier.Control, 0x41),
    new GlobalHotkeySettings(true, HotkeyModifier.Control, 0x41)), "duplicate shortcut detection is independent of enabled state");
var dualShortcutJson = System.Text.Json.JsonSerializer.Serialize(new CurtainUserSettings
    { PrivacyHotkey = new GlobalHotkeySettings(true, HotkeyModifier.Alt | HotkeyModifier.Shift, 0x42) });
Check(System.Text.Json.JsonSerializer.Deserialize<CurtainUserSettings>(dualShortcutJson)!.PrivacyHotkey.VirtualKey == 0x42,
    "custom privacy shortcut survives serialization");
passed += ProtectedAppRuleTests.Run();
passed += FullscreenInteractionTests.Run();
passed += AutoBindWindowPolicyTests.Run();
Console.WriteLine($"OK: {passed} assertions passed.");
