using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PubgShare.Capture;
using PubgShare.Network;

namespace PubgShare;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly DiscoveryService _discovery = new();
    private readonly PeerShareService _peers = new();
    private readonly ScreenCaptureService _capture = new();
    private ShareViewWindow? _view;
    private CapturePreviewWindow? _preview;
    private GlobalHotkey? _hotkey;
    private GlobalHotkey? _broadcastHotkey;
    private IReadOnlyList<MonitorInfo> _monitors = [];
    private readonly DispatcherTimer _pubgStatusTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _sharing;
    private bool _broadcasting = true;
    private bool _localTesting;
    private bool _loadingNickname;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;
        _discovery.PlayersChanged += () => Dispatcher.BeginInvoke(RefreshPlayers);
        _peers.StatusChanged += text => Dispatcher.BeginInvoke(() => StatusText.Text = text);
        _peers.SourcesChanged += () => Dispatcher.BeginInvoke(RefreshConnected);
        _peers.ViewersChanged += () => Dispatcher.BeginInvoke(OnViewersChanged);
        _peers.FrameReceived += OnRemoteFrame;
        _peers.SourceDisconnected += id => Dispatcher.BeginInvoke(() => _view?.MarkDisconnected(id));
        _peers.SourceBroadcastPaused += id => Dispatcher.BeginInvoke(() => _view?.MarkBroadcastPaused(id));
        _peers.SourceBroadcastResumed += id => Dispatcher.BeginInvoke(() => _view?.MarkBroadcastResumed(id));
        _capture.FrameReady += OnLocalFrame;
        _capture.StatusChanged += text => Dispatcher.BeginInvoke(() => StatusText.Text = text);
        _pubgStatusTimer.Tick += (_, _) => RefreshPubgStatus();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loadingNickname = true;
        NicknameBox.Text = _settings.Nickname;
        _loadingNickname = false;

        _monitors = MonitorInfo.Enumerate();

        var ips = LanGuard.GetLanIPv4Addresses();
        LocalIpText.Text = ips.Count == 0
            ? "사설 랜 주소를 찾지 못했습니다."
            : string.Join("   ", ips.Select(ip => ip.ToString()));

        if (_monitors.Count < 2)
            StatusText.Text = "듀얼 모니터가 필요합니다. 게임용 모니터와 팀원 화면용 모니터를 연결하세요.";
        else if (ips.Count == 0)
            StatusText.Text = "사설 랜에 연결되어 있어야 합니다. 게임 화면은 인터넷으로 보내지 않습니다.";
        else
            StatusText.Text = "찾기를 눌러 같은 랜의 플레이어를 검색하세요. Windows 방화벽에서 허용이 필요할 수 있습니다.";

        try
        {
            _peers.Start(_settings.Nickname);
            _peers.SetBroadcasting(true);
            _discovery.Start(_settings.PlayerId, _settings.Nickname, gameStatus: ToPlayerGameStatus(PubgWindowFinder.GetBroadcastStatus().State));
        }
        catch (Exception ex)
        {
            StatusText.Text = "랜 검색을 시작하지 못했습니다. UDP 47800 / TCP 47801 포트를 확인하세요. " + ex.Message;
        }

        ApplyBuildVariant();
        RefreshPubgStatus();
        RefreshBroadcastUi();
        RegisterBroadcastHotkey();
        _pubgStatusTimer.Start();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        SaveNickname();
        _pubgStatusTimer.Stop();
        StopBroadcast();
        StopLocalTest();
        StopSharing();
        _broadcastHotkey?.Dispose();
        _broadcastHotkey = null;
        _peers.Dispose();
        _capture.Dispose();
        _discovery.Dispose();
    }

    private void RefreshPubgStatus()
    {
        var status = PubgWindowFinder.GetBroadcastStatus();
        PubgStatusText.Text = status.Message;
        if (status.CanBroadcast)
        {
            PubgStatusDot.Fill = new SolidColorBrush(Color.FromRgb(34, 160, 90));
            PubgStatusBorder.Background = new SolidColorBrush(Color.FromRgb(232, 246, 237));
        }
        else if (status.State == PubgBroadcastState.NotRunning)
        {
            PubgStatusDot.Fill = new SolidColorBrush(Color.FromRgb(154, 165, 177));
            PubgStatusBorder.Background = new SolidColorBrush(Color.FromRgb(244, 246, 248));
        }
        else
        {
            PubgStatusDot.Fill = new SolidColorBrush(Color.FromRgb(214, 140, 20));
            PubgStatusBorder.Background = new SolidColorBrush(Color.FromRgb(255, 246, 230));
        }

        _discovery.UpdateGameStatus(ToPlayerGameStatus(status.State));
    }

    private static PlayerGameStatus ToPlayerGameStatus(PubgBroadcastState state) => state switch
    {
        PubgBroadcastState.Ready => PlayerGameStatus.Ready,
        PubgBroadcastState.NotRunning => PlayerGameStatus.NotRunning,
        _ => PlayerGameStatus.Unavailable
    };

    private void NicknameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loadingNickname)
            return;
        SaveNickname();
    }

    private void SaveNickname()
    {
        var nickname = AppSettings.Sanitize(NicknameBox.Text);
        NicknameBox.Text = nickname;
        if (_settings.Nickname == nickname)
            return;

        _settings.Nickname = nickname;
        _settings.Save();
        _peers.UpdateNickname(nickname);
        _discovery.UpdateNickname(nickname);
    }

    private void FpsSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FpsLabel is not null)
            FpsLabel.Text = $"{(int)FpsSlider.Value} fps";
    }

    private void QualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QualityLabel is not null)
            QualityLabel.Text = $"품질 {(int)QualitySlider.Value}";
    }

    private void ApplyBuildVariant()
    {
        if (!BuildFlags.AlwaysBroadcast)
            return;

        Title = "WeArTeam Auto";
        AppTitleText.Text = "WeArTeam Auto";
        SubtitleText.Text = "실행하면 화면 송출이 켜집니다";
        BroadcastStatusBorder.Visibility = Visibility.Collapsed;
        BroadcastButton.Visibility = Visibility.Collapsed;
        BroadcastHint.Visibility = Visibility.Collapsed;
        Grid.SetColumn(CaptureTestButton, 0);
        Grid.SetColumnSpan(CaptureTestButton, 3);
    }

    private void BroadcastButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleBroadcast();
    }

    private void ToggleBroadcast()
    {
        if (BuildFlags.AlwaysBroadcast)
            return;

        if (_broadcasting)
        {
            StopBroadcast();
            StatusText.Text = "내 화면 송출을 중지했습니다. 팀원에게는 대기 화면이 보입니다.";
            return;
        }

        StartBroadcast();
    }

    private void StartBroadcast()
    {
        var status = PubgWindowFinder.GetBroadcastStatus();
        if (!status.CanBroadcast)
        {
            StatusText.Text = status.Message + " 게임 창이 보이면 다시 송출하세요.";
            return;
        }

        _broadcasting = true;
        _peers.SetBroadcasting(true);
        EnsureCapture();
        RefreshBroadcastUi();
        StatusText.Text = _peers.ViewerCount > 0
            ? "내 게임 화면을 팀원에게 보내는 중입니다. 전투가 끝나면 Ctrl+Shift+S 로 중지하세요."
            : "내 화면 송출을 켰습니다. 팀원이 연결되면 게임 화면이 전달됩니다.";
    }

    private void StopBroadcast()
    {
        if (!_broadcasting && !_peers.IsBroadcasting)
        {
            RefreshBroadcastUi();
            return;
        }

        _broadcasting = false;
        _peers.SetBroadcasting(false);
        if (!_localTesting)
            _capture.Stop();
        RefreshBroadcastUi();
    }

    private void RefreshBroadcastUi()
    {
        BroadcastButton.Content = _broadcasting ? "내 화면 송출 중지" : "내 화면 송출 시작";
        if (_broadcasting)
        {
            BroadcastStatusDot.Fill = new SolidColorBrush(Color.FromRgb(34, 160, 90));
            BroadcastStatusBorder.Background = new SolidColorBrush(Color.FromRgb(232, 246, 237));
            BroadcastStatusText.Text = "내 화면 송출 중 · 팀원이 내 게임 화면을 볼 수 있습니다";
        }
        else
        {
            BroadcastStatusDot.Fill = new SolidColorBrush(Color.FromRgb(154, 165, 177));
            BroadcastStatusBorder.Background = new SolidColorBrush(Color.FromRgb(244, 246, 248));
            BroadcastStatusText.Text = "내 화면 송출 중지 · 팀원에게 보내지 않습니다";
        }

        _view?.SetLocalBroadcasting(_broadcasting);
    }

    private void RegisterBroadcastHotkey()
    {
        if (BuildFlags.AlwaysBroadcast || _broadcastHotkey is not null)
            return;

        _broadcastHotkey = new GlobalHotkey(this, 0x53, 0x51A8);
        _broadcastHotkey.Pressed += () => Dispatcher.BeginInvoke(ToggleBroadcast);
        if (!_broadcastHotkey.Register())
            StatusText.Text = "Ctrl+Shift+S 단축키를 등록하지 못했습니다. 내 화면 송출 시작 버튼을 사용하세요.";
    }

    private void CaptureTestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_localTesting)
        {
            StopLocalTest();
            StatusText.Text = "송출 테스트를 종료했습니다. 다른 플레이어에게는 보내지 않았습니다.";
            return;
        }

        StartLocalTest();
    }

    private void StartLocalTest()
    {
        var status = PubgWindowFinder.GetBroadcastStatus();
        if (!status.CanBroadcast)
        {
            StatusText.Text = status.Message + " 게임 창이 보이면 다시 테스트하세요.";
            return;
        }

        _monitors = MonitorInfo.Enumerate();
        EnsureCapture();

        _preview = new CapturePreviewWindow();
        _preview.Closed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_localTesting)
            {
                StopLocalTest();
                StatusText.Text = "송출 테스트를 종료했습니다. 다른 플레이어에게는 보내지 않았습니다.";
            }
        });

        var viewMonitor = ResolveViewMonitor();
        if (viewMonitor is not null)
            _preview.PlaceOnMonitor(viewMonitor);
        else
            _preview.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _localTesting = true;
        CaptureTestButton.Content = "송출 테스트 중지";
        _preview.Show();
        EnsureHotkey();
        StatusText.Text = "내 게임 화면을 로컬에서만 확인하는 중입니다. 다른 플레이어에게는 전송하지 않습니다.";
    }

    private void StopLocalTest()
    {
        if (!_localTesting && _preview is null)
            return;

        _localTesting = false;
        CaptureTestButton.Content = "내 화면 송출 테스트";

        if (_preview is not null)
        {
            var preview = _preview;
            _preview = null;
            preview.Close();
        }

        if (!_broadcasting)
            _capture.Stop();

        if (!_sharing)
        {
            _hotkey?.Dispose();
            _hotkey = null;
        }
    }

    private async void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchButton.IsEnabled = false;
        StatusText.Text = "같은 랜에서 플레이어를 찾는 중입니다...";
        try
        {
            await _discovery.SearchAsync();
            RefreshPlayers();
            var count = _discovery.GetPlayers().Count;
            StatusText.Text = count == 0
                ? "검색된 플레이어가 없습니다. 팀원 PC에서 프로그램이 켜져 있는지 확인하세요."
                : $"{count}명의 플레이어를 찾았습니다. 최대 3명을 선택한 뒤 연결해서 보세요.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "검색하지 못했습니다. " + ex.Message;
        }
        finally
        {
            SearchButton.IsEnabled = true;
        }
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        SaveNickname();
        if (!ValidateReady())
            return;

        var selected = PlayerList.SelectedItems.Cast<DiscoveredPlayer>().Take(3).ToList();
        if (selected.Count == 0)
            selected = _discovery.GetPlayers().Take(3).ToList();
        if (selected.Count == 0)
        {
            StatusText.Text = "먼저 찾기로 플레이어를 검색하세요.";
            return;
        }

        ConnectButton.IsEnabled = false;
        try
        {
            foreach (var player in selected)
                await _peers.ConnectAsync(player);

            StartSharingUi();
        }
        catch (Exception ex)
        {
            StatusText.Text = "연결하지 못했습니다. " + ex.Message;
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private void LeaveButton_Click(object sender, RoutedEventArgs e)
    {
        StopSharing();
        _peers.DisconnectSources();
        LeaveButton.IsEnabled = false;
        StatusText.Text = "연결을 종료했습니다.";
        RefreshConnected();
    }

    private void StartSharingUi()
    {
        var viewMonitor = ResolveViewMonitor();
        if (viewMonitor is null)
        {
            StatusText.Text = "팀원 화면을 띄울 다른 모니터를 찾지 못했습니다.";
            return;
        }

        if (_broadcasting)
            EnsureCapture();

        if (_view is null)
        {
            _view = new ShareViewWindow();
            _view.StopRequested += () => Dispatcher.BeginInvoke(() =>
            {
                if (_sharing)
                    LeaveButton_Click(this, new RoutedEventArgs());
            });
            _view.ConfigureBroadcastControl(!BuildFlags.AlwaysBroadcast);
            _view.BroadcastToggleRequested += () => Dispatcher.BeginInvoke(ToggleBroadcast);
            _view.PlaceOnMonitor(viewMonitor);
            _view.Show();
        }

        _sharing = true;
        RefreshConnected();
        RefreshBroadcastUi();
        EnsureHotkey();

        LeaveButton.IsEnabled = true;
        WindowState = WindowState.Minimized;
        StatusText.Text = BuildFlags.AlwaysBroadcast
            ? "연결된 팀원 화면을 보는 중입니다. 내 화면은 계속 송출됩니다. 연결을 끝내려면 Ctrl+Shift+X 를 누르세요."
            : "연결된 팀원 화면을 보는 중입니다. 내 화면 송출은 Ctrl+Shift+S 로 중지하고, 연결을 끝내려면 Ctrl+Shift+X 를 누르세요.";
    }

    private void EnsureHotkey()
    {
        if (_hotkey is not null)
            return;

        _hotkey = new GlobalHotkey(this, 0x58, 0x51A7);
        _hotkey.Pressed += OnStopHotkey;
        _hotkey.Register();
    }

    private void OnStopHotkey()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_sharing)
                LeaveButton_Click(this, new RoutedEventArgs());
            else if (_localTesting)
            {
                StopLocalTest();
                StatusText.Text = "송출 테스트를 종료했습니다. 다른 플레이어에게는 보내지 않았습니다.";
            }
        });
    }

    private void StopSharing()
    {
        _sharing = false;
        if (_view is not null)
        {
            var view = _view;
            _view = null;
            view.Close();
        }

        if (!_broadcasting && !_localTesting)
            _capture.Stop();

        if (!_localTesting)
        {
            _hotkey?.Dispose();
            _hotkey = null;
        }

        WindowState = WindowState.Normal;
        Activate();
    }

    private void OnViewersChanged()
    {
        if (_broadcasting)
            EnsureCapture();
        else if (!_localTesting)
            _capture.Stop();
    }

    private void EnsureCapture()
    {
        var fallback = _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors.FirstOrDefault();
        if (fallback is null)
            return;
        if (_capture.IsRunning)
            return;
        _capture.Start(fallback, (int)FpsSlider.Value, (int)QualitySlider.Value, 1280);
    }

    private MonitorInfo? ResolveViewMonitor()
    {
        _monitors = MonitorInfo.Enumerate();
        if (_monitors.Count < 2)
            return null;

        MonitorInfo? gameMonitor = null;
        if (PubgWindowFinder.TryGetGameBounds(out var gameBounds))
            gameMonitor = PubgWindowFinder.FindMonitorForGame(_monitors, gameBounds);

        return _monitors.FirstOrDefault(m => gameMonitor is null || m.DeviceName != gameMonitor.DeviceName)
            ?? _monitors.FirstOrDefault(m => !m.IsPrimary)
            ?? _monitors[0];
    }

    private void OnLocalFrame(byte[] jpeg, int width, int height)
    {
        if (_localTesting)
            _preview?.ShowFrame(jpeg, width, height);

        if (_broadcasting && _peers.ViewerCount > 0)
            _peers.SendFrame(jpeg, width, height);
    }

    private void OnRemoteFrame(string playerId, byte[] jpeg, int width, int height)
    {
        _view?.ShowFrame(playerId, jpeg);
    }

    private void RefreshPlayers()
    {
        var selected = PlayerList.SelectedItems.Cast<DiscoveredPlayer>().Select(p => p.PlayerId).ToHashSet();
        var players = _discovery.GetPlayers();
        PlayerList.ItemsSource = players;
        foreach (var player in players.Where(p => selected.Contains(p.PlayerId)))
            PlayerList.SelectedItems.Add(player);
    }

    private void RefreshConnected()
    {
        var sources = _peers.Sources;
        ConnectedList.ItemsSource = sources.Select(s => s.Nickname).ToList();
        _view?.BindPlayers(sources.Select(s => (s.Id, s.Nickname)).ToList());
        LeaveButton.IsEnabled = sources.Count > 0 || _sharing;
    }

    private bool ValidateReady()
    {
        if (string.IsNullOrWhiteSpace(NicknameBox.Text))
        {
            StatusText.Text = "닉네임을 입력하세요.";
            return false;
        }
        if (_monitors.Count < 2)
        {
            StatusText.Text = "듀얼 모니터가 필요합니다.";
            return false;
        }
        if (LanGuard.GetLanIPv4Addresses().Count == 0)
        {
            StatusText.Text = "사설 랜에 연결된 상태에서만 사용할 수 있습니다.";
            return false;
        }
        return true;
    }
}
