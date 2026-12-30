using System.Runtime.InteropServices;
using Curtain.Core.Geometry;

namespace Curtain.App.Interop;

internal sealed class WindowSelectionHitTest(nint mainWindow)
{
    private const uint WmNcHitTest = 0x0084;
    private bool _checkingPastResizeBorder;

    internal (nint Direct, nint Root, nint SelectionRoot) At(PixelPoint point)
    {
        var cursor = new NativeMethods.Point { X = point.X, Y = point.Y };
        nint direct = NativeMethods.WindowFromPoint(cursor);
        nint root = NativeMethods.GetAncestor(direct, NativeMethods.GA_ROOT);
        if (direct != mainWindow || !IsOutsideVisibleFrame(point))
            return (direct, root, root);

        // WindowFromPoint includes our invisible resize border. Retry the same
        // point without that border while preserving Windows' normal Z-order.
        _checkingPastResizeBorder = true;
        try
        {
            nint hit = NativeMethods.WindowFromPoint(cursor);
            return (direct, root, NativeMethods.GetAncestor(hit, NativeMethods.GA_ROOT));
        }
        finally { _checkingPastResizeBorder = false; }
    }

    internal nint? HandleMessage(uint message) =>
        _checkingPastResizeBorder && message == WmNcHitTest ? (nint)(-1) : null;

    private bool IsOutsideVisibleFrame(PixelPoint point) =>
        NativeMethods.DwmGetWindowAttribute(mainWindow, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
            out var frame, Marshal.SizeOf<NativeMethods.Rect>()) == 0 && frame.ToPixelRect().IsValid &&
        (point.X < frame.Left || point.X >= frame.Right || point.Y < frame.Top || point.Y >= frame.Bottom);
}
