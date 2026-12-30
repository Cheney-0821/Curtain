using System.Runtime.InteropServices;
using Curtain.Core.Geometry;

namespace Curtain.App.Interop;

internal static class HoverInputNative
{
    internal const uint WmInput = 0x00FF;
    private const string MicrosoftCandidateClass = "Microsoft.IME.UIManager.CandidateWindow.Host";
    private const uint RawInputHeaderCommand = 0x10000005;
    private const uint RawInputKeyboard = 1;
    private const uint InputSink = 0x00000100, RemoveDevice = 0x00000001;
    private const uint MenuOrMove = 0x00000002 | 0x00000004 | 0x00000008 | 0x00000010;

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage, Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type, Size;
        public nint Device, Parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public NativeMethods.Rect CaretRect;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(ref RawInputDevice device, uint count, uint size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint input, uint command, out RawInputHeader data,
        ref uint size, uint headerSize);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int MapWindowPoints(nint from, nint to, ref NativeMethods.Point point, uint count);

    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint window);

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll")]
    private static extern bool LogicalToPhysicalPointForPerMonitorDPI(nint window, ref NativeMethods.Point point);

    internal static bool SetKeyboardNotifications(nint window, bool enabled)
    {
        var device = new RawInputDevice { UsagePage = 1, Usage = 6,
            Flags = enabled ? InputSink : RemoveDevice, Target = enabled ? window : 0 };
        return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<RawInputDevice>());
    }

    internal static bool IsKeyboardActivity(nint input)
    {
        // Read the device kind. The raw keyboard payload is never requested.
        uint headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        uint size = headerSize;
        return GetRawInputData(input, RawInputHeaderCommand, out var header, ref size, headerSize) == headerSize &&
            header.Type == RawInputKeyboard;
    }

    internal static bool TryGetFocus(nint target, uint thread, out GuiThreadInfo info)
    {
        info = new() { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(thread, ref info) && info.Active == target && info.Focus != 0 &&
            (info.Flags & MenuOrMove) == 0 && NativeMethods.GetAncestor(info.Focus, NativeMethods.GA_ROOT) == target;
    }

    internal static PixelPoint? GetCaret(nint target, GuiThreadInfo info)
    {
        if (info.Caret == 0 || info.CaretRect.Bottom <= info.CaretRect.Top ||
            NativeMethods.GetAncestor(info.Caret, NativeMethods.GA_ROOT) != target) return null;

        var point = new NativeMethods.Point { X = info.CaretRect.Left,
            Y = info.CaretRect.Top + (info.CaretRect.Bottom - info.CaretRect.Top) / 2 };
        nint previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(info.Caret));
        if (previous == 0) return null;
        try
        {
            if (MapWindowPoints(info.Caret, 0, ref point, 1) == 0 && Marshal.GetLastPInvokeError() != 0) return null;
            return LogicalToPhysicalPointForPerMonitorDPI(info.Caret, ref point) ? new(point.X, point.Y) : null;
        }
        finally { SetThreadDpiAwarenessContext(previous); }
    }

    internal static bool IsCandidateFor(nint window, nint target, uint thread)
    {
        if (window == 0 || window == target || !NativeMethods.IsWindowVisible(window)) return false;
        nint owner = NativeMethods.GetWindow(window, NativeMethods.GW_OWNER);
        bool belongs = owner != 0
            ? NativeMethods.GetAncestor(owner, NativeMethods.GA_ROOT) == target
            : NativeMethods.GetWindowThreadProcessId(window, out _) == thread;
        return belongs && NativeMethods.ClassOf(window) == MicrosoftCandidateClass;
    }

    internal static bool HasCandidate(nint target, uint thread, PixelRect targetBounds, ref nint lastCandidate)
    {
        if (IsCandidateFor(lastCandidate, target, thread) && NativeMethods.GetVisibleBounds(lastCandidate) is { } cached &&
            targetBounds.Intersects(cached)) return true;
        lastCandidate = 0;
        nint window = NativeMethods.GetWindow(target, NativeMethods.GW_HWNDPREV);
        for (int i = 0; window != 0 && i < 512; i++, window = NativeMethods.GetWindow(window, NativeMethods.GW_HWNDPREV))
        {
            if (!IsCandidateFor(window, target, thread) || NativeMethods.GetVisibleBounds(window) is not { } bounds ||
                !targetBounds.Intersects(bounds)) continue;
            lastCandidate = window;
            return true;
        }
        return false;
    }
}
