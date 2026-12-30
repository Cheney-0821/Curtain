using System.ComponentModel;
using System.Runtime.InteropServices;
using Curtain.App.Interop;
using Curtain.Core.Geometry;

namespace Curtain.App.Services;

/// <summary>Receives keyboard activity on a message-only window with an independent input queue.</summary>
internal sealed class HoverKeyboardActivity : IDisposable
{
    internal sealed record Sample(nint Foreground, PixelPoint Pointer, long Timestamp);

    private const uint RegistrationChanged = NativeMethods.WM_APP + 1;
    private const uint Stop = NativeMethods.WM_APP + 2;
    private volatile bool _enabled = true;
    private volatile bool _disposed;
    private nint _window;
    private Sample? _latest;

    internal HoverKeyboardActivity()
    {
        new Thread(Run) { Name = "Curtain hover keyboard activity", IsBackground = true }.Start();
    }

    internal void SetEnabled(bool enabled)
    {
        if (_disposed || _enabled == enabled) return;
        _enabled = enabled;
        Interlocked.Exchange(ref _latest, null);
        Post(RegistrationChanged);
    }

    internal Sample? TakeLatest() => Interlocked.Exchange(ref _latest, null);

    private void Run()
    {
        nint window = 0;
        bool registered = false;
        try
        {
            window = HandleNative.CreateWindowExW(0, "Static", "", 0, 0, 0, 0, 0,
                (nint)(-3), 0, HandleNative.GetModuleHandleW(null), 0); // HWND_MESSAGE
            if (window == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            Volatile.Write(ref _window, window);
            if (_disposed) return;
            SyncRegistration(window, ref registered);

            while (SelectionNative.GetMessageW(out var message, 0, 0, 0) > 0)
            {
                if (_disposed || message.Id == Stop) break;
                if (message.Id == RegistrationChanged)
                    SyncRegistration(window, ref registered);
                else if (message.Id == HoverInputNative.WmInput)
                {
                    if (registered && _enabled && HoverInputNative.IsKeyboardActivity(message.LParam) &&
                        NativeMethods.GetCursorPos(out var cursor))
                    {
                        Interlocked.Exchange(ref _latest, new Sample(NativeMethods.GetForegroundWindow(),
                            new PixelPoint(cursor.X, cursor.Y), Environment.TickCount64));
                    }
                    HandleNative.DefWindowProcW(window, message.Id, (nint)message.WParam, message.LParam);
                }
                else SelectionNative.DispatchMessageW(ref message);
            }
        }
        catch (Exception error)
        {
            CurtainDiagnostics.WriteException("overlay.hover-input.listener-failed", error,
                stage: "keyboard-activity", reasonCode: "ListenerFailed");
        }
        finally
        {
            Volatile.Write(ref _window, 0);
            if (registered) HoverInputNative.SetKeyboardNotifications(window, false);
            if (window != 0) HandleNative.DestroyWindow(window);
        }
    }

    private void SyncRegistration(nint window, ref bool registered)
    {
        bool enabled = _enabled;
        if (registered == enabled) return;
        Interlocked.Exchange(ref _latest, null);
        if (HoverInputNative.SetKeyboardNotifications(window, enabled))
        {
            registered = enabled;
            CurtainDiagnostics.Write("overlay.hover-input.listener-state", stage: "keyboard-activity",
                reasonCode: enabled ? "Enabled" : "Disabled");
        }
        else CurtainDiagnostics.Write("overlay.hover-input.registration-failed", CurtainDiagnosticLevel.Warning,
            stage: "keyboard-activity", reasonCode: enabled ? "RegisterFailed" : "UnregisterFailed",
            errorCode: Marshal.GetLastPInvokeError());
    }

    private void Post(uint message)
    {
        nint window = Volatile.Read(ref _window);
        if (window != 0) NativeMethods.PostMessageW(window, message, 0, 0);
    }

    public void Dispose()
    {
        _disposed = true;
        _enabled = false;
        Interlocked.Exchange(ref _latest, null);
        Post(Stop);
    }
}
