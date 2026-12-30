using System.ComponentModel;
using System.Diagnostics;
using Curtain.App.Interop;

namespace Curtain.App.Services;

internal readonly record struct WindowDiagnosticIdentity(int ProcessId, string? ProcessName, string? WindowClass)
{
    internal static WindowDiagnosticIdentity Read(nint window)
    {
        if (window == 0) return default;
        NativeMethods.GetWindowThreadProcessId(window, out uint processId);
        return new((int)processId, ReadProcessName(processId), SafeWindowClass(NativeMethods.ClassOf(window)));
    }

    private static string ReadProcessName(uint processId)
    {
        if (processId == 0) return "unavailable";
        if (processId == Environment.ProcessId) return "curtain";
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return SafeProcessName(process.ProcessName) ?? "unavailable";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or
                                      NotSupportedException or System.Security.SecurityException)
        {
            return "unavailable";
        }
    }

    internal static string? SafeProcessName(string? name)
    {
        string? code = name?.ToLowerInvariant();
        return code switch
        {
            null or "" => null,
            "curtain" or "chrome" or "chromium" or "msedge" or "firefox" or "brave" or "opera" or "vivaldi" or
            "explorer" or "applicationframehost" or "notepad" or "weixin" or "wechat" or "wxwork" or "unavailable" => code,
            _ => "other"
        };
    }

    internal static string? SafeWindowClass(string? name) => name switch
    {
        null or "" => null,
        "Chrome_WidgetWin_0" or "Chrome_WidgetWin_1" or "Chrome_RenderWidgetHostHWND" or "MozillaWindowClass" or
        "ApplicationFrameWindow" or "Windows.UI.Core.CoreWindow" or "WinUIDesktopWin32WindowClass" or
        "Microsoft.UI.Content.DesktopChildSiteBridge" or "CabinetWClass" or "Notepad" or "Shell_TrayWnd" or
        "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "Curtain.Gaussian.Overlay" => name,
        _ => "other"
    };
}
