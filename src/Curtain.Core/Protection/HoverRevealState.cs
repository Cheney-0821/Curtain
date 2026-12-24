using Curtain.Core.Geometry;

namespace Curtain.Core.Protection;

public sealed class HoverRevealState
{
    private PixelPoint? _stationaryPointer;

    public bool Update(PixelPoint? pointerInWindow, bool eligible)
    {
        if (pointerInWindow != _stationaryPointer) _stationaryPointer = null;
        return eligible && pointerInWindow.HasValue && !_stationaryPointer.HasValue;
    }

    // A deliberate close also covers a stationary pointer. The next movement can reveal again.
    public void Reset(PixelPoint? stationaryPointer = null) => _stationaryPointer = stationaryPointer;
}
