using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Curtain.App.Interop;
using Curtain.Core.Geometry;
using Curtain.Core.Protection;
using Curtain.Core.Sessions;
using Curtain.Core.Settings;
using Microsoft.UI.Dispatching;

namespace Curtain.App.Services;

internal sealed class CurtainManager : IDisposable
{
    private readonly TargetRegistry _registry = new();
    private readonly Dictionary<long, CurtainSession> _sessions = new();
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _watchdog;
    private readonly DispatcherQueueTimer _hoverTimer;
    private CurtainSession? _hoverSession;
    private HoverKeyboardActivity? _hoverKeyboard;
    private readonly HoverTypingState _typingHover = new();
    private CurtainSession? _typingSession;
    private nint _typingFocus, _typingCandidate;
    private long _nextCandidateSearch;
    private HoverTypingSource? _typingSource;
    private bool _primaryButtonDown;
    private bool _temporaryRevealSuspended;
    private bool _disposed;
    internal WindowProtectionSettings ProtectionDefaults { get; private set; } = new();
    internal void SetProtectionDefaults(WindowProtectionSettings settings)
    {
        ProtectionDefaults = settings;
        foreach (var session in _sessions.Values.ToArray()) session.SetProtectionDefaults(settings);
        RefreshHoverTimer();
    }
    internal bool HasWindows => _sessions.Count != 0;
    public ObservableCollection<ProtectedWindowItem> Windows { get; } = new();
    public event Action<string>? Notice;
    public event Action? CollectionChanged;
    internal event Action<CurtainSession, PixelPoint, nint>? ProtectionMenuRequested;
    internal event Action<CurtainSession>? ClearRegionsChanged;
    internal CurtainManager(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _watchdog = dispatcher.CreateTimer();
        _watchdog.Interval = TimeSpan.FromMilliseconds(300);
        _watchdog.IsRepeating = true;
        _watchdog.Tick += OnTick;
        _watchdog.Start();
        _hoverTimer = dispatcher.CreateTimer();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(16);
        _hoverTimer.IsRepeating = true;
        _hoverTimer.Tick += OnHoverTick;
    }
    internal ProtectedWindowItem Attach(nint hwnd, bool initiallyClosed = true,
        string? operationId = null, ProtectedAppRule? rule = null, int regionSlot = -1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string? ruleId = rule?.RuleId.ToString("N");
        operationId ??= CurtainDiagnostics.NewOperationId();
        WindowSelectionResult selection = WindowSelectionEvaluator.Evaluate(hwnd);
        if (!selection.IsSelectable)
        {
            CurtainDiagnostics.Write("window.attach.rejected", CurtainDiagnosticLevel.Warning,
                operationId: operationId, stage: "selection-evaluate", reasonCode: selection.ReasonCode,
                hwnd: hwnd.ToInt64(), errorCode: selection.Win32Error != 0 ? selection.Win32Error : selection.HResult,
                ruleId: ruleId);
            throw new InvalidOperationException(selection.ReasonCode);
        }
        if (TargetWindow.Read(hwnd) is not { } identity)
        {
            CurtainDiagnostics.Write("window.attach.rejected", CurtainDiagnosticLevel.Warning,
                operationId: operationId, stage: "target-identity", reasonCode: "TargetIdentityUnavailable",
                hwnd: hwnd.ToInt64(), ruleId: ruleId);
            throw new InvalidOperationException("TargetIdentityUnavailable");
        }
        CurtainDiagnostics.Write("window.attach.started", operationId: operationId,
            stage: "manager-attach", reasonCode: "Started", hwnd: hwnd.ToInt64(),
            targetProcessId: (int)identity.ProcessId, ruleId: ruleId);
        if (_sessions.TryGetValue(identity.Handle, out var previous))
        {
            if (!previous.IsDestroyed && previous.Target.Identity == identity)
            {
                CurtainDiagnostics.Write("window.attach.reused", operationId: operationId,
                    stage: "manager-attach", reasonCode: "ExistingSession", hwnd: hwnd.ToInt64(),
                    targetProcessId: (int)identity.ProcessId, sessionId: previous.SessionId, ruleId: ruleId);
                return previous.Item;
            }
            Remove(previous, "IdentityReplaced", out _);
        }
        var target = _registry.Attach(identity);
        CurtainSession? session = null;
        try
        {
            session = new(target, _dispatcher, ProtectionDefaults, initiallyClosed, rule?.CustomProtection,
                operationId, rule, regionSlot);
            if (_temporaryRevealSuspended) session.SetTemporaryRevealSuspended(true);
            session.Ended += OnEnded;
            session.Notice += OnNotice;
            session.ProtectionMenuRequested += OnProtectionMenuRequested;
            session.ClearRegionsChanged += OnClearRegionsChanged;
            _sessions.Add(identity.Handle, session);
            Windows.Add(session.Item);
            RefreshHoverTimer();
            UpdateRuntimeWindowCounts();
            CollectionChanged?.Invoke();
            CurtainDiagnostics.Write("window.attach.completed", operationId: operationId,
                stage: "manager-attach", reasonCode: "Success", hwnd: hwnd.ToInt64(),
                targetProcessId: (int)identity.ProcessId, sessionId: session.SessionId, ruleId: ruleId);
            return session.Item;
        }
        catch (Exception ex)
        {
            CurtainDiagnostics.WriteException("window.attach.failed", ex, operationId: operationId,
                stage: "session-create", reasonCode: "SessionCreateFailed", hwnd: hwnd.ToInt64(),
                targetProcessId: (int)identity.ProcessId, sessionId: session?.SessionId, ruleId: ruleId);
            session?.Dispose(); _registry.Remove(target); throw;
        }
    }
    internal bool HasSession(WindowIdentity identity) =>
        _sessions.TryGetValue(identity.Handle, out var session) &&
        !session.IsDestroyed && session.Target.Identity == identity;

    internal nint ResolveProtectedWindow(nint hwnd)
    {
        foreach (var session in _sessions.Values)
            if (session.OwnsOverlay(hwnd)) return (nint)session.Target.Identity.Handle;
        return hwnd;
    }
    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        foreach (var session in _sessions.Values.ToArray()) session.RefreshSafely();
        if (_hoverTimer.IsRunning && !_sessions.Values.Any(session => session.HasHoverReveal)) RefreshHoverTimer();
        UpdateRuntimeWindowCounts();
    }
    internal void RefreshHoverTimer()
    {
        bool enabled = !_disposed && _sessions.Values.Any(session => session.HasHoverReveal);
        if (enabled)
        {
            if (!_hoverTimer.IsRunning) _hoverTimer.Start();
        }
        else
        {
            _hoverTimer.Stop();
            _hoverKeyboard?.SetEnabled(false);
            _hoverSession?.SampleHoverReveal(null);
            _hoverSession = null;
            _primaryButtonDown = false;
            EndTypingHover();
        }
    }

    private void OnHoverTick(DispatcherQueueTimer sender, object args)
    {
        bool protectedHover = _sessions.Values.Any(session => session.HasHoverReveal && session.Target.IsClosed);
        if (protectedHover) _hoverKeyboard ??= new HoverKeyboardActivity();
        _hoverKeyboard?.SetEnabled(protectedHover);
        if (!protectedHover)
        {
            SetHoverSample(null, null);
            _primaryButtonDown = false;
            EndTypingHover();
            return;
        }

        CurtainSession? hit = null;
        PixelPoint? point = null;
        if (NativeMethods.GetCursorPos(out var cursor))
        {
            point = new PixelPoint(cursor.X, cursor.Y);
            SampleHoverClick(cursor, point.Value);
            if (_hoverKeyboard?.TakeLatest() is { } activity && activity.Pointer == point.Value)
                SampleKeyboardActivity(activity, cursor, point.Value);
            if (SampleTypingHover(point.Value)) return;
            nint window = NativeMethods.WindowFromPoint(cursor);
            nint root = window == 0 ? 0 : NativeMethods.GetAncestor(window, NativeMethods.GA_ROOT);
            if (root != 0)
                hit = _sessions.Values.FirstOrDefault(session => session.HasHoverReveal && session.IsHoverRoot(root));
        }
        else EndTypingHover();
        SetHoverSample(hit, point);
    }

    private void SampleHoverClick(NativeMethods.Point cursor, PixelPoint point)
    {
        bool down = (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0;
        if (down && !_primaryButtonDown)
        {
            nint root = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(cursor), NativeMethods.GA_ROOT);
            if (_sessions.TryGetValue(root.ToInt64(), out var session) && session.CanSampleHover)
                session.RememberHoverClick(point);
        }
        _primaryButtonDown = down;
    }

    private void SampleKeyboardActivity(HoverKeyboardActivity.Sample activity, NativeMethods.Point cursor, PixelPoint point)
    {
        if (activity.Foreground != NativeMethods.GetForegroundWindow() ||
            !_sessions.TryGetValue(activity.Foreground.ToInt64(), out var session) ||
            !session.CanSampleHover || session.HoverTargetBounds is not { } bounds ||
            !ClearArea.Contains(bounds, point)) return;
        uint thread = session.Target.Identity.ThreadId;
        nint root = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(cursor), NativeMethods.GA_ROOT);
        if (!session.IsHoverRoot(root) && !HoverInputNative.IsCandidateFor(root, session.Handle, thread) &&
            !(_typingSession == session && _typingHover.IsAt(point))) return;
        if (!HoverInputNative.TryGetFocus(session.Handle, thread, out var info)) return;

        if (_typingSession != session || _typingFocus != info.Focus || !_typingHover.IsAt(point)) EndTypingHover();
        _typingSession = session;
        _typingFocus = info.Focus;
        _nextCandidateSearch = 0;
        _typingHover.NoteKeyboardInput(point, activity.Timestamp);
    }

    private bool SampleTypingHover(PixelPoint pointer)
    {
        if (_typingSession is not { } session) return false;
        if (_typingHover.IsAt(pointer) && session.CanSampleHover && session.HoverTargetBounds is { } bounds)
        {
            if (NativeMethods.GetForegroundWindow() != session.Handle)
                session.RestoreHoverBlur(pointer);
            else if (HoverInputNative.TryGetFocus(session.Handle, session.Target.Identity.ThreadId, out var info) &&
                info.Focus == _typingFocus)
            {
                var caret = HoverInputNative.GetCaret(session.Handle, info);
                if (caret is { } textPoint && !ClearArea.Contains(bounds, textPoint)) caret = null;
                long now = Environment.TickCount64;
                var inputAnchor = session.HoverInputAnchor;
                bool candidateVisible = false;
                if (caret is null && inputAnchor is null && (_typingCandidate != 0 || now >= _nextCandidateSearch))
                {
                    candidateVisible = HoverInputNative.HasCandidate(session.Handle, session.Target.Identity.ThreadId,
                        bounds, ref _typingCandidate);
                    _nextCandidateSearch = now + 40;
                }
                if (_typingHover.Sample(pointer, bounds, caret, inputAnchor, candidateVisible, now) is { } sample)
                {
                    if (_typingSource != sample.Source)
                    {
                        _typingSource = sample.Source;
                        WriteHoverInput(session, sample.Source.ToString());
                    }
                    var anchor = session.EffectiveProtection.HoverReveal == HoverRevealMode.Pointer ? sample.Point : pointer;
                    SetHoverSample(session, anchor, pointer);
                    return true;
                }
            }
        }
        EndTypingHover();
        return false;
    }

    private void SetHoverSample(CurtainSession? hit, PixelPoint? point, PixelPoint? pointer = null)
    {
        if (_hoverSession != hit) _hoverSession?.SampleHoverReveal(null);
        _hoverSession = hit;
        hit?.SampleHoverReveal(point, pointer);
    }

    private void EndTypingHover()
    {
        if (_typingSession is { } session && _typingSource.HasValue) WriteHoverInput(session, "Pointer");
        _typingSession = null;
        _typingSource = null;
        _typingFocus = _typingCandidate = 0;
        _nextCandidateSearch = 0;
        _typingHover.Reset();
    }

    private static void WriteHoverInput(CurtainSession session, string source) =>
        CurtainDiagnostics.Write("overlay.hover-input.changed", operationId: session.OperationId,
            stage: session.EffectiveProtection.HoverReveal.ToString(), reasonCode: source,
            sessionId: session.SessionId, ruleId: session.RuleId);

    internal void SetTemporaryRevealSuspended(bool suspended)
    {
        if (_disposed || _temporaryRevealSuspended == suspended) return;
        _temporaryRevealSuspended = suspended;
        foreach (var session in _sessions.Values.ToArray()) session.SetTemporaryRevealSuspended(suspended);
        RefreshHoverTimer();
    }

    internal void SetAllClosed(bool closed)
    {
        if (_disposed) return;
        foreach (var session in _sessions.Values.ToArray()) session.SetClosed(closed);
    }
    internal void Detach(ProtectedWindowItem item)
    {
        CurtainSession session = item.Session;
        string operationId = CurtainDiagnostics.NewOperationId();
        CurtainDiagnostics.Write("window.detach.started", operationId: operationId,
            stage: "manager-detach", reasonCode: "UserRequested",
            hwnd: session.Target.Identity.Handle, targetProcessId: (int)session.Target.Identity.ProcessId,
            sessionId: session.SessionId, ruleId: session.RuleId);

        bool removed = Remove(session, "UserRequested", out string resultCode, operationId);
        CurtainDiagnostics.Write(removed ? "window.detach.completed" : "window.detach.failed",
            removed ? CurtainDiagnosticLevel.Information : CurtainDiagnosticLevel.Warning,
            operationId: operationId, stage: "manager-detach",
            reasonCode: resultCode,
            hwnd: session.Target.Identity.Handle, targetProcessId: (int)session.Target.Identity.ProcessId,
            sessionId: session.SessionId, ruleId: session.RuleId);
    }

    private void OnNotice(string message) => Notice?.Invoke(message);
    private void OnClearRegionsChanged(CurtainSession session) => ClearRegionsChanged?.Invoke(session);
    private void OnProtectionMenuRequested(CurtainSession session, PixelPoint point, nint pinHandle) =>
        ProtectionMenuRequested?.Invoke(session, point, pinHandle);

    private void OnEnded(CurtainSession session, string message)
    {
        string reasonCode = message switch
        {
            "TargetClosedWindowRemoved" => "TargetClosed",
            "OverlayErrorWindowRemoved" => "OverlayError",
            _ => "SessionEnded"
        };
        Remove(session, reasonCode, out _);
        Notice?.Invoke(message);
    }

    private bool Remove(CurtainSession session, string reasonCode, out string resultCode, string? operationId = null)
    {
        if (!_registry.Remove(session.Target))
        {
            resultCode = "SessionNotRegistered";
            return false;
        }
        _sessions.Remove(session.Target.Identity.Handle);
        if (ReferenceEquals(_hoverSession, session)) _hoverSession = null;
        if (_typingSession == session) EndTypingHover();
        RefreshHoverTimer();
        session.Ended -= OnEnded;
        session.Notice -= OnNotice;
        session.ProtectionMenuRequested -= OnProtectionMenuRequested;
        session.ClearRegionsChanged -= OnClearRegionsChanged;
        bool cleanupSucceeded = true;
        try
        {
            session.Dispose();
        }
        catch (Exception ex)
        {
            cleanupSucceeded = false;
            CurtainDiagnostics.WriteException("session.cleanup.failed", ex,
                operationId: operationId ?? session.OperationId, stage: "manager-remove",
                reasonCode: "SessionDisposeFailed", hwnd: session.Target.Identity.Handle,
                targetProcessId: (int)session.Target.Identity.ProcessId,
                sessionId: session.SessionId, ruleId: session.RuleId);
        }
        Windows.Remove(session.Item);
        resultCode = cleanupSucceeded ? "Success" : "CleanupIncomplete";
        CurtainDiagnostics.Write(cleanupSucceeded ? "session.ended" : "session.removed.cleanup-incomplete",
            cleanupSucceeded ? CurtainDiagnosticLevel.Information : CurtainDiagnosticLevel.Warning,
            operationId: operationId ?? session.OperationId, stage: "manager-remove", reasonCode: reasonCode,
            hwnd: session.Target.Identity.Handle, targetProcessId: (int)session.Target.Identity.ProcessId,
            sessionId: session.SessionId, ruleId: session.RuleId);
        UpdateRuntimeWindowCounts();
        CollectionChanged?.Invoke();
        return cleanupSucceeded;
    }

    private void UpdateRuntimeWindowCounts() => CurtainRuntimeStatus.SetWindowCounts(
        _sessions.Count, _sessions.Values.Count(session => session.Target.IsClosed));
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RefreshHoverTimer(); _hoverTimer.Tick -= OnHoverTick;
        _hoverKeyboard?.Dispose();
        _watchdog.Stop(); _watchdog.Tick -= OnTick;
        foreach (var session in _sessions.Values.ToArray()) Remove(session, "AppShutdown", out _);
    }
}
