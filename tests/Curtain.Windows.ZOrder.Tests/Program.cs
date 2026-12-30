using System.Runtime.InteropServices;
using Curtain.App.Interop;
using Curtain.App.Services;
using Curtain.Core.Geometry;
using Curtain.Core.Protection;
using Curtain.Core.Sessions;

NativeZOrderCheck.Run();
NativeZOrderCheck.CheckTypingCandidate();
NativeZOrderCheck.CheckSelectionResizeBorder();

internal static class NativeZOrderCheck
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title,
        uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint attributes);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref TestWindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string name, nint instance);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam);
    private static readonly WindowProc DefaultProcedure = DefWindowProcW;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TestWindowClass
    {
        public uint Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu, Name;
    }

    private static void Check(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException(name);
        Console.WriteLine("PASS: " + name);
    }

    internal static void Run()
    {
        nint foreground = NativeMethods.GetForegroundWindow();
        var display = PrivacyNative.Displays()[0];
        var area = new ScreenRect(display.Monitor, display.Left + 80, display.Top + 80, 120, 80);
        nint overlay = CreateWindowExW(0x08000080, "STATIC", "Curtain Z-order check", 0x80000000,
            area.Left, area.Top, area.Width, area.Height, 0, 0, 0, 0);
        nint popup = CreateWindowExW(0x08000080, "STATIC", "Controlled popup", 0x80000000,
            area.Left, area.Top, area.Width, area.Height, 0, 0, 0, 0);
        try
        {
            Check(overlay != 0 && popup != 0, "controlled HWND creation");
            PrivacyNative.PositionFullScreen(overlay, area, showWindow: false);
            Check(!NativeMethods.IsWindowVisible(overlay), "hidden positioning does not show overlay");
            NativeMethods.ShowWindow(overlay, 4);
            Check(PrivacyNative.RaiseFullScreen(overlay), "visible overlay can be raised without activation");
            for (int i = 0; i < 10; i++)
            {
                PrivacyNative.PositionFullScreen(popup, area);
                nint detected = PrivacyNative.FindFullScreenOccluder(overlay, area);
                Check(detected == popup, $"new topmost popup is detected ({i + 1}/10)");
                Check(PrivacyNative.RaiseFullScreen(overlay) &&
                    PrivacyNative.FindFullScreenOccluder(overlay, area) == 0,
                    $"non-activating Z-order repair ({i + 1}/10)");
            }
            Check(NativeMethods.GetForegroundWindow() == foreground, "foreground unchanged");
            NativeMethods.GetWindowRect(overlay, out var rect);
            Check(rect.Left == area.Left && rect.Top == area.Top &&
                rect.Right - rect.Left == area.Width && rect.Bottom - rect.Top == area.Height,
                "repair preserves geometry");
            PrivacyNative.PositionFullScreen(popup, area with { Left = area.Left + 200 });
            Check(PrivacyNative.FindFullScreenOccluder(overlay, area) == 0, "non-overlapping popup ignored");
            PrivacyNative.PositionFullScreen(popup, area with { Width = 1, Height = 1 });
            Check(PrivacyNative.FindFullScreenOccluder(overlay, area) == 0, "1x1 shell-style helper ignored");
            NativeMethods.ShowWindow(overlay, NativeMethods.SW_HIDE);
            Check(PrivacyNative.RaiseFullScreen(overlay) && !NativeMethods.IsWindowVisible(overlay),
                "raising never reveals a hidden overlay");
        }
        finally
        {
            if (popup != 0) DestroyWindow(popup);
            if (overlay != 0) DestroyWindow(overlay);
        }
        Check(!NativeMethods.IsWindow(overlay) && !NativeMethods.IsWindow(popup), "controlled HWNDs released");
        CheckContainedToolPopup(new(area.Left, area.Top, area.Left + 300, area.Top + 220));
        Console.WriteLine("Native HWND checks only; Acrylic and WinEvent guard GUI acceptance remain separate.");
    }

    private static void CheckContainedToolPopup(PixelRect bounds)
    {
        const uint noActivate = 0x08000000;
        const uint toolWindow = 0x00000080;
        const uint popupStyle = 0x80000000;
        PixelRect inside = new(bounds.Left + 40, bounds.Top + 40, bounds.Left + 150, bounds.Top + 120);
        nint target = CreateWindowExW(noActivate, "STATIC", "", popupStyle, bounds.Left, bounds.Top,
            bounds.Width, bounds.Height, 0, 0, 0, 0);
        nint overlay = CreateWindowExW(noActivate | toolWindow, "STATIC", "", popupStyle, bounds.Left,
            bounds.Top, bounds.Width, bounds.Height, target, 0, 0, 0);
        nint pin = CreateWindowExW(noActivate | toolWindow, "STATIC", "", popupStyle, bounds.Left,
            bounds.Top, 18, 12, target, 0, 0, 0);
        nint popup = CreateWindowExW(noActivate | toolWindow, "BUTTON", "", popupStyle, inside.Left,
            inside.Top, inside.Width, inside.Height, 0, 0, 0, 0);
        nint above = CreateWindowExW(noActivate | toolWindow | 0x8, "STATIC", "", popupStyle, inside.Left,
            inside.Top, 12, 12, 0, 0, 0, 0);
        nint regionControl = CreateWindowExW(noActivate | toolWindow, "STATIC", "", popupStyle, inside.Left,
            inside.Top, 18, 12, overlay, 0, 0, 0);
        try
        {
            Check(target != 0 && overlay != 0 && pin != 0 && popup != 0 && above != 0 && regionControl != 0,
                "window and ownerless tool popup created");
            nint foreground = NativeMethods.GetForegroundWindow();
            uint thread = NativeMethods.GetWindowThreadProcessId(target, out uint process);
            NativeMethods.ShowWindow(target, 4);
            Check(NativeMethods.PositionAbove(overlay, target, bounds), "window overlay initially covers target");
            NativeMethods.ShowWindow(popup, 4);
            Check(NativeMethods.SetWindowPos(popup, 0, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE |
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE), "tool popup opens above target");
            string popupClass = NativeMethods.ClassOf(popup);
            Check(NativeMethods.FindContainedToolPopup(target, bounds, process, thread, popupClass, true)?.Handle == popup,
                "matching ownerless tool popup detected");
            Check(NativeMethods.FindContainedToolPopup(target, bounds, process, thread, "OTHER", true) is null &&
                NativeMethods.FindContainedToolPopup(target, bounds, 0, thread, popupClass, true) is null &&
                NativeMethods.FindContainedToolPopup(target, bounds, process, thread, popupClass, false) is null,
                "unrelated class and process rejected");
            Check(NativeMethods.PositionAbove(overlay, popup, bounds) &&
                NativeMethods.GetWindow(popup, NativeMethods.GW_HWNDPREV) == overlay,
                "overlay covers foreground-positioned popup");
            Check(NativeMethods.GetForegroundWindow() == foreground &&
                NativeMethods.GetWindow(overlay, NativeMethods.GW_OWNER) == target &&
                NativeMethods.GetVisibleBounds(popup) == inside, "focus, owner and popup position preserved");
            NativeMethods.SetWindowPos(popup, 0, bounds.Right - 20, inside.Top, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            Check(NativeMethods.FindContainedToolPopup(target, bounds, process, thread, popupClass, true) is null,
                "partially overlapping popup does not raise the main window overlay");
            NativeMethods.ShowWindow(popup, NativeMethods.SW_HIDE);
            Check(NativeMethods.FindContainedToolPopup(target, bounds, process, thread, popupClass, true) is null,
                "hidden popup does not raise the overlay");

            NativeMethods.ShowWindow(pin, 4);
            NativeMethods.ShowWindow(above, 4);
            Check(NativeMethods.KeepAboveNormalWindows(overlay, pin), "overlay and pin raised before popup opens");
            Check(IsAbove(above, pin) && IsAbove(pin, overlay), "unrelated always-on-top window stays above the pin and overlay");
            Check(NativeMethods.EnsureAbove(regionControl, overlay) && IsAbove(regionControl, overlay) &&
                !NativeMethods.IsWindowVisible(regionControl), "hidden clear-area control joins the overlay band without appearing");
            NativeMethods.SetWindowPos(popup, 0, inside.Left, inside.Top, inside.Width, inside.Height,
                NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOACTIVATE);
            Check(IsAbove(overlay, popup), "newly shown popup starts below overlay without a correction");
            Check(NativeMethods.SetOverlayOwner(popup, target) &&
                NativeMethods.FindContainedToolPopup(target, bounds, process, thread, popupClass, false)?.Handle == popup,
                "owned tool popup matches the stricter owner rule");
            var identity = new WindowIdentity(target.ToInt64(), process, thread, NativeMethods.ClassOf(target), 0);
            Check(NativeMethods.FindClearEmojiPanel(identity, bounds, popupClass, EmojiPanelKind.WeCom, 96)?.Handle == popup &&
                NativeMethods.FindClearEmojiPanel(identity with { ProcessId = 0 }, bounds, popupClass, EmojiPanelKind.WeCom, 96) is null &&
                NativeMethods.FindClearEmojiPanel(identity, bounds, popupClass, EmojiPanelKind.WeChat, 96) is null,
                "clear emoji panel requires the matching process, ownership and panel profile");
            Check(NativeMethods.PositionBetweenOwnerAndPopup(overlay, target, popup, bounds, pin) &&
                IsAbove(popup, overlay) && IsAbove(overlay, target) &&
                NativeMethods.GetWindow(overlay, NativeMethods.GW_OWNER) == target &&
                NativeMethods.GetForegroundWindow() == foreground,
                "clear panel stays above the overlay while the owner stays covered and focus is unchanged");
            Check(NativeMethods.PositionAbove(pin, overlay, bounds) &&
                NativeMethods.PositionBetweenOwnerAndPopup(overlay, target, popup, bounds, pin) &&
                IsAbove(popup, pin) && IsAbove(pin, overlay),
                "pin and clear panel retain their order across repeated updates");
            Check(NativeMethods.PositionAbove(overlay, target, bounds) &&
                NativeMethods.PositionAbove(pin, overlay, bounds) &&
                (NativeMethods.GetWindowLongPtr(overlay, NativeMethods.GWL_EXSTYLE).ToInt64() & 0x8) == 0 &&
                (NativeMethods.GetWindowLongPtr(pin, NativeMethods.GWL_EXSTYLE).ToInt64() & 0x8) == 0 &&
                NativeMethods.GetForegroundWindow() == foreground,
                "overlay and pin return to normal Z-order without changing foreground");
            const uint orderOnly = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;
            Check(NativeMethods.SetWindowPos(regionControl, (nint)1, 0, 0, 0, 0, orderOnly) &&
                IsAbove(overlay, regionControl),
                "clear-area control can be displaced during reordering");
            NativeMethods.ShowWindow(regionControl, NativeMethods.SW_SHOWNOACTIVATE);
            Check(NativeMethods.EnsureAbove(regionControl, overlay) && IsAbove(regionControl, overlay) &&
                NativeMethods.GetWindow(regionControl, NativeMethods.GW_OWNER) == overlay &&
                NativeMethods.GetForegroundWindow() == foreground,
                "clear-area control returns above the normal overlay and preserves focus and ownership");
            NativeMethods.ShowWindow(popup, NativeMethods.SW_HIDE);
            Check(!NativeMethods.PositionBetweenOwnerAndPopup(overlay, target, popup, bounds, pin) &&
                NativeMethods.KeepAboveNormalWindows(overlay, pin) && IsAbove(overlay, target),
                "closing the panel restores the normal blur layer above the owner");
        }
        finally
        {
            if (regionControl != 0) DestroyWindow(regionControl);
            if (above != 0) DestroyWindow(above);
            if (popup != 0) DestroyWindow(popup);
            if (pin != 0) DestroyWindow(pin);
            if (overlay != 0) DestroyWindow(overlay);
            if (target != 0) DestroyWindow(target);
        }
    }

    internal static void CheckTypingCandidate()
    {
        const string candidateClass = "Microsoft.IME.UIManager.CandidateWindow.Host";
        const uint popup = 0x80000000, noActivateTool = 0x08000080;
        var module = GetModuleHandleW(null);
        var windowClass = new TestWindowClass { Name = candidateClass, Instance = module,
            Procedure = Marshal.GetFunctionPointerForDelegate(DefaultProcedure) };
        Check(RegisterClassW(ref windowClass) != 0, "IME candidate fixture class registered");
        var display = PrivacyNative.Displays()[0];
        int left = display.Left - 2200, top = display.Top - 1600;
        var bounds = new PixelRect(left, top, left + 480, top + 320);
        nint owner = 0, other = 0, candidate = 0;
        try
        {
            owner = CreateWindowExW(noActivateTool, "STATIC", "", popup, left, top, 480, 320, 0, 0, module, 0);
            other = CreateWindowExW(noActivateTool, "STATIC", "", popup, left, top, 480, 320, 0, 0, module, 0);
            candidate = CreateWindowExW(noActivateTool, candidateClass, "", popup, left + 30, top + 140,
                200, 38, owner, 0, module, 0);
            Check(owner != 0 && other != 0 && candidate != 0, "IME fixture uses controlled native windows");
            NativeMethods.ShowWindow(owner, NativeMethods.SW_SHOWNOACTIVATE);
            NativeMethods.ShowWindow(candidate, NativeMethods.SW_SHOWNOACTIVATE);
            uint thread = NativeMethods.GetWindowThreadProcessId(owner, out _);
            bool registered = HoverInputNative.SetKeyboardNotifications(owner, true);
            bool unregistered = HoverInputNative.SetKeyboardNotifications(owner, false);
            Check(registered && unregistered, "keyboard activity can be started and stopped for this process");
            Check(HoverInputNative.IsCandidateFor(candidate, owner, thread) &&
                !HoverInputNative.IsCandidateFor(candidate, other, thread),
                "IME candidate belongs only to its edit window, including when another window shares its thread");
            nint previous = 0;
            Check(HoverInputNative.HasCandidate(owner, thread, bounds, ref previous) && previous == candidate,
                "visible IME popup marks an input session");
            Check(NativeMethods.SetWindowPos(candidate, 0, left, top + 140, 470, 38,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE) &&
                HoverInputNative.HasCandidate(owner, thread, bounds, ref previous),
                "the same IME session stays active after its candidate list shifts and grows");
            NativeMethods.ShowWindow(candidate, NativeMethods.SW_HIDE);
            Check(!HoverInputNative.HasCandidate(owner, thread, bounds, ref previous) && previous == 0,
                "selecting a candidate discards the hidden window even when its handle is cached");
        }
        finally
        {
            if (candidate != 0) DestroyWindow(candidate);
            if (other != 0) DestroyWindow(other);
            if (owner != 0) DestroyWindow(owner);
            UnregisterClassW(candidateClass, module);
        }
    }

    internal static void CheckSelectionResizeBorder()
    {
        nint desktop = CreateDesktopW("CurtainPickerTest_" + Guid.NewGuid().ToString("N"), 0, 0, 0, 0x01ff, 0);
        Check(desktop != 0, "picker fixtures use a private desktop");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (!SetThreadDesktop(desktop)) throw new InvalidOperationException("Cannot attach to picker test desktop");
                CheckSelectionResizeBorderOnDesktop();
            }
            catch (Exception error) { failure = error; }
        });
        try { thread.Start(); thread.Join(); }
        finally { CloseDesktop(desktop); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    private static void CheckSelectionResizeBorderOnDesktop()
    {
        const string fixtureClass = "Curtain.Picker.ResizeBorder.Test";
        const uint popup = 0x80000000;
        const uint overlapped = 0x00CF0000;
        const uint showWithoutActivation = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
        var display = PrivacyNative.Displays()[0];
        int left = display.Left + 80, top = display.Top + 80;
        nint foreground = NativeMethods.GetForegroundWindow();
        nint module = GetModuleHandleW(null);
        var windowClass = new TestWindowClass { Name = fixtureClass, Instance = module,
            Procedure = Marshal.GetFunctionPointerForDelegate(DefaultProcedure) };
        Check(RegisterClassW(ref windowClass) != 0, "picker fixture class registered");
        nint target = 0, main = 0;
        try
        {
            target = CreateWindowExW((uint)NativeMethods.WS_EX_NOACTIVATE, fixtureClass, "", popup,
                left, top, 520, 420, 0, 0, module, 0);
            main = CreateWindowExW((uint)NativeMethods.WS_EX_NOACTIVATE, fixtureClass, "", overlapped,
                left + 100, top + 60, 320, 300, 0, 0, module, 0);
            Check(target != 0 && main != 0, "picker fixtures created");
            var hitTest = new WindowSelectionHitTest(main);
            using var messages = new WindowMessageHost(main, hitTest.HandleMessage);
            Check(NativeMethods.SetWindowPos(target, -1, left, top, 520, 420, showWithoutActivation) &&
                NativeMethods.SetWindowPos(main, -1, left + 100, top + 60, 320, 300, showWithoutActivation),
                "picker fixtures shown in overlapping Z-order");
            PixelRect visible = NativeMethods.GetVisibleBounds(main) ?? throw new InvalidOperationException("No picker frame");
            var edge = new PixelPoint(visible.Left - 1, visible.Top + visible.Height / 2);
            Check(hitTest.At(new(left + 20, edge.Y)).SelectionRoot == target, "exposed background window remains selectable");
            var atEdge = hitTest.At(edge);
            Check(atEdge.Direct == main && atEdge.Root == main && atEdge.SelectionRoot == target,
                "the invisible resize border does not block the target during selection");
            Check(hitTest.At(new(visible.Left + 30, edge.Y)).SelectionRoot == main,
                "the visible foreground window blocks selection behind it");
            Check(NativeMethods.WindowFromPoint(new() { X = edge.X, Y = edge.Y }) == main &&
                NativeMethods.IsWindowVisible(main) && NativeMethods.GetVisibleBounds(main) == visible &&
                NativeMethods.GetForegroundWindow() == foreground,
                "selection preserves normal resize hit testing, visibility, geometry and focus");
        }
        finally
        {
            if (main != 0) DestroyWindow(main);
            if (target != 0) DestroyWindow(target);
            UnregisterClassW(fixtureClass, module);
        }
    }

    private static bool IsAbove(nint upper, nint lower)
    {
        for (nint window = NativeMethods.GetWindow(lower, NativeMethods.GW_HWNDPREV);
             window != 0; window = NativeMethods.GetWindow(window, NativeMethods.GW_HWNDPREV))
        {
            if (window == upper) return true;
        }
        return false;
    }
}

// The linked NativeMethods file references a title fallback. These tests never
// read window titles or call that fallback, and do not need WinUI resources.
namespace Curtain.App.Localization
{
    internal static class LocalizationService
    {
        internal static string Get(string key, params object?[] args) => key;
    }
}
