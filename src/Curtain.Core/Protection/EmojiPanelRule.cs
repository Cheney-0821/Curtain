using Curtain.Core.Geometry;

namespace Curtain.Core.Protection;

public enum EmojiPanelKind { None, WeChat, WeCom }

public static class EmojiPanelRule
{
    private static bool IsWeChat(string process) =>
        process.Equals("Weixin", StringComparison.OrdinalIgnoreCase) ||
        process.Equals("WeChat", StringComparison.OrdinalIgnoreCase);

    public static bool SupportsProcess(string process) =>
        IsWeChat(process) || process.Equals("WXWork", StringComparison.OrdinalIgnoreCase);

    public static EmojiPanelKind IdentifyTarget(string process, string windowClass)
    {
        if (IsWeChat(process) &&
            windowClass.StartsWith("Qt", StringComparison.Ordinal) &&
            windowClass.EndsWith("QWindowIcon", StringComparison.Ordinal))
            return EmojiPanelKind.WeChat;
        return process.Equals("WXWork", StringComparison.OrdinalIgnoreCase) && windowClass == "WeWorkWindow"
            ? EmojiPanelKind.WeCom : EmojiPanelKind.None;
    }

    public static bool IsWeChatPanelBounds(PixelRect target, PixelRect popup, int dpi)
    {
        if (!target.IsValid || !popup.IsValid) return false;
        double scale = Math.Max(96, dpi) / 96d;
        // The observed square panel ended immediately above the compose toolbar. The same Qt
        // class also hosted much smaller tools, including panels owned by the chat window.
        double width = popup.Width / scale, height = popup.Height / scale;
        if (width is < 440 or > 550 || height is < 440 or > 550 || Math.Abs(width - height) > 8) return false;
        int horizontalOverlap = Math.Min(target.Right, popup.Right) - Math.Max(target.Left, popup.Left);
        return horizontalOverlap >= popup.Width / 2 &&
            popup.Bottom >= target.Top + target.Height * 0.65 &&
            popup.Bottom <= target.Bottom + 48 * scale;
    }
}
