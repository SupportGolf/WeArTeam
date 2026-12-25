using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace PubgShare.Capture;

internal sealed class GameWindowCapturer : IDisposable
{
    private static readonly FeatureLevel[] FeatureLevels =
    [
        FeatureLevel.Level_11_1,
        FeatureLevel.Level_11_0,
        FeatureLevel.Level_10_1,
        FeatureLevel.Level_10_0
    ];

    private IntPtr _hwnd;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDirect3DDevice? _winrtDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private ID3D11Texture2D? _staging;
    private int _width;
    private int _height;
    private bool _usePrintWindow;
    private int _wgcBlackStreak;
    private bool _disposed;

    public bool TryCapture(IntPtr hwnd, out Bitmap? frame)
    {
        frame = null;
        if (hwnd == IntPtr.Zero)
            return false;

        if (_hwnd != hwnd)
        {
            ResetCapture();
            _hwnd = hwnd;
            _usePrintWindow = false;
            _wgcBlackStreak = 0;
        }

        if (!_usePrintWindow)
        {
            frame = TryCaptureWgc();
            if (frame is not null && !IsMostlyBlack(frame))
            {
                _wgcBlackStreak = 0;
                return true;
            }

            frame?.Dispose();
            frame = null;
            _wgcBlackStreak++;
            if (_wgcBlackStreak < 6)
                return false;

            _usePrintWindow = true;
            ResetWgc();
        }

        frame = TryCapturePrintWindow(hwnd);
        if (frame is null)
            return false;
        if (IsMostlyBlack(frame))
        {
            frame.Dispose();
            frame = null;
            return false;
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ResetCapture();
    }

    private Bitmap? TryCaptureWgc()
    {
        try
        {
            EnsureWgc();
            if (_framePool is null || _context is null)
                return null;

            using var next = _framePool.TryGetNextFrame();
            if (next is null)
                return null;

            var size = next.ContentSize;
            if (size.Width <= 0 || size.Height <= 0)
                return null;

            if (size.Width != _width || size.Height != _height)
            {
                RecreatePool(size.Width, size.Height);
                return null;
            }

            var access = next.Surface.As<GraphicsCaptureInterop.IDirect3DDxgiInterfaceAccess>();
            var textureIid = GraphicsCaptureInterop.D3D11Texture2DGuid;
            var texturePointer = access.GetInterface(ref textureIid);
            using var texture = new ID3D11Texture2D(texturePointer);
            EnsureStaging(size.Width, size.Height);
            if (_staging is null)
                return null;

            _context.CopyResource(_staging, texture);
            _context.Flush();
            var mapped = _context.Map(_staging, 0, MapMode.Read, MapFlags.None);
            try
            {
                using var full = JpegEncoder.FromBgra(mapped.DataPointer, _width, _height, (int)mapped.RowPitch);
                return CropToClient(full, _hwnd);
            }
            finally
            {
                _context.Unmap(_staging, 0);
            }
        }
        catch
        {
            ResetWgc();
            return null;
        }
    }

    private void EnsureWgc()
    {
        if (_session is not null && _framePool is not null && _item is not null)
            return;

        if (!GraphicsCaptureSession.IsSupported())
            throw new InvalidOperationException("이 Windows에서는 게임 창 캡처를 사용할 수 없습니다.");

        EnsureDevice();
        _item = GraphicsCaptureInterop.CreateItemForWindow(_hwnd);
        _width = Math.Max(1, _item.Size.Width);
        _height = Math.Max(1, _item.Size.Height);
        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            _item.Size);
        _session = _framePool.CreateCaptureSession(_item);
        _session.IsCursorCaptureEnabled = false;
        try { _session.IsBorderRequired = false; } catch { /* Older Windows keeps the capture border. */ }
        _session.StartCapture();
    }

    private void RecreatePool(int width, int height)
    {
        _width = width;
        _height = height;
        _staging?.Dispose();
        _staging = null;
        _framePool?.Recreate(
            _winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            new Windows.Graphics.SizeInt32 { Width = width, Height = height });
    }

    private void EnsureDevice()
    {
        if (_device is not null && _context is not null && _winrtDevice is not null)
            return;

        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            FeatureLevels,
            out _device,
            out _context).CheckError();

        _winrtDevice = GraphicsCaptureInterop.CreateWinRtDevice(_device!.NativePointer);
    }

    private void EnsureStaging(int width, int height)
    {
        if (_staging is not null && _width == width && _height == height)
            return;

        _staging?.Dispose();
        _staging = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        });
        _width = width;
        _height = height;
    }

    private static Bitmap? TryCapturePrintWindow(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var window) || window.Right <= window.Left || window.Bottom <= window.Top)
            return null;

        var width = window.Right - window.Left;
        var height = window.Bottom - window.Top;
        if (width < 320 || height < 240)
            return null;

        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        var hdc = graphics.GetHdc();
        try
        {
            if (!PrintWindow(hwnd, hdc, 2))
            {
                bitmap.Dispose();
                return null;
            }
        }
        finally
        {
            graphics.ReleaseHdc(hdc);
        }

        var cropped = CropToClient(bitmap, hwnd);
        if (!ReferenceEquals(cropped, bitmap))
            bitmap.Dispose();
        return cropped;
    }

    private static Bitmap CropToClient(Bitmap source, IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var window) ||
            !GetClientRect(hwnd, out var client) ||
            client.Right <= client.Left ||
            client.Bottom <= client.Top)
        {
            return new Bitmap(source);
        }

        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin))
            return new Bitmap(source);

        var x = origin.X - window.Left;
        var y = origin.Y - window.Top;
        var width = client.Right - client.Left;
        var height = client.Bottom - client.Top;
        if (x < 0 || y < 0 || x + width > source.Width || y + height > source.Height || width < 320 || height < 240)
        {
            x = 0;
            y = 0;
            width = source.Width;
            height = source.Height;
        }

        var cropped = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(cropped);
        graphics.DrawImage(source, new Rectangle(0, 0, width, height), new Rectangle(x, y, width, height), GraphicsUnit.Pixel);
        return cropped;
    }

    private static bool IsMostlyBlack(Bitmap bitmap)
    {
        long sum = 0;
        var samples = 0;
        for (var y = bitmap.Height / 8; y < bitmap.Height; y += Math.Max(1, bitmap.Height / 12))
        {
            for (var x = bitmap.Width / 8; x < bitmap.Width; x += Math.Max(1, bitmap.Width / 16))
            {
                var color = bitmap.GetPixel(x, y);
                sum += color.R + color.G + color.B;
                samples++;
            }
        }

        return samples > 0 && sum / samples < 12;
    }

    private void ResetCapture()
    {
        ResetWgc();
        _hwnd = IntPtr.Zero;
    }

    private void ResetWgc()
    {
        _session?.Dispose();
        _session = null;
        _framePool?.Dispose();
        _framePool = null;
        _item = null;
        _staging?.Dispose();
        _staging = null;
        _winrtDevice?.Dispose();
        _winrtDevice = null;
        _context?.Dispose();
        _context = null;
        _device?.Dispose();
        _device = null;
        _width = 0;
        _height = 0;
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }
}
