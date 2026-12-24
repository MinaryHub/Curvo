using System.Numerics;
using Curvo.Geometry;
using Curvo.Presets;
using Curvo.Rendering;
using Curvo.UI;

namespace Curvo;

/// <summary>GPU 없이 확인할 수 있는 변형 계산 · 편집 조작 · 프리셋 검사.</summary>
internal static class WarpChecks
{
    private const float Aspect = 16.0f / 9.0f;
    private static readonly Vector2 Viewport = new(1920, 1080);

    public static void Run(Action<bool, string> check)
    {
        Grid(check);
        Placement(check);
        Shapes(check);
        Mapping(check);
        Creases(check);
        Framing(check);
        Editing(check);
        History(check);
        Presets(check);
    }

    private static IEnumerable<Vector2> Samples(int divisions = 12)
    {
        for (int row = 0; row <= divisions; row++)
            for (int column = 0; column <= divisions; column++)
                yield return new Vector2(column / (float)divisions, row / (float)divisions);
    }

    private static float MaxError(Func<Vector2, Vector2> left, Func<Vector2, Vector2> right)
        => Samples().Max(p => Vector2.Distance(left(p), right(p)));

    // ---- 제어점 격자 ------------------------------------------------------
    private static void Grid(Action<bool, string> check)
    {
        float identity = 0;
        foreach (MeshInterpolation interpolation in Enum.GetValues<MeshInterpolation>())
            foreach ((int columns, int rows) in new[] { (2, 2), (2, 7), (4, 4), (9, 3), (12, 12) })
            {
                var grid = new ControlPointGrid(columns, rows, interpolation);
                identity = MathF.Max(identity, MaxError(p => grid.Evaluate(p.X, p.Y), p => p));
            }
        check(identity < 1e-4f, $"uniform grid is the identity for every size and interpolation (error {identity:E2})");

        ControlPointGrid bezier = Distorted(4, 3, MeshInterpolation.Bezier);
        ControlPointGrid elevated = bezier.Clone();
        elevated.Resize(9, 7);
        float elevation = MaxError(p => bezier.Evaluate(p.X, p.Y), p => elevated.Evaluate(p.X, p.Y));
        check(elevation < 1e-3f && elevated.Columns == 9 && elevated.Rows == 7,
            $"columns and rows grow separately without moving the picture (error {elevation:E2})");

        bool passes = true;
        foreach (MeshInterpolation interpolation in new[] { MeshInterpolation.Smooth, MeshInterpolation.Linear })
        {
            ControlPointGrid grid = Distorted(5, 4, interpolation);
            for (int i = 0; i < grid.Count; i++)
            {
                Vector2 node = grid.NodeParameter(i);
                if (Vector2.Distance(grid.Evaluate(node.X, node.Y), grid[i]) > 1e-4f) passes = false;
            }
        }
        check(passes, "smooth and straight grids pass through every control point");

        float switching = 0;
        foreach (MeshInterpolation from in Enum.GetValues<MeshInterpolation>())
            foreach (MeshInterpolation to in Enum.GetValues<MeshInterpolation>())
            {
                ControlPointGrid source = Distorted(4, 4, from), target = source.Clone();
                target.ChangeInterpolation(to);
                for (int i = 0; i < source.Count; i++)
                {
                    Vector2 node = source.NodeParameter(i);
                    switching = MathF.Max(switching, Vector2.Distance(
                        source.Evaluate(node.X, node.Y), target.Evaluate(node.X, node.Y)));
                }
            }
        check(switching < 1e-3f, $"switching the grid type keeps the picture in place (error {switching:E2})");
    }

    private static ControlPointGrid Distorted(int columns, int rows, MeshInterpolation interpolation)
    {
        var grid = new ControlPointGrid(columns, rows, interpolation);
        for (int i = 0; i < grid.Count; i++)
            grid[i] += new Vector2(0.05f * MathF.Sin(i * 1.7f), 0.05f * MathF.Cos(i * 2.3f));
        return grid;
    }

    // ---- 화면 배치 --------------------------------------------------------
    private static void Placement(Action<bool, string> check)
    {
        var first = Homography.FromUnitSquare(new(0.1f, 0), new(1, 0.1f), new(0.9f, 1), new(0, 0.9f));
        var second = Homography.FromUnitSquare(new(0, 0.2f), new(0.8f, 0), new(1, 1), new(0.1f, 0.8f));
        Homography both = Homography.Compose(second, first);
        float compose = MaxError(p => second.Transform(first.Transform(p)), both.Transform);
        check(compose < 1e-4f, $"composing two perspective transforms (error {compose:E2})");

        // 90도 돌리면 화면에서 가로였던 픽셀 길이가 그대로 세로 길이가 되어야 한다.
        Homography quarter = new ScreenPlacement { Rotation = 90.0f }.Build(Aspect);
        Vector2 left = quarter.Transform(new Vector2(0.25f, 0.5f)) * Viewport;
        Vector2 right = quarter.Transform(new Vector2(0.75f, 0.5f)) * Viewport;
        check(MathF.Abs(left.X - right.X) < 0.1f && MathF.Abs(right.Y - left.Y - 960.0f) < 0.1f,
            "rotation keeps pixel lengths and turns clockwise");

        bool convex = true;
        foreach (float x in new[] { -1.0f, 0.0f, 1.0f })
            foreach (float y in new[] { -1.0f, 0.0f, 1.0f })
            {
                Homography keystone = new ScreenPlacement { KeystoneX = x, KeystoneY = y }.Build(Aspect);
                Vector2[] corners = WarpSettings.CreateDefaultCorners().Select(keystone.Transform).ToArray();
                if (!Homography.IsConvexQuad(corners) || corners.Any(c => c.X < -1e-4f || c.X > 1.0001f)) convex = false;
            }
        check(convex, "every keystone setting stays a valid shape inside the frame");

        ScreenPlacement cleaned = new ScreenPlacement { ScaleX = float.NaN, Rotation = 9999, OffsetX = -7 }.Sanitized();
        check(cleaned.ScaleX == 1.0f && cleaned.Rotation == 180.0f && cleaned.OffsetX == -1.0f,
            "broken position values are cleaned up");
    }

    // ---- 표면 모양 --------------------------------------------------------
    private static void Shapes(Action<bool, string> check)
    {
        check(SurfaceShapes.All.Select(d => d.Kind).Distinct().Count() == Enum.GetValues<SurfaceShapeKind>().Length &&
              SurfaceShapes.All.Select(d => d.Key).Distinct().Count() == SurfaceShapes.All.Length &&
              SurfaceShapes.All.All(d => d.Parameters.Length <= SurfaceShape.MaxParameters),
            $"shape catalogue is complete ({SurfaceShapes.All.Length} shapes)");

        var notNeutral = new List<string>();
        var invisible = new List<string>();
        var broken = new List<string>();
        foreach (ShapeDefinition definition in SurfaceShapes.All)
        {
            SurfaceShape neutral = SurfaceShape.FromValues(definition, true, null);
            if (MaxError(p => neutral.Apply(p, Aspect), p => p) > 1e-4f) notNeutral.Add(definition.Key);

            SurfaceShape initial = SurfaceShape.CreateInitial(definition.Kind);
            if (MaxError(p => initial.Apply(p, Aspect), p => p) < 0.02f) invisible.Add(definition.Key);

            // 모든 매개변수의 양 끝 조합에서 숫자가 깨지거나 화면이 접히지 않아야 한다.
            int count = definition.Parameters.Length;
            for (int mask = 0; mask < 1 << count; mask++)
            {
                SurfaceShape shape = initial;
                for (int i = 0; i < count; i++)
                    shape = shape.WithValue(i, (mask >> i & 1) == 0
                        ? definition.Parameters[i].Minimum
                        : definition.Parameters[i].Maximum);
                foreach (float aspect in new[] { 0.5625f, 1.0f, Aspect, 3.6f })
                    if (Samples().Select(p => shape.Apply(p, aspect)).Any(p => !(p.Length() < 20.0f)))
                        broken.Add(definition.Key);
            }
        }
        check(notNeutral.Count == 0, $"shapes do nothing at their neutral values {string.Join(",", notNeutral)}");
        check(invisible.Count == 0, $"a newly added shape is visible at once {string.Join(",", invisible)}");
        check(broken.Count == 0, $"shapes stay finite at every extreme {string.Join(",", broken.Distinct())}");

        // 방 모서리: 각 면 안의 직선은 직선으로 남고, 왼쪽 면과 오른쪽 면은 꺾임선에서 이어진다.
        SurfaceShape corner = SurfaceShape.CreateInitial(SurfaceShapeKind.RoomCorner).WithValue(0, 0.8f).WithValue(1, 0.4f);
        Vector2 a = corner.Apply(new(0.0f, 0.1f), Aspect), b = corner.Apply(new(0.2f, 0.4f), Aspect);
        Vector2 c = corner.Apply(new(0.4f, 0.7f), Aspect);
        float bend = MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));
        float seam = Vector2.Distance(corner.Apply(new(0.39999f, 0.9f), Aspect), corner.Apply(new(0.40001f, 0.9f), Aspect));
        check(bend < 1e-4f && seam < 1e-3f, $"room corner keeps lines straight on each wall (bend {bend:E1}, seam {seam:E1})");

        float overflow = 0;
        foreach (float angle in new[] { 40.0f, 120.0f, 180.0f, 270.0f, 360.0f, -90.0f })
        {
            SurfaceShape fan = SurfaceShape.CreateInitial(SurfaceShapeKind.Fan).WithValue(0, angle);
            foreach (Vector2 p in Samples(24).Select(p => fan.Apply(p, Aspect)))
                overflow = MathF.Max(overflow, MathF.Max(MathF.Max(-p.X, p.X - 1), MathF.Max(-p.Y, p.Y - 1)));
        }
        check(overflow < 1e-3f, $"fans and rings fit inside the frame (overflow {overflow:E1})");
    }

    // ---- 좌표 변환과 핸들 --------------------------------------------------
    private static WarpSettings Busy()
    {
        var settings = new WarpSettings
        {
            CornerPinEnabled = true,
            Placement = new ScreenPlacement { Rotation = 12, ScaleX = 0.8f, KeystoneY = 0.5f, OffsetY = 0.05f },
            Shapes = new[]
            {
                SurfaceShape.CreateInitial(SurfaceShapeKind.CurvedWall),
                SurfaceShape.CreateInitial(SurfaceShapeKind.Fan),
            },
        };
        settings.SetCornerPoints(new Vector2[] { new(0.1f, 0.05f), new(0.95f, 0.15f), new(0.9f, 0.98f), new(0.02f, 0.8f) });
        settings.ReplaceGrid(Distorted(5, 4, MeshInterpolation.Smooth));
        return settings;
    }

    private static void Mapping(Action<bool, string> check)
    {
        WarpSettings settings = Busy();
        var mapping = new WarpMapping(settings, Aspect);

        float handle = 0, onSurface = 0, corner = 0;
        for (int i = 0; i < settings.Grid.Count; i++)
        {
            Vector2 output = mapping.ControlPointToOutput(i), node = settings.Grid.NodeParameter(i);
            handle = MathF.Max(handle, Vector2.Distance(mapping.OutputToControlPoint(i, output), settings.Grid[i]));
            onSurface = MathF.Max(onSurface, Vector2.Distance(output, mapping.Project(node.X, node.Y)));
        }
        foreach (Vector2 point in settings.CornerPoints)
            corner = MathF.Max(corner, Vector2.Distance(mapping.OutputToCorner(mapping.CornerToOutput(point)), point));
        check(handle < 1e-3f && corner < 1e-3f, $"handles convert to the screen and back (error {handle:E1}, {corner:E1})");
        check(onSurface < 1e-3f, $"handles sit on the picture they move (error {onSurface:E1})");

        var vertices = new WarpVertex[MeshBuilder.VertexCount(settings.Tessellation)];
        MeshBuilder.BuildVertices(settings, Aspect, vertices);
        float mesh = vertices.Max(v => Vector2.Distance(v.Projected, mapping.Project(v.TexCoord.X, v.TexCoord.Y)));
        check(mesh < 1e-3f, $"drawn mesh matches the mapping used by the editor (error {mesh:E1})");
    }

    private static void Creases(Action<bool, string> check)
    {
        Span<float> samples = stackalloc float[17];
        MeshBuilder.BuildSamples(samples, new[] { 0.31f, 0.33f, 0.9f });
        bool increasing = samples[0] == 0.0f && samples[16] == 1.0f;
        for (int i = 1; i < samples.Length; i++) increasing &= samples[i] > samples[i - 1];
        check(increasing && samples.Contains(0.31f) && samples.Contains(0.33f) && samples.Contains(0.9f),
            "mesh lines land exactly on folds");

        // 칸보다 꺾임선이 많거나 끝에 몰려도 0~1 이 순서대로 채워져야 한다.
        Span<float> crowded = stackalloc float[5];
        MeshBuilder.BuildSamples(crowded, new[] { 0.95f, 0.96f, 0.97f, 0.98f, 0.99f });
        bool ordered = crowded[0] == 0.0f && crowded[4] == 1.0f;
        for (int i = 1; i < crowded.Length; i++) ordered &= crowded[i] > crowded[i - 1];
        check(ordered, "crowded folds never fold the mesh back on itself");
    }

    // ---- 내용 배치 --------------------------------------------------------
    private static void Framing(Action<bool, string> check)
    {
        static Vector2 At(PictureFraming framing, float x, float y, float source = Aspect)
            => framing.BuildSampling(source, Aspect).ToSource(new Vector2(x, y));
        static bool Near(Vector2 value, float x, float y) => Vector2.Distance(value, new Vector2(x, y)) < 1e-4f;

        PictureFraming none = PictureFraming.Default;
        check(Near(At(none, 0, 0), 0, 0) && Near(At(none, 0.3f, 0.8f), 0.3f, 0.8f), "untouched picture maps straight through");
        check(Near(At(none with { FlipHorizontal = true }, 0.2f, 0.3f), 0.8f, 0.3f) &&
              Near(At(none with { FlipVertical = true }, 0.2f, 0.3f), 0.2f, 0.7f), "flips");
        // 시계 방향 90도: 화면 왼쪽 위에는 원본의 왼쪽 아래가 온다.
        check(Near(At(none with { QuarterTurns = 1 }, 0, 0), 0, 1) && Near(At(none with { QuarterTurns = 2 }, 0, 0), 1, 1) &&
              Near(At(none with { QuarterTurns = 3 }, 0, 0), 1, 0), "quarter turns go clockwise");
        check(Near(At(none with { CropLeft = 0.2f, CropBottom = 0.1f }, 0, 1), 0.2f, 0.9f), "crop cuts the source edges");

        // 4:3 을 16:9 에 [맞춤]: 좌우에 여백이 생기고 높이는 꽉 찬다. [채움]: 위아래가 잘린다.
        PictureSampling fit = (none with { Fit = PictureFit.Fit }).BuildSampling(4.0f / 3.0f, Aspect);
        PictureSampling fill = (none with { Fit = PictureFit.Fill }).BuildSampling(4.0f / 3.0f, Aspect);
        check(fit.LetterboxU && !fit.LetterboxV && Near(fit.ToSource(new(0.125f, 0)), 0, 0), "fit adds side bars to 4:3");
        check(!fill.LetterboxU && !fill.LetterboxV && Near(fill.ToSource(new(0, 0)), 0, 0.125f), "fill crops 4:3 top and bottom");
        check(!(none with { Zoom = 2, PanX = 0.5f }).BuildSampling(Aspect, Aspect).LetterboxU &&
              (none with { Zoom = 0.5f }).BuildSampling(Aspect, Aspect).LetterboxU, "zooming out leaves black, zooming in does not");
    }

    // ---- 편집 조작 --------------------------------------------------------
    private sealed class Bench
    {
        public WarpSettings Settings { get; } = new();
        public OverlayState Overlay { get; } = new() { EditMode = true };
        public UndoHistory History { get; } = new();
        public WarpEditSession Session { get; }

        public Bench() => Session = new WarpEditSession(Settings, Overlay, History, edit => edit(Settings), () => { });

        public Vector2 Handle(int index) => new WarpMapping(Settings, Aspect).ControlPointToOutput(index);

        public void Drag(Vector2 from, Vector2 to, bool toggle = false, bool constrain = false)
        {
            Session.PointerDown(from, Viewport, toggle);
            Session.PointerMove(to, constrain);
            Session.PointerUp();
        }
    }

    private static void Editing(Action<bool, string> check)
    {
        var bench = new Bench();
        Vector2 start = bench.Settings.Grid[5], grab = start + new Vector2(6, 4) / Viewport;
        bench.Session.PointerDown(grab, Viewport, false);
        bench.Session.PointerUp();
        check(bench.Settings.Grid[5] == start && !bench.History.CanUndo && bench.Overlay.SelectedControlPoints.Contains(5),
            "clicking a handle selects it without moving it");

        bench.Drag(grab, grab + new Vector2(0.1f, 0.05f));
        check(Vector2.Distance(bench.Settings.Grid[5], start + new Vector2(0.1f, 0.05f)) < 1e-4f,
            "dragging keeps the grab offset (no jump)");
        bench.Session.Undo();
        check(bench.Settings.Grid[5] == start, "one drag is one undo step");

        bench.Drag(start, start + new Vector2(0.1f, 0.02f), constrain: true);
        check(MathF.Abs(bench.Settings.Grid[5].Y - start.Y) < 1e-5f && bench.Settings.Grid[5].X > start.X + 0.09f,
            "shift keeps a drag on one axis");

        // 빈 곳에서 시작해 왼쪽 위 네 점을 감싸고, 그중 하나를 끌면 넷이 함께 움직인다.
        bench = new Bench();
        bench.Drag(new Vector2(-0.1f, -0.1f), new Vector2(0.5f, 0.5f));
        bool four = bench.Overlay.SelectedControlPoints.Count == 4 && bench.Overlay.Marquee is null;
        bench.Drag(bench.Handle(5), bench.Handle(5) + new Vector2(0.05f, 0));
        check(four && MathF.Abs(bench.Settings.Grid[0].X - 0.05f) < 1e-4f && bench.Settings.Grid[2].X == 2 / 3.0f,
            "box selection moves as a group");
        bench.Session.ResetSelection();
        check(bench.Settings.Grid[0] == Vector2.Zero, "delete puts selected points back");

        bench = new Bench();
        bench.Overlay.MirrorHorizontally = bench.Overlay.MirrorVertically = true;
        bench.Drag(bench.Handle(5), bench.Handle(5) + new Vector2(0.04f, 0.03f));
        ControlPointGrid grid = bench.Settings.Grid;
        check(Vector2.Distance(grid[6], new Vector2(1 - grid[5].X, grid[5].Y)) < 1e-4f &&
              Vector2.Distance(grid[9], new Vector2(grid[5].X, 1 - grid[5].Y)) < 1e-4f &&
              Vector2.Distance(grid[10], Vector2.One - grid[5]) < 1e-4f, "symmetry moves the mirrored points");

        bench = new Bench { Settings = { CornerPinEnabled = true, Placement = new ScreenPlacement { Rotation = 20, ScaleX = 0.7f } } };
        var mapping = new WarpMapping(bench.Settings, Aspect);
        Vector2 corner = mapping.CornerToOutput(Vector2.Zero);
        bench.Drag(corner, corner + new Vector2(0.05f, 0.05f));
        Vector2 landed = mapping.CornerToOutput(bench.Settings.CornerPoints[0]);
        check(Vector2.Distance(landed, corner + new Vector2(0.05f, 0.05f)) < 1e-3f, "corners follow the mouse on a rotated screen");
        bench.Drag(landed, mapping.CornerToOutput(new Vector2(0.9f, 0.9f)));
        check(Homography.IsConvexQuad(bench.Settings.CornerPoints), "a corner cannot be dragged into a twisted shape");

        bench = new Bench();
        bench.Session.SelectNext(1);
        bench.Session.SelectNext(1);
        bool second = bench.Overlay.SelectedControlPoints.SetEquals(new[] { 1 });
        bench.Session.Nudge(new Vector2(10, 0), Viewport);
        bench.Session.Nudge(new Vector2(10, 0), Viewport);
        bool nudged = MathF.Abs((bench.Settings.Grid[1].X - 1 / 3.0f) * 1920 - 20) < 0.01f;
        bench.Session.Undo();
        check(second && nudged && MathF.Abs(bench.Settings.Grid[1].X - 1 / 3.0f) < 1e-6f,
            "tab picks the next handle, arrow keys move it and undo together");

        bench.Overlay.EditMode = false;
        bench.Session.ToggleReferenceGrid();
        check(bench.Overlay is { EditMode: true, ShowReferenceGrid: true }, "F3 shows the guide even when edit mode was off");
    }

    private static void History(Action<bool, string> check)
    {
        var settings = new WarpSettings();
        var history = new UndoHistory();
        for (int i = 1; i <= 50; i++)
        {
            history.PushCoalesced(settings, "brightness", 1000 + i * 20);
            settings.Brightness = 1.0f + i * 0.01f;
        }
        history.PushCoalesced(settings, "contrast", 2100);
        settings.Contrast = 1.5f;
        history.PushCoalesced(settings, "contrast", 2100 + AppConfig.UndoCoalesceMilliseconds + 1);
        settings.Contrast = 1.7f;

        bool ok = history.Undo(settings) && settings.Contrast == 1.5f;
        ok &= history.Undo(settings) && settings.Contrast == 1.0f && settings.Brightness == 1.5f;
        ok &= history.Undo(settings) && settings.Brightness == 1.0f && !history.CanUndo;
        check(ok, "a slider drag undoes in one step");
    }

    // ---- 프리셋 -----------------------------------------------------------
    private static void Presets(Action<bool, string> check)
    {
        string path = Path.Combine(Path.GetTempPath(), $"curvo-check-{Environment.ProcessId}.json");
        try
        {
            WarpSettings settings = Busy();
            settings.Picture = new PictureFraming
            {
                Fit = PictureFit.Fill, QuarterTurns = 3, FlipVertical = true, CropTop = 0.1f, Zoom = 1.5f, PanX = -0.2f,
                RepeatX = 3, MirrorRepeats = true, Kaleidoscope = 6,
            };
            settings.Shapes = settings.Shapes.Append(SurfaceShape.CreateInitial(SurfaceShapeKind.Wave).WithEnabled(false)).ToArray();
            (settings.Saturation, settings.Hue, settings.BlueGain) = (0.5f, -30, 0.9f);
            var media = new PresetMedia { Kind = PresetMedia.KindSlides, Path = "a.png", Paths = new() { "a.png", "b.png" } };
            PresetStore.Save(Preset.FromState("check", settings, null, null, media), path);

            Preset loaded = PresetStore.Load(path)!;
            var restored = new WarpSettings();
            loaded.ApplyTo(restored);
            var before = new WarpMapping(settings, Aspect);
            var after = new WarpMapping(restored, Aspect);
            float error = MaxError(p => before.Project(p.X, p.Y), p => after.Project(p.X, p.Y));
            check(error < 1e-5f && restored.Picture == settings.Picture && restored.Placement == settings.Placement &&
                  restored.Shapes.Count == 3 && !restored.Shapes[2].Enabled &&
                  (restored.Saturation, restored.Hue, restored.BlueGain) == (0.5f, -30.0f, 0.9f) &&
                  loaded.Media.Paths is { Count: 2 },
                $"preset keeps every new setting (error {error:E1})");

            // 1.4.x 가 저장한 파일. 새 항목이 하나도 없다.
            File.WriteAllText(path, """
            { "version": 1, "name": "old",
              "cornerPin": { "enabled": true, "points": [[0.1,0],[1,0],[1,1],[0,1]] },
              "bezier": { "enabled": true, "gridSize": 3, "tessellation": 32,
                "controlPoints": [[0,0],[0.5,0.1],[1,0],[0,0.5],[0.5,0.6],[1,0.5],[0,1],[0.5,1],[1,1]] },
              "color": { "enabled": true, "brightness": 1.2, "contrast": 1, "gamma": 1 } }
            """);
            var old = new WarpSettings { Shapes = settings.Shapes, Picture = settings.Picture };
            PresetStore.Load(path)!.ApplyTo(old);
            check(old.Grid is { Columns: 3, Rows: 3, Interpolation: MeshInterpolation.Bezier } &&
                  old.Grid[4] == new Vector2(0.5f, 0.6f) && old.CornerPoints[0].X == 0.1f && old.Brightness == 1.2f &&
                  old.Shapes.Count == 0 && old.Picture == PictureFraming.Default && old.Saturation == 1.0f,
                "presets from version 1 still load");

            File.WriteAllText(path, """
            { "version": 2, "picture": null, "position": { "scaleX": 1e30, "rotation": -9000 },
              "shapes": [ { "type": "fromTheFuture" }, null, { "type": "lens", "params": { "amount": 99, "nope": 1 } } ],
              "bezier": { "columns": 500, "rows": -3, "controlPoints": [[1]] }, "edgeBlend": { "gamma": 0 } }
            """);
            var edited = new WarpSettings();
            PresetStore.Load(path)!.ApplyTo(edited);
            check(edited.Shapes.Count == 1 && edited.Shapes[0][0] == 1.0f && edited.Grid is { Columns: 12, Rows: 2 } &&
                  edited.Placement is { ScaleX: AppConfig.MaxPlacementScale, Rotation: -180.0f } &&
                  edited.EdgeBlendGamma == AppConfig.MinEdgeBlendGamma,
                "hand-edited presets are cleaned up instead of failing");
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.ToString());
            check(false, "preset checks");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
