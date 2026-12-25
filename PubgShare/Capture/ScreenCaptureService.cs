using System.Diagnostics;
using System.Drawing;

namespace PubgShare.Capture;

internal sealed class ScreenCaptureService : IDisposable
{
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private GameWindowCapturer? _capturer;
    private bool _disposed;
    private bool _waitingForGame;

    public event Action<byte[], int, int>? FrameReady;
    public event Action<string>? StatusChanged;

    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;

    public void Start(MonitorInfo monitor, int fps, int jpegQuality, int maxWidth)
    {
        Stop();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => CaptureLoop(Math.Clamp(fps, 8, 30), jpegQuality, maxWidth, token), token);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _loop?.Wait(1000); } catch { /* ignore */ }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
        _capturer?.Dispose();
        _capturer = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }

    private void CaptureLoop(int fps, int jpegQuality, int maxWidth, CancellationToken cancellationToken)
    {
        _capturer = new GameWindowCapturer();
        StatusChanged?.Invoke("PUBG 게임 창만 송출합니다.");
        var interval = TimeSpan.FromMilliseconds(1000.0 / fps);
        var clock = Stopwatch.StartNew();

        while (!cancellationToken.IsCancellationRequested)
        {
            var started = clock.Elapsed;
            try
            {
                if (!PubgWindowFinder.TryGetGameWindow(out var hwnd))
                {
                    if (!_waitingForGame)
                    {
                        _waitingForGame = true;
                        StatusChanged?.Invoke("PUBG 창을 찾지 못했습니다. 게임을 실행하면 게임 화면만 송출합니다.");
                    }
                }
                else if (_capturer.TryCapture(hwnd, out var gameFrame) && gameFrame is not null)
                {
                    using (gameFrame)
                    {
                        if (_waitingForGame)
                        {
                            _waitingForGame = false;
                            StatusChanged?.Invoke("PUBG 게임 창만 송출합니다.");
                        }

                        var jpeg = JpegEncoder.Encode(gameFrame, maxWidth, jpegQuality);
                        var width = gameFrame.Width > maxWidth ? maxWidth : gameFrame.Width;
                        var height = gameFrame.Width > maxWidth
                            ? Math.Max(1, (int)Math.Round(gameFrame.Height * (maxWidth / (double)gameFrame.Width)))
                            : gameFrame.Height;
                        FrameReady?.Invoke(jpeg, width, height);
                    }
                }
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke("캡처 오류: " + ex.Message);
            }

            var remaining = interval - (clock.Elapsed - started);
            if (remaining > TimeSpan.Zero)
            {
                if (cancellationToken.WaitHandle.WaitOne(remaining))
                    break;
            }
        }
    }
}
