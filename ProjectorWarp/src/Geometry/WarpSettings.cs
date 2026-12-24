using System.Numerics;

namespace Curvo.Geometry;

/// <summary>출력 화면에 겹쳐 그리는 테스트 패턴 종류.</summary>
internal enum TestPattern
{
    None = 0,
    Grid = 1,
    Checker = 2,
    Rings = 3,
    ColorBars = 4,
    WhiteField = 5,
    BlackField = 6,
}

/// <summary>
/// 변형 + 색상 보정 전체 상태. 프리셋 저장 단위이자 실행 취소 스냅샷 단위.
/// 모든 좌표는 출력 화면 기준 정규화(0~1) 좌표이다. 적용 순서는 <see cref="WarpMapping"/> 참고.
/// </summary>
internal sealed class WarpSettings
{
    // ---- 내용 배치: 투사 영역 안에 원본을 놓는 방식 -----------------------
    public PictureFraming Picture { get; set; } = PictureFraming.Default;

    // ---- 화면 배치: 보정이 끝난 화면 전체의 이동 · 크기 · 회전 · 키스톤 ----
    public ScreenPlacement Placement { get; set; } = ScreenPlacement.Default;

    // ---- 표면 모양: 위에서부터 차례로 적용 --------------------------------
    /// <summary>바꿀 때는 항상 새 배열로 통째로 갈아 끼운다(렌더 스레드가 읽는 중일 수 있다).</summary>
    public IReadOnlyList<SurfaceShape> Shapes { get; set; } = Array.Empty<SurfaceShape>();

    // ---- 코너 핀 ----------------------------------------------------------
    public bool CornerPinEnabled { get; set; }

    /// <summary>좌상, 우상, 우하, 좌하 순서.</summary>
    public Vector2[] CornerPoints { get; private set; } = CreateDefaultCorners();

    // ---- 제어점 격자 ------------------------------------------------------
    /// <summary>제어점 격자를 쓸지. 보간 방식은 격자가 갖는다(이름은 베지어만 있던 때의 것).</summary>
    public bool BezierEnabled { get; set; } = true;

    public ControlPointGrid Grid { get; private set; } = new();

    private int _tessellation = AppConfig.DefaultTessellation;

    public int Tessellation
    {
        get => _tessellation;
        set => _tessellation = Math.Clamp(value, AppConfig.MinTessellation, AppConfig.MaxTessellation);
    }

    // ---- 색상 보정 --------------------------------------------------------
    public bool ColorEnabled { get; set; }

    public float Brightness { get; set; } = AppConfig.DefaultBrightness;

    public float Contrast { get; set; } = AppConfig.DefaultContrast;

    public float Gamma { get; set; } = AppConfig.DefaultGamma;

    public float Saturation { get; set; } = 1.0f;

    /// <summary>색상 회전(도).</summary>
    public float Hue { get; set; }

    // 채널별 이득. 색온도가 다른 프로젝터끼리 흰색을 맞출 때 쓴다.
    public float RedGain { get; set; } = 1.0f;

    public float GreenGain { get; set; } = 1.0f;

    public float BlueGain { get; set; } = 1.0f;

    // ---- 엣지 블렌딩 ------------------------------------------------------
    public bool EdgeBlendEnabled { get; set; }

    public float EdgeBlendLeft { get; set; }

    public float EdgeBlendRight { get; set; }

    public float EdgeBlendTop { get; set; }

    public float EdgeBlendBottom { get; set; }

    public float EdgeBlendGamma { get; set; } = AppConfig.DefaultEdgeBlendGamma;

    public static Vector2[] CreateDefaultCorners() => new[]
    {
        new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1),
    };

    public void SetCornerPoints(IReadOnlyList<Vector2> corners)
    {
        if (corners.Count != 4) return;
        CornerPoints = corners.ToArray();
    }

    /// <summary>네 모서리를 옮긴다. 사각형이 꼬이거나 오목해지면 바꾸지 않고 false 를 돌려준다.</summary>
    public bool TrySetCorners(Vector2[] corners)
    {
        if (!Homography.IsConvexQuad(corners)) return false;
        CornerPoints = corners;
        return true;
    }

    public Homography BuildCornerPin() => CornerPinEnabled
        ? Homography.FromUnitSquare(CornerPoints[0], CornerPoints[1], CornerPoints[2], CornerPoints[3])
        : Homography.Identity;

    /// <summary>
    /// 화면을 휘게 하는 것(모양 · 제어점 · 코너 핀 · 화면 배치)을 모두 초기화한다.
    /// 내용 배치(자르기 · 맞춤 · 뒤집기)와 색상 · 블렌딩은 정렬과 무관하므로 그대로 둔다.
    /// </summary>
    public void ResetGeometry()
    {
        CornerPoints = CreateDefaultCorners();
        Grid.Reset();
        Shapes = Array.Empty<SurfaceShape>();
        Placement = ScreenPlacement.Default;
    }

    public WarpSettings Clone()
    {
        var clone = new WarpSettings();
        clone.CopyFrom(this);
        return clone;
    }

    /// <summary>다른 상태의 값을 그대로 덮어쓴다(실행 취소 복원 · 복제 공용).</summary>
    public void CopyFrom(WarpSettings other)
    {
        Picture = other.Picture;
        Placement = other.Placement;
        Shapes = other.Shapes;
        CornerPinEnabled = other.CornerPinEnabled;
        CornerPoints = (Vector2[])other.CornerPoints.Clone();
        BezierEnabled = other.BezierEnabled;
        Grid = other.Grid.Clone();
        Tessellation = other.Tessellation;
        ColorEnabled = other.ColorEnabled;
        Brightness = other.Brightness;
        Contrast = other.Contrast;
        Gamma = other.Gamma;
        Saturation = other.Saturation;
        Hue = other.Hue;
        RedGain = other.RedGain;
        GreenGain = other.GreenGain;
        BlueGain = other.BlueGain;
        EdgeBlendEnabled = other.EdgeBlendEnabled;
        EdgeBlendLeft = other.EdgeBlendLeft;
        EdgeBlendRight = other.EdgeBlendRight;
        EdgeBlendTop = other.EdgeBlendTop;
        EdgeBlendBottom = other.EdgeBlendBottom;
        EdgeBlendGamma = other.EdgeBlendGamma;
    }

    public void ReplaceGrid(ControlPointGrid grid) => Grid = grid;
}
