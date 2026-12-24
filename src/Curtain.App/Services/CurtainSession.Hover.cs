using Curtain.App.Interop;
using Curtain.Core.Geometry;
using Curtain.Core.Protection;
using Curtain.Core.Settings;

namespace Curtain.App.Services;

internal sealed partial class CurtainSession
{
    private readonly HoverRevealState _hoverState = new();
    private bool _temporaryRevealSuspended;
    private bool _hoverRenderFailed;

    internal bool HasHoverReveal => !_disposed && !_temporaryRevealSuspended &&
        !_hoverRenderFailed && _curtain?.HoverRevealAvailable == true && EffectiveProtection.HoverReveal != HoverRevealMode.Off;

    internal bool IsHoverRoot(nint root) => root == Handle || OwnsOverlay(root);

    internal void SampleHoverReveal(PixelPoint? screenPoint)
    {
        if (_disposed || _curtain is not { } curtain) return;
        if (screenPoint is not { } point || _lastPlacement is not { } layout ||
            !ClearArea.Contains(layout.Target, point))
        {
            _hoverState.Update(null, false);
            UpdateHoverVisual(HoverRevealMode.Off);
            return;
        }

        bool eligible = HasHoverReveal && Target.IsClosed && _drag is null && curtain.CanHoverReveal;
        bool reveal = _hoverState.Update(point, eligible);
        UpdateHoverVisual(reveal ? EffectiveProtection.HoverReveal : HoverRevealMode.Off,
            new(point.X - layout.Target.Left, point.Y - layout.Target.Top));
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
