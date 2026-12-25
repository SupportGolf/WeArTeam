using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using PubgShare.Capture;

namespace PubgShare;

public partial class ShareViewWindow : Window
{
    private readonly Border[] _slots;
    private readonly System.Windows.Controls.Image[] _views;
    private readonly System.Windows.Controls.Image[] _placeholders;
    private readonly TextBlock[] _names;
    private readonly TextBlock[] _waits;
    private readonly StackPanel[] _waitPanels;
    private readonly HashSet<string> _pending = [];
    private readonly HashSet<string> _paused = [];
    private readonly HashSet<string> _resumed = [];
    private readonly string?[] _slotIds = new string?[3];
    private readonly string[] _slotNames = ["빈 자리 1", "빈 자리 2", "빈 자리 3"];
    private Point _dragStart;
    private int _dragSlot = -1;
    private bool _dragging;
    private bool _canToggleBroadcast = true;

    public ShareViewWindow()
    {
        InitializeComponent();
        _slots = [Slot0, Slot1, Slot2];
        _views = [View0, View1, View2];
        _placeholders = [Placeholder0, Placeholder1, Placeholder2];
        _names = [Name0, Name1, Name2];
        _waits = [Wait0, Wait1, Wait2];
        _waitPanels = [WaitPanel0, WaitPanel1, WaitPanel2];
        for (var i = 0; i < _slots.Length; i++)
            _slots[i].Tag = i;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) => StopRequested?.Invoke();
    }

    public event Action? StopRequested;
    public event Action? BroadcastToggleRequested;

    public void ConfigureBroadcastControl(bool canToggle)
    {
        _canToggleBroadcast = canToggle;
        if (canToggle)
            return;

        ShareHintText.Text = "화면을 끌어 자리를 바꿀 수 있습니다 · Ctrl+Shift+X 연결 종료";
        LocalShareText.Text = "내 화면 송출 중";
    }

    public void SetLocalBroadcasting(bool broadcasting)
    {
        if (!_canToggleBroadcast)
        {
            LocalShareText.Text = "내 화면 송출 중";
            return;
        }

        LocalShareText.Text = broadcasting
            ? "내 화면 송출 중 · Ctrl+Shift+S 로 중지"
            : "내 화면 송출 중지 · Ctrl+Shift+S 로 시작";
    }

    public void PlaceOnMonitor(MonitorInfo monitor)
    {
        var width = Math.Min(1280, Math.Max(800, monitor.Bounds.Width - 80));
        var height = Math.Min(800, Math.Max(500, monitor.Bounds.Height - 80));
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowState = WindowState.Normal;
        Width = width;
        Height = height;
        Left = monitor.Bounds.Left + Math.Max(0, (monitor.Bounds.Width - width) / 2);
        Top = monitor.Bounds.Top + Math.Max(0, (monitor.Bounds.Height - height) / 2);
    }

    public void BindPlayers(IReadOnlyList<(string Id, string Name)> players)
    {
        var incoming = players.Take(3).ToDictionary(p => p.Id, p => p.Name);
        for (var i = 0; i < 3; i++)
        {
            if (_slotIds[i] is string existing && !incoming.ContainsKey(existing))
            {
                lock (_pending)
                {
                    _paused.Remove(existing);
                    _resumed.Remove(existing);
                }
                ClearSlot(i);
            }
            else if (_slotIds[i] is string keep)
                _slotNames[i] = incoming[keep];
        }

        foreach (var player in players.Take(3))
        {
            if (_slotIds.Contains(player.Id))
                continue;

            var empty = Array.FindIndex(_slotIds, id => id is null);
            if (empty < 0)
                break;

            _slotIds[empty] = player.Id;
            _slotNames[empty] = player.Name;
            bool paused;
            lock (_pending)
                paused = _paused.Contains(player.Id);
            ShowWaiting(empty, paused ? "공유 중지" : "연결 중");
        }

        RefreshSlotLabels();
    }

    public void ShowFrame(string playerId, byte[] jpeg)
    {
        if (Array.IndexOf(_slotIds, playerId) < 0)
            return;

        lock (_pending)
        {
            if (_paused.Contains(playerId) || !_pending.Add(playerId))
                return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var current = Array.IndexOf(_slotIds, playerId);
                bool paused;
                lock (_pending)
                    paused = _paused.Contains(playerId);
                if (current < 0 || paused)
                    return;

                using var stream = new MemoryStream(jpeg);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                _views[current].Source = image;
                ShowLive(current);
            }
            catch
            {
                // Drop a corrupt frame and keep the previous image.
            }
            finally
            {
                lock (_pending)
                    _pending.Remove(playerId);
            }
        });
    }

    public void MarkDisconnected(string playerId)
    {
        var index = Array.IndexOf(_slotIds, playerId);
        if (index < 0)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            var current = Array.IndexOf(_slotIds, playerId);
            if (current < 0)
                return;

            lock (_pending)
            {
                _paused.Remove(playerId);
                _resumed.Remove(playerId);
            }
            ShowWaiting(current, "연결 끊김");
        });
    }

    public void MarkBroadcastPaused(string playerId)
    {
        Dispatcher.BeginInvoke(() =>
        {
            lock (_pending)
            {
                _paused.Add(playerId);
                _resumed.Remove(playerId);
            }

            var current = Array.IndexOf(_slotIds, playerId);
            if (current < 0)
                return;

            ShowWaiting(current, "공유 중지");
        });
    }

    public void MarkBroadcastResumed(string playerId)
    {
        Dispatcher.BeginInvoke(() =>
        {
            lock (_pending)
            {
                _paused.Remove(playerId);
                _resumed.Add(playerId);
            }

            var current = Array.IndexOf(_slotIds, playerId);
            if (current < 0)
                return;

            if (_views[current].Source is null)
                ShowWaiting(current, "연결 중");
        });
    }

    private void Slot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border slot)
            return;

        _dragSlot = Convert.ToInt32(slot.Tag);
        _dragStart = e.GetPosition(this);
        _dragging = false;
        slot.CaptureMouse();
    }

    private void Slot_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragSlot < 0 || e.LeftButton != MouseButtonState.Pressed)
            return;

        var position = e.GetPosition(this);
        if (Math.Abs(position.X - _dragStart.X) >= 8 || Math.Abs(position.Y - _dragStart.Y) >= 8)
            _dragging = true;
    }

    private void Slot_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border slot)
            slot.ReleaseMouseCapture();

        var from = _dragSlot;
        var dragging = _dragging;
        _dragSlot = -1;
        _dragging = false;
        if (!dragging || from < 0)
            return;

        var target = FindSlotAt(e.GetPosition(this));
        if (target < 0 || target == from)
            return;

        SwapSlots(from, target);
    }

    private int FindSlotAt(Point position)
    {
        for (var i = 0; i < _slots.Length; i++)
        {
            var topLeft = _slots[i].TranslatePoint(new Point(0, 0), this);
            var bounds = new Rect(topLeft, new Size(_slots[i].ActualWidth, _slots[i].ActualHeight));
            if (bounds.Contains(position))
                return i;
        }

        return -1;
    }

    private void SwapSlots(int from, int to)
    {
        (_slotIds[from], _slotIds[to]) = (_slotIds[to], _slotIds[from]);
        (_slotNames[from], _slotNames[to]) = (_slotNames[to], _slotNames[from]);
        (_views[from].Source, _views[to].Source) = (_views[to].Source, _views[from].Source);
        (_placeholders[from].Visibility, _placeholders[to].Visibility) = (_placeholders[to].Visibility, _placeholders[from].Visibility);
        (_waits[from].Text, _waits[to].Text) = (_waits[to].Text, _waits[from].Text);
        (_waitPanels[from].Visibility, _waitPanels[to].Visibility) = (_waitPanels[to].Visibility, _waitPanels[from].Visibility);
        RefreshSlotLabels();
    }

    private void ClearSlot(int index)
    {
        _slotIds[index] = null;
        _slotNames[index] = $"빈 자리 {index + 1}";
        ShowWaiting(index, "대기 중");
    }

    private void ShowWaiting(int index, string text)
    {
        _views[index].Source = null;
        _placeholders[index].Visibility = Visibility.Visible;
        _waits[index].Text = text;
        _waitPanels[index].Visibility = Visibility.Visible;
    }

    private void ShowLive(int index)
    {
        _placeholders[index].Visibility = Visibility.Collapsed;
        _waitPanels[index].Visibility = Visibility.Collapsed;
    }

    private void RefreshSlotLabels()
    {
        for (var i = 0; i < 3; i++)
            _names[i].Text = _slotNames[i];
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift))
            return;

        if (e.Key == Key.X)
        {
            StopRequested?.Invoke();
            e.Handled = true;
        }
        else if (_canToggleBroadcast && e.Key == Key.S)
        {
            BroadcastToggleRequested?.Invoke();
            e.Handled = true;
        }
    }
}
