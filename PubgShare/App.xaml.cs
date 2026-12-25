using System.IO;
using System.Windows;
using PubgShare.Capture;

namespace PubgShare;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                RunSelfTest();
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "pubgshare-self-test.txt"), "ERROR: " + ex);
            }
            Shutdown();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--loopback-test", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                RunLoopbackTest();
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "pubgshare-loopback-test.txt"), "ERROR: " + ex);
            }
            Shutdown();
            return;
        }

        base.OnStartup(e);
    }

    private static void RunSelfTest()
    {
        var monitors = MonitorInfo.Enumerate();
        if (monitors.Count == 0)
            throw new InvalidOperationException("모니터를 찾지 못했습니다.");

        var monitor = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        using var dxgi = TryCreateDxgi(monitor.DeviceName);
        System.Drawing.Bitmap? captured = null;
        if (dxgi is not null)
        {
            for (var i = 0; i < 20 && captured is null; i++)
                captured = dxgi.TryCapture(100);
        }

        var dxgiAvg = captured is null ? -1 : AverageLuma(captured);
        captured ??= new GdiScreenCapturer(monitor.Bounds).Capture();
        using BitmapHolder holder = new(captured);
        using var gdi = new GdiScreenCapturer(monitor.Bounds).Capture();

        var jpeg = JpegEncoder.Encode(holder.Bitmap, 1280, 60);
        var output = Path.Combine(Path.GetTempPath(), "pubgshare-self-test.jpg");
        File.WriteAllBytes(output, jpeg);
        var gdiPath = Path.Combine(Path.GetTempPath(), "pubgshare-self-test-gdi.jpg");
        File.WriteAllBytes(gdiPath, JpegEncoder.Encode(gdi, 1280, 60));
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "pubgshare-self-test.txt"),
            $"monitors={monitors.Count}; capture={holder.Bitmap.Width}x{holder.Bitmap.Height}; jpeg={jpeg.Length}; dxgiAvg={dxgiAvg}; gdiAvg={AverageLuma(gdi)}; file={output}");
    }

    private static void RunLoopbackTest()
    {
        using var source = new PubgShare.Network.PeerShareService();
        using var viewer = new PubgShare.Network.PeerShareService();
        var received = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var frameCount = 0;
        viewer.FrameReceived += (_, jpeg, _, _) =>
        {
            received.TrySetResult(jpeg.Length);
            Interlocked.Increment(ref frameCount);
        };
        viewer.SourceBroadcastPaused += _ => paused.TrySetResult(true);
        viewer.SourceBroadcastResumed += _ => resumed.TrySetResult(true);

        source.Start("Host", 47811);
        viewer.Start("Client", 47812);
        viewer.ConnectAsync(new PubgShare.Network.DiscoveredPlayer
        {
            PlayerId = "host",
            Nickname = "Host",
            Address = System.Net.IPAddress.Loopback,
            Port = 47811
        }).GetAwaiter().GetResult();
        Thread.Sleep(300);

        if (!resumed.Task.Wait(TimeSpan.FromSeconds(4)))
            throw new TimeoutException("연결 직후 기본 송출 상태를 받지 못했습니다.");

        using var bitmap = new System.Drawing.Bitmap(320, 180);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            graphics.Clear(System.Drawing.Color.Orange);
        var jpeg = JpegEncoder.Encode(bitmap, 1280, 60);
        source.SendFrame(jpeg, bitmap.Width, bitmap.Height);
        if (!received.Task.Wait(TimeSpan.FromSeconds(8)))
            throw new TimeoutException("루프백으로 화면 프레임을 받지 못했습니다.");

        source.SetBroadcasting(false);
        if (!paused.Task.Wait(TimeSpan.FromSeconds(4)))
            throw new TimeoutException("송출 중지 상태를 받지 못했습니다.");

        var framesBeforePauseSend = frameCount;
        source.SendFrame(jpeg, bitmap.Width, bitmap.Height);
        Thread.Sleep(250);
        if (frameCount != framesBeforePauseSend)
            throw new InvalidOperationException("송출 중지 중에 화면 프레임이 전달되었습니다.");

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "pubgshare-loopback-test.txt"),
            $"ok viewers={source.ViewerCount} jpeg={received.Task.Result} frames={frameCount}");
    }

    private static int AverageLuma(System.Drawing.Bitmap bitmap)
    {
        long sum = 0;
        var samples = 0;
        for (var y = 0; y < bitmap.Height; y += 16)
        {
            for (var x = 0; x < bitmap.Width; x += 16)
            {
                var c = bitmap.GetPixel(x, y);
                sum += (c.R + c.G + c.B) / 3;
                samples++;
            }
        }
        return samples == 0 ? 0 : (int)(sum / samples);
    }

    private static DxgiScreenCapturer? TryCreateDxgi(string deviceName)
    {
        try { return new DxgiScreenCapturer(deviceName); }
        catch { return null; }
    }

    private sealed class BitmapHolder : IDisposable
    {
        public BitmapHolder(System.Drawing.Bitmap bitmap) => Bitmap = bitmap;
        public System.Drawing.Bitmap Bitmap { get; }
        public void Dispose() => Bitmap.Dispose();
    }
}
