using System.ComponentModel;
using Curtain.App.Localization;
using Curtain.Core.Protection;
using Curtain.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Curtain.App.Services;

public sealed class ProtectedApplicationItem : INotifyPropertyChanged
{
    internal string Key { get; }
    internal ProtectedWindowItem[] Members { get; private set; } = [];
    private ProtectedAppRule? _rule;
    private bool _iconRequested;
    private bool _disposed;
    private (string Path, string? AppId)? _iconIdentity;
    private WindowProtectionSettings _defaults = new();
    internal Guid? RuleId => _rule?.RuleId;
    internal ProtectedAppRule? Rule => _rule;
    public bool HasWindows => Members.Length != 0;
    public bool CanCustomize => HasWindows || _rule?.KeepEmojiPanelClear is not null;
    public ImageSource? Icon { get; private set; }
    public Visibility FallbackIconVisibility => Icon is null ? Visibility.Visible : Visibility.Collapsed;
    public WindowProtectionSettings ProtectionOptions => HasWindows ? Members[0].ProtectionOptions
        : WindowBlurScale.Resolve(_defaults, _rule?.CustomProtection);
    public bool UsesGlobal => HasWindows ? Members[0].UsesGlobal : _rule?.CustomProtection is null;
    public string Title => _rule?.DisplayName ?? Members.FirstOrDefault()?.Title ?? string.Empty;
    public string State => HasWindows ? LocalizationService.Get("ApplicationWindowState", Members.Length,
        Members.Count(item => item.Session.Target.IsClosed)) : LocalizationService.Get("ApplicationNotRunning");
    public event PropertyChangedEventHandler? PropertyChanged;

    internal ProtectedApplicationItem(string key, ProtectedWindowItem[] members, ProtectedAppRule? rule,
        WindowProtectionSettings defaults)
    {
        Key = key;
        Update(members, rule, defaults);
    }

    internal void Update(ProtectedWindowItem[] members, ProtectedAppRule? rule, WindowProtectionSettings defaults)
    {
        foreach (var item in Members) item.PropertyChanged -= OnMemberChanged;
        Members = members;
        _rule = rule;
        _defaults = defaults;
        foreach (var item in Members) item.PropertyChanged += OnMemberChanged;
        PropertyChanged?.Invoke(this, new(nameof(ProtectionOptions)));
        PropertyChanged?.Invoke(this, new(nameof(UsesGlobal)));
        PropertyChanged?.Invoke(this, new(nameof(Title)));
        PropertyChanged?.Invoke(this, new(nameof(State)));
        PropertyChanged?.Invoke(this, new(nameof(HasWindows)));
        PropertyChanged?.Invoke(this, new(nameof(CanCustomize)));
        if (_iconRequested) LoadIcon();
    }

    internal void LoadIcon()
    {
        if (_disposed) return;
        _iconRequested = true;
        var identity = _rule?.Identity;
        if (identity is null && _iconIdentity is null && Members.FirstOrDefault() is { } member)
            identity = ApplicationIdentityReader.TryRead((nint)member.Session.Target.Identity.Handle).Identity;
        if (identity is null) return;
        var source = (identity.ExecutablePath, identity.ApplicationUserModelId);
        if (_iconIdentity == source) return;
        _iconIdentity = source;
        _ = LoadIconAsync(identity, source);
    }

    private async Task LoadIconAsync(ProtectedAppIdentity identity, (string, string?) source)
    {
        ImageSource? image;
        try { image = await ApplicationIconLoader.LoadAsync(identity); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        { image = null; }
        if (_disposed || _iconIdentity != source) return;
        Icon = image;
        CurtainDiagnostics.Write("ui.application-icon.resolved", stage: "application-list",
            reasonCode: image is null ? "Fallback" : "Loaded", ruleId: RuleId?.ToString("N"));
        PropertyChanged?.Invoke(this, new(nameof(Icon)));
        PropertyChanged?.Invoke(this, new(nameof(FallbackIconVisibility)));
    }

    private void OnMemberChanged(object? sender, PropertyChangedEventArgs args)
    {
        PropertyChanged?.Invoke(this, new(nameof(ProtectionOptions)));
        PropertyChanged?.Invoke(this, new(nameof(UsesGlobal)));
        PropertyChanged?.Invoke(this, new(nameof(Title)));
        PropertyChanged?.Invoke(this, new(nameof(State)));
    }

    internal void Dispose()
    {
        _disposed = true;
        foreach (var item in Members) item.PropertyChanged -= OnMemberChanged;
    }
}
