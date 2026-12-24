using System.Collections.Immutable;
using System.Numerics;
using Curvo.Geometry;

namespace Curvo.Rendering;

/// <summary>범위 선택 사각형(출력 정규화 좌표).</summary>
internal sealed record SelectionMarquee(Vector2 Minimum, Vector2 Maximum)
{
    public static SelectionMarquee Between(Vector2 a, Vector2 b) => new(Vector2.Min(a, b), Vector2.Max(a, b));

    public bool Contains(Vector2 point) =>
        point.X >= Minimum.X && point.X <= Maximum.X && point.Y >= Minimum.Y && point.Y <= Maximum.Y;
}

/// <summary>
/// 편집 오버레이 표시 상태(프리셋에는 저장하지 않는 화면 전용 상태).
/// 렌더 스레드가 읽는 동안 UI 가 바꾸므로, 여러 값으로 된 상태는 불변 객체를 통째로 갈아 끼운다.
/// </summary>
internal sealed class OverlayState
{
    /// <summary>편집 모드. 끄면 오버레이를 전혀 그리지 않는다.</summary>
    public bool EditMode { get; set; }

    /// <summary>비교 보기. 켜진 동안 모든 변형을 건너뛰고 원본을 그대로 보여 준다.</summary>
    public bool Compare { get; set; }

    /// <summary>제어점 격자선 표시.</summary>
    public bool ShowControlGrid { get; set; } = true;

    /// <summary>참조 그리드 표시.</summary>
    public bool ShowReferenceGrid { get; set; }

    /// <summary>대각선 표시.</summary>
    public bool ShowDiagonals { get; set; }

    public TestPattern Pattern { get; set; } = TestPattern.None;

    /// <summary>제어점을 끌 때 좌우 / 상하 대칭인 점도 함께 움직인다.</summary>
    public bool MirrorHorizontally { get; set; }

    public bool MirrorVertically { get; set; }

    /// <summary>선택된 제어점 인덱스들.</summary>
    public ImmutableHashSet<int> SelectedControlPoints { get; set; } = ImmutableHashSet<int>.Empty;

    /// <summary>선택된 코너 핀 인덱스(-1 = 없음).</summary>
    public int SelectedCorner { get; set; } = -1;

    /// <summary>범위 선택 중이면 그 사각형.</summary>
    public SelectionMarquee? Marquee { get; set; }

    public void ClearSelection()
    {
        SelectedControlPoints = ImmutableHashSet<int>.Empty;
        SelectedCorner = -1;
        Marquee = null;
    }
}
