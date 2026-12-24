using System.Numerics;
using Curvo.Interop;
using Curvo.Rendering;

namespace Curvo.UI;

/// <summary>
/// 투사 화면(출력 창)의 마우스와, 출력 창 · 컨트롤 패널이 함께 쓰는 단축키를 편집 동작에 연결한다.
/// </summary>
internal sealed class OverlayEditor
{
    private const int VirtualKeyA = 0x41;
    private const int VirtualKeyO = 0x4F;
    private const int VirtualKeyR = 0x52;
    private const int VirtualKeyS = 0x53;
    private const int VirtualKeyY = 0x59;
    private const int VirtualKeyZ = 0x5A;

    private readonly ProjectionEngine _engine;
    private OutputWindow? _window;

    public OverlayEditor(ProjectionEngine engine, WarpEditSession session)
    {
        _engine = engine;
        Session = session;
    }

    public WarpEditSession Session { get; }

    public event Action? SavePresetRequested;

    public event Action? OpenPresetRequested;

    public void Attach(OutputWindow window)
    {
        Detach();
        _window = window;
        window.MouseDown += OnMouseDown;
        window.MouseMove += OnMouseMove;
        window.MouseUp += OnMouseUp;
        window.KeyDown += OnKeyDown;
        window.MouseCaptureLost += Session.CancelDrag;
    }

    public void Detach()
    {
        if (_window is null) return;
        _window.MouseDown -= OnMouseDown;
        _window.MouseMove -= OnMouseMove;
        _window.MouseUp -= OnMouseUp;
        _window.KeyDown -= OnKeyDown;
        _window.MouseCaptureLost -= Session.CancelDrag;
        _window = null;
        Session.CancelDrag();
    }

    /// <summary>방향키 한 번의 거리를 재는 출력 크기. 출력이 꺼져 있으면 흔한 해상도로 본다.</summary>
    public Vector2 OutputPixels => _window is { Width: > 0, Height: > 0 } window
        ? new Vector2(window.Width, window.Height)
        : new Vector2(1920, 1080);

    private void OnMouseDown(Vector2 point, OutputMouseButton button)
    {
        if (!_engine.Overlay.EditMode || _window is null || button != OutputMouseButton.Left) return;
        Session.PointerDown(point, OutputPixels, toggle: Win32.IsControlDown());
    }

    private void OnMouseMove(Vector2 point) => Session.PointerMove(point, constrainAxis: Win32.IsShiftDown());

    private void OnMouseUp(Vector2 point, OutputMouseButton button)
    {
        if (button == OutputMouseButton.Left) Session.PointerUp();
    }

    private void OnKeyDown(int virtualKey, bool isRepeat)
    {
        if (HandleCommandKey(virtualKey, isRepeat) || HandleEditKey(virtualKey)) return;

        switch (virtualKey)
        {
            case Win32.VK_ESCAPE when !isRepeat: _window?.ToggleFullscreen(); return;
            case Win32.VK_SPACE when !isRepeat: _engine.ToggleMediaPlayback(); return;
            case Win32.VK_PRIOR: _engine.PreviousSlide(); return;
            case Win32.VK_NEXT: _engine.NextSlide(); return;
        }
    }

    /// <summary>어느 창에 포커스가 있든 쓸 수 있는 단축키(기능 키, Ctrl 조합). 처리했으면 true.</summary>
    public bool HandleCommandKey(int virtualKey, bool isRepeat)
    {
        if (Win32.IsControlDown())
        {
            switch (virtualKey)
            {
                case VirtualKeyZ: Session.Undo(); return true;
                case VirtualKeyY: Session.Redo(); return true;
                case VirtualKeyR: if (!isRepeat) Session.ResetGeometry(); return true;
                case VirtualKeyS: if (!isRepeat) SavePresetRequested?.Invoke(); return true;
                case VirtualKeyO: if (!isRepeat) OpenPresetRequested?.Invoke(); return true;
            }
            return false;
        }

        // 토글은 키를 누르고 있는 동안 깜빡이지 않도록 처음 한 번만 받는다.
        Action? toggle = virtualKey switch
        {
            Win32.VK_F1 => Session.ToggleEditMode,
            Win32.VK_F2 => Session.NextPattern,
            Win32.VK_F3 => Session.ToggleReferenceGrid,
            Win32.VK_F4 => Session.ToggleDiagonals,
            Win32.VK_F5 => Session.ToggleCompare,
            _ => null,
        };
        if (toggle is null) return false;
        if (!isRepeat) toggle();
        return true;
    }

    /// <summary>핸들을 고르고 옮기는 키. 투사 화면이나 미리보기에 포커스가 있을 때만 쓴다.</summary>
    public bool HandleEditKey(int virtualKey)
    {
        bool shift = Win32.IsShiftDown();
        float step = shift ? AppConfig.NudgePixelsFast : AppConfig.NudgePixels;
        switch (virtualKey)
        {
            case Win32.VK_LEFT: return Session.Nudge(new Vector2(-step, 0), OutputPixels);
            case Win32.VK_RIGHT: return Session.Nudge(new Vector2(step, 0), OutputPixels);
            case Win32.VK_UP: return Session.Nudge(new Vector2(0, -step), OutputPixels);
            case Win32.VK_DOWN: return Session.Nudge(new Vector2(0, step), OutputPixels);
            case Win32.VK_TAB: Session.SelectNext(shift ? -1 : 1); return true;
            case Win32.VK_DELETE: return Session.ResetSelection();
            case VirtualKeyA when Win32.IsControlDown(): Session.SelectAll(); return true;
        }
        return false;
    }
}
