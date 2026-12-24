using System.Numerics;

namespace Curvo.Geometry;

/// <summary>
/// 보정이 끝난 화면 전체를 옮기고 · 키우고 · 돌리고 · 기울이는 변환. 모든 변형의 맨 마지막에 적용된다.
/// 불변이라 스레드 사이에 그대로 넘긴다.
/// </summary>
internal sealed record ScreenPlacement
{
    public static ScreenPlacement Default { get; } = new();

    public float ScaleX { get; init; } = 1.0f;

    public float ScaleY { get; init; } = 1.0f;

    /// <summary>화면 너비/높이에 대한 비율.</summary>
    public float OffsetX { get; init; }

    public float OffsetY { get; init; }

    /// <summary>시계 방향 각도(도).</summary>
    public float Rotation { get; init; }

    public float Skew { get; init; }

    /// <summary>가로 키스톤. 양수는 오른쪽, 음수는 왼쪽 변을 줄인다.</summary>
    public float KeystoneX { get; init; }

    /// <summary>세로 키스톤. 양수는 위쪽, 음수는 아래쪽 변을 줄인다.</summary>
    public float KeystoneY { get; init; }

    public ScreenPlacement Sanitized() => new()
    {
        ScaleX = PictureFraming.Limit(ScaleX, AppConfig.MinPlacementScale, AppConfig.MaxPlacementScale, 1.0f),
        ScaleY = PictureFraming.Limit(ScaleY, AppConfig.MinPlacementScale, AppConfig.MaxPlacementScale, 1.0f),
        OffsetX = PictureFraming.Limit(OffsetX, -1.0f, 1.0f, 0.0f),
        OffsetY = PictureFraming.Limit(OffsetY, -1.0f, 1.0f, 0.0f),
        Rotation = PictureFraming.Limit(Rotation, -180.0f, 180.0f, 0.0f),
        Skew = PictureFraming.Limit(Skew, -1.0f, 1.0f, 0.0f),
        KeystoneX = PictureFraming.Limit(KeystoneX, -1.0f, 1.0f, 0.0f),
        KeystoneY = PictureFraming.Limit(KeystoneY, -1.0f, 1.0f, 0.0f),
    };

    /// <param name="aspect">출력 가로/세로 비. 회전은 픽셀 기준이어야 찌그러지지 않는다.</param>
    public Homography Build(float aspect)
    {
        (float sin, float cos) = MathF.SinCos(Rotation * MathF.PI / 180.0f);

        // 가운데 기준 픽셀 비율 좌표에서 크기 → 기울임 → 회전 순으로 적용한다.
        float m11 = cos * ScaleX * aspect, m12 = (cos * Skew - sin) * ScaleY;
        float m21 = sin * ScaleX * aspect, m22 = (sin * Skew + cos) * ScaleY;
        m11 /= aspect;
        m12 /= aspect;
        var affine = Homography.FromRows(
            m11, m12, 0.5f + OffsetX - 0.5f * (m11 + m12),
            m21, m22, 0.5f + OffsetY - 0.5f * (m21 + m22),
            0.0f, 0.0f, 1.0f);

        // 가로와 세로를 한 사각형에 함께 넣으면 둘 다 클 때 오목해진다.
        // 차례로 합치면 각각이 화면 안의 볼록 사각형이므로 결과도 항상 볼록하다.
        Homography result = affine;
        if (KeystoneX != 0.0f) result = Homography.Compose(result, BuildKeystone(0.0f, KeystoneX));
        if (KeystoneY != 0.0f) result = Homography.Compose(result, BuildKeystone(KeystoneY, 0.0f));
        return result;
    }

    private static Homography BuildKeystone(float vertical, float horizontal)
    {
        const float Strength = 0.35f;
        float top = MathF.Max(vertical, 0.0f) * Strength, bottom = MathF.Max(-vertical, 0.0f) * Strength;
        float right = MathF.Max(horizontal, 0.0f) * Strength, left = MathF.Max(-horizontal, 0.0f) * Strength;
        return Homography.FromUnitSquare(
            new Vector2(top, left), new Vector2(1.0f - top, right),
            new Vector2(1.0f - bottom, 1.0f - right), new Vector2(bottom, 1.0f - left));
    }
}
