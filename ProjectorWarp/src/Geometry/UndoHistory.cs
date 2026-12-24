namespace Curvo.Geometry;

/// <summary>워핑 상태 스냅샷 기반 실행 취소 / 다시 실행.</summary>
internal sealed class UndoHistory
{
    private readonly List<WarpSettings> _undoStack = new();
    private readonly List<WarpSettings> _redoStack = new();
    /// <summary>마지막으로 묶어 기록한 조작과 그 시각. 슬라이더 한 번 끌기가 기록 수백 개가 되지 않게 한다.</summary>
    private string? _lastKey;
    private long _lastPushMilliseconds;

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>상태를 바꾸기 <b>직전</b>에 호출한다.</summary>
    public void Push(WarpSettings current)
    {
        _lastKey = null;
        _undoStack.Add(current.Clone());
        if (_undoStack.Count > AppConfig.UndoStackDepth) _undoStack.RemoveAt(0);
        _redoStack.Clear();
    }

    /// <summary>
    /// 같은 조작(key)이 짧은 간격으로 이어지면 처음 한 번만 기록한다.
    /// 슬라이더와 방향키처럼 잇달아 바뀌는 입력을 실행 취소 한 번으로 되돌리기 위한 것이다.
    /// </summary>
    public void PushCoalesced(WarpSettings current, string key) => PushCoalesced(current, key, Environment.TickCount64);

    internal void PushCoalesced(WarpSettings current, string key, long nowMilliseconds)
    {
        bool continues = _lastKey == key &&
            nowMilliseconds - _lastPushMilliseconds < AppConfig.UndoCoalesceMilliseconds;
        if (!continues) Push(current);
        _lastKey = key;
        _lastPushMilliseconds = nowMilliseconds;
    }

    public bool Undo(WarpSettings live)
    {
        _lastKey = null;
        if (_undoStack.Count == 0) return false;
        WarpSettings snapshot = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _redoStack.Add(live.Clone());
        live.CopyFrom(snapshot);
        return true;
    }

    public bool Redo(WarpSettings live)
    {
        _lastKey = null;
        if (_redoStack.Count == 0) return false;
        WarpSettings snapshot = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _undoStack.Add(live.Clone());
        live.CopyFrom(snapshot);
        return true;
    }

    public void Clear()
    {
        _lastKey = null;
        _undoStack.Clear();
        _redoStack.Clear();
    }
}
