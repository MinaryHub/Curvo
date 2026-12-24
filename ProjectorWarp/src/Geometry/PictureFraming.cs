using System.Numerics;

namespace Curvo.Geometry;

/// <summary>소스 화면비가 투사 영역과 다를 때 채우는 방식.</summary>
internal enum PictureFit
{
    /// <summary>비율을 무시하고 꽉 채운다.</summary>
    Stretch,
    /// <summary>비율을 지키고 남는 곳은 검게 둔다.</summary>
    Fit,
    /// <summary>비율을 지키고 넘치는 곳을 잘라 꽉 채운다.</summary>
    Fill,
}

/// <summary>
/// 투사 영역 <b>안에</b> 원본을 어떻게 놓을지. 메시를 건드리지 않고 텍스처 좌표만 바꾸므로
/// 벽에 맞춰 둔 기하 보정과 서로 간섭하지 않는다. 불변이라 스레드 사이에 그대로 넘긴다.
/// </summary>
internal sealed record PictureFraming
{
    public static PictureFraming Default { get; } = new();

    public PictureFit Fit { get; init; } = PictureFit.Stretch;

    /// <summary>시계 방향 90도 회전 횟수(0~3).</summary>
    public int QuarterTurns { get; init; }

    public bool FlipHorizontal { get; init; }

    public bool FlipVertical { get; init; }

    // 잘라낼 비율. 원본(회전 전) 기준이다.
    public float CropLeft { get; init; }

    public float CropRight { get; init; }

    public float CropTop { get; init; }

    public float CropBottom { get; init; }

    public float Zoom { get; init; } = 1.0f;

    public float PanX { get; init; }

    public float PanY { get; init; }

    public int RepeatX { get; init; } = 1;

    public int RepeatY { get; init; } = 1;

    /// <summary>반복할 때 한 칸 걸러 뒤집어 이음매를 없앤다.</summary>
    public bool MirrorRepeats { get; init; }

    /// <summary>만화경 조각 수. 0 이면 끔.</summary>
    public int Kaleidoscope { get; init; }

    /// <summary>손으로 고친 프리셋의 범위를 벗어난 값을 잘라 낸다.</summary>
    public PictureFraming Sanitized() => this with
    {
        Fit = Enum.IsDefined(Fit) ? Fit : PictureFit.Stretch,
        QuarterTurns = ((QuarterTurns % 4) + 4) % 4,
        CropLeft = Limit(CropLeft, 0.0f, AppConfig.MaxCrop, 0.0f),
        CropRight = Limit(CropRight, 0.0f, AppConfig.MaxCrop, 0.0f),
        CropTop = Limit(CropTop, 0.0f, AppConfig.MaxCrop, 0.0f),
        CropBottom = Limit(CropBottom, 0.0f, AppConfig.MaxCrop, 0.0f),
        Zoom = Limit(Zoom, AppConfig.MinZoom, AppConfig.MaxZoom, 1.0f),
        PanX = Limit(PanX, -1.0f, 1.0f, 0.0f),
        PanY = Limit(PanY, -1.0f, 1.0f, 0.0f),
        RepeatX = Math.Clamp(RepeatX, 1, AppConfig.MaxRepeat),
        RepeatY = Math.Clamp(RepeatY, 1, AppConfig.MaxRepeat),
        Kaleidoscope = Kaleidoscope < 2 ? 0 : Math.Min(Kaleidoscope, AppConfig.MaxKaleidoscope),
    };

    internal static float Limit(float value, float minimum, float maximum, float fallback)
        => float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    /// <summary>셰이더가 쓸 텍스처 좌표 변환을 만든다.</summary>
    /// <param name="sourceAspect">원본의 가로/세로 비.</param>
    /// <param name="surfaceAspect">투사 영역의 가로/세로 비.</param>
    public PictureSampling BuildSampling(float sourceAspect, float surfaceAspect)
    {
        float cropWidth = 1.0f - CropLeft - CropRight;
        float cropHeight = 1.0f - CropTop - CropBottom;

        float pictureAspect = sourceAspect * cropWidth / cropHeight;
        if ((QuarterTurns & 1) == 1) pictureAspect = 1.0f / pictureAspect;
        float tileAspect = surfaceAspect * RepeatY / RepeatX;

        // 그림이 한 칸(타일) 안에서 차지하는 크기. 1 이면 꽉 찬다.
        float ratio = pictureAspect / tileAspect;
        Vector2 cover = Fit switch
        {
            PictureFit.Fit => ratio > 1.0f ? new Vector2(1.0f, 1.0f / ratio) : new Vector2(ratio, 1.0f),
            PictureFit.Fill => ratio > 1.0f ? new Vector2(ratio, 1.0f) : new Vector2(1.0f, 1.0f / ratio),
            _ => Vector2.One,
        };
        cover *= Zoom;

        // 칸 좌표 t → 보이는 그림 좌표 d = t * scale + offset
        Vector2 scale = Vector2.One / cover;
        Vector2 offset = new Vector2(0.5f) - (new Vector2(0.5f) + new Vector2(PanX, PanY)) * scale;
        bool letterboxX = MathF.Min(offset.X, offset.X + scale.X) < -1e-4f || MathF.Max(offset.X, offset.X + scale.X) > 1.0001f;
        bool letterboxY = MathF.Min(offset.Y, offset.Y + scale.Y) < -1e-4f || MathF.Max(offset.Y, offset.Y + scale.Y) > 1.0001f;

        // 뒤집기는 보이는 화면 기준이므로 회전보다 바깥(먼저 되돌리는 쪽)에 둔다.
        if (FlipHorizontal) (scale.X, offset.X) = (-scale.X, 1.0f - offset.X);
        if (FlipVertical) (scale.Y, offset.Y) = (-scale.Y, 1.0f - offset.Y);

        // d → 회전 전 그림 좌표. (시계 방향 90도: 원본 위쪽이 화면 오른쪽으로 간다)
        (Vector3 rowU, Vector3 rowV) = QuarterTurns switch
        {
            1 => (new Vector3(0, scale.Y, offset.Y), new Vector3(-scale.X, 0, 1.0f - offset.X)),
            2 => (new Vector3(-scale.X, 0, 1.0f - offset.X), new Vector3(0, -scale.Y, 1.0f - offset.Y)),
            3 => (new Vector3(0, -scale.Y, 1.0f - offset.Y), new Vector3(scale.X, 0, offset.X)),
            _ => (new Vector3(scale.X, 0, offset.X), new Vector3(0, scale.Y, offset.Y)),
        };
        bool swapped = (QuarterTurns & 1) == 1;

        return new PictureSampling(
            rowU, rowV,
            new Vector4(CropLeft, CropTop, cropWidth, cropHeight),
            swapped ? letterboxY : letterboxX,
            swapped ? letterboxX : letterboxY,
            tileAspect);
    }
}

/// <summary>칸 좌표 (x, y, 1) 을 그림 좌표로 보내는 2x3 행렬과 자르기 영역.</summary>
/// <param name="CropRect">그림 좌표 0~1 이 가리키는 원본 영역 (왼쪽, 위, 너비, 높이).</param>
/// <param name="LetterboxU">그림의 u 방향으로 빈 곳이 생기는지. 그때만 바깥을 검게 칠한다.</param>
internal readonly record struct PictureSampling(
    Vector3 RowU, Vector3 RowV, Vector4 CropRect, bool LetterboxU, bool LetterboxV, float TileAspect)
{
    /// <summary>칸 좌표가 가리키는 원본 정규화 좌표(셰이더와 같은 식, 검증용).</summary>
    public Vector2 ToSource(Vector2 tile)
    {
        var homogeneous = new Vector3(tile, 1.0f);
        return new Vector2(
            CropRect.X + Vector3.Dot(RowU, homogeneous) * CropRect.Z,
            CropRect.Y + Vector3.Dot(RowV, homogeneous) * CropRect.W);
    }
}
