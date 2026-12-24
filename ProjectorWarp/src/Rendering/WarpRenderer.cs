using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.Graphics;
using Curvo.Geometry;

namespace Curvo.Rendering;

/// <summary>워핑 셰이더 상수 버퍼 레이아웃(warp.hlsl 의 WarpConstants 와 일치해야 한다).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WarpConstants
{
    public Vector4 ColorParams;
    public Vector4 ColorParams2;
    public Vector4 ColorGain;
    public Vector4 EdgeBlendWidth;
    public Vector4 EdgeBlendParams;
    public Vector4 PatternParams;
    public Vector4 SourceParams;
    public Vector4 SourceTexel;
    public Vector4 PictureRowU;
    public Vector4 PictureRowV;
    public Vector4 CropRect;
    public Vector4 RepeatParams;

    public const int SizeInBytes = 16 * 12;
}

/// <summary>
/// 소스 텍스처를 워핑 메시에 그려 출력 창 스왑체인으로 내보낸다.
/// 투사 경로는 GPU 에서 끝나며 CPU 로 픽셀을 내리지 않는다. 예외는 컨트롤 패널에 보여 줄
/// 작은 미리보기뿐이고, 그것도 GPU 가 다 그린 뒤에만 읽어 렌더 스레드를 세우지 않는다.
/// </summary>
internal sealed class WarpRenderer : IDisposable
{
    private const string WarpShaderFile = "warp.hlsl";
    private const string OverlayShaderFile = "overlay.hlsl";
    private const string VertexEntryPoint = "VSMain";
    private const string PixelEntryPoint = "PSMain";

    /// <summary>SRV 캐시 상한. 프레임 풀 재생성 시 오래된 항목을 정리한다.</summary>
    private const int MaxCachedSourceViews = 8;

    private static readonly Color4 ClearColor = new(0.0f, 0.0f, 0.0f, 1.0f);

    // 오버레이 색상
    private static readonly Vector4 ControlGridColor = new(0.15f, 0.85f, 1.0f, 0.75f);
    private static readonly Vector4 ReferenceGridColor = new(1.0f, 1.0f, 1.0f, 0.25f);
    private static readonly Vector4 DiagonalColor = new(1.0f, 0.85f, 0.2f, 0.6f);
    private static readonly Vector4 HandleColor = new(0.15f, 0.85f, 1.0f, 0.95f);
    private static readonly Vector4 SelectedHandleColor = new(1.0f, 0.35f, 0.2f, 1.0f);
    private static readonly Vector4 CornerHandleColor = new(0.4f, 1.0f, 0.4f, 0.95f);

    private readonly GraphicsDevice _graphics;
    private readonly OverlayBuilder _overlayBuilder = new();
    private readonly Dictionary<IntPtr, ID3D11ShaderResourceView> _sourceViews = new();

    private ID3D11VertexShader _warpVertexShader = null!;
    private ID3D11PixelShader _warpPixelShader = null!;
    private ID3D11InputLayout _warpInputLayout = null!;
    private ID3D11VertexShader _overlayVertexShader = null!;
    private ID3D11PixelShader _overlayPixelShader = null!;
    private ID3D11InputLayout _overlayInputLayout = null!;

    private ID3D11Buffer _constantBuffer = null!;
    private ID3D11SamplerState _sampler = null!;
    private ID3D11BlendState _opaqueBlend = null!;
    private ID3D11BlendState _alphaBlend = null!;
    private ID3D11RasterizerState _rasterizer = null!;

    private ID3D11Buffer? _warpVertexBuffer;
    private ID3D11Buffer? _warpIndexBuffer;
    private ID3D11Buffer? _overlayVertexBuffer;
    private int _overlayVertexCapacity;
    private int _meshTessellation = -1;
    private int _indexCount;
    private WarpVertex[] _meshVertices = Array.Empty<WarpVertex>();
    private bool _meshDirty = true;
    private float _meshAspect;
    private WarpSettings? _meshSettings;

    /// <summary>비교 보기([Compare])에서 쓰는, 아무 변형도 없는 설정.</summary>
    private static readonly WarpSettings Untouched = new() { BezierEnabled = false };

    private ID3D11Texture2D? _previewTarget;
    private ID3D11RenderTargetView? _previewView;
    private ID3D11Texture2D? _previewStaging;
    private int _previewWidth;
    private int _previewHeight;

    private ID3D11ShaderResourceView? _currentSourceView;
    private Vector2 _sourceUvScale = Vector2.One;
    private Vector2 _sourceTexel;
    private float _sourceAspect = 1.0f;
    private bool _disposed;

    public WarpRenderer(GraphicsDevice graphics)
    {
        _graphics = graphics;
        CreateShaders();
        CreateStates();
    }

    /// <summary>제어점/설정이 바뀌어 메시를 다시 만들어야 함을 표시한다.</summary>
    public void InvalidateMesh() => _meshDirty = true;

    private void CreateShaders()
    {
        ID3D11Device device = _graphics.Device;

        ReadOnlyMemory<byte> warpVertexCode = ShaderLoader.CompileVertexShader(WarpShaderFile, VertexEntryPoint);
        ReadOnlyMemory<byte> warpPixelCode = ShaderLoader.CompilePixelShader(WarpShaderFile, PixelEntryPoint);
        _warpVertexShader = device.CreateVertexShader(warpVertexCode.Span);
        _warpPixelShader = device.CreatePixelShader(warpPixelCode.Span);
        _warpInputLayout = device.CreateInputLayout(new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 12, 0),
        }, warpVertexCode.Span);

        ReadOnlyMemory<byte> overlayVertexCode = ShaderLoader.CompileVertexShader(OverlayShaderFile, VertexEntryPoint);
        ReadOnlyMemory<byte> overlayPixelCode = ShaderLoader.CompilePixelShader(OverlayShaderFile, PixelEntryPoint);
        _overlayVertexShader = device.CreateVertexShader(overlayVertexCode.Span);
        _overlayPixelShader = device.CreatePixelShader(overlayPixelCode.Span);
        _overlayInputLayout = device.CreateInputLayout(new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0),
            new InputElementDescription("COLOR", 0, Format.R32G32B32A32_Float, 8, 0),
        }, overlayVertexCode.Span);
    }

    private void CreateStates()
    {
        ID3D11Device device = _graphics.Device;

        _constantBuffer = device.CreateBuffer(new BufferDescription(
            WarpConstants.SizeInBytes, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

        _sampler = device.CreateSamplerState(SamplerDescription.LinearClamp);
        _opaqueBlend = device.CreateBlendState(BlendDescription.Opaque);
        _alphaBlend = device.CreateBlendState(BlendDescription.NonPremultiplied);
        _rasterizer = device.CreateRasterizerState(RasterizerDescription.CullNone);
    }

    /// <summary>새 캡처 프레임을 셰이더 리소스로 등록한다(GPU 복사 없음).</summary>
    public void SetSourceTexture(ID3D11Texture2D texture, SizeInt32 contentSize)
    {
        IntPtr key = texture.NativePointer;
        if (!_sourceViews.TryGetValue(key, out ID3D11ShaderResourceView? view))
        {
            if (_sourceViews.Count >= MaxCachedSourceViews) ClearSourceViews();
            view = _graphics.Device.CreateShaderResourceView(texture);
            _sourceViews[key] = view;
        }

        Texture2DDescription description = texture.Description;
        float scaleX = description.Width > 0 ? contentSize.Width / (float)description.Width : 1.0f;
        float scaleY = description.Height > 0 ? contentSize.Height / (float)description.Height : 1.0f;

        _currentSourceView = view;
        // 캡처 창이 막 커지면 콘텐츠가 텍스처보다 클 수 있다. 텍스처 밖을 가리키지 않게 자른다.
        _sourceUvScale = new Vector2(MathF.Min(scaleX, 1.0f), MathF.Min(scaleY, 1.0f));
        _sourceTexel = new Vector2(0.5f / Math.Max(1u, description.Width), 0.5f / Math.Max(1u, description.Height));
        _sourceAspect = contentSize.Width > 0 && contentSize.Height > 0
            ? contentSize.Width / (float)contentSize.Height
            : 1.0f;
    }

    public void ClearSource()
    {
        _currentSourceView = null;
        ClearSourceViews();
    }

    private void ClearSourceViews()
    {
        foreach (ID3D11ShaderResourceView view in _sourceViews.Values) view.Dispose();
        _sourceViews.Clear();
        _currentSourceView = null;
    }

    /// <summary>
    /// 한 프레임을 그린다. 호출자는 GraphicsDevice.RenderLock 을 잡고 있어야 한다.
    /// <para>
    /// Present 는 하지 않는다. vsync Present 는 최대 한 프레임(약 16ms) 동안 블록되므로
    /// 렌더 락을 쥔 채로 하면 캡처 콜백과 UI 의 설정 변경이 그만큼 함께 멈춘다.
    /// 호출자가 락을 놓은 뒤 <see cref="OutputWindow.Present"/> 를 부른다.
    /// </para>
    /// </summary>
    public void Render(OutputWindow window, WarpSettings settings, OverlayState overlay)
    {
        ID3D11RenderTargetView? renderTarget = window.RenderTargetView;
        if (renderTarget is null || window.Width <= 0 || window.Height <= 0) return;

        ID3D11DeviceContext context = _graphics.Context;
        DrawScene(context, renderTarget, window.Width, window.Height, window.Width / (float)window.Height, settings, overlay);

        // 비교 보기에서는 핸들이 가리킬 곡면이 없으므로 그리지 않는다.
        if (overlay.EditMode && !overlay.Compare)
            DrawOverlay(context, settings, overlay, window);

        RenderCount++;
    }

    private void DrawScene(ID3D11DeviceContext context, ID3D11RenderTargetView target, int width, int height,
        float aspect, WarpSettings settings, OverlayState overlay)
    {
        context.OMSetRenderTargets(target);
        context.RSSetViewport(0, 0, width, height);
        context.ClearRenderTargetView(target, ClearColor);

        // 소스가 없어도 풀필드 테스트 패턴은 그려야 정렬 작업이 가능하다.
        if (_currentSourceView is null && CurrentPattern == TestPattern.None) return;

        WarpSettings geometry = overlay.Compare ? Untouched : settings;
        EnsureMesh(geometry, aspect);
        if (_warpVertexBuffer is null || _warpIndexBuffer is null) return;

        UpdateConstants(context, settings, overlay.Compare ? PictureFraming.Default : settings.Picture, aspect);

        context.IASetInputLayout(_warpInputLayout);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.IASetVertexBuffer(0, _warpVertexBuffer, WarpVertex.SizeInBytes);
        context.IASetIndexBuffer(_warpIndexBuffer, Format.R16_UInt, 0);
        context.VSSetShader(_warpVertexShader);
        context.PSSetShader(_warpPixelShader);
        context.PSSetConstantBuffer(0, _constantBuffer);
        context.PSSetSampler(0, _sampler);
        context.PSSetShaderResource(0, _currentSourceView!);
        context.OMSetBlendState(_opaqueBlend);
        context.RSSetState(_rasterizer);
        context.DrawIndexed((uint)_indexCount, 0, 0);

        // 다음 패스에서 리소스 바인딩 충돌이 나지 않도록 해제한다.
        context.PSSetShaderResource(0, null!);
    }

    // ---- 컨트롤 패널 미리보기 ----------------------------------------------

    /// <summary>
    /// 출력과 같은 그림(핸들 제외)을 작은 텍스처에 그리고 CPU 로 복사하도록 GPU 에 맡긴다.
    /// 결과는 나중에 <see cref="TryReadPreview"/> 로 받는다. 호출자는 렌더 락을 잡고 있어야 한다.
    /// </summary>
    public void BeginPreview(float aspect, WarpSettings settings, OverlayState overlay)
    {
        int width = aspect >= 1.0f ? AppConfig.PreviewLongSide : (int)MathF.Round(AppConfig.PreviewLongSide * aspect);
        int height = aspect >= 1.0f ? (int)MathF.Round(AppConfig.PreviewLongSide / aspect) : AppConfig.PreviewLongSide;
        EnsurePreviewTargets(Math.Max(1, width), Math.Max(1, height));

        ID3D11DeviceContext context = _graphics.Context;
        DrawScene(context, _previewView!, _previewWidth, _previewHeight, aspect, settings, overlay);
        context.CopyResource(_previewStaging!, _previewTarget!);
        // Present 가 뒤따르지 않으므로 직접 밀어 넣어야 GPU 가 바로 시작한다.
        context.Flush();
    }

    /// <summary>GPU 가 미리보기를 다 그렸으면 BGRA 픽셀을 buffer 에 옮긴다. 아직이면 기다리지 않고 false.</summary>
    public bool TryReadPreview(ref byte[] buffer, out int width, out int height)
    {
        (width, height) = (_previewWidth, _previewHeight);
        if (_previewStaging is null) return false;

        ID3D11DeviceContext context = _graphics.Context;
        if (context.Map(_previewStaging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait,
                out MappedSubresource mapped).Failure)
            return false;
        try
        {
            int rowBytes = width * 4;
            if (buffer.Length != rowBytes * height) buffer = new byte[rowBytes * height];
            for (int row = 0; row < height; row++)
                Marshal.Copy(mapped.DataPointer + (nint)(row * mapped.RowPitch), buffer, row * rowBytes, rowBytes);
        }
        finally
        {
            context.Unmap(_previewStaging, 0);
        }
        return true;
    }

    private void EnsurePreviewTargets(int width, int height)
    {
        if (_previewTarget is not null && _previewWidth == width && _previewHeight == height) return;

        DisposePreviewTargets();
        var description = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget,
        };
        _previewTarget = _graphics.Device.CreateTexture2D(description);
        _previewView = _graphics.Device.CreateRenderTargetView(_previewTarget);

        description.Usage = ResourceUsage.Staging;
        description.BindFlags = BindFlags.None;
        description.CPUAccessFlags = CpuAccessFlags.Read;
        _previewStaging = _graphics.Device.CreateTexture2D(description);
        (_previewWidth, _previewHeight) = (width, height);
    }

    private void DisposePreviewTargets()
    {
        _previewView?.Dispose();
        _previewTarget?.Dispose();
        _previewStaging?.Dispose();
        _previewView = null;
        _previewTarget = null;
        _previewStaging = null;
    }

    private void DrawOverlay(ID3D11DeviceContext context, WarpSettings settings, OverlayState overlay, OutputWindow window)
    {
        _overlayBuilder.Begin(window.Width, window.Height);
        BuildOverlayGeometry(settings, overlay, window.Width / (float)window.Height);
        DrawOverlayBuffer(context, _alphaBlend);
    }

    private void BuildOverlayGeometry(WarpSettings settings, OverlayState overlay, float aspect)
    {
        float lineWidth = AppConfig.OverlayLineWidthPixels;
        // 호모그래피는 8x8 가우스 소거로 만들어지므로 점마다 다시 만들지 않고 한 번만 만들어 재사용한다.
        var mapping = new WarpMapping(settings, aspect);

        if (overlay.ShowReferenceGrid)
        {
            int divisions = AppConfig.ReferenceGridDivisions;
            for (int i = 0; i <= divisions; i++)
            {
                float t = i / (float)divisions;
                _overlayBuilder.AddLine(new Vector2(t, 0), new Vector2(t, 1), ReferenceGridColor, lineWidth);
                _overlayBuilder.AddLine(new Vector2(0, t), new Vector2(1, t), ReferenceGridColor, lineWidth);
            }
        }

        if (overlay.ShowDiagonals)
        {
            _overlayBuilder.AddLine(new Vector2(0, 0), new Vector2(1, 1), DiagonalColor, lineWidth);
            _overlayBuilder.AddLine(new Vector2(1, 0), new Vector2(0, 1), DiagonalColor, lineWidth);
        }

        if (settings.CornerPinEnabled)
        {
            Vector2[] corners = settings.CornerPoints;
            for (int i = 0; i < corners.Length; i++)
            {
                Vector2 current = mapping.CornerToOutput(corners[i]);
                Vector2 next = mapping.CornerToOutput(corners[(i + 1) % corners.Length]);
                _overlayBuilder.AddLine(current, next, CornerHandleColor, lineWidth);
                _overlayBuilder.AddHandle(current,
                    overlay.SelectedCorner == i ? SelectedHandleColor : CornerHandleColor,
                    AppConfig.HandleRadiusPixels * 1.1f);
            }
        }

        if (settings.BezierEnabled && overlay.ShowControlGrid)
        {
            ControlPointGrid grid = settings.Grid;
            var handles = new Vector2[grid.Count];
            for (int i = 0; i < handles.Length; i++) handles[i] = mapping.ControlPointToOutput(i);

            for (int i = 0; i < handles.Length; i++)
            {
                if ((i + 1) % grid.Columns != 0)
                    _overlayBuilder.AddLine(handles[i], handles[i + 1], ControlGridColor, lineWidth);
                if (i + grid.Columns < handles.Length)
                    _overlayBuilder.AddLine(handles[i], handles[i + grid.Columns], ControlGridColor, lineWidth);
            }

            IReadOnlySet<int> selection = overlay.SelectedControlPoints;
            for (int i = 0; i < handles.Length; i++)
            {
                _overlayBuilder.AddHandle(handles[i],
                    selection.Contains(i) ? SelectedHandleColor : HandleColor, AppConfig.HandleRadiusPixels);
            }
        }

        if (overlay.Marquee is { } marquee)
        {
            Vector2 topRight = new(marquee.Maximum.X, marquee.Minimum.Y);
            Vector2 bottomLeft = new(marquee.Minimum.X, marquee.Maximum.Y);
            _overlayBuilder.AddLine(marquee.Minimum, topRight, SelectedHandleColor, lineWidth);
            _overlayBuilder.AddLine(topRight, marquee.Maximum, SelectedHandleColor, lineWidth);
            _overlayBuilder.AddLine(marquee.Maximum, bottomLeft, SelectedHandleColor, lineWidth);
            _overlayBuilder.AddLine(bottomLeft, marquee.Minimum, SelectedHandleColor, lineWidth);
        }
    }

    private void DrawOverlayBuffer(ID3D11DeviceContext context, ID3D11BlendState blendState)
    {
        int vertexCount = _overlayBuilder.Count;
        if (vertexCount == 0) return;

        EnsureOverlayBuffer(vertexCount);
        if (_overlayVertexBuffer is null) return;

        WriteBuffer(context, _overlayVertexBuffer, _overlayBuilder.Vertices, vertexCount);

        context.IASetInputLayout(_overlayInputLayout);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.IASetVertexBuffer(0, _overlayVertexBuffer, OverlayVertex.SizeInBytes);
        context.VSSetShader(_overlayVertexShader);
        context.PSSetShader(_overlayPixelShader);
        context.OMSetBlendState(blendState);
        context.RSSetState(_rasterizer);
        context.Draw((uint)vertexCount, 0);
    }

    private static void WriteBuffer(ID3D11DeviceContext context, ID3D11Buffer buffer, IReadOnlyList<OverlayVertex> source, int count)
    {
        MappedSubresource mapped = context.Map(buffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            var destination = new Span<OverlayVertex>(mapped.DataPointer.ToPointer(), count);
            for (int i = 0; i < count; i++) destination[i] = source[i];
        }
        context.Unmap(buffer, 0);
    }

    private void EnsureOverlayBuffer(int vertexCount)
    {
        if (_overlayVertexBuffer is not null && _overlayVertexCapacity >= vertexCount) return;

        _overlayVertexBuffer?.Dispose();
        _overlayVertexCapacity = Math.Max(vertexCount * 2, 1024);
        _overlayVertexBuffer = _graphics.Device.CreateBuffer(new BufferDescription(
            (uint)(_overlayVertexCapacity * OverlayVertex.SizeInBytes),
            BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
    }

    private void EnsureMesh(WarpSettings settings, float aspect)
    {
        // 회전 · 원형 모양은 화면비에 따라 달라지므로 출력 크기가 바뀌면 다시 만든다.
        if (aspect != _meshAspect || !ReferenceEquals(settings, _meshSettings))
        {
            _meshAspect = aspect;
            _meshSettings = settings;
            _meshDirty = true;
        }

        int tessellation = settings.Tessellation;
        if (tessellation != _meshTessellation)
        {
            _warpVertexBuffer?.Dispose();
            _warpIndexBuffer?.Dispose();

            int vertexCount = MeshBuilder.VertexCount(tessellation);
            _meshVertices = new WarpVertex[vertexCount];
            _warpVertexBuffer = _graphics.Device.CreateBuffer(new BufferDescription(
                (uint)(vertexCount * WarpVertex.SizeInBytes),
                BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

            ushort[] indices = MeshBuilder.BuildIndices(tessellation);
            _indexCount = indices.Length;
            _warpIndexBuffer = _graphics.Device.CreateBuffer(indices, BindFlags.IndexBuffer);

            _meshTessellation = tessellation;
            _meshDirty = true;
        }

        if (!_meshDirty || _warpVertexBuffer is null) return;

        MeshBuilder.BuildVertices(settings, aspect, _meshVertices);

        ID3D11DeviceContext context = _graphics.Context;
        MappedSubresource mapped = context.Map(_warpVertexBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            var destination = new Span<WarpVertex>(mapped.DataPointer.ToPointer(), _meshVertices.Length);
            _meshVertices.AsSpan().CopyTo(destination);
        }
        context.Unmap(_warpVertexBuffer, 0);
        _meshDirty = false;
    }

    private void UpdateConstants(
        ID3D11DeviceContext context, WarpSettings settings, PictureFraming picture, float aspect)
    {
        // [화면 배치]에서 가로·세로를 따로 줄였으면 [맞춤]은 그 결과 모양에 대해 비율을 지켜야 한다.
        ScreenPlacement placement = settings.Placement;
        PictureSampling sampling = picture.BuildSampling(_sourceAspect, aspect * placement.ScaleX / placement.ScaleY);
        (float hueSin, float hueCos) = MathF.SinCos(settings.Hue * MathF.PI / 180.0f);

        var constants = new WarpConstants
        {
            ColorParams = new Vector4(settings.Brightness, settings.Contrast, settings.Gamma,
                settings.ColorEnabled ? 1.0f : 0.0f),
            ColorParams2 = new Vector4(settings.Saturation, hueCos, hueSin, 0),
            ColorGain = new Vector4(settings.RedGain, settings.GreenGain, settings.BlueGain, 0),
            EdgeBlendWidth = new Vector4(settings.EdgeBlendLeft, settings.EdgeBlendRight,
                settings.EdgeBlendTop, settings.EdgeBlendBottom),
            EdgeBlendParams = new Vector4(settings.EdgeBlendGamma, settings.EdgeBlendEnabled ? 1.0f : 0.0f, 0, 0),
            PatternParams = new Vector4((float)CurrentPattern, AppConfig.TestPatternGridDivisions,
                AppConfig.TestPatternCheckerDivisions, AppConfig.TestPatternRingCount),
            SourceParams = new Vector4(_sourceUvScale.X, _sourceUvScale.Y, aspect, sampling.TileAspect),
            SourceTexel = new Vector4(_sourceTexel, 0, 0),
            PictureRowU = new Vector4(sampling.RowU, sampling.LetterboxU ? 1.0f : 0.0f),
            PictureRowV = new Vector4(sampling.RowV, sampling.LetterboxV ? 1.0f : 0.0f),
            CropRect = sampling.CropRect,
            RepeatParams = new Vector4(picture.RepeatX, picture.RepeatY,
                picture.MirrorRepeats ? 1.0f : 0.0f, picture.Kaleidoscope),
        };

        MappedSubresource mapped = context.Map(_constantBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            *(WarpConstants*)mapped.DataPointer.ToPointer() = constants;
        }
        context.Unmap(_constantBuffer, 0);
    }

    /// <summary>렌더 직전에 설정되는 현재 테스트 패턴.</summary>
    public TestPattern CurrentPattern { get; set; } = TestPattern.None;

    /// <summary>지금까지 그린 프레임 수. 불필요한 재렌더가 없는지 검증할 때 쓴다.</summary>
    public long RenderCount { get; private set; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ClearSourceViews();
        DisposePreviewTargets();
        _warpVertexBuffer?.Dispose();
        _warpIndexBuffer?.Dispose();
        _overlayVertexBuffer?.Dispose();
        _constantBuffer.Dispose();
        _sampler.Dispose();
        _opaqueBlend.Dispose();
        _alphaBlend.Dispose();
        _rasterizer.Dispose();
        _warpInputLayout.Dispose();
        _warpVertexShader.Dispose();
        _warpPixelShader.Dispose();
        _overlayInputLayout.Dispose();
        _overlayVertexShader.Dispose();
        _overlayPixelShader.Dispose();
    }
}
