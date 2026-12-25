using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PubgShare.Capture;

namespace PubgShare;

public partial class CapturePreviewWindow : Window
{
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _pending;
    private int _frames;
    private DateTime _lastFrameUtc = DateTime.MinValue;
    private DateTime _startedUtc = DateTime.UtcNow;

    public CapturePreviewWindow()
    {
        InitializeComponent();
        _watchTimer.Tick += (_, _) => RefreshInfo();
        Loaded += (_, _) =>
        {
            _startedUtc = DateTime.UtcNow;
            _watchTimer.Start();
        };
        Closed += (_, _) => _watchTimer.Stop();
    }

    public void PlaceOnMonitor(MonitorInfo monitor)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = monitor.Bounds.Left;
        Top = monitor.Bounds.Top;
        Width = monitor.Bounds.Width;
        Height = monitor.Bounds.Height;
        WindowState = WindowState.Normal;
        WindowState = WindowState.Maximized;
    }

    public void ShowFrame(byte[] jpeg, int width, int height)
    {
        if (Interlocked.CompareExchange(ref _pending, 1, 0) != 0)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                using var stream = new MemoryStream(jpeg);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                PreviewImage.Source = image;
                WaitText.Visibility = Visibility.Collapsed;
                _frames++;
                _lastFrameUtc = DateTime.UtcNow;
                InfoText.Text = $"로컬 테스트 · {width}x{height} · {_frames}프레임 · 다른 플레이어에게 전송하지 않습니다";
            }
            catch
            {
                // Drop a corrupt frame and keep the previous image.
            }
            finally
            {
                Interlocked.Exchange(ref _pending, 0);
            }
        });
    }

    private void RefreshInfo()
    {
        if (_lastFrameUtc != DateTime.MinValue && DateTime.UtcNow - _lastFrameUtc < TimeSpan.FromSeconds(2))
            return;

        if (DateTime.UtcNow - _startedUtc < TimeSpan.FromSeconds(3) && _frames == 0)
            return;

        WaitText.Visibility = Visibility.Visible;
        WaitText.Text = _frames == 0
            ? "게임 화면을 가져오지 못했습니다.\nPUBG 창이 보이는지 확인하세요."
            : "게임 화면이 잠시 끊겼습니다.\nPUBG 창이 최소화되지 않았는지 확인하세요.";
    }
}
