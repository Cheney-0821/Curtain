using System.Runtime.InteropServices;
using System.Diagnostics;
using Curtain.App.Interop;
using Curtain.App.Windows;
using Curtain.Core.Geometry;
using Curtain.Core.Protection;
using Curtain.Core.Sessions;
using Curtain.Core.Settings;
using Microsoft.UI.Dispatching;

namespace Curtain.App.Services;

internal sealed partial class CurtainSession : IDisposable
{
    private const int PinIntroMs = 1500, PinLeaveDelayMs = 1000;
    private CurtainWindow? _curtain;
    private PinWindow? _pin;
    private WindowHooks? _hooks;
    private DragGesture? _drag;
    private (DockedPin Placement, PixelRect Target, int Dpi)? _lastPlacement;
    private readonly DispatcherQueueTimer _pinHoverTimer;
    private PixelRect _pinRevealBounds;
    private long _pinKeepVisibleUntil;
    private readonly string? _popupClass;
    private nint _relatedPopup;
    private bool _keepEmojiPanelClear;
    private (nint Handle, string Outcome)? _lastEmojiPanelPlacement;
    private bool _disposed;
    private bool? _lastClosed;
    private bool? _lastAppliedProtectionState;
    private WindowProtectionSettings _defaults;
    internal WindowProtectionSettings? CustomProtection { get; private set; }
    internal WindowProtectionSettings EffectiveProtection => WindowBlurScale.Resolve(_defaults, CustomProtection);
    private Process? _process;
    private string _applicationName = string.Empty;
    internal string SessionId { get; } = Guid.NewGuid().ToString("N");
    private readonly string _operationId;
    private string? _ruleId;
    internal string OperationId => _operationId;
    internal string? RuleId => _ruleId;
    internal Guid? RememberedRuleId => Guid.TryParse(_ruleId, out var id) ? id : null;
    internal int RegionSlot { get; private set; } = -1;
    internal EmojiPanelKind EmojiPanelProfile { get; }
    internal void AssociateRememberedRule(ProtectedAppRule rule, int slot)
    {
        if (_disposed || (RememberedRuleId == rule.RuleId && RegionSlot == slot)) return;
        _ruleId = rule.RuleId.ToString("N");
        RegionSlot = slot;
        _keepEmojiPanelClear = rule.KeepEmojiPanelClear == true;
        _curtain?.AssociateRememberedRule(_ruleId);
        var layouts = (rule.ClearLayouts ?? []).Where(layout => string.Equals(
            layout.WindowClass, Target.Identity.ClassName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (layouts.FirstOrDefault(layout => layout.Slot == slot) is { } saved)
            _curtain?.RestoreClearRegions(saved.Restore(ambiguous: layouts.Length > 1));
    }

    internal WindowClearLayout CaptureClearLayout(bool requiresConfirmation) =>
        new(Target.Identity.ClassName, RegionSlot, _curtain?.CaptureClearRegions() ?? [], requiresConfirmation);

    internal nint Handle => (nint)Target.Identity.Handle;
    public ProtectedTarget Target { get; }
    public ProtectedWindowItem Item { get; }
    public bool IsDestroyed => _disposed || _hooks?.IsDestroyed == true;
    public event Action<CurtainSession, string>? Ended;
    internal event Action<CurtainSession, PixelPoint, nint>? ProtectionMenuRequested;
    internal event Action<CurtainSession>? ClearRegionsChanged;
    public event Action<string>? Notice;
    internal bool WaitForFirstFrame(Action callback) => _curtain?.WaitForFirstFrame(callback) == true;

    internal CurtainSession(ProtectedTarget target, DispatcherQueue dispatcher, WindowProtectionSettings defaults,
        bool initiallyClosed = true, WindowProtectionSettings? customProtection = null,
        string? operationId = null, ProtectedAppRule? rule = null, int regionSlot = -1)
    {
        _operationId = operationId ?? CurtainDiagnostics.NewOperationId();
        _ruleId = rule?.RuleId.ToString("N");
        _defaults = defaults;
        CustomProtection = customProtection is null ? null : WindowBlurScale.Normalize(customProtection);
        Target = target;
        Target.SetClosed(initiallyClosed);
        Item = new(this, Localization.LocalizationService.Get("ProtectedApplication"));
        _pinHoverTimer = dispatcher.CreateTimer();
        _pinHoverTimer.Interval = TimeSpan.FromMilliseconds(32);
        _pinHoverTimer.Tick += OnPinHover;
        string stage = "process-open";
        CurtainDiagnostics.Write("session.create.started", operationId: _operationId,
            stage: stage, reasonCode: initiallyClosed ? "InitiallyClosed" : "InitiallyOpen",
            hwnd: target.Identity.Handle, targetProcessId: (int)target.Identity.ProcessId,
            sessionId: SessionId, ruleId: _ruleId);
        try
        {
            _process = Process.GetProcessById((int)target.Identity.ProcessId);
            if (_process.StartTime.ToUniversalTime().Ticks != target.Identity.ProcessStartTicks)
                throw new InvalidOperationException("目标进程已经更换。");
            _ = _process.Handle;
            _applicationName = ReadApplicationName(_process);
            string processName = _process.ProcessName;
            EmojiPanelProfile = EmojiPanelRule.IdentifyTarget(processName, target.Identity.ClassName);
            _popupClass = EmojiPanelProfile switch
            {
                EmojiPanelKind.WeChat => target.Identity.ClassName[..^"Icon".Length] + "ToolSaveBits",
                EmojiPanelKind.WeCom => "WeWorkEmotionWindow",
                _ => null
            };
            stage = "curtain-window-create";
            _curtain = new CurtainWindow(dispatcher, Target.Identity.Handle, Target.Identity.ProcessId,
                _operationId, SessionId, _ruleId);
            _curtain.RenderFailed += OnRenderFailed;
            _curtain.FirstFramePresented += OnFirstFramePresented;
            _curtain.SurfacePressed += OnPressed;
            _curtain.SurfaceMoved += OnMoved;
            _curtain.SurfaceEnded += CancelGesture;
            _curtain.ProtectionMenuRequested += RequestProtectionMenu;
            _curtain.ClearRegionsChanged += OnClearRegionsChanged;
            if (rule is not null) AssociateRememberedRule(rule, regionSlot);
            _pin = new PinWindow();
            _pin.ToggleRequested += Toggle;
            _pin.ContextMenuRequested += RequestPinMenu;
            stage = "owner-assignment";
            AssignOverlayOwner(_curtain.Handle, "CurtainOwner");
            AssignOverlayOwner(_pin.Handle, "PinOwner");
            CurtainDiagnostics.Write("session.overlay.owner-assigned", operationId: _operationId,
                stage: "owner-assignment", reasonCode: "CurtainOwnerAssigned",
                hwnd: _curtain.Handle.ToInt64(), ownerHwnd: Handle.ToInt64(), relatedHwnd: _pin.Handle.ToInt64(),
                targetProcessId: (int)Target.Identity.ProcessId, sessionId: SessionId, ruleId: _ruleId);
            CurtainDiagnostics.Write("session.overlay.owner-assigned", operationId: _operationId,
                stage: "owner-assignment", reasonCode: "PinOwnerAssigned",
                hwnd: _pin.Handle.ToInt64(), ownerHwnd: Handle.ToInt64(), relatedHwnd: _curtain.Handle.ToInt64(),
                targetProcessId: (int)Target.Identity.ProcessId, sessionId: SessionId, ruleId: _ruleId);
            stage = "target-hooks";
            _hooks = new WindowHooks(dispatcher, Handle, target.Identity.ThreadId, _popupClass, RefreshSafely);
            if (!IsCurrent()) throw new InvalidOperationException("目标已经关闭。");
            stage = "initial-refresh";
            Refresh(animateVisibilityChange: true, showPinOnAttach: initiallyClosed);
            if (IsDestroyed) throw new InvalidOperationException("目标已经关闭。");
            CurtainDiagnostics.Write("session.create.completed", operationId: _operationId,
                stage: "initial-refresh", reasonCode: "Success", hwnd: target.Identity.Handle,
                targetProcessId: (int)target.Identity.ProcessId, sessionId: SessionId, ruleId: _ruleId);
            CurtainDiagnostics.Write("protection.state.changed", operationId: _operationId,
                stage: "session-create", reasonCode: Target.IsClosed ? "Closed" : "Open",
                hwnd: Target.Identity.Handle, targetProcessId: (int)Target.Identity.ProcessId,
                sessionId: SessionId, ruleId: _ruleId);
        }
        catch (Exception ex)
        {
            CurtainDiagnostics.WriteException("session.create.failed", ex, operationId: _operationId,
                stage: stage, reasonCode: "SessionCreateFailed", hwnd: Target.Identity.Handle,
                targetProcessId: (int)Target.Identity.ProcessId, sessionId: SessionId, ruleId: _ruleId);
            Dispose();
            throw;
        }
    }
    private void AssignOverlayOwner(nint overlay, string stage)
    {
        if (NativeMethods.SetOverlayOwner(overlay, Handle, out int errorCode)) return;
        var target = CurtainDiagnostics.IsEnabled ? WindowDiagnosticIdentity.Read(Handle) : default;
        CurtainDiagnostics.Write("session.overlay.owner-failed", CurtainDiagnosticLevel.Warning,
            operationId: _operationId, stage: stage, reasonCode: "OwnerAssignmentFailed",
            hwnd: overlay.ToInt64(), ownerHwnd: Handle.ToInt64(),
            relatedHwnd: NativeMethods.GetWindow(overlay, NativeMethods.GW_OWNER).ToInt64(),
            targetProcessId: (int)Target.Identity.ProcessId, errorCode: errorCode,
            processName: target.ProcessName, windowClass: target.WindowClass,
            sessionId: SessionId, ruleId: _ruleId);
        if (errorCode != 0)
            throw new System.ComponentModel.Win32Exception(errorCode, "无法设置保护窗口的归属，未完成绑定。");
        throw new InvalidOperationException("无法设置保护窗口的归属，未完成绑定。");
    }
    private void OnRenderFailed() { if (!_disposed) Ended?.Invoke(this, "OverlayErrorWindowRemoved"); }
    private void OnClearRegionsChanged() => ClearRegionsChanged?.Invoke(this);
    private void OnFirstFramePresented() => CurtainDiagnostics.Write("overlay.first-frame-presented",
        operationId: _operationId, stage: "curtain-window-paint", reasonCode: "Success",
        hwnd: Target.Identity.Handle, targetProcessId: (int)Target.Identity.ProcessId,
        sessionId: SessionId, ruleId: _ruleId);
    private static string ReadApplicationName(Process process)
    {
        try
        {
            var version = process.MainModule?.FileVersionInfo;
            if (!string.IsNullOrWhiteSpace(version?.FileDescription)) return version.FileDescription.Trim();
            if (!string.IsNullOrWhiteSpace(version?.ProductName)) return version.ProductName.Trim();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        { }
        return process.ProcessName;
    }
    internal bool OwnsOverlay(nint hwnd) => _curtain?.Handle == hwnd || _pin?.Handle == hwnd ||
        _curtain?.OwnsAreaControl(hwnd) == true;
    private bool IsCurrent() => _process is not null && TargetWindow.Matches(Target.Identity, _process);
    internal void Toggle() => SetClosed(!Target.IsClosed);
    internal bool CanToggleFromShortcut => !_disposed && !IsDestroyed && IsCurrent();
    internal void ConfigureWindowProtection(WindowProtectionSettings? custom, string? operationId = null)
    {
        if (_disposed) return;
        WindowProtectionSettings? previous = CustomProtection;
        HoverRevealMode previousHover = EffectiveProtection.HoverReveal;
        CustomProtection = custom;
        if (previousHover != EffectiveProtection.HoverReveal) EndHoverReveal();
        CancelGesture();
        RefreshSafely();
        if (previous != CustomProtection)
            CurtainDiagnostics.Write("protection.settings.changed", operationId: operationId ?? _operationId,
                stage: "window-settings", reasonCode: custom is null ? "FollowGlobal" : "Custom",
                hwnd: Target.Identity.Handle, targetProcessId: (int)Target.Identity.ProcessId,
                sessionId: SessionId, ruleId: _ruleId);
    }
    internal void SetProtectionDefaults(WindowProtectionSettings defaults)
    {
        HoverRevealMode previousHover = EffectiveProtection.HoverReveal;
        _defaults = defaults;
        if (previousHover != EffectiveProtection.HoverReveal) EndHoverReveal();
        if (CustomProtection is null) RefreshSafely();
    }

    internal void SetEmojiPanelClear(bool enabled)
    {
        if (_disposed || _keepEmojiPanelClear == enabled) return;
        _keepEmojiPanelClear = enabled;
        RefreshSafely();
    }

    private void RecordEmojiPanelPlacement(nint panel, string outcome)
    {
        (nint Handle, string Outcome)? placement = panel == 0 ? null : (panel, outcome);
        if (_lastEmojiPanelPlacement == placement) return;
        _lastEmojiPanelPlacement = placement;
        CurtainDiagnostics.Write("overlay.emoji-panel.placement",
            outcome == "LayerRejected" ? CurtainDiagnosticLevel.Warning : CurtainDiagnosticLevel.Information,
            operationId: _operationId, stage: EmojiPanelProfile.ToString(), reasonCode: outcome,
            hwnd: Handle.ToInt64(), relatedHwnd: panel.ToInt64(), sessionId: SessionId, ruleId: _ruleId);
    }

    internal bool BeginClearRegionEdit(Action<bool> finished)
    {
        if (IsDestroyed || _curtain is not { } curtain ||
            !IsCurrent() || NativeMethods.GetVisibleBounds(Handle) is not { } bounds) return false;
        EndHoverReveal();
        CancelGesture();
        NativeMethods.ReturnToNormalZOrder(curtain.Handle);
        if (_pin is { } pin) NativeMethods.ReturnToNormalZOrder(pin.Handle);
        int dpi = Math.Max(96, (int)NativeMethods.GetDpiForWindow(Handle));
        bool started = curtain.BeginClearRegionEdit(bounds, dpi, saved =>
        {
            _lastAppliedProtectionState = null;
            RefreshSafely();
            finished(saved);
        });
        if (started) RefreshSafely();
        return started;
    }

    internal void CancelClearRegionEdit() => _curtain?.EndClearRegionEdit(save: false);

    private void RequestProtectionMenu(PixelPoint point) => ProtectionMenuRequested?.Invoke(this, point, 0);

    private void RequestPinMenu(PixelPoint point)
    {
        if (_pin is { } pin) ProtectionMenuRequested?.Invoke(this, point, pin.Handle);
    }

    internal void ShowProtectionMenu(PixelPoint point, nint pinHandle, Action draw,
        Action<WindowProtectionSettings> configure, Action remove)
    {
        if (!IsDestroyed && (pinHandle != 0 || Target.IsClosed))
            _curtain?.ShowProtectionMenu(pinHandle, point, draw, configure, remove);
    }

    internal void SetClosed(bool closed)
    {
        if (_disposed) return;
        EndHoverReveal(holdAtPointer: closed);
        if (Target.IsClosed == closed) return;
        CancelGesture();
        Target.SetClosed(closed);
        CurtainDiagnostics.Write("protection.state.changed", operationId: _operationId,
            stage: "window-protection", reasonCode: closed ? "Closed" : "Open", hwnd: Target.Identity.Handle,
            targetProcessId: (int)Target.Identity.ProcessId, sessionId: SessionId, ruleId: _ruleId);
        RefreshSafely(animateVisibilityChange: true, forceVisibilityUpdate: true);
    }
    internal void RefreshSafely() => RefreshSafely(animateVisibilityChange: false, forceVisibilityUpdate: false);

    private void RefreshSafely(bool animateVisibilityChange, bool forceVisibilityUpdate)
    {
        if (_disposed) return;
        try { Refresh(animateVisibilityChange, forceVisibilityUpdate); }
        catch (Exception ex)
        {
            CurtainDiagnostics.WriteException("session.refresh.failed", ex, operationId: _operationId,
                stage: "refresh", reasonCode: "SessionRefreshFailed", hwnd: Target.Identity.Handle,
                targetProcessId: (int)Target.Identity.ProcessId, sessionId: SessionId, ruleId: _ruleId);
            Ended?.Invoke(this, "OverlayErrorWindowRemoved");
        }
    }
    private void Refresh(bool animateVisibilityChange = false, bool forceVisibilityUpdate = false,
        bool showPinOnAttach = false)
    {
        if (_curtain is null || _pin is null) return;
        if (IsDestroyed || !IsCurrent())
        {
            Ended?.Invoke(this, "TargetClosedWindowRemoved");
            return;
        }
        WindowMetadataDiagnostics.Poll(Handle);
        var bounds = NativeMethods.GetVisibleBounds(Handle);
        Target.SetSuspended(bounds is null);
        Item.Update(_applicationName, Target.IsClosed, Target.IsSuspended);
        if (bounds is null)
        {
            _relatedPopup = 0;
            RecordEmojiPanelPlacement(0, "Inactive");
            if (_hooks is not null) _hooks.TrackedPopup = 0;
            EndHoverReveal();
            CancelGesture();
            CancelClearRegionEdit();
            _pinHoverTimer.Stop();
            SetPinVisibility(false, default);
            _curtain.CancelAndHide();
            _lastAppliedProtectionState = null;
            return;
        }
        if (_drag is not null && ((NativeMethods.GetAsyncKeyState(0x01) & 0x8000) == 0 ||
            (NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0 || NativeMethods.IsZoomed(Handle))) CancelGesture();
        int dpi = Math.Max(96, (int)NativeMethods.GetDpiForWindow(Handle));
        var monitor = NativeMethods.GetMonitorBounds(Handle, bounds.Value);
        var placement = GetPinPlacement(bounds.Value, monitor.Work, monitor.Monitor, dpi, NativeMethods.IsZoomed(Handle));
        var current = (placement, bounds.Value, dpi);
        if (_lastPlacement != current)
        {
            if (placement.IsInside) SetPinVisibility(false, default);
            _lastPlacement = current;
            CurtainDiagnostics.Write("overlay.geometry.changed", operationId: _operationId,
                stage: "window-overlay-geometry", reasonCode: "PositionRecalculated",
                hwnd: _curtain.Handle.ToInt64(), ownerHwnd: Handle.ToInt64(), relatedHwnd: _pin.Handle.ToInt64(),
                targetProcessId: (int)Target.Identity.ProcessId,
                left: bounds.Value.Left, top: bounds.Value.Top, width: bounds.Value.Width, height: bounds.Value.Height,
                metricName: "Dpi", metricValue: dpi, sessionId: SessionId, ruleId: _ruleId);
            CurtainDiagnostics.Write("overlay.pin.geometry.changed", operationId: _operationId,
                stage: "pin-placement", reasonCode: "PositionRecalculated",
                hwnd: _pin.Handle.ToInt64(), ownerHwnd: Handle.ToInt64(), relatedHwnd: _curtain.Handle.ToInt64(),
                targetProcessId: (int)Target.Identity.ProcessId,
                left: placement.Bounds.Left, top: placement.Bounds.Top,
                width: placement.Bounds.Width, height: placement.Bounds.Height,
                metricName: "Dpi", metricValue: dpi, sessionId: SessionId, ruleId: _ruleId);
        }
        if (_lastClosed != Target.IsClosed) { _lastClosed = Target.IsClosed; _pin.UpdateState(Target.IsClosed); }
        _pin.UpdatePlacement(placement, dpi);
        if (_curtain.IsEditingClearRegions)
        {
            NativeMethods.SetWindowPos(_curtain.Handle, 0, bounds.Value.Left, bounds.Value.Top,
                bounds.Value.Width, bounds.Value.Height, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            _curtain.SetTargetMaximized(NativeMethods.IsZoomed(Handle));
            _curtain.UpdateRegionEditorTarget(bounds.Value, dpi);
            _pinHoverTimer.Stop();
            SetPinVisibility(false, default);
            return;
        }
        var popup = Target.IsClosed && _popupClass is { } popupClass
            ? NativeMethods.FindContainedToolPopup(Handle, bounds.Value, Target.Identity.ProcessId,
                Target.Identity.ThreadId, popupClass, EmojiPanelProfile == EmojiPanelKind.WeChat)
            : null;
        var clearPanel = Target.IsClosed && !_temporaryRevealSuspended &&
            _keepEmojiPanelClear && _popupClass is { } panelClass
            ? NativeMethods.FindClearEmojiPanel(Target.Identity, bounds.Value, panelClass, EmojiPanelProfile, dpi)
            : null;
        bool panelInFront = clearPanel is { } panel &&
            NativeMethods.PositionBetweenOwnerAndPopup(_curtain.Handle, Handle, panel.Handle, bounds.Value, _pin.Handle);
        if (_keepEmojiPanelClear && !_temporaryRevealSuspended && (clearPanel ?? popup) is { } candidate)
            RecordEmojiPanelPlacement(candidate.Handle, panelInFront ? "Clear" :
                clearPanel is null ? "ProfileNotMatched" : "LayerRejected");
        else
            RecordEmojiPanelPlacement(0, "Inactive");
        var relatedPopup = panelInFront ? clearPanel : popup;
        _relatedPopup = relatedPopup?.Handle ?? 0;
        if (_hooks is not null) _hooks.TrackedPopup = _relatedPopup;
        bool aboveNormalWindows = false;
        // A local clear region can open the popup even when global click-through is off.
        if (Target.IsClosed && _popupClass is not null && !panelInFront)
        {
            nint foreground = NativeMethods.GetForegroundWindow();
            if (foreground == Handle || foreground == popup?.Handle)
                aboveNormalWindows = NativeMethods.KeepAboveNormalWindows(_curtain.Handle, _pin.Handle);
        }
        bool positioned = panelInFront || (aboveNormalWindows
            ? NativeMethods.PositionGeometry(_curtain.Handle, bounds.Value, showWindow: false)
            : NativeMethods.PositionAbove(_curtain.Handle, popup?.Handle ?? Handle, bounds.Value, showWindow: false));
        if (!positioned)
            CurtainDiagnostics.Write("overlay.position.failed", CurtainDiagnosticLevel.Warning,
                operationId: _operationId, stage: "position-above-target", reasonCode: "PositionAboveFailed",
                hwnd: _curtain.Handle.ToInt64(), targetProcessId: (int)Target.Identity.ProcessId,
                errorCode: Marshal.GetLastPInvokeError(), sessionId: SessionId, ruleId: _ruleId);
        _curtain.SetTargetMaximized(NativeMethods.IsZoomed(Handle));
        _curtain.AllowClearRegions(true, relatedPopup?.Bounds is { } area
            ? new PixelRect(area.Left - bounds.Value.Left, area.Top - bounds.Value.Top,
                area.Right - bounds.Value.Left, area.Bottom - bounds.Value.Top)
            : null);
        _curtain.ConfigureWorkingProtection(EffectiveProtection);
        if (aboveNormalWindows)
            NativeMethods.PositionGeometry(_pin.Handle, placement.Bounds, showWindow: !placement.IsInside);
        else
        {
            nint pinAnchor = Target.IsClosed || _curtain.IsVisible ? _curtain.Handle : Handle;
            NativeMethods.PositionAbove(_pin.Handle, pinAnchor, placement.Bounds, showWindow: !placement.IsInside);
        }
        _curtain.SyncAreaControlZOrder();
        _pinRevealBounds = PinPlacement.RevealBounds(placement, bounds.Value,
            placement.IsFullScreen ? monitor.Monitor : monitor.Work, dpi);
        if (_pinRevealBounds.IsValid)
        {
            if (showPinOnAttach)
            {
                _pinKeepVisibleUntil = Environment.TickCount64 + PinIntroMs;
                SetPinVisibility(true, placement.Bounds, animate: true);
            }
            if (!_pinHoverTimer.IsRunning) _pinHoverTimer.Start();
        }
        else _pinHoverTimer.Stop();
        _curtain.SetPrimaryPinBounds(_pin.IsVisible ? placement.Bounds : default);
        if (forceVisibilityUpdate || _lastAppliedProtectionState != Target.IsClosed)
        {
            _curtain.SetProtectedVisible(Target.IsClosed, animateVisibilityChange);
            _lastAppliedProtectionState = Target.IsClosed;
        }
    }

    private DockedPin GetPinPlacement(PixelRect target, PixelRect work, PixelRect monitor, int dpi, bool maximized)
    {
        var placement = PinPlacement.Calculate(target, work, monitor, dpi, maximized);
        return !placement.IsInside && NativeMethods.HasSnappedWindowAbove(Handle, target, placement.Bounds, dpi)
            ? PinPlacement.Calculate(target, work, monitor, dpi, maximized, outsideOccupied: true)
            : placement;
    }

    private void OnPinHover(DispatcherQueueTimer sender, object args)
    {
        // Keep the menu's owner visible as the pointer moves into the menu.
        if (_disposed || _drag is not null || _curtain?.IsProtectionMenuOpen == true ||
            _pin is not { } pin || _lastPlacement is not { } layout) return;
        long now = Environment.TickCount64;
        if (NativeMethods.GetCursorPos(out var cursor))
        {
            var point = new PixelPoint(cursor.X, cursor.Y);
            if (ClearArea.Contains(_pinRevealBounds, point) ||
                (pin.IsVisible && ClearArea.Contains(layout.Placement.Bounds, point)))
            {
                nint hit = NativeMethods.WindowFromPoint(cursor);
                nint root = hit == 0 ? 0 : NativeMethods.GetAncestor(hit, NativeMethods.GA_ROOT);
                if (root == Handle || OwnsOverlay(root))
                    _pinKeepVisibleUntil = Math.Max(_pinKeepVisibleUntil, now + PinLeaveDelayMs);
            }
        }
        try { SetPinVisibility(now < _pinKeepVisibleUntil, layout.Placement.Bounds, animate: true); }
        catch (Exception ex)
        {
            _pinHoverTimer.Stop();
            SetPinVisibility(false, default);
            CurtainDiagnostics.WriteException("overlay.pin.reveal-failed", ex, operationId: _operationId,
                stage: "pin-reveal", sessionId: SessionId, ruleId: _ruleId);
        }
    }

    private void SetPinVisibility(bool show, PixelRect bounds, bool animate = false)
    {
        if (_pin is not { } pin) return;
        if (!animate && !show) _pinKeepVisibleUntil = 0;
        pin.SetInwardReveal(show, animate);
        _curtain?.SetPrimaryPinBounds(pin.IsVisible ? bounds : default);
    }

    private void OnPressed(PixelPoint point)
    {
        if (_disposed || !Target.IsClosed || !IsCurrent() ||
            (_relatedPopup != 0 && NativeMethods.GetForegroundWindow() == _relatedPopup)) return;
        bool accepted = NativeMethods.SetForegroundWindow(Handle);
        RefreshSafely();
        bool activated = NativeMethods.GetForegroundWindow() == Handle;
        CurtainDiagnostics.Write("window.activation.result", activated ? CurtainDiagnosticLevel.Information : CurtainDiagnosticLevel.Warning,
            operationId: _operationId, stage: "protected-window-activation",
            reasonCode: accepted ? activated ? "ForegroundAccepted" : "ForegroundAcceptedButNotActive" : "ForegroundRejected",
            hwnd: Handle.ToInt64(), targetProcessId: (int)Target.Identity.ProcessId,
            errorCode: accepted ? 0 : Marshal.GetLastPInvokeError(), sessionId: SessionId, ruleId: _ruleId);
        if (!activated) Notice?.Invoke("TargetWindowNotForeground");
        if (_disposed || NativeMethods.GetVisibleBounds(Handle) is not { } visible ||
            !NativeMethods.GetWindowRect(Handle, out var raw)) return;
        if (_curtain?.HasSurfaceCapture != true)
        { Notice?.Invoke("PointerCaptureFailed"); return; }
        int dpi = Math.Max(96, (int)NativeMethods.GetDpiForWindow(Handle));
        var monitor = NativeMethods.GetMonitorBounds(Handle, visible);
        if (!DragGesture.CanMove(visible, monitor.Work, monitor.Monitor, NativeMethods.IsZoomed(Handle), dpi))
        { Notice?.Invoke("MoveNotSupported"); return; }
        _drag = new(point, raw.ToPixelRect(), Math.Max(1, NativeMethods.GetSystemMetricsForDpi(68, (uint)dpi) / 2),
            Math.Max(1, NativeMethods.GetSystemMetricsForDpi(69, (uint)dpi) / 2));
    }
    private void OnMoved(PixelPoint point)
    {
        if (_drag?.Move(point) is not { } next) return;
        if (!IsCurrent() || NativeMethods.IsIconic(Handle) || NativeMethods.IsZoomed(Handle) ||
            _curtain is null || _pin is null || NativeMethods.GetVisibleBounds(Handle) is not { } visible ||
            !NativeMethods.GetWindowRect(Handle, out var raw)) { CancelGesture(); return; }
        var monitor = NativeMethods.GetMonitorBounds(Handle, next);
        int dpi = Math.Max(96, (int)NativeMethods.GetDpiForWindow(Handle));
        var work = NativeMethods.GetWorkAreaAt(point, monitor.Work);
        next = DragGesture.KeepReachable(next, work,
            (int)Math.Round(64 * dpi / 96.0), (int)Math.Round(32 * dpi / 96.0));
        var nextVisible = DragGesture.TranslateVisibleBounds(raw.ToPixelRect(), visible, next);
        var placement = GetPinPlacement(nextVisible, work, monitor.Monitor, dpi, false);
        if (placement.IsInside) SetPinVisibility(false, default);
        _pin.UpdatePlacement(placement, dpi);
        bool moved = NativeMethods.MoveProtectedWindows(Handle, next, _curtain.Handle,
            nextVisible, _pin.Handle, placement.Bounds, showPin: !placement.IsInside);
        if (!moved)
        {
            CurtainDiagnostics.Write("overlay.drag.failed", CurtainDiagnosticLevel.Warning,
                operationId: _operationId, stage: "move-protected-windows", reasonCode: "MoveProtectedWindowsFailed",
                hwnd: Handle.ToInt64(), relatedHwnd: _curtain.Handle.ToInt64(), ownerHwnd: _pin.Handle.ToInt64(),
                targetProcessId: (int)Target.Identity.ProcessId, errorCode: Marshal.GetLastPInvokeError(),
                sessionId: SessionId, ruleId: _ruleId);
            CancelGesture(); Notice?.Invoke("MoveFailed");
        }
        // The batch already positioned all three windows. WinEvent/watchdog reconcile actual bounds.
        if (!moved) RefreshSafely();
    }
    private void CancelGesture()
    {
        _drag?.End(); _drag = null;
        _curtain?.ReleaseSurfaceCapture();
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pinHoverTimer.Stop();
        _pinHoverTimer.Tick -= OnPinHover;
        var failures = new List<Exception>();
        void Release(string stage, Action cleanup)
        {
            try { cleanup(); }
            catch (Exception ex)
            {
                failures.Add(ex);
                CurtainDiagnostics.WriteException("session.cleanup.failed", ex, operationId: _operationId,
                    stage: stage, reasonCode: "ResourceDisposeFailed", hwnd: Target.Identity.Handle,
                    targetProcessId: (int)Target.Identity.ProcessId, sessionId: SessionId, ruleId: _ruleId);
            }
        }
        Release("item", Item.Dispose);
        Release("gesture", CancelGesture);
        var hooks = _hooks; _hooks = null;
        Release("hooks", () => hooks?.Dispose());
        var process = _process; _process = null;
        Release("process", () => process?.Dispose());
        var pin = _pin; _pin = null;
        if (pin is not null)
        {
            Release("pin-unsubscribe", () => pin.ToggleRequested -= Toggle);
            pin.ContextMenuRequested -= RequestPinMenu;
            Release("pin-close", pin.Close);
        }
        var curtain = _curtain; _curtain = null;
        if (curtain is not null)
        {
            Release("overlay-unsubscribe", () =>
            {
                curtain.RenderFailed -= OnRenderFailed;
                curtain.FirstFramePresented -= OnFirstFramePresented;
                curtain.SurfacePressed -= OnPressed; curtain.SurfaceMoved -= OnMoved;
                curtain.ProtectionMenuRequested -= RequestProtectionMenu;
                curtain.ClearRegionsChanged -= OnClearRegionsChanged;
                curtain.SurfaceEnded -= CancelGesture;
            });
            Release("overlay-hide", curtain.CancelAndHide);
            Release("overlay-close", curtain.CloseOwnedWindow);
        }
        if (failures.Count > 0) throw new AggregateException("SessionCleanupIncomplete", failures);
    }
}
