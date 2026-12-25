using System.Drawing;
using System.Drawing.Imaging;

namespace PubgShare.Capture;

internal sealed class GdiScreenCapturer : IDisposable
{
    private readonly Rectangle _bounds;

    public GdiScreenCapturer(Rectangle bounds)
    {
        _bounds = bounds;
    }

    public int Width => _bounds.Width;
    public int Height => _bounds.Height;

    public Bitmap Capture()
    {
        var bitmap = new Bitmap(_bounds.Width, _bounds.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(_bounds.Left, _bounds.Top, 0, 0, _bounds.Size, CopyPixelOperation.SourceCopy);
        return bitmap;
    }

    public void Dispose()
    {
    }
}
