using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Curvo.Geometry;
using Curvo.Rendering;

namespace Curvo.UI;

/// <summary>컨트롤 패널 중 화면을 변형하는 부분: 미리보기 화면과 [Picture] · [Position] · [Warp] · [Colour] 탭.</summary>
public partial class MainWindow
{
    /// <summary>설정 값을 조작부에 다시 채우는 함수들. 조작부를 연결할 때 하나씩 쌓인다.</summary>
    private readonly List<Action> _refreshers = new();
    private readonly List<ShapeCard> _shapeCards = new();
    private WriteableBitmap? _previewBitmap;

    // ---- 연결 -------------------------------------------------------------

    private void InitializeWarpControls()
    {
        Canvas.Attach(Settings, Overlay, _editor.Session);
        _editor.Session.Changed += SyncUiFromState;
        _engine.PreviewReady += OnPreviewReady;

        PatternCombo.ItemsSource = new[]
        {
            PatternListItem.Create(TestPattern.None, "None"),
            PatternListItem.Create(TestPattern.Grid, "Grid"),
            PatternListItem.Create(TestPattern.Checker, "Checkerboard"),
            PatternListItem.Create(TestPattern.Rings, "Concentric rings"),
            PatternListItem.Create(TestPattern.ColorBars, "Colour bars"),
            PatternListItem.Create(TestPattern.WhiteField, "White field"),
            PatternListItem.Create(TestPattern.BlackField, "Black field"),
        };
        InterpolationCombo.ItemsSource = InterpolationListItem.All;
        int[] sizes = Enumerable.Range(AppConfig.MinGridSize, AppConfig.MaxGridSize - AppConfig.MinGridSize + 1).ToArray();
        GridColumnsCombo.ItemsSource = sizes;
        GridRowsCombo.ItemsSource = sizes;

        BindPicture();
        BindPosition();
        BindWarp();
        BindColor();
        SyncUiFromState();
    }

    private void BindPicture()
    {
        BindCheck(FlipHorizontalToggle, s => s.Picture.FlipHorizontal, (s, on) => s.Picture = s.Picture with { FlipHorizontal = on });
        BindCheck(FlipVerticalToggle, s => s.Picture.FlipVertical, (s, on) => s.Picture = s.Picture with { FlipVertical = on });
        Bind(ZoomSlider, s => s.Picture.Zoom, (s, v) => s.Picture = s.Picture with { Zoom = v });
        Bind(PanXSlider, s => s.Picture.PanX, (s, v) => s.Picture = s.Picture with { PanX = v });
        Bind(PanYSlider, s => s.Picture.PanY, (s, v) => s.Picture = s.Picture with { PanY = v });
        Bind(CropLeftSlider, s => s.Picture.CropLeft, (s, v) => s.Picture = s.Picture with { CropLeft = v });
        Bind(CropRightSlider, s => s.Picture.CropRight, (s, v) => s.Picture = s.Picture with { CropRight = v });
        Bind(CropTopSlider, s => s.Picture.CropTop, (s, v) => s.Picture = s.Picture with { CropTop = v });
        Bind(CropBottomSlider, s => s.Picture.CropBottom, (s, v) => s.Picture = s.Picture with { CropBottom = v });
        Bind(RepeatXSlider, s => s.Picture.RepeatX, (s, v) => s.Picture = s.Picture with { RepeatX = (int)v });
        Bind(RepeatYSlider, s => s.Picture.RepeatY, (s, v) => s.Picture = s.Picture with { RepeatY = (int)v });
        BindCheck(MirrorRepeatsCheck, s => s.Picture.MirrorRepeats, (s, on) => s.Picture = s.Picture with { MirrorRepeats = on });
        Bind(KaleidoscopeSlider, s => s.Picture.Kaleidoscope, (s, v) => s.Picture = s.Picture with { Kaleidoscope = (int)v });
    }

    private void BindPosition()
    {
        Bind(KeystoneXSlider, s => s.Placement.KeystoneX, (s, v) => s.Placement = s.Placement with { KeystoneX = v });
        Bind(KeystoneYSlider, s => s.Placement.KeystoneY, (s, v) => s.Placement = s.Placement with { KeystoneY = v });
        Bind(ScaleXSlider, s => s.Placement.ScaleX, (s, v) => s.Placement = Resize(s.Placement, v, v / s.Placement.ScaleX, width: true));
        Bind(ScaleYSlider, s => s.Placement.ScaleY, (s, v) => s.Placement = Resize(s.Placement, v, v / s.Placement.ScaleY, width: false));
        Bind(OffsetXSlider, s => s.Placement.OffsetX, (s, v) => s.Placement = s.Placement with { OffsetX = v });
        Bind(OffsetYSlider, s => s.Placement.OffsetY, (s, v) => s.Placement = s.Placement with { OffsetY = v });
        Bind(RotationSlider, s => s.Placement.Rotation, (s, v) => s.Placement = s.Placement with { Rotation = v });
        Bind(SkewSlider, s => s.Placement.Skew, (s, v) => s.Placement = s.Placement with { Skew = v });
    }

    /// <summary>한 변을 value 로 바꾸고, [Keep proportions] 가 켜져 있으면 다른 변도 같은 비율로 바꾼다.</summary>
    private ScreenPlacement Resize(ScreenPlacement placement, float value, float ratio, bool width)
    {
        bool locked = LockScaleCheck.IsChecked == true;
        ScreenPlacement resized = width
            ? placement with { ScaleX = value, ScaleY = locked ? placement.ScaleY * ratio : placement.ScaleY }
            : placement with { ScaleY = value, ScaleX = locked ? placement.ScaleX * ratio : placement.ScaleX };
        return resized.Sanitized();
    }

    private void BindWarp()
    {
        BindCheck(BezierCheck, s => s.BezierEnabled, (s, on) => s.BezierEnabled = on);
        BindCheck(CornerPinCheck, s => s.CornerPinEnabled, (s, on) => s.CornerPinEnabled = on);
        Bind(TessellationSlider, s => s.Tessellation, (s, v) => s.Tessellation = (int)v);

        foreach (ShapeDefinition definition in SurfaceShapes.All)
        {
            var add = new Button { Content = definition.Label, ToolTip = definition.Hint, Padding = new Thickness(9, 3, 9, 3) };
            add.Click += (_, _) => EditShapes(shapes => shapes.Add(SurfaceShape.CreateInitial(definition.Kind)));
            AddShapePanel.Children.Add(add);
        }
    }

    private void BindColor()
    {
        BindCheck(ColorEnableCheck, s => s.ColorEnabled, (s, on) => s.ColorEnabled = on);
        BindColor(BrightnessSlider, s => s.Brightness, (s, v) => s.Brightness = v);
        BindColor(ContrastSlider, s => s.Contrast, (s, v) => s.Contrast = v);
        BindColor(GammaSlider, s => s.Gamma, (s, v) => s.Gamma = v);
        BindColor(SaturationSlider, s => s.Saturation, (s, v) => s.Saturation = v);
        BindColor(HueSlider, s => s.Hue, (s, v) => s.Hue = v);
        BindColor(RedSlider, s => s.RedGain, (s, v) => s.RedGain = v);
        BindColor(GreenSlider, s => s.GreenGain, (s, v) => s.GreenGain = v);
        BindColor(BlueSlider, s => s.BlueGain, (s, v) => s.BlueGain = v);

        BindCheck(EdgeBlendCheck, s => s.EdgeBlendEnabled, (s, on) => s.EdgeBlendEnabled = on);
        BindBlend(BlendLeftSlider, s => s.EdgeBlendLeft, (s, v) => s.EdgeBlendLeft = v);
        BindBlend(BlendRightSlider, s => s.EdgeBlendRight, (s, v) => s.EdgeBlendRight = v);
        BindBlend(BlendTopSlider, s => s.EdgeBlendTop, (s, v) => s.EdgeBlendTop = v);
        BindBlend(BlendBottomSlider, s => s.EdgeBlendBottom, (s, v) => s.EdgeBlendBottom = v);
        BindBlend(BlendGammaSlider, s => s.EdgeBlendGamma, (s, v) => s.EdgeBlendGamma = v);
    }

    // 꺼진 채로 값만 바꾸면 아무 일도 일어나지 않아 고장처럼 보인다. 값을 만지면 기능도 켠다.
    private void BindColor(ParameterSlider slider, Func<WarpSettings, double> read, Action<WarpSettings, float> write)
        => Bind(slider, read, (s, v) => { write(s, v); s.ColorEnabled = true; });

    private void BindBlend(ParameterSlider slider, Func<WarpSettings, double> read, Action<WarpSettings, float> write)
        => Bind(slider, read, (s, v) => { write(s, v); s.EdgeBlendEnabled = true; });

    private void Bind(ParameterSlider slider, Func<WarpSettings, double> read, Action<WarpSettings, float> write)
    {
        _refreshers.Add(() => slider.Value = read(Settings));
        slider.ValueChanged += (_, _) => EditContinuously(slider.Name, s => write(s, (float)slider.Value));
    }

    private void BindCheck(ToggleButton toggle, Func<WarpSettings, bool> read, Action<WarpSettings, bool> write)
    {
        _refreshers.Add(() => toggle.IsChecked = read(Settings));
        // Click 은 사용자가 눌렀을 때만 오므로 코드에서 값을 채울 때 되돌아 들어오지 않는다.
        toggle.Click += (_, _) => Edit(s => write(s, toggle.IsChecked == true));
    }

    /// <summary>한 번에 끝나는 변경. 실행 취소 한 단계가 된다.</summary>
    private void Edit(Action<WarpSettings> change)
    {
        _engine.History.Push(Settings);
        _engine.EditSettings(change);
        SyncUiFromState();
    }

    /// <summary>슬라이더처럼 이어지는 변경. 같은 key 로 잇달아 오면 실행 취소 한 단계로 묶인다.</summary>
    private void EditContinuously(string key, Action<WarpSettings> change)
    {
        _engine.History.PushCoalesced(Settings, key);
        _engine.EditSettings(change);
        SyncUiFromState();
    }

    // ---- 상태 → 화면 ------------------------------------------------------

    private void SyncUiFromState()
    {
        bool previous = _suppressSync;
        _suppressSync = true;
        try
        {
            foreach (Action refresh in _refreshers) refresh();

            FitStretchToggle.IsChecked = Settings.Picture.Fit == PictureFit.Stretch;
            FitFitToggle.IsChecked = Settings.Picture.Fit == PictureFit.Fit;
            FitFillToggle.IsChecked = Settings.Picture.Fit == PictureFit.Fill;

            InterpolationCombo.SelectedIndex = (int)Settings.Grid.Interpolation;
            GridColumnsCombo.SelectedItem = Settings.Grid.Columns;
            GridRowsCombo.SelectedItem = Settings.Grid.Rows;
            SyncShapeCards();

            EditModeToggle.IsChecked = Overlay.EditMode;
            CompareToggle.IsChecked = Overlay.Compare;
            ControlGridCheck.IsChecked = Overlay.ShowControlGrid;
            // 안내선은 편집 모드에서만 보인다. 보이지 않는데 켜진 것으로 표시하지 않는다.
            ReferenceGridCheck.IsChecked = Overlay is { EditMode: true, ShowReferenceGrid: true };
            DiagonalCheck.IsChecked = Overlay is { EditMode: true, ShowDiagonals: true };
            MirrorHorizontalCheck.IsChecked = Overlay.MirrorHorizontally;
            MirrorVerticalCheck.IsChecked = Overlay.MirrorVertically;
            PatternCombo.SelectedIndex = (int)Overlay.Pattern;

            UndoButton.IsEnabled = _engine.History.CanUndo;
            RedoButton.IsEnabled = _engine.History.CanRedo;
        }
        finally
        {
            _suppressSync = previous;
        }
        Canvas.InvalidateVisual();
    }

    // ---- 도구 막대 --------------------------------------------------------

    private void OnEditModeClick(object sender, RoutedEventArgs e) => _editor.Session.ToggleEditMode();

    private void OnCompareClick(object sender, RoutedEventArgs e) => _editor.Session.ToggleCompare();

    private void OnReferenceGridClick(object sender, RoutedEventArgs e) => _editor.Session.ToggleReferenceGrid();

    private void OnDiagonalsClick(object sender, RoutedEventArgs e) => _editor.Session.ToggleDiagonals();

    private void OnUndoClick(object sender, RoutedEventArgs e) => _editor.Session.Undo();

    private void OnRedoClick(object sender, RoutedEventArgs e) => _editor.Session.Redo();

    private void OnResetClick(object sender, RoutedEventArgs e) => _editor.Session.ResetGeometry();

    private void OnOverlayToggleChanged(object sender, RoutedEventArgs e)
    {
        Overlay.ShowControlGrid = ControlGridCheck.IsChecked == true;
        Overlay.MirrorHorizontally = MirrorHorizontalCheck.IsChecked == true;
        Overlay.MirrorVertically = MirrorVerticalCheck.IsChecked == true;
        if (!Overlay.ShowControlGrid) Overlay.ClearSelection();
        _engine.RequestRender();
        SyncUiFromState();
    }

    private void OnPatternChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSync || PatternCombo.SelectedItem is not PatternListItem item) return;
        Overlay.Pattern = item.Pattern;
        _engine.RequestRender();
    }

    /// <summary>
    /// 투사 화면에서 쓰는 단축키를 패널에서도 받는다. 모니터가 하나뿐이거나 출력이 꺼져 있으면
    /// 출력 창에 포커스를 줄 수 없다.
    /// </summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;

        int virtualKey = KeyInterop.VirtualKeyFromKey(e.Key);
        // Tab 은 가로채지 않는다. 키보드만 쓰는 사람이 미리보기에서 빠져나갈 수 없게 된다.
        bool onCanvas = Canvas.IsKeyboardFocused && e.Key != Key.Tab;
        e.Handled = _editor.HandleCommandKey(virtualKey, e.IsRepeat) || (onCanvas && _editor.HandleEditKey(virtualKey));
    }

    // ---- 내용 배치 · 화면 배치 · 색상 --------------------------------------

    private void OnFitClick(object sender, RoutedEventArgs e)
    {
        PictureFit fit = ReferenceEquals(sender, FitFitToggle) ? PictureFit.Fit
            : ReferenceEquals(sender, FitFillToggle) ? PictureFit.Fill
            : PictureFit.Stretch;
        // 이미 켜진 것을 다시 눌러 꺼진 모양이 되지 않도록, 값이 그대로여도 표시는 맞춘다.
        if (fit == Settings.Picture.Fit) SyncUiFromState();
        else Edit(s => s.Picture = s.Picture with { Fit = fit });
    }

    private void OnTurnLeftClick(object sender, RoutedEventArgs e) => Turn(3);

    private void OnTurnRightClick(object sender, RoutedEventArgs e) => Turn(1);

    private void Turn(int quarters) => Edit(s =>
    {
        // 뒤집기는 회전한 뒤에 하므로, 한 방향으로만 뒤집혀 있으면 도는 방향이 거꾸로 보인다.
        PictureFraming picture = s.Picture;
        if (picture.FlipHorizontal != picture.FlipVertical) quarters = 4 - quarters;
        s.Picture = picture with { QuarterTurns = (picture.QuarterTurns + quarters) % 4 };
    });

    private void OnResetPictureClick(object sender, RoutedEventArgs e) => Edit(s => s.Picture = PictureFraming.Default);

    private void OnResetPositionClick(object sender, RoutedEventArgs e) => Edit(s => s.Placement = ScreenPlacement.Default);

    private void OnResetColorClick(object sender, RoutedEventArgs e) => Edit(s =>
    {
        s.Brightness = AppConfig.DefaultBrightness;
        s.Contrast = AppConfig.DefaultContrast;
        s.Gamma = AppConfig.DefaultGamma;
        s.Saturation = s.RedGain = s.GreenGain = s.BlueGain = 1.0f;
        s.Hue = 0.0f;
    });

    // ---- 제어점 격자 ------------------------------------------------------

    private void OnInterpolationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSync || InterpolationCombo.SelectedItem is not InterpolationListItem item) return;
        Edit(s => s.Grid.ChangeInterpolation(item.Interpolation));
    }

    private void OnGridSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSync || GridColumnsCombo.SelectedItem is not int columns || GridRowsCombo.SelectedItem is not int rows)
            return;
        // 점의 번호가 달라지므로 선택도 함께 지운다.
        _editor.Session.Apply(s => s.Grid.Resize(columns, rows));
    }

    // ---- 표면 모양 --------------------------------------------------------

    /// <summary>모양 하나의 설정 카드. 값만 바뀔 때는 다시 만들지 않고 채워 넣는다(끌던 슬라이더가 사라지지 않게).</summary>
    private sealed record ShapeCard(SurfaceShapeKind Kind, FrameworkElement Element, CheckBox Enabled, ParameterSlider[] Sliders);

    private void EditShapes(Action<List<SurfaceShape>> change) => Edit(s =>
    {
        var shapes = s.Shapes.ToList();
        change(shapes);
        s.Shapes = shapes.ToArray();
    });

    private void SyncShapeCards()
    {
        IReadOnlyList<SurfaceShape> shapes = Settings.Shapes;
        if (!shapes.Select(s => s.Kind).SequenceEqual(_shapeCards.Select(c => c.Kind)))
        {
            _shapeCards.Clear();
            ShapeList.Children.Clear();
            for (int i = 0; i < shapes.Count; i++)
            {
                ShapeCard card = CreateShapeCard(shapes[i].Definition, i, shapes.Count);
                _shapeCards.Add(card);
                ShapeList.Children.Add(card.Element);
            }
        }

        for (int i = 0; i < shapes.Count; i++)
        {
            _shapeCards[i].Enabled.IsChecked = shapes[i].Enabled;
            for (int j = 0; j < _shapeCards[i].Sliders.Length; j++) _shapeCards[i].Sliders[j].Value = shapes[i][j];
        }

        bool full = shapes.Count >= AppConfig.MaxShapes;
        AddShapePanel.IsEnabled = !full;
        ShapeLimitText.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
    }

    private ShapeCard CreateShapeCard(ShapeDefinition definition, int index, int count)
    {
        var enabled = new CheckBox { Content = definition.Label, FontWeight = FontWeights.SemiBold };
        enabled.Click += (_, _) => EditShapes(shapes => shapes[index] = shapes[index].WithEnabled(enabled.IsChecked == true));

        var header = new DockPanel { LastChildFill = true };
        // 오른쪽부터 붙으므로 삭제, 아래로, 위로 순서로 넣는다.
        AddIcon("✕", "Remove", true, shapes => shapes.RemoveAt(index));
        AddIcon("▼", "Move down", index < count - 1, shapes => (shapes[index], shapes[index + 1]) = (shapes[index + 1], shapes[index]));
        AddIcon("▲", "Move up", index > 0, shapes => (shapes[index], shapes[index - 1]) = (shapes[index - 1], shapes[index]));
        header.Children.Add(enabled);

        void AddIcon(string glyph, string name, bool usable, Action<List<SurfaceShape>> change)
        {
            var button = new Button
            {
                Content = glyph, ToolTip = name, IsEnabled = usable, Style = (Style)FindResource("IconButton"),
            };
            AutomationProperties.SetName(button, $"{name}: {definition.Label}");
            button.Click += (_, _) => EditShapes(change);
            DockPanel.SetDock(button, Dock.Right);
            header.Children.Add(button);
        }

        var panel = new StackPanel();
        panel.Children.Add(header);
        panel.Children.Add(new TextBlock
        {
            Text = definition.Hint, Style = (Style)FindResource("Hint"), Margin = new Thickness(0, 0, 0, 4),
        });

        var sliders = new ParameterSlider[definition.Parameters.Length];
        for (int j = 0; j < sliders.Length; j++)
        {
            int parameterIndex = j;
            ShapeParameter parameter = definition.Parameters[j];
            ParameterSlider slider = sliders[j] = new ParameterSlider
            {
                Label = parameter.Label,
                Minimum = parameter.Minimum,
                Maximum = parameter.Maximum,
                DefaultValue = parameter.Default,
                DisplayScale = parameter.DisplayScale,
                Suffix = parameter.Suffix,
                Decimals = parameter.Decimals,
            };
            slider.ValueChanged += (_, _) => EditContinuously($"shape {index} {parameter.Key}", s =>
            {
                SurfaceShape[] shapes = s.Shapes.ToArray();
                shapes[index] = shapes[index].WithValue(parameterIndex, (float)slider.Value);
                s.Shapes = shapes;
            });
            panel.Children.Add(slider);
        }

        var card = new Border
        {
            BorderBrush = (Brush)FindResource("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Background = (Brush)FindResource("CardAlt"),
            Padding = new Thickness(10, 6, 10, 8),
            Margin = new Thickness(0, 4, 0, 4),
            Child = panel,
        };
        return new ShapeCard(definition.Kind, card, enabled, sliders);
    }

    // ---- 미리보기 ---------------------------------------------------------

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdatePreviewState();

    /// <summary>출력이 켜져 있고 패널이 보일 때만 실제 그림을 받아 온다.</summary>
    private void UpdatePreviewState()
    {
        bool wanted = _engine.IsOutputActive && WindowState != WindowState.Minimized;
        _engine.PreviewEnabled = wanted;
        if (!_engine.IsOutputActive) Canvas.Picture = _previewBitmap = null;
    }

    private void UpdateOutputAspect()
    {
        if (_engine.Window is { Width: > 0, Height: > 0 } window) Canvas.OutputAspect = window.Width / (double)window.Height;
        else if (SelectedOutputMonitor() is { Width: > 0, Height: > 0 } monitor) Canvas.OutputAspect = monitor.Width / (double)monitor.Height;
    }

    private void OnPreviewReady(byte[] pixels, int width, int height)
    {
        if (_previewBitmap is null || _previewBitmap.PixelWidth != width || _previewBitmap.PixelHeight != height)
        {
            _previewBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            UpdateOutputAspect();
        }
        _previewBitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        Canvas.Picture = _previewBitmap;
    }
}
