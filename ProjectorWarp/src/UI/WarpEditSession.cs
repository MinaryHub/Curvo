using System.Collections.Immutable;
using System.Numerics;
using Curvo.Geometry;
using Curvo.Rendering;

namespace Curvo.UI;

/// <summary>
/// 핸들 선택 · 끌기 · 미세 이동 같은 편집 조작의 실제 동작.
/// 투사 화면(<see cref="OverlayEditor"/>)과 컨트롤 패널의 미리보기(<see cref="WarpCanvas"/>)가
/// 같은 것을 쓰므로 어디서 편집해도 똑같이 움직인다. 좌표는 모두 출력 정규화 좌표(0~1)이다.
/// </summary>
internal sealed class WarpEditSession
{
    /// <summary>이만큼(픽셀) 움직이기 전에는 클릭으로 본다. 고르기만 하려다 정렬이 어긋나는 것을 막는다.</summary>
    private const float DragThresholdPixels = 2.0f;

    private enum DragKind
    {
        None,
        /// <summary>빈 곳을 눌러 범위 선택 중.</summary>
        Marquee,
        Corner,
        ControlPoints,
    }

    private readonly WarpSettings _settings;
    private readonly OverlayState _overlay;
    private readonly UndoHistory _history;
    private readonly Action<Action<WarpSettings>> _edit;
    private readonly Action _requestRender;

    private DragKind _drag;
    private bool _dragMoved;
    /// <summary>끌지 않고 놓으면 선택을 누른 점 하나로 줄일지. Ctrl 로 더한 직후에는 줄이지 않는다.</summary>
    private bool _collapseOnClick;
    private int _dragLeader = -1;
    private Vector2 _dragStart;
    private Vector2 _viewport = Vector2.One;
    /// <summary>끌기 시작 시점의 상태. 움직임은 항상 여기서부터 다시 계산해 오차가 쌓이지 않는다.</summary>
    private WarpSettings _dragOrigin;
    private ImmutableHashSet<int> _selectionBeforeMarquee = ImmutableHashSet<int>.Empty;

    /// <param name="edit">설정을 렌더 스레드와 겹치지 않게 바꾸고 다시 그리는 함수.</param>
    public WarpEditSession(WarpSettings settings, OverlayState overlay, UndoHistory history,
        Action<Action<WarpSettings>> edit, Action requestRender)
    {
        _settings = settings;
        _overlay = overlay;
        _history = history;
        _edit = edit;
        _requestRender = requestRender;
        _dragOrigin = settings;
    }

    /// <summary>설정이나 선택이 바뀌어 화면 표시를 맞춰야 할 때.</summary>
    public event Action? Changed;

    public bool IsDragging => _drag != DragKind.None;

    private bool CanEditControlPoints => _settings.BezierEnabled && _overlay.ShowControlGrid;

    private void NotifyOverlay()
    {
        _requestRender();
        Changed?.Invoke();
    }

    // ---- 마우스 ----------------------------------------------------------

    /// <param name="viewport">화면 픽셀 크기. 잡기 판정과 화면비 계산에 쓴다.</param>
    /// <param name="toggle">기존 선택에 더하거나 뺀다(Ctrl).</param>
    public void PointerDown(Vector2 point, Vector2 viewport, bool toggle)
    {
        CancelDrag();
        if (viewport.X <= 0 || viewport.Y <= 0 || _overlay.Compare) return;

        _viewport = viewport;
        _dragStart = point;
        _dragMoved = false;
        _collapseOnClick = !toggle;
        _dragOrigin = _settings.Clone();
        var mapping = new WarpMapping(_settings, viewport.X / viewport.Y);

        // 네 모서리에서는 코너 핀과 제어점이 겹친다. 그냥 누르면 코너 핀, Ctrl 과 함께면 제어점이 잡힌다.
        if (_settings.CornerPinEnabled && !toggle)
        {
            int corner = FindNearest(4, i => mapping.CornerToOutput(_settings.CornerPoints[i]), point);
            if (corner >= 0)
            {
                _overlay.ClearSelection();
                _overlay.SelectedCorner = corner;
                (_drag, _dragLeader) = (DragKind.Corner, corner);
                NotifyOverlay();
                return;
            }
        }

        int hit = CanEditControlPoints ? FindNearest(_settings.Grid.Count, mapping.ControlPointToOutput, point) : -1;
        if (hit < 0)
        {
            _selectionBeforeMarquee = toggle ? _overlay.SelectedControlPoints : ImmutableHashSet<int>.Empty;
            _drag = DragKind.Marquee;
            return;
        }

        ImmutableHashSet<int> selection = _overlay.SelectedControlPoints;
        if (toggle) selection = selection.Contains(hit) ? selection.Remove(hit) : selection.Add(hit);
        else if (!selection.Contains(hit)) selection = ImmutableHashSet.Create(hit);

        _overlay.SelectedCorner = -1;
        _overlay.SelectedControlPoints = selection;
        if (selection.Contains(hit)) (_drag, _dragLeader) = (DragKind.ControlPoints, hit);
        NotifyOverlay();
    }

    /// <param name="constrainAxis">가로나 세로 한 방향으로만 움직인다(Shift).</param>
    public void PointerMove(Vector2 point, bool constrainAxis)
    {
        if (_drag == DragKind.None) return;

        Vector2 delta = point - _dragStart;
        Vector2 pixels = delta * _viewport;
        if (!_dragMoved && pixels.Length() < DragThresholdPixels) return;

        bool firstMove = !_dragMoved;
        _dragMoved = true;

        if (_drag == DragKind.Marquee)
        {
            _overlay.Marquee = SelectionMarquee.Between(_dragStart, point);
            _requestRender();
            Changed?.Invoke();
            return;
        }

        // 실제로 움직이기 직전에 한 번만 기록한다.
        if (firstMove) _history.Push(_settings);
        if (constrainAxis)
            delta = MathF.Abs(pixels.X) >= MathF.Abs(pixels.Y) ? delta with { Y = 0.0f } : delta with { X = 0.0f };

        MoveSelection(_dragOrigin, _dragLeader, delta);
        Changed?.Invoke();
    }

    public void PointerUp()
    {
        DragKind drag = _drag;
        bool moved = _dragMoved;
        int leader = _dragLeader;
        SelectionMarquee? marquee = _overlay.Marquee;
        EndDrag();

        if (drag == DragKind.Marquee)
        {
            ImmutableHashSet<int> selection = _selectionBeforeMarquee;
            if (moved && marquee is not null && CanEditControlPoints)
            {
                var mapping = new WarpMapping(_settings, _viewport.X / _viewport.Y);
                selection = selection.Union(Enumerable.Range(0, _settings.Grid.Count)
                    .Where(i => marquee.Contains(mapping.ControlPointToOutput(i))));
            }
            _overlay.ClearSelection();
            _overlay.SelectedControlPoints = selection;
            NotifyOverlay();
        }
        else if (drag == DragKind.ControlPoints && !moved && _collapseOnClick)
        {
            // 여러 점을 고른 상태에서 하나를 끌지 않고 누르기만 했으면 그 점만 남긴다.
            _overlay.SelectedControlPoints = ImmutableHashSet.Create(leader);
            NotifyOverlay();
        }
    }

    /// <summary>끌던 것을 그 자리에서 놓는다(마우스 캡처를 잃었을 때).</summary>
    public void CancelDrag()
    {
        if (_drag == DragKind.None) return;
        EndDrag();
        NotifyOverlay();
    }

    private void EndDrag()
    {
        _drag = DragKind.None;
        _dragLeader = -1;
        _dragMoved = false;
        _overlay.Marquee = null;
    }

    /// <summary>픽셀 반경 안에서 가장 가까운 핸들의 인덱스. 없으면 -1.</summary>
    private int FindNearest(int count, Func<int, Vector2> position, Vector2 target)
    {
        float bestDistance = AppConfig.HandlePickRadiusPixels;
        int best = -1;
        for (int i = 0; i < count; i++)
        {
            float distance = ((position(i) - target) * _viewport).Length();
            if (distance <= bestDistance) (bestDistance, best) = (distance, i);
        }
        return best;
    }

    // ---- 이동 -------------------------------------------------------------

    /// <summary>origin 상태에서 선택한 핸들들을 출력 좌표로 delta 만큼 옮긴 결과를 설정에 쓴다.</summary>
    private void MoveSelection(WarpSettings origin, int leader, Vector2 delta)
    {
        float aspect = _viewport.X / _viewport.Y;
        if (_overlay.SelectedCorner >= 0)
        {
            Vector2[] corners = MoveCorners(origin, aspect, delta);
            _edit(settings => settings.TrySetCorners(corners));
            return;
        }

        ImmutableHashSet<int> selection = _overlay.SelectedControlPoints;
        if (selection.IsEmpty) return;
        Dictionary<int, Vector2> moved = MoveControlPoints(origin, aspect, selection, leader, delta);
        _edit(settings =>
        {
            foreach ((int index, Vector2 value) in moved) settings.Grid[index] = value;
        });
    }

    private Vector2[] MoveCorners(WarpSettings origin, float aspect, Vector2 delta)
    {
        // 좌상, 우상, 우하, 좌하 순서에서 좌우 / 상하 / 대각 짝.
        int index = _overlay.SelectedCorner;
        var mapping = new WarpMapping(origin, aspect);
        var corners = (Vector2[])origin.CornerPoints.Clone();
        Vector2 moved = Clamp(mapping.OutputToCorner(mapping.CornerToOutput(corners[index]) + delta));
        Vector2 change = moved - corners[index];
        corners[index] = moved;

        int horizontal = index ^ 1, vertical = 3 - index, diagonal = vertical ^ 1;
        if (_overlay.MirrorHorizontally) corners[horizontal] = Clamp(corners[horizontal] + change * new Vector2(-1, 1));
        if (_overlay.MirrorVertically) corners[vertical] = Clamp(corners[vertical] + change * new Vector2(1, -1));
        if (_overlay.MirrorHorizontally && _overlay.MirrorVertically)
            corners[diagonal] = Clamp(corners[diagonal] - change);
        return corners;
    }

    private Dictionary<int, Vector2> MoveControlPoints(
        WarpSettings origin, float aspect, ImmutableHashSet<int> selection, int leader, Vector2 delta)
    {
        ControlPointGrid grid = origin.Grid;
        var mapping = new WarpMapping(origin, aspect);
        var moved = new Dictionary<int, Vector2>();
        bool horizontal = _overlay.MirrorHorizontally, vertical = _overlay.MirrorVertically;

        if (!horizontal && !vertical)
        {
            // 핸들마다 화면에서 같은 거리만큼 움직인다(코너 핀으로 기울어 있어도 마우스를 따라온다).
            foreach (int index in selection)
                moved[index] = Clamp(mapping.OutputToControlPoint(index, mapping.ControlPointToOutput(index) + delta));
            return moved;
        }

        // 대칭: 끄는 핸들과 같은 쪽은 그대로, 반대쪽은 거울처럼, 가운데 줄은 그 축으로 움직이지 않는다.
        if (!selection.Contains(leader)) leader = selection.Min();
        Vector2 change = mapping.OutputToControlPoint(leader, mapping.ControlPointToOutput(leader) + delta) - grid[leader];
        (int leaderSideX, int leaderSideY) = Side(grid, leader);
        foreach (int index in selection)
        {
            for (int copy = 0; copy < 4; copy++)
            {
                if ((copy & 1) != 0 && !horizontal || (copy & 2) != 0 && !vertical) continue;
                int column = index % grid.Columns, row = index / grid.Columns;
                if ((copy & 1) != 0) column = grid.Columns - 1 - column;
                if ((copy & 2) != 0) row = grid.Rows - 1 - row;
                int target = row * grid.Columns + column;

                (int sideX, int sideY) = Side(grid, target);
                var factor = new Vector2(
                    horizontal ? sideX * leaderSideX : 1,
                    vertical ? sideY * leaderSideY : 1);
                moved[target] = Clamp(grid[target] + change * factor);
            }
        }
        return moved;
    }

    /// <summary>격자 가운데를 기준으로 어느 쪽인지(-1, 0, 1).</summary>
    private static (int X, int Y) Side(ControlPointGrid grid, int index) => (
        Math.Sign(2 * (index % grid.Columns) - (grid.Columns - 1)),
        Math.Sign(2 * (index / grid.Columns) - (grid.Rows - 1)));

    private static Vector2 Clamp(Vector2 point) => Vector2.Clamp(point,
        new Vector2(AppConfig.MinControlCoordinate), new Vector2(AppConfig.MaxControlCoordinate));

    // ---- 키보드 · 버튼 명령 ------------------------------------------------

    /// <summary>선택한 핸들을 픽셀 단위로 옮긴다.</summary>
    /// <returns>옮길 것이 있었는지.</returns>
    public bool Nudge(Vector2 pixels, Vector2 viewport)
    {
        bool hasSelection = _overlay.SelectedCorner >= 0 || !_overlay.SelectedControlPoints.IsEmpty;
        if (!hasSelection || IsDragging || viewport.X <= 0 || viewport.Y <= 0) return false;

        _viewport = viewport;
        _history.PushCoalesced(_settings, "nudge");
        MoveSelection(_settings.Clone(), leader: -1, pixels / viewport);
        Changed?.Invoke();
        return true;
    }

    public void SelectAll()
    {
        if (!CanEditControlPoints || IsDragging) return;
        _overlay.SelectedCorner = -1;
        _overlay.SelectedControlPoints = Enumerable.Range(0, _settings.Grid.Count).ToImmutableHashSet();
        NotifyOverlay();
    }

    /// <summary>다음(또는 이전) 핸들 하나를 고른다. 마우스 없이 방향키로만 맞출 때 쓴다.</summary>
    public void SelectNext(int direction)
    {
        if (IsDragging) return;
        ImmutableHashSet<int> selection = _overlay.SelectedControlPoints;
        int corners = _settings.CornerPinEnabled ? 4 : 0;
        int total = corners + (CanEditControlPoints ? _settings.Grid.Count : 0);
        if (total == 0) return;

        // 코너 핀 4 개 다음에 제어점을 이어 붙인 순서로 돈다.
        int current = _overlay.SelectedCorner >= 0 ? _overlay.SelectedCorner
            : !selection.IsEmpty ? corners + (direction > 0 ? selection.Max() : selection.Min())
            : direction > 0 ? -1 : 0;
        int next = ((current + direction) % total + total) % total;

        _overlay.ClearSelection();
        if (next < corners) _overlay.SelectedCorner = next;
        else _overlay.SelectedControlPoints = ImmutableHashSet.Create(next - corners);
        NotifyOverlay();
    }

    /// <summary>선택한 핸들만 원래 자리로 되돌린다.</summary>
    public bool ResetSelection()
    {
        if (IsDragging) return false;
        int corner = _overlay.SelectedCorner;
        ImmutableHashSet<int> selection = _overlay.SelectedControlPoints;
        if (corner < 0 && selection.IsEmpty) return false;

        _history.Push(_settings);
        _edit(settings =>
        {
            if (corner >= 0)
            {
                var corners = (Vector2[])settings.CornerPoints.Clone();
                corners[corner] = WarpSettings.CreateDefaultCorners()[corner];
                settings.TrySetCorners(corners);
            }
            foreach (int index in selection.Where(i => i < settings.Grid.Count))
                settings.Grid[index] = settings.Grid.NodeParameter(index);
        });
        Changed?.Invoke();
        return true;
    }

    public void ResetGeometry() => Apply(settings => settings.ResetGeometry());

    /// <summary>실행 취소를 한 번 기록하고 설정을 바꾼다. 격자 구조가 바뀔 수 있으므로 선택도 지운다.</summary>
    public void Apply(Action<WarpSettings> change)
    {
        EndDrag();
        _history.Push(_settings);
        _overlay.ClearSelection();
        _edit(change);
        Changed?.Invoke();
    }

    public void Undo() => ApplyHistory(undo: true);

    public void Redo() => ApplyHistory(undo: false);

    private void ApplyHistory(bool undo)
    {
        EndDrag();
        bool changed = false;
        _edit(settings =>
        {
            changed = undo ? _history.Undo(settings) : _history.Redo(settings);
            // 다시 그리기 전에 선택을 지워야 이전 격자의 선택 표시가 남지 않는다.
            if (changed) _overlay.ClearSelection();
        });
        if (changed) Changed?.Invoke();
    }

    public void ToggleEditMode()
    {
        _overlay.EditMode = !_overlay.EditMode;
        NotifyOverlay();
    }

    /// <summary>참조 그리드. 안내선은 편집 모드에서만 보이므로, 켤 때는 편집 모드도 함께 켠다.</summary>
    public void ToggleReferenceGrid()
    {
        bool visible = _overlay.EditMode && _overlay.ShowReferenceGrid;
        _overlay.ShowReferenceGrid = !visible;
        if (!visible) _overlay.EditMode = true;
        NotifyOverlay();
    }

    public void ToggleDiagonals()
    {
        bool visible = _overlay.EditMode && _overlay.ShowDiagonals;
        _overlay.ShowDiagonals = !visible;
        if (!visible) _overlay.EditMode = true;
        NotifyOverlay();
    }

    public void ToggleCompare()
    {
        EndDrag();
        _overlay.Compare = !_overlay.Compare;
        NotifyOverlay();
    }

    public void NextPattern()
    {
        TestPattern[] patterns = Enum.GetValues<TestPattern>();
        _overlay.Pattern = patterns[(Array.IndexOf(patterns, _overlay.Pattern) + 1) % patterns.Length];
        NotifyOverlay();
    }
}
