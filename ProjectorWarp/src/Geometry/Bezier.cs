using System.Numerics;

namespace Curvo.Geometry;

/// <summary>
/// 베지어 기저와 차수 상승. 곡면 자체의 합산은 <see cref="ControlPointGrid"/> 가 한다.
/// </summary>
internal static class Bezier
{
    /// <summary>번스타인 기저 다항식 B_i^n(t) 를 basis[0..n] 에 채운다.</summary>
    public static void ComputeBasis(int degree, float t, Span<float> basis)
    {
        if (basis.Length < degree + 1)
            throw new ArgumentException("The basis span is smaller than the degree.", nameof(basis));

        // 드 카스텔죠 방식의 점화식으로 이항계수 누적 오차 없이 계산한다.
        basis[0] = 1.0f;
        float oneMinusT = 1.0f - t;
        for (int n = 1; n <= degree; n++)
        {
            float saved = 0.0f;
            for (int i = 0; i < n; i++)
            {
                float temp = basis[i];
                basis[i] = saved + oneMinusT * temp;
                saved = t * temp;
            }
            basis[n] = saved;
        }
    }

    /// <summary>
    /// u 방향(각 행)으로 차수를 1 올린다. 곡면 형상을 그대로 유지한 채 열이 하나 늘어난다.
    /// </summary>
    public static Vector2[] ElevateColumns(ReadOnlySpan<Vector2> control, int columns, int rows)
    {
        var result = new Vector2[(columns + 1) * rows];
        for (int row = 0; row < rows; row++)
            ElevateLine(control.Slice(row * columns, columns), result.AsSpan(row * (columns + 1), columns + 1));
        return result;
    }

    /// <summary>v 방향(각 열)으로 차수를 1 올린다. 형상을 유지한 채 행이 하나 늘어난다.</summary>
    public static Vector2[] ElevateRows(ReadOnlySpan<Vector2> control, int columns, int rows)
    {
        var result = new Vector2[columns * (rows + 1)];
        Span<Vector2> line = stackalloc Vector2[AppConfig.MaxGridSize];
        Span<Vector2> elevated = stackalloc Vector2[AppConfig.MaxGridSize + 1];
        for (int column = 0; column < columns; column++)
        {
            for (int row = 0; row < rows; row++) line[row] = control[row * columns + column];
            ElevateLine(line[..rows], elevated[..(rows + 1)]);
            for (int row = 0; row <= rows; row++) result[row * columns + column] = elevated[row];
        }
        return result;
    }

    /// <summary>1차원 베지어 곡선의 차수를 1 올린다.</summary>
    private static void ElevateLine(ReadOnlySpan<Vector2> source, Span<Vector2> destination)
    {
        int n = source.Length - 1;
        destination[0] = source[0];
        destination[n + 1] = source[n];
        for (int i = 1; i <= n; i++)
        {
            float alpha = (float)i / (n + 1);
            destination[i] = alpha * source[i - 1] + (1.0f - alpha) * source[i];
        }
    }

    /// <summary>
    /// 균일한 매개변수 위치에서 주어진 점들을 <b>지나가는</b> 베지어 제어점을 구한다(1차원 보간의 역문제).
    /// 스플라인·직선 격자를 베지어로 바꿀 때 형상이 튀지 않게 하는 데 쓴다.
    /// </summary>
    public static void InterpolateLine(ReadOnlySpan<Vector2> samples, Span<Vector2> control)
    {
        int count = samples.Length;
        int stride = count + 2;
        // 차수 11 까지 풀어야 하므로 double 로 계산한다.
        var matrix = new double[count * stride];
        Span<float> basis = stackalloc float[AppConfig.MaxGridSize];
        for (int row = 0; row < count; row++)
        {
            ComputeBasis(count - 1, row / (float)(count - 1), basis);
            for (int column = 0; column < count; column++) matrix[row * stride + column] = basis[column];
            matrix[row * stride + count] = samples[row].X;
            matrix[row * stride + count + 1] = samples[row].Y;
        }

        for (int pivotColumn = 0; pivotColumn < count; pivotColumn++)
        {
            int pivotRow = pivotColumn;
            for (int row = pivotColumn + 1; row < count; row++)
            {
                if (Math.Abs(matrix[row * stride + pivotColumn]) > Math.Abs(matrix[pivotRow * stride + pivotColumn]))
                    pivotRow = row;
            }
            for (int k = 0; k < stride && pivotRow != pivotColumn; k++)
            {
                (matrix[pivotRow * stride + k], matrix[pivotColumn * stride + k]) =
                    (matrix[pivotColumn * stride + k], matrix[pivotRow * stride + k]);
            }
            for (int row = 0; row < count; row++)
            {
                if (row == pivotColumn) continue;
                double factor = matrix[row * stride + pivotColumn] / matrix[pivotColumn * stride + pivotColumn];
                for (int k = pivotColumn; k < stride; k++)
                    matrix[row * stride + k] -= factor * matrix[pivotColumn * stride + k];
            }
        }

        for (int i = 0; i < count; i++)
        {
            double diagonal = matrix[i * stride + i];
            control[i] = new Vector2(
                (float)(matrix[i * stride + count] / diagonal),
                (float)(matrix[i * stride + count + 1] / diagonal));
        }
    }
}
