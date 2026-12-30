using Curtain.App.Interop;
using Curtain.App.Localization;
using Curtain.App.Windows;
using System.Runtime.InteropServices;
using Curtain.Core.Geometry;
using Curtain.Core.Selection;
using Curtain.Core.Sessions;
using Microsoft.UI.Dispatching;

namespace Curtain.App.Services;

internal sealed class WindowPicker : IDisposable
{
    private readonly record struct WindowHit(nint Direct, nint Root, nint Target);

    private readonly CurtainManager _manager;
    private readonly DispatcherQueue _dispatcher;
    private readonly WindowSelectionHitTest _hitTest;
    private readonly DispatcherQueueTimer _timer;
    private SelectionOutlineWindow? _outline;
    private SelectionSpotlightWindow? _spotlight;
    private SelectionMouseHook? _hook;
    private WindowIdentity? _candidate;
    private DateTime _until;
    private LocalizationMessage? _lastPreview;
    private bool _f8Down;
    private bool _handoffPending;
    private int _generation;
    private (nint Root, nint Target, string Reason)? _lastDiagnosticState;
    private string _operationId = string.Empty;
    internal string OperationId => _operationId;
    public bool IsActive { get; private set; }
    public event Action<LocalizationMessage>? PreviewChanged;
    public event Func<nint, LocalizationMessage, CurtainSession?>? Finished;
    public event Action? HandoffCompleted;
    internal WindowPicker(CurtainManager manager, DispatcherQueue dispatcher, WindowSelectionHitTest hitTest)
    {
        _manager = manager; _dispatcher = dispatcher; _hitTest = hitTest;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(50); _timer.IsRepeating = true;
        _timer.Tick += OnTick;
    }
    internal void Start(string? operationId = null)
    {
        if (IsActive) return;
        _operationId = operationId ?? CurtainDiagnostics.NewOperationId();
        _lastDiagnosticState = null;
        CurtainDiagnostics.Write("picker.started", operationId: _operationId,
            stage: "picker-start", reasonCode: "Started");
        _outline = new SelectionOutlineWindow();
        IsActive = true; _candidate = null; _until = DateTime.UtcNow.AddSeconds(45);
        int generation = ++_generation;
        _f8Down = (NativeMethods.GetAsyncKeyState(0x77) & 0x8000) != 0;
        try
        {
            _hook = new SelectionMouseHook(_dispatcher, (outcome, point) =>
            {
                if (!IsActive || generation != _generation) return;
                try
                {
                    if (outcome == SelectionOutcome.Cancel) Stop(0, "PickerCancelled");
                    else Confirm(point);
                }
                catch (Exception ex)
                {
                    CurtainDiagnostics.WriteException("picker.confirm.failed", ex, operationId: _operationId,
                        stage: "confirmation-callback", reasonCode: "PickerConfirmationFailed");
                    Stop(0, "PickerConfirmationFailed");
                }
            }, _operationId);
            if (!_hook.IsInstalled)
            {
                CurtainDiagnostics.Write("picker.mouse-hook", CurtainDiagnosticLevel.Warning,
                    operationId: _operationId, stage: "mouse-hook", reasonCode: "MouseHookUnavailable",
                    errorCode: _hook.InstallError);
                _hook.Dispose(); _hook = null;
            }
            else CurtainDiagnostics.Write("picker.mouse-hook", operationId: _operationId,
                stage: "mouse-hook", reasonCode: "MouseHookInstalled");
            CurtainDiagnostics.Write("picker.confirmation-mode", operationId: _operationId,
                stage: _hook is null ? "f8-fallback" : "mouse-hook",
                reasonCode: _hook is null ? "F8Enabled" : "MouseClickEnabled");
            _spotlight = new SelectionSpotlightWindow();
            _spotlight.Update(null);
            _timer.Start();
            Preview(_hook is null ? "PickerPromptF8" : "PickerPromptClick");
            CurtainDiagnostics.Write("picker.visuals.created", operationId: _operationId,
                stage: "outline-spotlight", reasonCode: "Success");
        }
        catch (Exception ex)
        {
            CurtainDiagnostics.WriteException("picker.start.failed", ex, operationId: _operationId,
                stage: "outline-spotlight", reasonCode: "PickerStartFailed");
            Stop(0, "PickerFailedStart"); throw;
        }
    }
    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (!IsActive) return;
        if (_handoffPending)
        {
            if (DateTime.UtcNow >= _until || (NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0)
                CompleteHandoff();
            return;
        }
        try
        {
            if (DateTime.UtcNow >= _until)
            { Stop(0, "PickerEnded"); return; }
            if ((NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0) { Stop(0, "PickerCancelled"); return; }
            if (!NativeMethods.GetCursorPos(out var cursor)) return;
            var point = new PixelPoint(cursor.X, cursor.Y);
            Update(point, out _);
            bool f8 = (NativeMethods.GetAsyncKeyState(0x77) & 0x8000) != 0;
            if (f8 && !_f8Down) Confirm(point);
            _f8Down = f8;
        }
        catch (Exception ex)
        {
            CurtainDiagnostics.WriteException("picker.failed", ex, operationId: _operationId,
                stage: "picker-tick", reasonCode: "PickerFailedSafely");
            Stop(0, "PickerFailedSafely");
        }
    }
    private WindowHit WindowAt(PixelPoint point)
    {
        var (direct, root, selectionRoot) = _hitTest.At(point);
        nint candidate = selectionRoot == _outline?.Handle ? (nint)(_candidate?.Handle ?? 0) : selectionRoot;
        return new(direct, root, _manager.ResolveProtectedWindow(candidate));
    }

    private WindowSelectionResult Update(PixelPoint point, out WindowHit hit)
    {
        hit = WindowAt(point);
        WindowSelectionResult evaluation = WindowSelectionEvaluator.Evaluate(hit.Target);
        if (!evaluation.IsSelectable)
            return RejectCandidate(hit, point, evaluation);
        if (TargetWindow.Read(hit.Target) is not { } identity)
            return RejectCandidate(hit, point, WindowSelectionResult.Reject("ProcessIdentityUnavailable"));
        if (NativeMethods.GetVisibleBounds(hit.Target) is not { } bounds)
            return RejectCandidate(hit, point, WindowSelectionResult.Reject("WindowBoundsUnavailable", Marshal.GetLastPInvokeError()));

        RecordCandidateState(hit, point, evaluation);
        _candidate = identity;
        int dpi = Math.Max(96, (int)NativeMethods.GetDpiForWindow(hit.Target));
        _spotlight?.Update(bounds, dpi);
        _outline?.Show(bounds, dpi);
        Preview(_hook is null ? "PickerTargetF8" : "PickerTargetClick", NativeMethods.TitleOf(hit.Target));
        return evaluation;
    }

    private WindowSelectionResult RejectCandidate(WindowHit hit, PixelPoint point, WindowSelectionResult evaluation)
    {
        RecordCandidateState(hit, point, evaluation);
        _candidate = null;
        _spotlight?.Update(null);
        _outline?.Hide();
        Preview(_hook is null ? "PickerMoveF8" : "PickerMoveClick");
        return evaluation;
    }

    private void Confirm(PixelPoint point)
    {
        WindowSelectionResult evaluation = Update(point, out WindowHit hit);
        if (_candidate is not { } identity)
        {
            WriteDecision("picker.confirm.rejected", "confirm", hit, point, evaluation.ReasonCode,
                CurtainDiagnosticLevel.Warning, evaluation.Win32Error != 0 ? evaluation.Win32Error : evaluation.HResult);
            return;
        }
        if (!TargetWindow.Matches(identity))
        {
            WriteDecision("picker.confirm.rejected", "confirm", hit, point, "TargetChangedBeforeConfirm",
                CurtainDiagnosticLevel.Warning);
            return;
        }
        if (_manager.HasSession(identity))
        {
            WriteDecision("picker.confirm.rejected", "confirm", hit, point, "AlreadyAdded");
            Stop(0, "PickerAlreadyAdded");
            return;
        }
        WriteDecision("picker.confirmed", "confirm", hit, point, "Success");
        Stop((nint)identity.Handle, "PickerConfirmed");
    }

    private void RecordCandidateState(WindowHit hit, PixelPoint point, WindowSelectionResult evaluation)
    {
        var state = (hit.Root, hit.Target, evaluation.ReasonCode);
        if (_lastDiagnosticState == state) return;
        _lastDiagnosticState = state;
        WriteDecision(evaluation.IsSelectable ? "picker.candidate.accepted" : "picker.candidate.rejected",
            "window-from-point-ga-root", hit, point, evaluation.ReasonCode,
            errorCode: evaluation.Win32Error != 0 ? evaluation.Win32Error : evaluation.HResult);
    }

    private void WriteDecision(string eventName, string stage, WindowHit hit, PixelPoint point, string reason,
        CurtainDiagnosticLevel level = CurtainDiagnosticLevel.Information, int errorCode = 0)
    {
        if (!CurtainDiagnostics.IsEnabled) return;
        var direct = WindowDiagnosticIdentity.Read(hit.Direct);
        var target = hit.Target == hit.Direct ? direct : WindowDiagnosticIdentity.Read(hit.Target);
        nint owner = hit.Root == 0 ? 0 : NativeMethods.GetWindow(hit.Root, NativeMethods.GW_OWNER);
        var bounds = NativeMethods.GetVisibleBounds(hit.Root).GetValueOrDefault();
        CurtainDiagnostics.Write(eventName, level, operationId: _operationId, stage: stage, reasonCode: reason,
            hwnd: hit.Target.ToInt64(), windowFromPointHwnd: hit.Direct.ToInt64(), relatedHwnd: hit.Root.ToInt64(),
            ownerHwnd: owner.ToInt64(), targetProcessId: target.ProcessId, processName: target.ProcessName,
            windowClass: target.WindowClass, hitProcessId: direct.ProcessId, hitProcessName: direct.ProcessName,
            hitWindowClass: direct.WindowClass, errorCode: errorCode, mouseX: point.X, mouseY: point.Y,
            left: bounds.Left, top: bounds.Top, width: bounds.Width, height: bounds.Height);
    }

    private void Preview(string key, params object?[] arguments)
    {
        if (_lastPreview is { } last && last.Key == key && last.Arguments.SequenceEqual(arguments)) return;
        _lastPreview = LocalizationMessage.Create(key, arguments);
        PreviewChanged?.Invoke(_lastPreview);
    }
    internal void Cancel()
    {
        if (_handoffPending) CompleteHandoff();
        else if (IsActive) Stop(0, "PickerCancelled");
    }

    private void Stop(nint selected, string key)
    {
        bool wasActive = IsActive;
        ++_generation; _timer.Stop();
        _hook?.Dispose(); _hook = null;
        _candidate = null; _lastPreview = null;

        // Confirmation is a handoff, unlike cancellation. Keep the selection
        // visuals until the new protected HWND has been attached and shown.
        bool handoff = wasActive && selected != nint.Zero;
        IsActive = handoff;

        if (!handoff) ReleaseSelectionVisuals();
        CurtainDiagnostics.Write("picker.ended", operationId: _operationId, stage: "picker-stop",
            reasonCode: key, hwnd: selected.ToInt64());
        bool deferVisualRelease = false;
        try
        {
            CurtainSession? session = wasActive ? Finished?.Invoke(selected, LocalizationMessage.Create(key)) : null;
            if (handoff && session is not null)
            {
                _handoffPending = true;
                int generation = _generation;
                deferVisualRelease = session.WaitForFirstFrame(() =>
                {
                    if (_handoffPending && generation == _generation) CompleteHandoff();
                });
                if (deferVisualRelease)
                {
                    _until = DateTime.UtcNow.AddSeconds(1);
                    _timer.Start();
                }
            }
        }
        finally
        {
            if (handoff && !deferVisualRelease) CompleteHandoff();
            else if (!handoff) IsActive = false;
        }
    }

    private void CompleteHandoff()
    {
        _timer.Stop();
        _handoffPending = false;
        IsActive = false;
        ReleaseSelectionVisuals();
        HandoffCompleted?.Invoke();
    }

    private void ReleaseSelectionVisuals()
    {
        _outline?.Dispose(); _outline = null;
        _spotlight?.Dispose(); _spotlight = null;
    }
    public void Dispose()
    {
        if (_handoffPending) CompleteHandoff();
        else Stop(0, "PickerSelectionEnded");
        _timer.Tick -= OnTick;
    }
}
