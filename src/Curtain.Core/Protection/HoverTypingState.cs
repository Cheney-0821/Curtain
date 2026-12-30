using Curtain.Core.Geometry;

namespace Curtain.Core.Protection;

public enum HoverTypingSource { Caret, InputAnchor, Held }

public sealed class HoverTypingState
{
    private const int WaitForTextPositionMs = 1800;
    private PixelPoint? _keyboardPointer;
    private PixelPoint? _lastCaret;
    private long _lastInput;
    private bool _observedCandidate;

    public bool IsAt(PixelPoint pointer) => _keyboardPointer == pointer;

    public void NoteKeyboardInput(PixelPoint pointer, long now)
    {
        if (!IsAt(pointer)) Reset();
        _keyboardPointer = pointer;
        _lastInput = now;
    }

    public (PixelPoint Point, HoverTypingSource Source)? Sample(PixelPoint pointer, PixelRect target,
        PixelPoint? caret, PixelPoint? inputAnchor, bool candidateVisible, long now)
    {
        if (!IsAt(pointer) || !ClearArea.Contains(target, pointer)) return null;
        if (caret is { } point && ClearArea.Contains(target, point))
        {
            _lastCaret = point;
            return (point, HoverTypingSource.Caret);
        }
        if (_lastCaret is { } last && ClearArea.Contains(target, last)) return (last, HoverTypingSource.Held);
        if (inputAnchor is { } anchor && ClearArea.Contains(target, anchor)) return (anchor, HoverTypingSource.InputAnchor);

        _observedCandidate |= candidateVisible;
        return _observedCandidate || now - _lastInput < WaitForTextPositionMs ? (pointer, HoverTypingSource.Held) : null;
    }

    public void Reset()
    {
        _keyboardPointer = null;
        _lastCaret = null;
        _observedCandidate = false;
    }
}
