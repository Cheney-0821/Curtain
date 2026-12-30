using Curtain.App.Interop;
using Curtain.Core.Geometry;
using Curtain.Core.Protection;
using Curtain.Core.Settings;

namespace Curtain.App.Services;

internal sealed partial class CurtainSession
{
    private readonly HoverRevealState _hoverState = new();
    private PixelPoint? _lastHoverClick;
    private bool _temporaryRevealSuspended;
    private bool _hoverRenderFailed;

    internal bool HasHoverReveal => !_disposed && !_temporaryRevealSuspended &&
        !_hoverRenderFailed && _curtain?.HoverRevealAvailable == true && EffectiveProtection.HoverReveal != HoverRevealMode.Off;

    internal bool CanSampleHover => HasHoverReveal && Target.IsClosed && _drag is null && _curtain?.CanHoverReveal == true;
    internal PixelRect? HoverTargetBounds => _lastPlacement?.Target;
    internal bool IsHoverRoot(nint root) => root == Handle || OwnsOverlay(root);

    internal PixelPoint? HoverInputAnchor => _lastHoverClick is { } local && _lastPlacement is { } layout
        ? new(local.X + layout.Target.Left, local.Y + layout.Target.Top) : null;

    internal void RememberHoverClick(PixelPoint screenPoint)
    {
        if (_lastPlacement is { } layout && ClearArea.Contains(layout.Target, screenPoint))
            _lastHoverClick = new(screenPoint.X - layout.Target.Left, screenPoint.Y - layout.Target.Top);
    }

    internal void SampleHoverReveal(PixelPoint? screenPoint, PixelPoint? physicalPointer = null)
    {
        if (_disposed || _curtain is null) return;
        if (screenPoint is not { } point || _lastPlacement is not { } layout ||
            !ClearArea.Contains(layout.Target, point))
        {
            _hoverState.Update(null, false);
            UpdateHoverVisual(HoverRevealMode.Off);
            return;
        }

        bool reveal = _hoverState.Update(physicalPointer ?? point, CanSampleHover);
        UpdateHoverVisual(reveal ? EffectiveProtection.HoverReveal : HoverRevealMode.Off,
            new(point.X - layout.Target.Left, point.Y - layout.Target.Top));
    }

    internal void RestoreHoverBlur(PixelPoint stationaryPointer)
    {
        _hoverState.Reset(stationaryPointer);
        UpdateHoverVisual(HoverRevealMode.Off, immediate: true);
    }

    internal void SetTemporaryRevealSuspended(bool suspended)
    {
        if (_disposed || _temporaryRevealSuspended == suspended) return;
        _temporaryRevealSuspended = suspended;
        EndHoverReveal();
        if (EmojiPanelProfile != EmojiPanelKind.None && _keepEmojiPanelClear) RefreshSafely();
    }

    private void EndHoverReveal(bool holdAtPointer = false)
    {
        _lastHoverClick = null;
        PixelPoint? stationaryPointer = null;
        if (holdAtPointer && HasHoverReveal && _lastPlacement is { } layout && NativeMethods.GetCursorPos(out var cursor) &&
            IsHoverRoot(NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(cursor), NativeMethods.GA_ROOT)) &&
            ClearArea.Contains(layout.Target, new(cursor.X, cursor.Y)))
            stationaryPointer = new(cursor.X, cursor.Y);
        _hoverState.Reset(stationaryPointer);
        UpdateHoverVisual(HoverRevealMode.Off, immediate: true);
    }

    private void UpdateHoverVisual(HoverRevealMode mode, PixelPoint point = default, bool immediate = false)
    {
        try { _curtain?.SetHoverReveal(mode, point, immediate); }
        catch (Exception error)
        {
            _hoverRenderFailed = true;
            CurtainDiagnostics.WriteException("overlay.hover-reveal.failed", error, operationId: _operationId,
                stage: "window-protection", sessionId: SessionId, ruleId: _ruleId);
        }
    }
}
