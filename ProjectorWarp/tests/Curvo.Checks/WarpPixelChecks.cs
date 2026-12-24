using System.Numerics;
using System.Runtime.InteropServices;
using Curvo.Geometry;
using Curvo.Rendering;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;

namespace Curvo;

/// <summary>화면 밖 렌더 타겟(미리보기 경로)에 실제로 그려 색을 확인하는 검사.</summary>
internal static class WarpPixelChecks
{
    private const float Aspect = 16.0f / 9.0f;

    // 원본 네 칸의 색(B, G, R).
    private static readonly (int B, int G, int R) Red = (0, 0, 255), Green = (0, 255, 0), Blue = (255, 0, 0), White = (255, 255, 255), Black = (0, 0, 0);

    public static void Run(GraphicsDevice graphics, Action<bool, string> check)
    {
        using var renderer = new WarpRenderer(graphics);
        // 왼쪽 위 빨강, 오른쪽 위 초록, 왼쪽 아래 파랑, 오른쪽 아래 흰색.
        // 텍스처는 콘텐츠보다 크고 남는 곳은 자홍색이다(캡처 창을 줄였을 때와 같은 상황).
        using ID3D11Texture2D source = CreateSource(graphics.Device, 256, 144, 320, 200);
        renderer.SetSourceTexture(source, new SizeInt32 { Width = 256, Height = 144 });

        var settings = new WarpSettings();
        var overlay = new OverlayState();
        var pixels = Array.Empty<byte>();
        int width = 0, height = 0;

        void Draw()
        {
            renderer.InvalidateMesh();
            renderer.BeginPreview(Aspect, settings, overlay);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!renderer.TryReadPreview(ref pixels, out width, out height))
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("The preview never finished.");
                Thread.Sleep(1);
            }
        }

        (int B, int G, int R) Pixel(int x, int y) => (pixels[(y * width + x) * 4], pixels[(y * width + x) * 4 + 1], pixels[(y * width + x) * 4 + 2]);
        (int B, int G, int R) At(float x, float y) => Pixel((int)(x * width), (int)(y * height));
        bool Is(float x, float y, (int B, int G, int R) color)
        {
            (int b, int g, int r) = At(x, y);
            return Math.Abs(b - color.B) < 24 && Math.Abs(g - color.G) < 24 && Math.Abs(r - color.R) < 24;
        }

        Draw();
        bool edges = Pixel(0, 0) == Red && Pixel(width - 1, 0) == Green && Pixel(0, height - 1) == Blue && Pixel(width - 1, height - 1) == White;
        check(edges && Is(0.25f, 0.25f, Red) && Is(0.75f, 0.75f, White),
            $"untouched picture is exact to the last pixel ({width}x{height}, right edge {Pixel(width - 1, 0)})");

        settings.Picture = new PictureFraming { QuarterTurns = 1 };
        Draw();
        check(Is(0.25f, 0.25f, Blue) && Is(0.75f, 0.25f, Red) && Is(0.75f, 0.75f, Green), "turned 90° clockwise");

        settings.Picture = new PictureFraming { Zoom = 0.5f };
        Draw();
        check(Is(0.1f, 0.5f, Black) && Is(0.5f, 0.1f, Black) && Is(0.3f, 0.3f, Red) && Is(0.7f, 0.7f, White), "zoomed out on black");

        settings.Picture = new PictureFraming { RepeatX = 2, MirrorRepeats = true };
        Draw();
        check(Is(0.1f, 0.25f, Red) && Is(0.4f, 0.25f, Green) && Is(0.6f, 0.25f, Green) && Is(0.9f, 0.25f, Red), "mirrored repeats");

        settings.Picture = new PictureFraming { Kaleidoscope = 4 };
        Draw();
        check(At(0.3f, 0.2f) == At(0.7f, 0.2f) || Is(0.7f, 0.2f, At(0.3f, 0.2f)), "kaleidoscope is symmetric");

        settings.Picture = PictureFraming.Default;
        settings.Placement = new ScreenPlacement { ScaleX = 0.5f, ScaleY = 0.5f, OffsetX = 0.25f };
        Draw();
        check(Is(0.3f, 0.5f, Black) && Is(0.6f, 0.4f, Red) && Is(0.9f, 0.6f, White), "scaled and moved");

        settings.Placement = ScreenPlacement.Default;
        settings.Shapes = new[] { SurfaceShape.CreateInitial(SurfaceShapeKind.Dome) };
        Draw();
        check(Is(0.02f, 0.02f, Black) && Is(0.98f, 0.98f, Black) && Is(0.3f, 0.3f, Red) && Is(0.5f, 0.03f, Pixel(width / 2, 12)) && !Is(0.5f, 0.03f, Black),
            "dome rounds the corners off");

        // 모든 모양의 시작 값과, 소실선이 화면 안으로 들어오는 심한 코너 핀을 그려 본다.
        settings.CornerPinEnabled = true;
        settings.SetCornerPoints(new Vector2[] { new(0.45f, 0), new(0.55f, 0), new(1.4f, 1), new(-0.4f, 1) });
        bool drawn = true;
        foreach (ShapeDefinition definition in SurfaceShapes.All)
        {
            settings.Shapes = new[] { SurfaceShape.CreateInitial(definition.Kind) };
            Draw();
            drawn &= Enumerable.Range(0, width * height).Any(i => pixels[i * 4 + 2] > 200);
        }
        check(drawn, "every shape draws under a steep corner pin");

        settings = new WarpSettings { ColorEnabled = true, Saturation = 0.0f };
        Draw();
        (int blue, int green, int red) = At(0.25f, 0.25f);
        check(blue == green && green == red && Is(0.75f, 0.75f, White), $"saturation 0 is grey ({red})");
        settings.Saturation = 1.0f;
        settings.Hue = 120.0f;
        Draw();
        check(Is(0.25f, 0.25f, Green) && Is(0.75f, 0.75f, White), $"hue turns red into green, white stays {At(0.25f, 0.25f)}");

        settings.Placement = new ScreenPlacement { Rotation = 45 };
        overlay.Compare = true;
        Draw();
        check(Is(0.02f, 0.02f, Green), "compare shows the picture without any warp");
        overlay.Compare = false;
        Draw();
        check(Is(0.02f, 0.02f, Black), "leaving compare brings the warp back");
    }

    private static ID3D11Texture2D CreateSource(ID3D11Device device, int width, int height, int textureWidth, int textureHeight)
    {
        var data = new byte[textureWidth * textureHeight * 4];
        for (int y = 0; y < textureHeight; y++)
        {
            for (int x = 0; x < textureWidth; x++)
            {
                (int B, int G, int R) color = x >= width || y >= height ? (255, 0, 255)
                    : y < height / 2 ? (x < width / 2 ? Red : Green)
                    : x < width / 2 ? Blue : White;
                int offset = (y * textureWidth + x) * 4;
                (data[offset], data[offset + 1], data[offset + 2], data[offset + 3]) =
                    ((byte)color.B, (byte)color.G, (byte)color.R, 255);
            }
        }

        GCHandle pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            return device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)textureWidth,
                Height = (uint)textureHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            }, new[] { new SubresourceData(pinned.AddrOfPinnedObject(), (uint)(textureWidth * 4)) });
        }
        finally
        {
            pinned.Free();
        }
    }
}
