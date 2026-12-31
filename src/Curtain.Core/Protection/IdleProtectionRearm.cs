namespace Curtain.Core.Protection;

/// <summary>Tracks the last window-protection action and the full-screen restore cooldown.</summary>
public sealed class IdleProtectionRearm
{
    private long? _resumedAt;
    private uint? _lastProtectedWindowInput;
    public void Resume(long now) => _resumedAt = now;
    public bool AllowsActivation(long now, double minutes) =>
        _resumedAt is not { } resumed || now - resumed >= minutes * 60_000;

    public bool AllowsWindowActivation(uint lastInputTick) => _lastProtectedWindowInput != lastInputTick;
    public void WindowsProtected(uint lastInputTick) => _lastProtectedWindowInput = lastInputTick;
}
