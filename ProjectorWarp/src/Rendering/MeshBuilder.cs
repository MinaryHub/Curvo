using System.Numerics;
using System.Runtime.InteropServices;
using Curvo.Geometry;

namespace Curvo.Rendering;

/// <summary>
/// 워핑 메시 정점. 위치는 출력 동차 좌표 (x·w, y·w, w) 이다. 원근 나눗셈과 텍스처 원근 보간,
/// 소실선 너머(w ≤ 0) 잘라내기를 GPU 가 하므로 심한 키스톤에서도 화면이 찢어지지 않는다.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WarpVertex
{
    public Vector3 Position;
    public Vector2 TexCoord;

    public const int SizeInBytes = 20;

    /// <summary>원근 나눗셈까지 한 정규화 출력 좌표.</summary>
    public readonly Vector2 Projected => new(Position.X / Position.Z, Position.Y / Position.Z);
}

/// <summary>오버레이 정점.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct OverlayVertex
{
    public Vector2 Position;
    public Vector4 Color;

    public const int SizeInBytes = 24;

    public OverlayVertex(Vector2 position, Vector4 color)
    {
        Position = position;
        Color = color;
    }
}

/// <summary>표면 모양 · 제어점 격자 · 코너 핀 · 화면 배치를 모두 적용한 테셀레이션 메시를 만든다.</summary>
internal static class MeshBuilder
{
    public static int VertexCount(int tessellation) => (tessellation + 1) * (tessellation + 1);

    public static int IndexCount(int tessellation) => tessellation * tessellation * 6;

    /// <summary>정점 위치와 텍스처 좌표를 계산해 destination 에 채운다.</summary>
    /// <param name="aspect">출력 가로/세로 비.</param>
    public static void BuildVertices(WarpSettings settings, float aspect, Span<WarpVertex> destination)
    {
        int tessellation = settings.Tessellation;
        int side = tessellation + 1;
        ControlPointGrid grid = settings.Grid;
        var mapping = new WarpMapping(settings, aspect);

        Span<float> samplesU = stackalloc float[side];
        Span<float> samplesV = stackalloc float[side];
        BuildSamples(samplesU, CollectCreases(settings, vertical: true));
        BuildSamples(samplesV, CollectCreases(settings, vertical: false));

        // u 는 열, v 는 행에만 의존하므로 보간 가중치를 정점마다 다시 구하지 않고
        // 격자선마다 한 번씩만 구해 재사용한다(제어점을 드래그할 때 매번 도는 경로다).
        const int Stride = AppConfig.MaxGridSize;
        Span<float> weightsU = stackalloc float[side * Stride];
        Span<float> weightsV = stackalloc float[side * Stride];
        for (int i = 0; i < side && settings.BezierEnabled; i++)
        {
            SurfaceBasis.Compute(grid.Interpolation, grid.Columns, samplesU[i], weightsU.Slice(i * Stride, Stride));
            SurfaceBasis.Compute(grid.Interpolation, grid.Rows, samplesV[i], weightsV.Slice(i * Stride, Stride));
        }

        for (int row = 0; row < side; row++)
        {
            for (int column = 0; column < side; column++)
            {
                var parameter = new Vector2(samplesU[column], samplesV[row]);
                Vector2 surface = mapping.Surface(
                    parameter, weightsU.Slice(column * Stride, Stride), weightsV.Slice(row * Stride, Stride));
                destination[row * side + column] = new WarpVertex
                {
                    Position = mapping.ToOutputHomogeneous(surface),
                    TexCoord = parameter,
                };
            }
        }
    }

    /// <summary>화면이 꺾이는 위치(직선 격자의 격자선, 모서리 접기)를 모은다.</summary>
    private static List<float> CollectCreases(WarpSettings settings, bool vertical)
    {
        var creases = new List<float>();
        ControlPointGrid grid = settings.Grid;
        if (settings.BezierEnabled && grid.Interpolation == MeshInterpolation.Linear)
        {
            int count = vertical ? grid.Columns : grid.Rows;
            for (int i = 1; i < count - 1; i++) creases.Add(i / (float)(count - 1));
        }
        foreach (SurfaceShape shape in settings.Shapes)
        {
            if (shape.Enabled && shape.TryGetCrease(out bool isVertical, out float position) && isVertical == vertical)
                creases.Add(position);
        }
        creases.Sort();
        return creases;
    }

    /// <summary>
    /// 0~1 을 samples.Length - 1 칸으로 나누되, 꺾이는 위치마다 정점이 정확히 하나 놓이게 한다.
    /// 균등하게만 나누면 꺾임선이 칸 중간에 걸려 모서리가 한 칸 폭(1920px 에서 최대 30px)으로 뭉개진다.
    /// </summary>
    internal static void BuildSamples(Span<float> samples, IReadOnlyList<float> sortedCreases)
    {
        int last = samples.Length - 1;
        int previousIndex = 0;
        float previousValue = 0.0f;
        samples[0] = 0.0f;

        foreach (float crease in sortedCreases)
        {
            if (crease - previousValue < 1e-4f || crease > 1.0f - 1e-4f) continue;
            int index = Math.Max((int)MathF.Round(crease * last), previousIndex + 1);
            if (index >= last) break;   // 남은 칸이 없다
            FillEvenly(samples, previousIndex, previousValue, index, crease);
            (previousIndex, previousValue) = (index, crease);
        }
        FillEvenly(samples, previousIndex, previousValue, last, 1.0f);
    }

    private static void FillEvenly(Span<float> samples, int fromIndex, float from, int toIndex, float to)
    {
        for (int i = fromIndex + 1; i < toIndex; i++)
            samples[i] = from + (to - from) * (i - fromIndex) / (toIndex - fromIndex);
        samples[toIndex] = to;
    }

    /// <summary>테셀레이션 격자의 삼각형 인덱스.</summary>
    public static ushort[] BuildIndices(int tessellation)
    {
        int side = tessellation + 1;
        var indices = new ushort[IndexCount(tessellation)];
        int cursor = 0;
        for (int row = 0; row < tessellation; row++)
        {
            for (int column = 0; column < tessellation; column++)
            {
                int topLeft = row * side + column;
                int topRight = topLeft + 1;
                int bottomLeft = topLeft + side;
                int bottomRight = bottomLeft + 1;

                indices[cursor++] = (ushort)topLeft;
                indices[cursor++] = (ushort)topRight;
                indices[cursor++] = (ushort)bottomLeft;

                indices[cursor++] = (ushort)topRight;
                indices[cursor++] = (ushort)bottomRight;
                indices[cursor++] = (ushort)bottomLeft;
            }
        }
        return indices;
    }
}

/// <summary>
/// 오버레이 도형을 삼각형 목록으로 쌓는다. 선 두께를 픽셀 단위로 유지하기 위해
/// 출력 해상도를 알고 있어야 한다.
/// </summary>
internal sealed class OverlayBuilder
{
    private readonly List<OverlayVertex> _vertices = new();
    private float _pixelWidth = 1.0f;
    private float _pixelHeight = 1.0f;

    public IReadOnlyList<OverlayVertex> Vertices => _vertices;

    public int Count => _vertices.Count;

    public void Begin(int outputWidth, int outputHeight)
    {
        _pixelWidth = Math.Max(1, outputWidth);
        _pixelHeight = Math.Max(1, outputHeight);
        _vertices.Clear();
    }

    public void AddLine(Vector2 start, Vector2 end, Vector4 color, float thicknessPixels)
    {
        Vector2 startPixels = ToPixels(start);
        Vector2 endPixels = ToPixels(end);
        Vector2 direction = endPixels - startPixels;
        float length = direction.Length();
        if (length < float.Epsilon) return;

        Vector2 normal = new Vector2(-direction.Y, direction.X) / length * (thicknessPixels * 0.5f);

        Vector2 a = ToNormalized(startPixels + normal);
        Vector2 b = ToNormalized(endPixels + normal);
        Vector2 c = ToNormalized(endPixels - normal);
        Vector2 d = ToNormalized(startPixels - normal);
        AddQuad(a, b, c, d, color);
    }

    /// <summary>정규화 좌표를 중심으로 하는 정사각형 핸들.</summary>
    public void AddHandle(Vector2 center, Vector4 color, float radiusPixels)
    {
        Vector2 centerPixels = ToPixels(center);
        Vector2 offset = new(radiusPixels, radiusPixels);
        Vector2 a = ToNormalized(centerPixels + new Vector2(-offset.X, -offset.Y));
        Vector2 b = ToNormalized(centerPixels + new Vector2(offset.X, -offset.Y));
        Vector2 c = ToNormalized(centerPixels + new Vector2(offset.X, offset.Y));
        Vector2 d = ToNormalized(centerPixels + new Vector2(-offset.X, offset.Y));
        AddQuad(a, b, c, d, color);
    }

    public void AddQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector4 color)
    {
        _vertices.Add(new OverlayVertex(a, color));
        _vertices.Add(new OverlayVertex(b, color));
        _vertices.Add(new OverlayVertex(c, color));
        _vertices.Add(new OverlayVertex(a, color));
        _vertices.Add(new OverlayVertex(c, color));
        _vertices.Add(new OverlayVertex(d, color));
    }

    private Vector2 ToPixels(Vector2 normalized) => new(normalized.X * _pixelWidth, normalized.Y * _pixelHeight);

    private Vector2 ToNormalized(Vector2 pixels) => new(pixels.X / _pixelWidth, pixels.Y / _pixelHeight);
}
