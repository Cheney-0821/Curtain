using Curtain.App.Interop;
using Curtain.Core.Settings;
using Curtain.Core.Protection;
using Microsoft.UI.Dispatching;

namespace Curtain.App.Services;

/// <summary>Polls the Windows session's last keyboard/mouse input, not key contents.</summary>
internal sealed class IdleProtectionMonitor : IDisposable
{
    private readonly DispatcherQueueTimer _timer;
    private readonly Func<AutoProtectionSettings> _getSettings;
    private readonly Func<AutoProtectionScope, bool> _activate;
    private readonly Action _refreshScreens;
    private readonly Func<bool> _isAutomaticScreenProtectionActive;
    private AutoProtectionSettings? _lastLoggedSettings;
    private bool _wasThresholdReached;
    private readonly IdleProtectionRearm _rearm = new();
    internal void ResetAfterResume()
    {
        _rearm.Resume(Environment.TickCount64);
        _wasThresholdReached = false;
    }
    internal IdleProtectionMonitor(DispatcherQueue dispatcher, Func<AutoProtectionSettings> getSettings,
        Func<bool> isAutomaticScreenProtectionActive, Func<AutoProtectionScope, bool> activate, Action refreshScreens)
    {
        _getSettings = getSettings;
        _isAutomaticScreenProtectionActive = isAutomaticScreenProtectionActive;
        _activate = activate;
        _refreshScreens = refreshScreens;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.IsRepeating = true;
        _timer.Tick += OnTick;
        _timer.Start();
    }
    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        try
        {
            _refreshScreens();
            var settings = _getSettings();
            var idle = settings.Enabled ? PrivacyNative.GetIdleSample() : null;
            double idleSeconds = idle?.Duration.TotalSeconds ?? 0;
            bool screenActive = _isAutomaticScreenProtectionActive();
            CurtainRuntimeStatus.SetAutoProtection(settings.Enabled, settings.IdleMinutes,
                settings.Scope.ToString(), screenActive, idleSeconds);
            if (_lastLoggedSettings != settings)
            {
                _lastLoggedSettings = settings;
                CurtainDiagnostics.Write("idle.settings", stage: "idle-monitor",
                    reasonCode: settings.Enabled ? "Enabled" : "Disabled",
                    metricName: "IdleThresholdSeconds", metricValue: settings.IdleMinutes * 60);
            }
            if (!settings.Enabled) return;
            bool reached = _rearm.AllowsActivation(Environment.TickCount64, settings.IdleMinutes) &&
                idle is { } sample && sample.Duration >= TimeSpan.FromMinutes(settings.IdleMinutes);
            if (reached != _wasThresholdReached)
            {
                _wasThresholdReached = reached;
                CurtainDiagnostics.Write("idle.threshold", reached ? CurtainDiagnosticLevel.Information : CurtainDiagnosticLevel.Trace,
                    stage: "idle-threshold", reasonCode: reached ? "Reached" : "Reset",
                    errorCode: (int)Math.Min(int.MaxValue, idleSeconds),
                    metricName: "IdleSeconds", metricValue: idleSeconds);
            }
            if (!reached || screenActive || idle is not { } input) return;
            bool windows = settings.Scope == AutoProtectionScope.AddedWindows;
            if (windows && !_rearm.AllowsWindowActivation(input.LastInputTick)) return;
            if (_activate(settings.Scope) && windows) _rearm.WindowsProtected(input.LastInputTick);
        }
        catch (Exception ex)
        {
            CurtainDiagnostics.WriteException("idle.monitor.failed", ex,
                stage: "idle-tick", reasonCode: "IdleMonitorFailure");
            System.Diagnostics.Debug.WriteLine("Curtain idle monitor: " + ex.Message);
        }
    }
    public void Dispose()
    {
        _timer.Stop(); _timer.Tick -= OnTick;
        CurtainDiagnostics.Write("idle.monitor.stopped", stage: "idle-monitor", reasonCode: "Disposed");
    }
}
