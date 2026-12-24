using System.Numerics;

namespace Curvo.Geometry;

/// <summary>
/// 설정 한 벌과 출력 화면비로 정해지는 좌표 변환. 메시 · 편집 오버레이 · 드래그가 모두 이것 하나를 쓰므로
/// 화면에 보이는 핸들과 실제로 휘는 위치가 어긋나지 않는다.
/// <para>
/// 순서: 원본 위치 (u,v) → 표면 모양들 + 제어점 격자 → 코너 핀 → 화면 배치(키스톤 · 이동 · 회전).
/// 모양과 격자는 <b>변위를 더하는</b> 방식으로 합친다. 격자를 모양 뒤에 함수로 합성하면
/// 핸들을 끌 때마다 모양의 역함수를 수치로 풀어야 하고, 부채꼴처럼 역이 없는 곳에서는 끌리지도 않는다.
/// </para>
/// </summary>
internal sealed class WarpMapping
{
    private readonly ControlPointGrid _grid;
    private readonly bool _meshEnabled;
    private readonly SurfaceShape[] _shapes;
    private readonly Homography _placement;
    private readonly Homography _placementInverse;
    private readonly Homography _total;
    private readonly Homography _totalInverse;

    public WarpMapping(WarpSettings settings, float aspect)
    {
        Aspect = aspect > 0.0f && float.IsFinite(aspect) ? aspect : 1.0f;
        _grid = settings.Grid;
        _meshEnabled = settings.BezierEnabled;
        _shapes = settings.Shapes.Where(shape => shape.Enabled).ToArray();
        _placement = settings.Placement.Build(Aspect);
        _placementInverse = _placement.Invert();
        _total = Homography.Compose(_placement, settings.BuildCornerPin());
        _totalInverse = _total.Invert();
    }

    public float Aspect { get; }

    /// <summary>표면 모양들이 (u,v) 를 옮긴 만큼.</summary>
    private Vector2 ShapeDisplacement(Vector2 parameter)
    {
        Vector2 point = parameter;
        foreach (SurfaceShape shape in _shapes) point = shape.Apply(point, Aspect);
        return point - parameter;
    }

    /// <summary>(u,v) 가 놓이는 곳(코너 핀 이전). 격자 가중치는 호출자가 구해 재사용한다.</summary>
    public Vector2 Surface(Vector2 parameter, ReadOnlySpan<float> weightsU, ReadOnlySpan<float> weightsV)
    {
        Vector2 mesh = _meshEnabled ? _grid.Combine(weightsU, weightsV) : parameter;
        return _shapes.Length == 0 ? mesh : mesh + ShapeDisplacement(parameter);
    }

    /// <summary>표면 위의 점을 출력 동차 좌표 (x·w, y·w, w) 로. w 가 0 이하인 부분은 GPU 가 잘라 낸다.</summary>
    public Vector3 ToOutputHomogeneous(Vector2 surface) => _total.TransformHomogeneous(surface);

    /// <summary>(u,v) 가 실제로 비치는 출력 위치.</summary>
    public Vector2 Project(float u, float v)
    {
        Span<float> weightsU = stackalloc float[AppConfig.MaxGridSize];
        Span<float> weightsV = stackalloc float[AppConfig.MaxGridSize];
        if (_meshEnabled)
        {
            SurfaceBasis.Compute(_grid.Interpolation, _grid.Columns, u, weightsU);
            SurfaceBasis.Compute(_grid.Interpolation, _grid.Rows, v, weightsV);
        }
        return _total.Transform(Surface(new Vector2(u, v), weightsU, weightsV));
    }

    // ---- 편집 핸들 --------------------------------------------------------

    /// <summary>제어점 핸들의 출력 위치.</summary>
    public Vector2 ControlPointToOutput(int index)
        => _total.Transform(_grid[index] + ShapeDisplacement(_grid.NodeParameter(index)));

    /// <summary>핸들을 출력 위치 output 에 두려면 제어점 값이 얼마여야 하는지.</summary>
    public Vector2 OutputToControlPoint(int index, Vector2 output)
        => _totalInverse.Transform(output) - ShapeDisplacement(_grid.NodeParameter(index));

    /// <summary>코너 핀 핸들은 배치 변환을 거친 뒤의, 실제 화면 모서리에 그린다.</summary>
    public Vector2 CornerToOutput(Vector2 corner) => _placement.Transform(corner);

    public Vector2 OutputToCorner(Vector2 output) => _placementInverse.Transform(output);
}
