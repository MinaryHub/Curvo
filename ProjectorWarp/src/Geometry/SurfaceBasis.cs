namespace Curvo.Geometry;

/// <summary>제어점 사이를 잇는 방식.</summary>
internal enum MeshInterpolation
{
    /// <summary>베지어 곡면. 제어점이 곡면을 끌어당긴다(전체가 매끈하게 휜다).</summary>
    Bezier,
    /// <summary>캣멀-롬 스플라인. 곡면이 제어점을 정확히 지나간다(국소 조정에 유리).</summary>
    Smooth,
    /// <summary>직선 보간. 격자선에서 꺾인다(각진 구조물, 여러 평면).</summary>
    Linear,
}

/// <summary>
/// 1차원 보간 가중치. 세 방식 모두 텐서곱 S(u,v) = Σ wi(u)·wj(v)·Pij 로 표현되므로
/// 가중치 계산만 바꾸면 메시 생성·샘플링 코드를 그대로 공유한다.
/// </summary>
internal static class SurfaceBasis
{
    /// <summary>제어점 count 개에 대한 t(0~1) 위치의 가중치를 weights[0..count-1] 에 채운다.</summary>
    public static void Compute(MeshInterpolation interpolation, int count, float t, Span<float> weights)
    {
        if (interpolation == MeshInterpolation.Bezier)
        {
            Bezier.ComputeBasis(count - 1, t, weights);
            return;
        }

        weights[..count].Clear();
        float scaled = t * (count - 1);
        int segment = Math.Clamp((int)MathF.Floor(scaled), 0, count - 2);
        float local = scaled - segment;

        if (interpolation == MeshInterpolation.Linear || count == 2)
        {
            weights[segment] = 1.0f - local;
            weights[segment + 1] = local;
            return;
        }

        float local2 = local * local, local3 = local2 * local;
        AddPhantomAware(weights, count, segment - 1, 0.5f * (-local3 + 2.0f * local2 - local));
        AddPhantomAware(weights, count, segment, 0.5f * (3.0f * local3 - 5.0f * local2 + 2.0f));
        AddPhantomAware(weights, count, segment + 1, 0.5f * (-3.0f * local3 + 4.0f * local2 + local));
        AddPhantomAware(weights, count, segment + 2, 0.5f * (local3 - local2));
    }

    /// <summary>
    /// 양 끝 바깥의 가상 점은 끝 두 점의 연장(2·P0 − P1)으로 둔다.
    /// 끝점을 그대로 복제하면 균일 격자가 항등 변환이 되지 않는다.
    /// </summary>
    private static void AddPhantomAware(Span<float> weights, int count, int index, float weight)
    {
        if (index < 0)
        {
            weights[0] += 2.0f * weight;
            weights[1] -= weight;
        }
        else if (index >= count)
        {
            weights[count - 1] += 2.0f * weight;
            weights[count - 2] -= weight;
        }
        else
        {
            weights[index] += weight;
        }
    }
}
