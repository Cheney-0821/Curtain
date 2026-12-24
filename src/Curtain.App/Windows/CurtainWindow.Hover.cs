using System.Diagnostics;
using System.Numerics;
using Curtain.Core.Geometry;
using Curtain.Core.Rendering;
using Curtain.Core.Settings;
using Curtain.App.Services;
using Microsoft.Graphics.Canvas.Effects;
using Windows.UI;
using Windows.UI.Composition;

namespace Curtain.App.Windows;

internal sealed partial class CurtainWindow
{
    private HoverRevealMode _hoverMode;
    private double _hoverReveal;
    private HoverTransition? _hoverTransition;
    private CompositionEffectBrush? _featheredBlur;
    private CompositionRadialGradientBrush? _feather;
    private CompositionColorGradientStop[] _featherStops = [];
    private Vector2? _featherCenter;
    private Vector2? _featherRadius;
    private SpriteVisual? _hoverProtectedTiles;
    private PixelRect _blurBounds;
    private bool _hoverAnimationFailed;

    private readonly record struct HoverTransition(double From, double To, long Started)
    {
        internal double Duration => OverlayFadeCurve.DurationFor(From, To);
        internal double Sample(long now) =>
            OverlayFadeCurve.Sample(From, To, Stopwatch.GetElapsedTime(Started, now).TotalMilliseconds, Duration);
    }

    internal bool HoverRevealAvailable => !_hoverAnimationFailed;
    internal bool CanHoverReveal => HoverRevealAvailable && _desiredVisible && IsVisible && _blurBounds.IsValid &&
        !_pendingShow && !IsEditingClearRegions && _areaDrag is null && !IsProtectionMenuOpen && !HasSurfaceCapture;

    private double WholeHoverBlurFactor => _hoverMode == HoverRevealMode.Window ? 1 - _hoverReveal / 255 : 1;

    internal void SetHoverReveal(HoverRevealMode mode, PixelPoint center = default, bool immediate = false)
    {
        if (_disposed) return;
        try
        {
            if (immediate)
            {
                ResetHoverReveal();
                return;
            }
            if (mode != HoverRevealMode.Off && _hoverMode != mode)
            {
                ResetHoverReveal();
                if (mode == HoverRevealMode.Pointer)
                {
                    EnsureFeatheredBlur();
                    MainBlurSurface.Brush = _featheredBlur;
                }
                _hoverMode = mode;
                if (mode == HoverRevealMode.Pointer)
                {
                    ApplyBlur();
                    UpdateHoverProtectedTiles();
                }
            }
            if (_hoverMode == HoverRevealMode.Off) return;
            if (mode == HoverRevealMode.Pointer && _feather is { } feather)
            {
                var nextCenter = new Vector2(center.X, center.Y);
                var radius = new Vector2(_settings.HoverRadius * RegionScale);
                if (_featherCenter != nextCenter)
                {
                    feather.EllipseCenter = nextCenter;
                    _featherCenter = nextCenter;
                }
                if (_featherRadius != radius)
                {
                    feather.EllipseRadius = radius;
                    _featherRadius = radius;
                }
            }
            double target = mode == HoverRevealMode.Off ? 0 : 255;
            if ((_hoverTransition?.To ?? _hoverReveal) == target) return;
            long now = Stopwatch.GetTimestamp();
            _hoverTransition = new(_hoverTransition?.Sample(now) ?? _hoverReveal, target, now);
            // Start the same blur curve on entry, before the next animation tick.
            TickHoverTransition();
            if (_hoverTransition.HasValue) _timer.Start();
        }
        catch
        {
            ResetHoverReveal();
            throw;
        }
    }

    private void TickHoverAnimation()
    {
        if (_hoverTransition is null) return;
        try { TickHoverTransition(); }
        catch (Exception error)
        {
            _hoverAnimationFailed = true;
            ResetHoverReveal();
            CurtainDiagnostics.WriteException("overlay.hover-reveal.failed", error, operationId: _operationId,
                stage: "animation", sessionId: _sessionId, ruleId: _ruleId);
        }
    }

    private void TickHoverTransition()
    {
        if (_hoverTransition is not { } motion) return;
        _hoverReveal = motion.Sample(Stopwatch.GetTimestamp());
        bool completed = _hoverReveal == motion.To;
        if (completed)
        {
            _hoverTransition = null;
            if (motion.To == 0)
            {
                ResetHoverReveal("Covered");
                return;
            }
        }
        ApplyHoverBlur();
        if (completed) WriteHoverDiagnostic("overlay.hover-reveal.completed", _hoverMode, "Revealed");
    }

    private void ResetHoverReveal(string reasonCode = "Interrupted")
    {
        var previous = _hoverMode;
        _hoverMode = HoverRevealMode.Off;
        _hoverTransition = null;
        _hoverReveal = 0;
        if (previous == HoverRevealMode.Pointer)
        {
            MainBlurSurface.Brush = _effect;
            if (_hoverProtectedTiles is { } tiles) tiles.IsVisible = false;
            ApplyFeatherOpacity();
        }
        else if (previous == HoverRevealMode.Window)
            ApplyHoverBlur();
        if (previous != HoverRevealMode.Off)
            WriteHoverDiagnostic("overlay.hover-reveal.completed", previous, reasonCode);
    }

    private void WriteHoverDiagnostic(string eventName, HoverRevealMode mode, string reasonCode) =>
        CurtainDiagnostics.Write(eventName, operationId: _operationId,
            stage: mode.ToString(), reasonCode: reasonCode, hwnd: Handle.ToInt64(),
            ownerHwnd: _protectedWindowHandle, targetProcessId: (int)_protectedProcessId,
            metricName: mode == HoverRevealMode.Pointer ? "RadiusDip" : null,
            metricValue: mode == HoverRevealMode.Pointer ? _settings.HoverRadius : 0,
            sessionId: _sessionId, ruleId: _ruleId);

    private void ApplyHoverBlur()
    {
        if (_hoverMode == HoverRevealMode.Pointer)
        {
            ApplyFeatherOpacity();
            return;
        }
        ApplyBlur();
        if (_areaTransition is { } area) ApplyAreaBlur(area.Sample(Stopwatch.GetTimestamp()));
    }

    private void EnsureFeatheredBlur()
    {
        if (_featheredBlur is not null) return;
        var feather = _compositor.CreateRadialGradientBrush();
        CompositionEffectBrush? brush = null;
        try
        {
            feather.MappingMode = CompositionMappingMode.Absolute;
            feather.ExtendMode = CompositionGradientExtendMode.Clamp;
            var stops = new[] { 0f, .65f, .82f, 1f }.Select(offset =>
                _compositor.CreateColorGradientStop(offset, Color.FromArgb(255, 255, 255, 255))).ToArray();
            foreach (var stop in stops) feather.ColorStops.Add(stop);
            using var blur = new GaussianBlurEffect
            {
                Name = "Blur", BorderMode = EffectBorderMode.Hard,
                Source = new CompositionEffectSourceParameter("Source")
            };
            using var mask = new AlphaMaskEffect
            {
                Source = blur,
                AlphaMask = new CompositionEffectSourceParameter("Feather")
            };
            using var factory = _compositor.CreateEffectFactory(mask, new[] { "Blur.BlurAmount" });
            brush = factory.CreateBrush();
            brush.SetSourceParameter("Source", _backdrop);
            brush.SetSourceParameter("Feather", feather);
            _feather = feather;
            _featherStops = stops;
            _featheredBlur = brush;
        }
        catch
        {
            brush?.Dispose();
            foreach (var stop in feather.ColorStops) stop.Dispose();
            feather.Dispose();
            throw;
        }
    }

    private void ApplyFeatherOpacity()
    {
        if (_featherStops.Length == 0) return;
        var center = Color.FromArgb((byte)Math.Round(255 - _hoverReveal), 255, 255, 255);
        _featherStops[0].Color = center;
        _featherStops[1].Color = center;
        _featherStops[2].Color = Color.FromArgb((byte)Math.Round(255 - _hoverReveal * .5), 255, 255, 255);
    }

    private void UpdateHoverProtectedTiles()
    {
        if (_hoverMode != HoverRevealMode.Pointer) return;
        var tiles = _clearRegions.Where(area => !area.IsClear && area != _areaTransition?.Area)
            .SelectMany(area => area.VisibleTiles(_blurBounds.Width, _blurBounds.Height, RegionScale)).ToArray();
        if (tiles.Length == 0)
        {
            if (_hoverProtectedTiles is { } previous) previous.IsVisible = false;
            return;
        }
        // Closed regions already have their own switch; keep them covered inside the moving feather.
        EnsureMainBlurVisual();
        if (_hoverProtectedTiles is null)
        {
            var visual = _compositor.CreateSpriteVisual();
            visual.RelativeSizeAdjustment = Vector2.One;
            visual.Brush = _effect;
            _visual.Children.InsertAbove(visual, _mainBlurVisual);
            _hoverProtectedTiles = visual;
        }
        SetBlurClip(_hoverProtectedTiles, tiles);
        _hoverProtectedTiles.IsVisible = true;
    }

    private void CloseHoverVisuals()
    {
        if (_hoverProtectedTiles is { } tiles)
        {
            ClearBlurClip(tiles);
            tiles.Brush = null;
            _visual.Children.Remove(tiles);
            tiles.Dispose();
        }
        MainBlurSurface.Brush = null;
        _featheredBlur?.Dispose();
        foreach (var stop in _featherStops) stop.Dispose();
        _feather?.Dispose();
    }
}
