using System.Numerics;

namespace Curvo.Geometry;

/// <summary>
/// 정규화 좌표(0~1)로 표현된 워핑 제어점 격자.
/// 인덱스는 row(v) * Columns + column(u) 이다.
/// </summary>
internal sealed class ControlPointGrid
{
    private Vector2[] _points;

    public ControlPointGrid(int gridSize = AppConfig.DefaultGridSize) : this(gridSize, gridSize)
    {
    }

    public ControlPointGrid(int columns, int rows, MeshInterpolation interpolation = MeshInterpolation.Bezier)
    {
        Columns = ClampSize(columns);
        Rows = ClampSize(rows);
        Interpolation = interpolation;
        _points = CreateUniform(Columns, Rows);
    }

    public int Columns { get; private set; }

    public int Rows { get; private set; }

    public MeshInterpolation Interpolation { get; private set; }

    public int Count => _points.Length;

    public ReadOnlySpan<Vector2> Points => _points;

    public Vector2 this[int index]
    {
        get => _points[index];
        set => _points[index] = value;
    }

    public Vector2 Get(int column, int row) => _points[row * Columns + column];

    /// <summary>제어점이 대응하는 원본 화면 위치(균일 격자 위치).</summary>
    public Vector2 NodeParameter(int index)
        => new((index % Columns) / (float)(Columns - 1), (index / Columns) / (float)(Rows - 1));

    public static int ClampSize(int size) => Math.Clamp(size, AppConfig.MinGridSize, AppConfig.MaxGridSize);

    private static Vector2[] CreateUniform(int columns, int rows)
    {
        var points = new Vector2[columns * rows];
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
                points[row * columns + column] = new Vector2(column / (float)(columns - 1), row / (float)(rows - 1));
        }
        return points;
    }

    /// <summary>제어점을 균일 격자로 되돌린다.</summary>
    public void Reset() => _points = CreateUniform(Columns, Rows);

    /// <summary>곡면 위의 점 S(u,v). 여러 점을 훑을 때는 가중치를 재사용하는 <see cref="Combine"/> 을 쓴다.</summary>
    public Vector2 Evaluate(float u, float v)
    {
        Span<float> weightsU = stackalloc float[AppConfig.MaxGridSize];
        Span<float> weightsV = stackalloc float[AppConfig.MaxGridSize];
        SurfaceBasis.Compute(Interpolation, Columns, u, weightsU);
        SurfaceBasis.Compute(Interpolation, Rows, v, weightsV);
        return Combine(weightsU, weightsV);
    }

    /// <summary>이미 구해 둔 열·행 가중치로 텐서곱 합만 계산한다.</summary>
    public Vector2 Combine(ReadOnlySpan<float> weightsU, ReadOnlySpan<float> weightsV)
    {
        Vector2 result = Vector2.Zero;
        for (int row = 0; row < Rows; row++)
        {
            float weightV = weightsV[row];
            if (weightV == 0.0f) continue;
            int offset = row * Columns;
            for (int column = 0; column < Columns; column++)
                result += weightsU[column] * weightV * _points[offset + column];
        }
        return result;
    }

    /// <summary>
    /// 격자 크기를 바꾼다. 베지어에서 늘릴 때는 차수 상승으로 형상을 완전히 보존하고,
    /// 그 밖에는 기존 곡면을 새 격자 위치에서 샘플링한다(근사).
    /// </summary>
    public void Resize(int columns, int rows)
    {
        columns = ClampSize(columns);
        rows = ClampSize(rows);
        if (columns == Columns && rows == Rows) return;

        if (Interpolation != MeshInterpolation.Bezier)
        {
            SetPoints(columns, rows, SampleSurface(columns, rows));
            return;
        }

        // 축마다 따로 처리해야 한 축을 줄이면서 다른 축을 늘려도 늘린 쪽은 정확히 보존된다.
        if (columns < Columns) SetPoints(columns, Rows, SampleSurface(columns, Rows));
        if (rows < Rows) SetPoints(Columns, rows, SampleSurface(Columns, rows));
        while (Columns < columns) SetPoints(Columns + 1, Rows, Bezier.ElevateColumns(_points, Columns, Rows));
        while (Rows < rows) SetPoints(Columns, Rows + 1, Bezier.ElevateRows(_points, Columns, Rows));
    }

    /// <summary>
    /// 보간 방식을 바꾼다. 지금 보이는 곡면을 새 방식의 제어점으로 옮겨 화면이 튀지 않게 한다.
    /// </summary>
    public void ChangeInterpolation(MeshInterpolation interpolation)
    {
        if (interpolation == Interpolation) return;

        // 스플라인과 직선은 제어점이 곧 곡면 위의 점이므로 격자 위치에서 샘플링하면 된다.
        Vector2[] samples = SampleSurface(Columns, Rows);
        Interpolation = interpolation;
        if (interpolation != MeshInterpolation.Bezier)
        {
            _points = samples;
            return;
        }

        Vector2[] control = InterpolateAsBezier(samples, Columns, Rows);
        // 촘촘한 격자의 뾰족한 변형은 고차 다항식으로 옮기면 크게 출렁인다. 그때는 점 위치만 물려받는다.
        _points = Array.TrueForAll(control, IsWithinEditRange) ? control : samples;
    }

    private static bool IsWithinEditRange(Vector2 point)
        => point.X >= AppConfig.MinControlCoordinate && point.X <= AppConfig.MaxControlCoordinate &&
           point.Y >= AppConfig.MinControlCoordinate && point.Y <= AppConfig.MaxControlCoordinate;

    private static Vector2[] InterpolateAsBezier(Vector2[] samples, int columns, int rows)
    {
        var rowSolved = new Vector2[samples.Length];
        for (int row = 0; row < rows; row++)
            Bezier.InterpolateLine(samples.AsSpan(row * columns, columns), rowSolved.AsSpan(row * columns, columns));

        var result = new Vector2[samples.Length];
        var line = new Vector2[rows];
        var solved = new Vector2[rows];
        for (int column = 0; column < columns; column++)
        {
            for (int row = 0; row < rows; row++) line[row] = rowSolved[row * columns + column];
            Bezier.InterpolateLine(line, solved);
            for (int row = 0; row < rows; row++) result[row * columns + column] = solved[row];
        }
        return result;
    }

    private Vector2[] SampleSurface(int columns, int rows)
    {
        var sampled = new Vector2[columns * rows];
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
                sampled[row * columns + column] = Evaluate(column / (float)(columns - 1), row / (float)(rows - 1));
        }
        return sampled;
    }

    private void SetPoints(int columns, int rows, Vector2[] points)
    {
        Columns = columns;
        Rows = rows;
        _points = points;
    }

    public ControlPointGrid Clone()
    {
        var clone = new ControlPointGrid(Columns, Rows, Interpolation);
        clone._points = (Vector2[])_points.Clone();
        return clone;
    }

    /// <summary>저장된 점으로 격자를 만든다. 개수가 맞지 않거나 숫자가 깨진 데이터는 균일 격자로 대체한다.</summary>
    public static ControlPointGrid FromPoints(
        int columns, int rows, MeshInterpolation interpolation, IReadOnlyList<Vector2> points)
    {
        var grid = new ControlPointGrid(columns, rows, interpolation);
        if (points.Count != grid.Count) return grid;
        foreach (Vector2 point in points)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) return grid;
        }
        for (int i = 0; i < points.Count; i++) grid._points[i] = points[i];
        return grid;
    }
}
