using System.Numerics;
using System.Text.Json.Serialization;
using Curvo.Capture;
using Curvo.Geometry;

namespace Curvo.Presets;

/// <summary>프리셋 파일 스키마(JSON, camelCase).</summary>
internal sealed class Preset
{
    public int Version { get; set; } = AppConfig.PresetSchemaVersion;

    public string Name { get; set; } = string.Empty;

    public PresetSource Source { get; set; } = new();

    public PresetOutput Output { get; set; } = new();

    /// <summary>투사 영역 안에서의 원본 배치(맞춤 · 뒤집기 · 자르기 · 확대 · 반복).</summary>
    public PresetPicture Picture { get; set; } = new();

    /// <summary>화면 전체의 이동 · 크기 · 회전 · 키스톤.</summary>
    public PresetPosition Position { get; set; } = new();

    /// <summary>적용 순서대로 나열한 표면 모양.</summary>
    public List<PresetShape> Shapes { get; set; } = new();

    public PresetCornerPin CornerPin { get; set; } = new();

    public PresetBezier Bezier { get; set; } = new();

    public PresetColor Color { get; set; } = new();

    public PresetEdgeBlend EdgeBlend { get; set; } = new();

    /// <summary>앱 내부 재생(동영상/슬라이드) 설정.</summary>
    public PresetMedia Media { get; set; } = new();

    /// <summary>현재 상태로부터 프리셋을 만든다.</summary>
    public static Preset FromState(string name, WarpSettings settings, CaptureTarget? source, string? outputMonitor,
        PresetMedia? media = null)
    {
        var preset = new Preset
        {
            Name = name,
            Source = new PresetSource
            {
                Type = source?.Kind == CaptureSourceKind.Monitor ? "monitor" : "window",
                MatchTitle = source?.MatchTitle,
                MatchProcess = source?.MatchProcess,
                MonitorDeviceName = source?.MonitorDeviceName,
            },
            Output = new PresetOutput { MonitorDeviceName = outputMonitor },
            Picture = PresetPicture.From(settings.Picture),
            Position = PresetPosition.From(settings.Placement),
            Shapes = settings.Shapes.Select(PresetShape.From).ToList(),
            CornerPin = new PresetCornerPin
            {
                Enabled = settings.CornerPinEnabled,
                Points = settings.CornerPoints.Select(ToPair).ToList(),
            },
            Bezier = new PresetBezier
            {
                Enabled = settings.BezierEnabled,
                Columns = settings.Grid.Columns,
                Rows = settings.Grid.Rows,
                Interpolation = settings.Grid.Interpolation,
                Tessellation = settings.Tessellation,
                ControlPoints = settings.Grid.Points.ToArray().Select(ToPair).ToList(),
            },
            Color = new PresetColor
            {
                Enabled = settings.ColorEnabled,
                Brightness = settings.Brightness,
                Contrast = settings.Contrast,
                Gamma = settings.Gamma,
                Saturation = settings.Saturation,
                Hue = settings.Hue,
                Red = settings.RedGain,
                Green = settings.GreenGain,
                Blue = settings.BlueGain,
            },
            EdgeBlend = new PresetEdgeBlend
            {
                Enabled = settings.EdgeBlendEnabled,
                Left = settings.EdgeBlendLeft,
                Right = settings.EdgeBlendRight,
                Top = settings.EdgeBlendTop,
                Bottom = settings.EdgeBlendBottom,
                Gamma = settings.EdgeBlendGamma,
            },
        };
        if (media is not null) preset.Media = media;
        return preset;
    }

    /// <summary>
    /// 프리셋 값을 기하/색상 설정에 적용한다. 파일은 손으로 고칠 수 있으므로
    /// 빠진 항목은 기본값으로, 범위를 벗어난 값은 잘라서 받아들인다.
    /// </summary>
    public void ApplyTo(WarpSettings settings)
    {
        settings.Picture = (Picture ?? new PresetPicture()).ToFraming();
        settings.Placement = (Position ?? new PresetPosition()).ToPlacement();
        // 이 버전이 모르는 모양은 건너뛴다. 나머지 보정까지 못 쓰게 하는 것보다 낫다.
        settings.Shapes = (Shapes ?? new List<PresetShape>())
            .Select(shape => shape?.ToShape())
            .OfType<SurfaceShape>()
            .Take(AppConfig.MaxShapes)
            .ToArray();

        PresetCornerPin cornerPin = CornerPin ?? new PresetCornerPin();
        settings.CornerPinEnabled = cornerPin.Enabled;
        List<Vector2> corners = ToVectors(cornerPin.Points);
        settings.SetCornerPoints(corners.Count == 4 && corners.TrueForAll(IsFinite)
            ? corners
            : WarpSettings.CreateDefaultCorners());

        PresetBezier mesh = Bezier ?? new PresetBezier();
        int squareSize = mesh.GridSize ?? AppConfig.DefaultGridSize;
        settings.BezierEnabled = mesh.Enabled;
        settings.Tessellation = mesh.Tessellation;
        settings.ReplaceGrid(ControlPointGrid.FromPoints(
            mesh.Columns ?? squareSize, mesh.Rows ?? squareSize,
            Enum.IsDefined(mesh.Interpolation) ? mesh.Interpolation : MeshInterpolation.Bezier,
            ToVectors(mesh.ControlPoints)));

        PresetColor color = Color ?? new PresetColor();
        settings.ColorEnabled = color.Enabled;
        settings.Brightness = Limit(color.Brightness, AppConfig.MinBrightness, AppConfig.MaxBrightness, AppConfig.DefaultBrightness);
        settings.Contrast = Limit(color.Contrast, AppConfig.MinContrast, AppConfig.MaxContrast, AppConfig.DefaultContrast);
        settings.Gamma = Limit(color.Gamma, AppConfig.MinGamma, AppConfig.MaxGamma, AppConfig.DefaultGamma);
        settings.Saturation = Limit(color.Saturation, 0.0f, AppConfig.MaxSaturation, 1.0f);
        settings.Hue = Limit(color.Hue, -180.0f, 180.0f, 0.0f);
        settings.RedGain = Limit(color.Red, 0.0f, AppConfig.MaxChannelGain, 1.0f);
        settings.GreenGain = Limit(color.Green, 0.0f, AppConfig.MaxChannelGain, 1.0f);
        settings.BlueGain = Limit(color.Blue, 0.0f, AppConfig.MaxChannelGain, 1.0f);

        PresetEdgeBlend blend = EdgeBlend ?? new PresetEdgeBlend();
        settings.EdgeBlendEnabled = blend.Enabled;
        settings.EdgeBlendLeft = Limit(blend.Left, 0.0f, AppConfig.MaxEdgeBlendWidth, 0.0f);
        settings.EdgeBlendRight = Limit(blend.Right, 0.0f, AppConfig.MaxEdgeBlendWidth, 0.0f);
        settings.EdgeBlendTop = Limit(blend.Top, 0.0f, AppConfig.MaxEdgeBlendWidth, 0.0f);
        settings.EdgeBlendBottom = Limit(blend.Bottom, 0.0f, AppConfig.MaxEdgeBlendWidth, 0.0f);
        settings.EdgeBlendGamma = Limit(blend.Gamma, AppConfig.MinEdgeBlendGamma, AppConfig.MaxEdgeBlendGamma,
            AppConfig.DefaultEdgeBlendGamma);
    }

    private static float Limit(float value, float minimum, float maximum, float fallback)
        => PictureFraming.Limit(value, minimum, maximum, fallback);

    private static float[] ToPair(Vector2 point) => new[] { point.X, point.Y };

    private static List<Vector2> ToVectors(List<float[]>? pairs)
        => (pairs ?? new List<float[]>())
            .Where(pair => pair is { Length: >= 2 })
            .Select(pair => new Vector2(pair[0], pair[1]))
            .ToList();

    private static bool IsFinite(Vector2 point) => float.IsFinite(point.X) && float.IsFinite(point.Y);
}

/// <summary>원본 배치. 값의 의미는 <see cref="PictureFraming"/> 과 같다.</summary>
internal sealed class PresetPicture
{
    public PictureFit Fit { get; set; } = PictureFit.Stretch;

    /// <summary>시계 방향 회전 각도(0, 90, 180, 270).</summary>
    public int Rotation { get; set; }

    public bool FlipHorizontal { get; set; }

    public bool FlipVertical { get; set; }

    public float CropLeft { get; set; }

    public float CropRight { get; set; }

    public float CropTop { get; set; }

    public float CropBottom { get; set; }

    public float Zoom { get; set; } = 1.0f;

    public float PanX { get; set; }

    public float PanY { get; set; }

    public int RepeatX { get; set; } = 1;

    public int RepeatY { get; set; } = 1;

    public bool MirrorRepeats { get; set; }

    public int Kaleidoscope { get; set; }

    public static PresetPicture From(PictureFraming framing) => new()
    {
        Fit = framing.Fit,
        Rotation = framing.QuarterTurns * 90,
        FlipHorizontal = framing.FlipHorizontal,
        FlipVertical = framing.FlipVertical,
        CropLeft = framing.CropLeft,
        CropRight = framing.CropRight,
        CropTop = framing.CropTop,
        CropBottom = framing.CropBottom,
        Zoom = framing.Zoom,
        PanX = framing.PanX,
        PanY = framing.PanY,
        RepeatX = framing.RepeatX,
        RepeatY = framing.RepeatY,
        MirrorRepeats = framing.MirrorRepeats,
        Kaleidoscope = framing.Kaleidoscope,
    };

    public PictureFraming ToFraming() => new PictureFraming
    {
        Fit = Fit,
        QuarterTurns = Rotation / 90,
        FlipHorizontal = FlipHorizontal,
        FlipVertical = FlipVertical,
        CropLeft = CropLeft,
        CropRight = CropRight,
        CropTop = CropTop,
        CropBottom = CropBottom,
        Zoom = Zoom,
        PanX = PanX,
        PanY = PanY,
        RepeatX = RepeatX,
        RepeatY = RepeatY,
        MirrorRepeats = MirrorRepeats,
        Kaleidoscope = Kaleidoscope,
    }.Sanitized();
}

/// <summary>화면 배치. 값의 의미는 <see cref="ScreenPlacement"/> 와 같다.</summary>
internal sealed class PresetPosition
{
    public float ScaleX { get; set; } = 1.0f;

    public float ScaleY { get; set; } = 1.0f;

    public float OffsetX { get; set; }

    public float OffsetY { get; set; }

    public float Rotation { get; set; }

    public float Skew { get; set; }

    public float KeystoneX { get; set; }

    public float KeystoneY { get; set; }

    public static PresetPosition From(ScreenPlacement placement) => new()
    {
        ScaleX = placement.ScaleX,
        ScaleY = placement.ScaleY,
        OffsetX = placement.OffsetX,
        OffsetY = placement.OffsetY,
        Rotation = placement.Rotation,
        Skew = placement.Skew,
        KeystoneX = placement.KeystoneX,
        KeystoneY = placement.KeystoneY,
    };

    public ScreenPlacement ToPlacement() => new ScreenPlacement
    {
        ScaleX = ScaleX,
        ScaleY = ScaleY,
        OffsetX = OffsetX,
        OffsetY = OffsetY,
        Rotation = Rotation,
        Skew = Skew,
        KeystoneX = KeystoneX,
        KeystoneY = KeystoneY,
    }.Sanitized();
}

/// <summary>표면 모양 하나. 종류와 매개변수 이름은 <see cref="SurfaceShapes.All"/> 의 Key 이다.</summary>
internal sealed class PresetShape
{
    public string Type { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public Dictionary<string, float> Params { get; set; } = new();

    public static PresetShape From(SurfaceShape shape) => new()
    {
        Type = shape.Definition.Key,
        Enabled = shape.Enabled,
        Params = shape.ToValues(),
    };

    public SurfaceShape? ToShape()
        => SurfaceShapes.Find(Type) is { } definition ? SurfaceShape.FromValues(definition, Enabled, Params) : null;
}

internal sealed class PresetSource
{
    /// <summary>"window" 또는 "monitor".</summary>
    public string Type { get; set; } = "window";

    public string? MatchTitle { get; set; }

    public string? MatchProcess { get; set; }

    public string? MonitorDeviceName { get; set; }

    [JsonIgnore]
    public CaptureSourceKind Kind =>
        Type.Equals("monitor", StringComparison.OrdinalIgnoreCase) ? CaptureSourceKind.Monitor : CaptureSourceKind.Window;
}

internal sealed class PresetOutput
{
    public string? MonitorDeviceName { get; set; }
}

internal sealed class PresetCornerPin
{
    public bool Enabled { get; set; }

    public List<float[]> Points { get; set; } = new();
}

internal sealed class PresetBezier
{
    public bool Enabled { get; set; } = true;

    /// <summary>스키마 1 의 정사각 격자 크기. 읽기만 하고 새로 쓰지 않는다.</summary>
    public int? GridSize { get; set; }

    public int? Columns { get; set; }

    public int? Rows { get; set; }

    public MeshInterpolation Interpolation { get; set; } = MeshInterpolation.Bezier;

    public int Tessellation { get; set; } = AppConfig.DefaultTessellation;

    public List<float[]> ControlPoints { get; set; } = new();
}

internal sealed class PresetColor
{
    public bool Enabled { get; set; }

    public float Brightness { get; set; } = AppConfig.DefaultBrightness;

    public float Contrast { get; set; } = AppConfig.DefaultContrast;

    public float Gamma { get; set; } = AppConfig.DefaultGamma;

    public float Saturation { get; set; } = 1.0f;

    public float Hue { get; set; }

    public float Red { get; set; } = 1.0f;

    public float Green { get; set; } = 1.0f;

    public float Blue { get; set; } = 1.0f;
}

internal sealed class PresetEdgeBlend
{
    public bool Enabled { get; set; }

    public float Left { get; set; }

    public float Right { get; set; }

    public float Top { get; set; }

    public float Bottom { get; set; }

    public float Gamma { get; set; } = AppConfig.DefaultEdgeBlendGamma;
}

/// <summary>내부 재생 설정. Kind 가 none 이 아니면 캡처 대신 이 미디어를 사용한다.</summary>
internal sealed class PresetMedia
{
    public const string KindNone = "none";
    public const string KindVideo = "video";
    public const string KindSlides = "slides";

    /// <summary>none | video | slides</summary>
    public string Kind { get; set; } = KindNone;

    public string? Path { get; set; }

    /// <summary>이미지 여러 장을 고른 슬라이드의 파일 목록(고른 순서). 파일 하나면 비운다.</summary>
    public List<string>? Paths { get; set; }

    public bool Loop { get; set; } = true;

    public double Volume { get; set; } = AppConfig.DefaultVolume;

    /// <summary>슬라이드 자동 전환 간격(초). 0 이면 수동.</summary>
    public double SlideIntervalSeconds { get; set; }

    [JsonIgnore]
    public bool IsVideo => Kind.Equals(KindVideo, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsSlides => Kind.Equals(KindSlides, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsActive => (IsVideo || IsSlides) && !string.IsNullOrWhiteSpace(Path);
}
