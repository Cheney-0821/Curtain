using Curtain.Core.Settings;

namespace Curtain.Core.Protection;

public sealed record WindowProtectionShortcut(string WindowClass, int Slot, GlobalHotkeySettings Keys,
    bool RequiresConfirmation = false)
{
    internal bool IsValid => !string.IsNullOrWhiteSpace(WindowClass) && WindowClass.Length <= 256 &&
        Slot is >= 0 and < WindowClearLayout.MaxLayouts && Keys is { Enabled: true } &&
        CurtainUserSettingsStore.IsValidHotkey(Keys);

    public bool Matches(string windowClass, int slot) =>
        Slot == slot && string.Equals(WindowClass, windowClass, StringComparison.OrdinalIgnoreCase);
}
