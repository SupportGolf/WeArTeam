using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace PubgShare.Capture;

internal static class JpegEncoder
{
    private static readonly ImageCodecInfo Codec = ImageCodecInfo.GetImageEncoders()
        .First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public static byte[] Encode(Bitmap source, int maxWidth, long quality)
    {
        Bitmap work = source;
        Bitmap? scaled = null;
        try
        {
            if (source.Width > maxWidth)
            {
                var height = Math.Max(1, (int)Math.Round(source.Height * (maxWidth / (double)source.Width)));
                scaled = new Bitmap(maxWidth, height, PixelFormat.Format24bppRgb);
                using var graphics = Graphics.FromImage(scaled);
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.CompositingQuality = CompositingQuality.HighSpeed;
                graphics.InterpolationMode = InterpolationMode.Low;
                graphics.SmoothingMode = SmoothingMode.None;
                graphics.DrawImage(source, 0, 0, maxWidth, height);
                work = scaled;
            }

            using var stream = new MemoryStream();
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, Math.Clamp(quality, 30L, 90L));
            work.Save(stream, Codec, parameters);
            return stream.ToArray();
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    public static Bitmap FromBgra(IntPtr source, int width, int height, int stride)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                var src = (byte*)source;
                var dst = (byte*)data.Scan0;
                var rowBytes = width * 4;
                for (var y = 0; y < height; y++)
                {
                    Buffer.MemoryCopy(src + y * stride, dst + y * data.Stride, data.Stride, rowBytes);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }
}
