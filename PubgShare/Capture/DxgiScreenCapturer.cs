using System.Drawing;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace PubgShare.Capture;

internal sealed class DxgiScreenCapturer : IDisposable
{
    private static readonly FeatureLevel[] FeatureLevels =
    [
        FeatureLevel.Level_11_1,
        FeatureLevel.Level_11_0,
        FeatureLevel.Level_10_1,
        FeatureLevel.Level_10_0
    ];

    private readonly string _deviceName;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _staging;
    private int _width;
    private int _height;
    private bool _disposed;

    public DxgiScreenCapturer(string deviceName)
    {
        _deviceName = deviceName;
        Initialize();
    }

    public int Width => _width;
    public int Height => _height;

    public Bitmap? TryCapture(int timeoutMs = 40)
    {
        if (_duplication is null || _context is null || _staging is null)
            Initialize();

        if (_duplication is null || _context is null || _staging is null)
            return null;

        IDXGIResource? desktopResource = null;
        var acquired = false;
        try
        {
            var result = _duplication.AcquireNextFrame((uint)timeoutMs, out _, out desktopResource);
            if (result.Failure)
            {
                if (result.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code)
                    return null;

                if (result.Code == Vortice.DXGI.ResultCode.AccessLost.Code)
                {
                    Reinitialize();
                    return null;
                }

                return null;
            }

            acquired = true;
            if (desktopResource is null)
                return null;

            using var texture = desktopResource.QueryInterface<ID3D11Texture2D>();
            var desc = texture.Description;
            if (desc.Format is not Format.B8G8R8A8_UNorm and not Format.B8G8R8A8_UNorm_SRgb)
                return null;

            if (desc.Width != _width || desc.Height != _height)
            {
                Reinitialize();
                return null;
            }

            _context.CopyResource(_staging, texture);
            _context.Flush();
            var mapped = _context.Map(_staging, 0, MapMode.Read, MapFlags.None);
            try
            {
                return JpegEncoder.FromBgra(mapped.DataPointer, _width, _height, (int)mapped.RowPitch);
            }
            finally
            {
                _context.Unmap(_staging, 0);
            }
        }
        catch
        {
            Reinitialize();
            return null;
        }
        finally
        {
            desktopResource?.Dispose();
            if (acquired)
            {
                try { _duplication?.ReleaseFrame(); } catch { /* ignore */ }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Cleanup();
    }

    private void Reinitialize()
    {
        Cleanup();
        try { Initialize(); } catch { /* retry on next frame */ }
    }

    private void Initialize()
    {
        Cleanup();

        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        IDXGIAdapter1? matchedAdapter = null;
        IDXGIOutput? matchedOutput = null;

        try
        {
            for (uint adapterIndex = 0; factory.EnumAdapters1(adapterIndex, out var adapter).Success; adapterIndex++)
            {
                var found = false;
                for (uint outputIndex = 0; adapter.EnumOutputs(outputIndex, out var output).Success; outputIndex++)
                {
                    if (string.Equals(output.Description.DeviceName, _deviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedAdapter = adapter;
                        matchedOutput = output;
                        found = true;
                        break;
                    }

                    output.Dispose();
                }

                if (found)
                    break;

                adapter.Dispose();
            }

            if (matchedAdapter is null || matchedOutput is null)
                throw new InvalidOperationException("선택한 모니터를 DXGI에서 찾지 못했습니다.");

            D3D11.D3D11CreateDevice(
                matchedAdapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                FeatureLevels,
                out _device,
                out _context).CheckError();

            using var output1 = matchedOutput.QueryInterface<IDXGIOutput1>();
            var bounds = output1.Description.DesktopCoordinates;
            _width = bounds.Right - bounds.Left;
            _height = bounds.Bottom - bounds.Top;

            _duplication = output1.DuplicateOutput(_device);
            _staging = _device!.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_width,
                Height = (uint)_height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None
            });
        }
        finally
        {
            matchedOutput?.Dispose();
            matchedAdapter?.Dispose();
        }
    }

    private void Cleanup()
    {
        _staging?.Dispose();
        _staging = null;
        _duplication?.Dispose();
        _duplication = null;
        _context?.Dispose();
        _context = null;
        _device?.Dispose();
        _device = null;
    }
}
