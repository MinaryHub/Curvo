using System.Numerics;

namespace Curvo.Geometry;

/// <summary>숫자 몇 개로 화면 전체를 휘게 하는 표면 모양의 종류.</summary>
internal enum SurfaceShapeKind
{
    CurvedWall,
    Arch,
    EdgeBow,
    Lens,
    Dome,
    Bulge,
    Twist,
    Wave,
    RoomCorner,
    CeilingFold,
    Fan,
}

/// <summary>모양 매개변수 하나의 이름 · 범위 · 표시 방식. UI 슬라이더와 프리셋 키가 모두 여기서 나온다.</summary>
/// <param name="Key">프리셋 JSON 키. 저장된 파일과의 약속이므로 바꾸지 않는다.</param>
/// <param name="Default">효과가 없는(또는 가운데인) 값. 슬라이더 초기화와 누락된 키에 쓴다.</param>
/// <param name="Initial">모양을 새로 추가했을 때의 값. 추가하자마자 화면에서 차이가 보여야 한다.</param>
internal sealed record ShapeParameter(
    string Key, string Label, float Minimum, float Maximum, float Default, float Initial,
    float DisplayScale = 100.0f, string Suffix = "%", int Decimals = 0);

/// <summary>모양 종류 하나의 설명과 매개변수 목록.</summary>
internal sealed record ShapeDefinition(
    SurfaceShapeKind Kind, string Key, string Label, string Hint, ShapeParameter[] Parameters);

/// <summary>
/// 화면에 얹는 표면 모양 하나. 불변이라 렌더 스레드가 읽는 동안 UI 가 바꿔 끼워도 안전하다.
/// </summary>
internal sealed class SurfaceShape
{
    /// <summary>모양 하나가 가질 수 있는 매개변수 수의 상한.</summary>
    public const int MaxParameters = 4;

    private readonly float[] _values;

    private SurfaceShape(ShapeDefinition definition, bool enabled, float[] values)
    {
        Definition = definition;
        Enabled = enabled;
        _values = values;
    }

    public ShapeDefinition Definition { get; }

    public SurfaceShapeKind Kind => Definition.Kind;

    public bool Enabled { get; }

    public float this[int index] => index < _values.Length ? _values[index] : 0.0f;

    /// <summary>바로 차이가 보이는 시작 값으로 새 모양을 만든다.</summary>
    public static SurfaceShape CreateInitial(SurfaceShapeKind kind)
    {
        ShapeDefinition definition = SurfaceShapes.Get(kind);
        return new SurfaceShape(definition, true, definition.Parameters.Select(p => p.Initial).ToArray());
    }

    /// <summary>저장된 값으로 만든다. 없는 키는 기본값, 범위를 벗어난 값은 잘라 쓴다.</summary>
    public static SurfaceShape FromValues(
        ShapeDefinition definition, bool enabled, IReadOnlyDictionary<string, float>? values)
    {
        var resolved = new float[definition.Parameters.Length];
        for (int i = 0; i < resolved.Length; i++)
        {
            ShapeParameter parameter = definition.Parameters[i];
            float value = values is not null && values.TryGetValue(parameter.Key, out float stored) && float.IsFinite(stored)
                ? stored
                : parameter.Default;
            resolved[i] = Math.Clamp(value, parameter.Minimum, parameter.Maximum);
        }
        return new SurfaceShape(definition, enabled, resolved);
    }

    public Dictionary<string, float> ToValues()
    {
        var values = new Dictionary<string, float>();
        for (int i = 0; i < Definition.Parameters.Length; i++) values[Definition.Parameters[i].Key] = _values[i];
        return values;
    }

    public SurfaceShape WithEnabled(bool enabled) => new(Definition, enabled, _values);

    public SurfaceShape WithValue(int index, float value)
    {
        ShapeParameter parameter = Definition.Parameters[index];
        var values = (float[])_values.Clone();
        values[index] = Math.Clamp(value, parameter.Minimum, parameter.Maximum);
        return new SurfaceShape(Definition, Enabled, values);
    }

    /// <summary>이 모양이 만드는 꺾임선의 위치. 메시 정점을 정확히 그 위에 두어야 모서리가 뭉개지지 않는다.</summary>
    public bool TryGetCrease(out bool vertical, out float position)
    {
        vertical = Kind == SurfaceShapeKind.RoomCorner;
        position = this[1];
        return Kind is SurfaceShapeKind.RoomCorner or SurfaceShapeKind.CeilingFold;
    }

    /// <summary>정규화 좌표를 이 모양대로 옮긴다.</summary>
    /// <param name="aspect">출력 가로/세로 비. 원·회전이 실제 화면에서 원·회전으로 보이려면 필요하다.</param>
    public Vector2 Apply(Vector2 point, float aspect) => Kind switch
    {
        SurfaceShapeKind.CurvedWall => CurvedWall(point),
        SurfaceShapeKind.Arch => Swap(CurvedWall(Swap(point))),
        SurfaceShapeKind.EdgeBow => EdgeBow(point),
        SurfaceShapeKind.Lens => Lens(point, aspect),
        SurfaceShapeKind.Dome => Dome(point, aspect),
        SurfaceShapeKind.Bulge => Bulge(point, aspect),
        SurfaceShapeKind.Twist => Twist(point, aspect),
        SurfaceShapeKind.Wave => Wave(point),
        SurfaceShapeKind.RoomCorner => Fold(point),
        SurfaceShapeKind.CeilingFold => Swap(Fold(Swap(point))),
        SurfaceShapeKind.Fan => Fan(point, aspect),
        _ => point,
    };

    private static Vector2 Swap(Vector2 point) => new(point.Y, point.X);

    /// <summary>가운데에서 1, 양 끝에서 0 인 포물선.</summary>
    private static float Parabola(float t)
    {
        float signed = 2.0f * t - 1.0f;
        return 1.0f - signed * signed;
    }

    /// <summary>
    /// 세로축 원통(굽은 벽 · 기둥). 가로선은 눈높이에서 멀수록 더 휘고, 가로 간격은 가장자리에서 압축된다.
    /// </summary>
    private Vector2 CurvedWall(Vector2 p)
    {
        float curvature = this[0], bow = this[1], level = this[2], wrap = this[3];
        float parabola = Parabola(p.X);
        return new Vector2(
            WrapAround(p.X, wrap),
            p.Y + curvature * 0.5f * (p.Y - level) * parabola + bow * 0.25f * parabola);
    }

    /// <summary>원통 표면의 각도 간격. 양수는 가장자리를 압축하고, 음수는 정확히 그 역변환이다.</summary>
    private static float WrapAround(float t, float amount)
    {
        const float MaximumAngle = 1.4f;
        float angle = MathF.Abs(amount) * MaximumAngle;
        if (angle < 1e-3f) return t;

        float signed = 2.0f * t - 1.0f;
        float mapped = amount > 0.0f
            ? MathF.Sin(signed * angle) / MathF.Sin(angle)
            : MathF.Asin(Math.Clamp(signed * MathF.Sin(angle), -1.0f, 1.0f)) / angle;
        return 0.5f + 0.5f * mapped;
    }

    /// <summary>네 변을 따로 휜다. 양수는 바깥, 음수는 안쪽.</summary>
    private Vector2 EdgeBow(Vector2 p)
    {
        const float Strength = 0.3f;
        float alongX = Parabola(p.X), alongY = Parabola(p.Y);
        return new Vector2(
            p.X + Strength * alongY * (this[3] * p.X - this[2] * (1.0f - p.X)),
            p.Y + Strength * alongX * (this[1] * p.Y - this[0] * (1.0f - p.Y)));
    }

    /// <summary>방사 왜곡. 양수 = 실패형(pincushion), 음수 = 술통형(barrel). 결과가 화면 안에 들도록 정규화한다.</summary>
    private Vector2 Lens(Vector2 p, float aspect)
    {
        float amount = this[0];
        // 술통형은 r(1 + k r²) 가 모서리까지 단조 증가해야 화면이 접히지 않는다(k > -1/3).
        float k = amount < 0.0f ? amount * 0.3f : amount * 0.6f;
        Vector2 center = CenterFrom(1);
        float dx = (p.X - center.X) * aspect, dy = p.Y - center.Y;
        float cornerSquared = (aspect * aspect + 1.0f) * 0.25f;
        float radiusSquared = MathF.Min((dx * dx + dy * dy) / cornerSquared, 1.1f);
        float nearestEdgeSquared = MathF.Min(aspect * aspect, 1.0f) / (aspect * aspect + 1.0f);
        float normalizer = k > 0.0f ? 1.0f + k : 1.0f + k * nearestEdgeSquared;
        float scale = (1.0f + k * radiusSquared) / normalizer;
        return center + (p - center) * scale;
    }

    /// <summary>사각형을 타원(또는 원)으로 옮긴다. 공 · 돔 · 둥근 스크린용.</summary>
    private Vector2 Dome(Vector2 p, float aspect)
    {
        float amount = this[0], circle = this[1];
        float x = 2.0f * p.X - 1.0f, y = 2.0f * p.Y - 1.0f;
        float discX = x * MathF.Sqrt(MathF.Max(0.0f, 1.0f - y * y * 0.5f));
        float discY = y * MathF.Sqrt(MathF.Max(0.0f, 1.0f - x * x * 0.5f));
        discX *= Lerp(1.0f, MathF.Min(1.0f, 1.0f / aspect), circle);
        discY *= Lerp(1.0f, MathF.Min(1.0f, aspect), circle);
        return Vector2.Lerp(p, new Vector2(0.5f + 0.5f * discX, 0.5f + 0.5f * discY), amount);
    }

    /// <summary>한 지점을 부풀리거나 오므린다. 계수는 어느 값에서도 화면이 접히지 않는 범위다.</summary>
    private Vector2 Bulge(Vector2 p, float aspect)
    {
        float falloff = RadialFalloff(p, aspect, this[1], CenterFrom(2), out Vector2 center);
        float amount = this[0] > 0.0f ? this[0] * 1.2f : this[0] * 0.9f;
        return center + (p - center) * (1.0f + amount * falloff);
    }

    /// <summary>한 지점을 중심으로 비튼다.</summary>
    private Vector2 Twist(Vector2 p, float aspect)
    {
        float falloff = RadialFalloff(p, aspect, this[1], CenterFrom(2), out Vector2 center);
        float angle = this[0] * MathF.PI / 180.0f * falloff;
        (float sin, float cos) = MathF.SinCos(angle);
        float dx = (p.X - center.X) * aspect, dy = p.Y - center.Y;
        return new Vector2(center.X + (dx * cos - dy * sin) / aspect, center.Y + dx * sin + dy * cos);
    }

    /// <summary>반경 안에서 1 → 0 으로 매끄럽게 줄어드는 가중치. 반경 단위는 화면 높이.</summary>
    private static float RadialFalloff(Vector2 p, float aspect, float radius, Vector2 center, out Vector2 usedCenter)
    {
        usedCenter = center;
        float dx = (p.X - center.X) * aspect, dy = p.Y - center.Y;
        float ratioSquared = (dx * dx + dy * dy) / (radius * radius);
        if (ratioSquared >= 1.0f) return 0.0f;
        float inside = 1.0f - ratioSquared;
        return inside * inside;
    }

    private Vector2 CenterFrom(int index) => new(this[index], this[index + 1]);

    private Vector2 Wave(Vector2 p)
    {
        const float Strength = 0.2f;
        float frequency = this[2] * MathF.Tau, phase = this[3] * MathF.PI / 180.0f;
        return new Vector2(
            p.X + this[1] * Strength * MathF.Sin(frequency * p.Y + phase),
            p.Y + this[0] * Strength * MathF.Sin(frequency * p.X + phase));
    }

    /// <summary>
    /// 두 평면이 만나는 모서리(방 구석). 각 면은 사다리꼴로의 정확한 원근 변환이라 면 안의 직선은 직선으로 남는다.
    /// </summary>
    private Vector2 Fold(Vector2 p)
    {
        const float Strength = 0.6f;
        float depth = this[0], position = this[1], level = this[2];
        // 큰 쪽이 화면 높이를 넘지 않도록 작은 쪽을 줄인다.
        float edge = depth > 0.0f ? 1.0f - depth * Strength : 1.0f;
        float crease = depth > 0.0f ? 1.0f : 1.0f + depth * Strength;

        bool left = p.X <= position;
        float length = left ? position : 1.0f - position;
        float s = (left ? p.X : 1.0f - p.X) / length;   // 바깥 변 0 → 꺾임선 1
        float g = edge / crease - 1.0f;
        float w = MathF.Max(1.0f + g * s, 0.1f);
        float along = s * (1.0f + g) / w * length;
        return new Vector2(left ? along : 1.0f - along, level + (p.Y - level) * edge / w);
    }

    /// <summary>부채꼴 · 고리. 위쪽 변이 바깥 호가 되고(음수 각도는 반대), 화면에 꽉 차게 맞춘다.</summary>
    private Vector2 Fan(Vector2 p, float aspect)
    {
        float degrees = this[0], hole = this[1];
        float half = MathF.Abs(degrees) * MathF.PI / 360.0f;
        if (half < 0.01f) return p;

        bool flipped = degrees < 0.0f;
        float y = flipped ? 1.0f - p.Y : p.Y;
        (float sin, float cos) = MathF.SinCos((2.0f * p.X - 1.0f) * half);
        float radius = Lerp(1.0f, hole, y);

        bool wide = half > MathF.PI * 0.5f;
        float width = 2.0f * (wide ? 1.0f : MathF.Sin(half));
        float bottom = wide ? -MathF.Cos(half) : -hole * MathF.Cos(half);
        float scale = MathF.Min(aspect / width, 1.0f / (bottom + 1.0f));

        float resultY = 0.5f + (-radius * cos - (bottom - 1.0f) * 0.5f) * scale;
        return new Vector2(0.5f + radius * sin * scale / aspect, flipped ? 1.0f - resultY : resultY);
    }

    private static float Lerp(float from, float to, float t) => from + (to - from) * t;
}

/// <summary>쓸 수 있는 표면 모양 목록. 여기에 항목을 더하면 UI 와 프리셋이 함께 따라온다.</summary>
internal static class SurfaceShapes
{
    private static readonly ShapeParameter CenterX = new("centerX", "Centre X", 0.0f, 1.0f, 0.5f, 0.5f);
    private static readonly ShapeParameter CenterY = new("centerY", "Centre Y", 0.0f, 1.0f, 0.5f, 0.5f);

    private static ShapeParameter Amount(string key, string label, float initial)
        => new(key, label, -1.0f, 1.0f, 0.0f, initial);

    private static ShapeParameter Degrees(string key, string label, float range, float initial)
        => new(key, label, -range, range, 0.0f, initial, DisplayScale: 1.0f, Suffix: "°");

    public static readonly ShapeDefinition[] All =
    {
        new(SurfaceShapeKind.CurvedWall, "curvedWall", "Curved wall", "Cylinder with a vertical axis: curved walls and pillars.", new[]
        {
            Amount("curvature", "Curvature", 0.35f),
            Amount("bow", "Bow", 0.0f),
            new ShapeParameter("level", "Eye level", 0.0f, 1.0f, 0.5f, 0.5f),
            Amount("wrap", "Wrap around", 0.0f),
        }),
        new(SurfaceShapeKind.Arch, "arch", "Arch / vault", "Cylinder with a horizontal axis: vaults and barrel ceilings.", new[]
        {
            Amount("curvature", "Curvature", 0.35f),
            Amount("bow", "Bow", 0.0f),
            new ShapeParameter("level", "Centre line", 0.0f, 1.0f, 0.5f, 0.5f),
            Amount("wrap", "Wrap around", 0.0f),
        }),
        new(SurfaceShapeKind.EdgeBow, "edgeBow", "Edge bow", "Bends each of the four edges in or out on its own.", new[]
        {
            Amount("top", "Top", 0.3f),
            Amount("bottom", "Bottom", 0.0f),
            Amount("left", "Left", 0.0f),
            Amount("right", "Right", 0.0f),
        }),
        new(SurfaceShapeKind.Lens, "lens", "Lens", "Barrel (−) or pincushion (+), the way a wide lens bends the picture.", new[]
        {
            Amount("amount", "Amount", -0.4f),
            CenterX,
            CenterY,
        }),
        new(SurfaceShapeKind.Dome, "dome", "Dome / ball", "Rounds the frame into an ellipse or a circle.", new[]
        {
            new ShapeParameter("amount", "Amount", 0.0f, 1.0f, 0.0f, 1.0f),
            new ShapeParameter("circle", "True circle", 0.0f, 1.0f, 0.0f, 0.0f),
        }),
        new(SurfaceShapeKind.Bulge, "bulge", "Bulge / pinch", "Swells (+) or squeezes (−) one spot.", new[]
        {
            Amount("amount", "Amount", 0.5f),
            new ShapeParameter("radius", "Radius", 0.05f, 1.5f, 0.5f, 0.5f),
            CenterX,
            CenterY,
        }),
        new(SurfaceShapeKind.Twist, "twist", "Twist", "Swirls the picture around one spot.", new[]
        {
            Degrees("angle", "Angle", 360.0f, 45.0f),
            new ShapeParameter("radius", "Radius", 0.05f, 1.5f, 0.5f, 0.5f),
            CenterX,
            CenterY,
        }),
        new(SurfaceShapeKind.Wave, "wave", "Wave", "Ripples for corrugated panels, curtains and drapes.", new[]
        {
            Amount("vertical", "Up / down", 0.25f),
            Amount("horizontal", "Left / right", 0.0f),
            new ShapeParameter("cycles", "Waves", 0.25f, 12.0f, 1.0f, 2.0f, DisplayScale: 1.0f, Suffix: "", Decimals: 2),
            new ShapeParameter("phase", "Phase", 0.0f, 360.0f, 0.0f, 0.0f, DisplayScale: 1.0f, Suffix: "°"),
        }),
        new(SurfaceShapeKind.RoomCorner, "roomCorner", "Room corner", "Folds the picture along a vertical line where two walls meet.", new[]
        {
            Amount("depth", "Depth", 0.4f),
            new ShapeParameter("position", "Fold position", 0.05f, 0.95f, 0.5f, 0.5f),
            new ShapeParameter("level", "Eye level", 0.0f, 1.0f, 0.5f, 0.5f),
        }),
        new(SurfaceShapeKind.CeilingFold, "ceilingFold", "Ceiling fold", "Folds along a horizontal line: wall to ceiling, or wall to floor.", new[]
        {
            Amount("depth", "Depth", 0.4f),
            new ShapeParameter("position", "Fold position", 0.05f, 0.95f, 0.5f, 0.5f),
            new ShapeParameter("level", "Centre line", 0.0f, 1.0f, 0.5f, 0.5f),
        }),
        new(SurfaceShapeKind.Fan, "fan", "Fan / ring", "Bends the picture into a fan or a full ring: cones, lampshades, round tables.", new[]
        {
            Degrees("angle", "Angle", 360.0f, 120.0f),
            new ShapeParameter("hole", "Inner radius", 0.0f, 0.95f, 0.4f, 0.4f),
        }),
    };

    public static ShapeDefinition Get(SurfaceShapeKind kind) => Array.Find(All, d => d.Kind == kind)!;

    public static ShapeDefinition? Find(string? key)
        => Array.Find(All, d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
}
