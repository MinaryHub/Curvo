using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Curvo.Geometry;
using Curvo.Rendering;
using Point = System.Windows.Point;
using Vector = System.Windows.Vector;

namespace Curvo.UI;

/// <summary>
/// 컨트롤 패널 안의 투사 화면 축소판. 투사 중이면 실제 그림을, 아니면 격자로 모양을 보여 주고
/// 핸들을 여기서도 끌 수 있다. 프로젝터 앞을 오가지 않고, 출력을 켜기 전에도 미리 맞춰 둘 수 있다.
/// </summary>
public sealed class WarpCanvas : FrameworkElement
{
    /// <summary>핸들을 화면 밖으로 끌어낼 수 있도록 남겨 두는 테두리 비율.</summary>
    private const double MarginRatio = 0.07;
    private const double MinimumMargin = 18.0;
    private const double HandleRadius = 5.0;
    /// <summary>표면 격자선의 간격 수와, 선 하나를 이루는 토막 수.</summary>
    private const int WireDivisions = 8;
    private const int WireSegments = 48;

    private static readonly Brush BackgroundBrush = Frozen(0xFF, 0x12, 0x18, 0x22);
    private static readonly Brush ScreenBrush = Frozen(0xFF, 0x05, 0x07, 0x0A);
    private static readonly Brush TextBrush = Frozen(0xFF, 0x9A, 0xA8, 0xBA);
    private static readonly Brush HandleBrush = Frozen(0xFF, 0x26, 0xD9, 0xF2);
    private static readonly Brush SelectedBrush = Frozen(0xFF, 0xFF, 0x73, 0x1A);
    private static readonly Brush CornerBrush = Frozen(0xFF, 0xFF, 0xD9, 0x26);
    private static readonly Pen ScreenPen = FrozenPen(Frozen(0xFF, 0x3A, 0x47, 0x59), 1.0);
    private static readonly Pen WirePen = FrozenPen(Frozen(0x99, 0x8F, 0xA3, 0xBC), 1.0);
    private static readonly Pen WireEdgePen = FrozenPen(Frozen(0xFF, 0xD5, 0xDF, 0xEB), 1.5);
    private static readonly Pen GridPen = FrozenPen(Frozen(0xB0, 0x26, 0xD9, 0xF2), 1.0);
    private static readonly Pen CornerPen = FrozenPen(Frozen(0xB0, 0xFF, 0xD9, 0x26), 1.0);
    private static readonly Pen MarqueePen = FrozenPen(SelectedBrush, 1.0);
    private static readonly Pen HandlePen = FrozenPen(Frozen(0xFF, 0x05, 0x07, 0x0A), 1.0);
    private static readonly Pen FocusPen = FrozenPen(HandleBrush, 1.0);
    private static readonly Typeface LabelTypeface = new("Segoe UI");
    private static readonly WarpSettings Untouched = new() { BezierEnabled = false };

    private WarpSettings? _settings;
    private OverlayState? _overlay;
    private WarpEditSession? _session;
    private ImageSource? _picture;
    private double _outputAspect = 16.0 / 9.0;

    public WarpCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Cross;
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
    }

    internal void Attach(WarpSettings settings, OverlayState overlay, WarpEditSession session)
    {
        (_settings, _overlay, _session) = (settings, overlay, session);
        InvalidateVisual();
    }

    /// <summary>투사 중인 실제 그림. 출력이 꺼져 있으면 null.</summary>
    public ImageSource? Picture
    {
        get => _picture;
        set
        {
            if (ReferenceEquals(_picture, value)) return;
            _picture = value;
            InvalidateVisual();
        }
    }

    /// <summary>출력 화면의 가로/세로 비.</summary>
    public double OutputAspect
    {
        get => _outputAspect;
        set
        {
            if (!(value > 0) || !double.IsFinite(value) || value == _outputAspect) return;
            _outputAspect = value;
            InvalidateVisual();
        }
    }

    /// <summary>축소판 안에서 출력 화면이 놓이는 사각형.</summary>
    private Rect ScreenRect()
    {
        double margin = Math.Max(MinimumMargin, Math.Min(ActualWidth, ActualHeight) * MarginRatio);
        double availableWidth = Math.Max(1, ActualWidth - 2 * margin);
        double availableHeight = Math.Max(1, ActualHeight - 2 * margin);
        double width = Math.Min(availableWidth, availableHeight * _outputAspect);
        double height = width / _outputAspect;
        return new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height);
    }

    // ---- 입력 -------------------------------------------------------------

    private Vector2 ToOutput(Point point)
    {
        Rect screen = ScreenRect();
        return new Vector2((float)((point.X - screen.X) / screen.Width), (float)((point.Y - screen.Y) / screen.Height));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_session is null) return;
        Rect screen = ScreenRect();
        CaptureMouse();
        _session.PointerDown(ToOutput(e.GetPosition(this)), new Vector2((float)screen.Width, (float)screen.Height),
            toggle: Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured)
            _session?.PointerMove(ToOutput(e.GetPosition(this)), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        _session?.PointerUp();
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        // 버튼을 떼서 놓은 경우에는 끌기가 이미 끝나 있어 아무 일도 하지 않는다.
        _session?.CancelDrag();
    }

    // ---- 그리기 -----------------------------------------------------------

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(BackgroundBrush, null, new Rect(RenderSize));
        if (_settings is null || _overlay is null || ActualWidth < 40 || ActualHeight < 40) return;

        Rect screen = ScreenRect();
        context.DrawRectangle(ScreenBrush, ScreenPen, screen);
        if (_picture is not null) context.DrawImage(_picture, screen);

        WarpSettings shown = _overlay.Compare ? Untouched : _settings;
        var mapping = new WarpMapping(shown, (float)_outputAspect);
        if (_picture is null) DrawWire(context, mapping, screen);
        if (!_overlay.Compare)
        {
            DrawControlPoints(context, mapping, screen);
            DrawCorners(context, mapping, screen);
        }

        if (_overlay.Marquee is { } marquee)
            context.DrawRectangle(null, MarqueePen, new Rect(
                ToCanvas(marquee.Minimum, screen), ToCanvas(marquee.Maximum, screen)));

        DrawText(context, _overlay.Compare ? "Comparing: warp is off (F5)" : _picture is null ? "Output is off" : "Live",
            new Point(8, 5));
        // 도움말 풍선은 끌어야 할 핸들을 가린다. 아직 아무것도 고르지 않았을 때만 여백에 적어 둔다.
        if (!_overlay.Compare && _overlay is { SelectedCorner: < 0, SelectedControlPoints.IsEmpty: true })
            DrawText(context, "Drag a handle · drag a box to select several · arrow keys to nudge", new Point(8, ActualHeight - 19));
        if (IsKeyboardFocused) context.DrawRectangle(null, FocusPen, new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1));
    }

    /// <summary>표면이 어떻게 휘는지 보여 주는 격자. 바깥 테두리를 진하게, 위쪽 변에는 표시를 단다.</summary>
    private static void DrawWire(DrawingContext context, WarpMapping mapping, Rect screen)
    {
        for (int line = 0; line <= WireDivisions; line++)
        {
            float t = line / (float)WireDivisions;
            Pen pen = line is 0 or WireDivisions ? WireEdgePen : WirePen;
            DrawCurve(context, pen, screen, s => mapping.Project(s, t));
            DrawCurve(context, pen, screen, s => mapping.Project(t, s));
        }

        Point top = ToCanvas(mapping.Project(0.5f, 0.0f), screen);
        Point inside = ToCanvas(mapping.Project(0.5f, 0.06f), screen);
        Vector direction = inside - top;
        if (!(direction.Length > 1)) return;
        direction.Normalize();
        var side = new Vector(-direction.Y, direction.X);
        DrawPolygon(context, WireEdgePen.Brush, top, top + direction * 9 + side * 6, top + direction * 9 - side * 6);
    }

    private static void DrawCurve(DrawingContext context, Pen pen, Rect screen, Func<float, Vector2> curve)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(ToCanvas(curve(0), screen), isFilled: false, isClosed: false);
            for (int i = 1; i <= WireSegments; i++)
                path.LineTo(ToCanvas(curve(i / (float)WireSegments), screen), isStroked: true, isSmoothJoin: true);
        }
        geometry.Freeze();
        context.DrawGeometry(null, pen, geometry);
    }

    private void DrawControlPoints(DrawingContext context, WarpMapping mapping, Rect screen)
    {
        if (!_settings!.BezierEnabled || !_overlay!.ShowControlGrid) return;

        ControlPointGrid grid = _settings.Grid;
        var handles = new Point[grid.Count];
        for (int i = 0; i < handles.Length; i++) handles[i] = ToCanvas(mapping.ControlPointToOutput(i), screen);
        for (int i = 0; i < handles.Length; i++)
        {
            if ((i + 1) % grid.Columns != 0) context.DrawLine(GridPen, handles[i], handles[i + 1]);
            if (i + grid.Columns < handles.Length) context.DrawLine(GridPen, handles[i], handles[i + grid.Columns]);
        }
        for (int i = 0; i < handles.Length; i++)
        {
            Brush brush = _overlay.SelectedControlPoints.Contains(i) ? SelectedBrush : HandleBrush;
            context.DrawEllipse(brush, HandlePen, handles[i], HandleRadius, HandleRadius);
        }
    }

    private void DrawCorners(DrawingContext context, WarpMapping mapping, Rect screen)
    {
        if (!_settings!.CornerPinEnabled) return;
        Point[] corners = _settings.CornerPoints.Select(c => ToCanvas(mapping.CornerToOutput(c), screen)).ToArray();
        for (int i = 0; i < 4; i++) context.DrawLine(CornerPen, corners[i], corners[(i + 1) % 4]);
        for (int i = 0; i < 4; i++)
        {
            var box = new Rect(corners[i] - new Vector(HandleRadius + 1, HandleRadius + 1),
                new Size(2 * HandleRadius + 2, 2 * HandleRadius + 2));
            context.DrawRectangle(_overlay!.SelectedCorner == i ? SelectedBrush : CornerBrush, HandlePen, box);
        }
    }

    private void DrawText(DrawingContext context, string text, Point position)
        => context.DrawText(new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, LabelTypeface, 11.5, TextBrush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip), position);

    private static void DrawPolygon(DrawingContext context, Brush brush, params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(points[0], isFilled: true, isClosed: true);
            path.PolyLineTo(points.Skip(1).ToArray(), isStroked: false, isSmoothJoin: false);
        }
        geometry.Freeze();
        context.DrawGeometry(brush, null, geometry);
    }

    /// <summary>소실선 근처의 점은 끝없이 멀어지므로 WPF 가 다룰 수 있는 범위로 자른다.</summary>
    private static Point ToCanvas(Vector2 output, Rect screen)
    {
        const float Limit = 20.0f;
        float x = float.IsFinite(output.X) ? Math.Clamp(output.X, -Limit, Limit) : 0.0f;
        float y = float.IsFinite(output.Y) ? Math.Clamp(output.Y, -Limit, Limit) : 0.0f;
        return new Point(screen.X + x * screen.Width, screen.Y + y * screen.Height);
    }

    private static Brush Frozen(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
