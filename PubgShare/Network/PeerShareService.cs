using System.Net;
using System.Net.Sockets;

namespace PubgShare.Network;

internal sealed class PeerShareService : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Viewer> _viewers = new();
    private readonly Dictionary<string, Source> _sources = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _nickname = "Player";
    private byte[]? _pendingFrame;
    private ushort _pendingWidth;
    private ushort _pendingHeight;
    private bool _broadcasting = true;
    private bool _disposed;

    public bool IsRunning { get; private set; }
    public int ViewerCount
    {
        get { lock (_gate) return _viewers.Count; }
    }

    public IReadOnlyList<RemotePeer> Sources
    {
        get
        {
            lock (_gate)
                return _sources.Values.Select(s => new RemotePeer(s.Id, s.Nickname)).ToList();
        }
    }

    public bool IsBroadcasting
    {
        get { lock (_gate) return _broadcasting; }
    }

    public event Action<string>? StatusChanged;
    public event Action? SourcesChanged;
    public event Action? ViewersChanged;
    public event Action<string, byte[], int, int>? FrameReceived;
    public event Action<string>? SourceDisconnected;
    public event Action<string>? SourceBroadcastPaused;
    public event Action<string>? SourceBroadcastResumed;

    public void Start(string nickname, int port = Protocol.SessionPort)
    {
        if (IsRunning)
            return;

        _nickname = AppSettings.Sanitize(nickname);
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        IsRunning = true;
        _ = AcceptLoopAsync(_cts.Token);
        StatusChanged?.Invoke("같은 랜에서 다른 플레이어가 나를 찾을 수 있습니다.");
    }

    public void UpdateNickname(string nickname)
    {
        _nickname = AppSettings.Sanitize(nickname);
    }

    public async Task ConnectAsync(DiscoveredPlayer player)
    {
        if (!IsRunning || _cts is null)
            throw new InvalidOperationException("공유 서비스가 시작되지 않았습니다.");
        if (!LanGuard.IsLanAddress(player.Address))
            throw new InvalidOperationException("사설 랜 주소로만 연결할 수 있습니다.");

        lock (_gate)
        {
            if (_sources.ContainsKey(player.PlayerId))
                return;
            if (_sources.Count >= Protocol.MaxPlayers - 1)
                throw new InvalidOperationException("한 번에 최대 3명의 화면만 볼 수 있습니다.");
        }

        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        await client.ConnectAsync(player.Address, player.Port, _cts.Token).ConfigureAwait(false);
        if (!LanGuard.IsLanEndPoint(client.Client.RemoteEndPoint))
        {
            client.Close();
            throw new InvalidOperationException("인터넷 주소로는 연결할 수 없습니다.");
        }

        var stream = client.GetStream();
        await Protocol.WriteAsync(stream, Protocol.EncodeText(Protocol.MessageType.Hello, 0, _nickname), _cts.Token)
            .ConfigureAwait(false);

        var welcome = await Protocol.ReadAsync(stream, _cts.Token).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"{player.Nickname} 님이 연결을 종료했습니다.");
        if (welcome.Type == Protocol.MessageType.Reject)
            throw new InvalidOperationException(Protocol.ReadText(welcome.Payload));
        if (welcome.Type != Protocol.MessageType.Welcome)
            throw new InvalidOperationException("상대 응답이 올바르지 않습니다.");

        var remoteName = AppSettings.Sanitize(Protocol.ReadText(welcome.Payload));
        var source = new Source(player.PlayerId, remoteName, client, stream);
        lock (_gate)
            _sources[player.PlayerId] = source;

        SourcesChanged?.Invoke();
        StatusChanged?.Invoke($"{remoteName} 님의 화면에 연결했습니다.");
        _ = ReadSourceLoopAsync(source, _cts.Token);
    }

    public void SetBroadcasting(bool broadcasting)
    {
        lock (_gate)
        {
            if (_broadcasting == broadcasting)
                return;
            _broadcasting = broadcasting;
            if (!broadcasting)
                _pendingFrame = null;
        }

        NotifyBroadcastState();
    }

    public void SendFrame(byte[] jpeg, int width, int height)
    {
        if (!IsRunning)
            return;

        lock (_gate)
        {
            if (!_broadcasting)
                return;

            _pendingFrame = jpeg;
            _pendingWidth = (ushort)Math.Clamp(width, 1, ushort.MaxValue);
            _pendingHeight = (ushort)Math.Clamp(height, 1, ushort.MaxValue);
        }

        FlushPendingFrame();
    }

    public void DisconnectSources()
    {
        List<Source> sources;
        lock (_gate)
        {
            sources = _sources.Values.ToList();
            _sources.Clear();
        }

        foreach (var source in sources)
            source.Dispose();

        SourcesChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        IsRunning = false;
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _listener?.Stop(); } catch { /* ignore */ }

        lock (_gate)
        {
            foreach (var viewer in _viewers.Values)
                viewer.Dispose();
            foreach (var source in _sources.Values)
                source.Dispose();
            _viewers.Clear();
            _sources.Clear();
        }

        _cts?.Dispose();
        _cts = null;
        _listener = null;
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        var listener = _listener;
        if (listener is null)
            return;

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                client.NoDelay = true;
                if (!LanGuard.IsLanEndPoint(client.Client.RemoteEndPoint))
                {
                    StatusChanged?.Invoke("인터넷 주소의 연결을 거부했습니다.");
                    client.Close();
                    continue;
                }

                _ = HandleViewerAsync(client, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                client?.Close();
                break;
            }
            catch (ObjectDisposedException)
            {
                client?.Close();
                break;
            }
            catch (Exception ex)
            {
                client?.Close();
                StatusChanged?.Invoke("연결 수락 오류: " + ex.Message);
            }
        }
    }

    private async Task HandleViewerAsync(TcpClient client, CancellationToken cancellationToken)
    {
        string? viewerId = null;
        try
        {
            var stream = client.GetStream();
            var hello = await Protocol.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
            if (hello is null || hello.Value.Type != Protocol.MessageType.Hello)
            {
                client.Close();
                return;
            }

            var nickname = AppSettings.Sanitize(Protocol.ReadText(hello.Value.Payload));
            viewerId = Guid.NewGuid().ToString("N");
            var viewer = new Viewer(viewerId, nickname, client, stream);

            lock (_gate)
            {
                if (_viewers.Count >= Protocol.MaxPlayers - 1)
                {
                    _ = Protocol.WriteAsync(stream, Protocol.EncodeText(Protocol.MessageType.Reject, 0, "시청 인원이 가득 찼습니다."), cancellationToken);
                    client.Close();
                    return;
                }

                _viewers[viewerId] = viewer;
            }

            await Protocol.WriteAsync(stream, Protocol.EncodeText(Protocol.MessageType.Welcome, 0, _nickname), cancellationToken)
                .ConfigureAwait(false);
            await SendBroadcastStateAsync(viewer, cancellationToken).ConfigureAwait(false);
            ViewersChanged?.Invoke();
            StatusChanged?.Invoke($"{nickname} 님이 내 화면 연결을 시작했습니다.");
            await ReadViewerLoopAsync(viewer, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Drop the viewer on handshake/read failure.
        }
        finally
        {
            if (viewerId is not null)
                RemoveViewer(viewerId);
            else
                try { client.Close(); } catch { /* ignore */ }
        }
    }

    private static async Task ReadViewerLoopAsync(Viewer viewer, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var message = await Protocol.ReadAsync(viewer.Stream, cancellationToken).ConfigureAwait(false);
            if (message is null || message.Value.Type == Protocol.MessageType.Goodbye)
                break;
        }
    }

    private async Task ReadSourceLoopAsync(Source source, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = await Protocol.ReadAsync(source.Stream, cancellationToken).ConfigureAwait(false);
                if (message is null)
                    break;
                if (message.Value.Type == Protocol.MessageType.Frame)
                    FrameReceived?.Invoke(source.Id, message.Value.Payload, message.Value.Width, message.Value.Height);
                else if (message.Value.Type == Protocol.MessageType.Stop)
                    SourceBroadcastPaused?.Invoke(source.Id);
                else if (message.Value.Type == Protocol.MessageType.Start)
                    SourceBroadcastResumed?.Invoke(source.Id);
            }
        }
        catch
        {
        }
        finally
        {
            RemoveSource(source.Id);
        }
    }

    private void FlushPendingFrame()
    {
        byte[]? jpeg;
        ushort width;
        ushort height;
        lock (_gate)
        {
            if (!_broadcasting)
            {
                _pendingFrame = null;
                return;
            }

            jpeg = _pendingFrame;
            width = _pendingWidth;
            height = _pendingHeight;
            _pendingFrame = null;
        }

        if (jpeg is null)
            return;

        var packet = Protocol.Encode(Protocol.MessageType.Frame, 0, jpeg, width, height);
        List<Viewer> viewers;
        lock (_gate)
            viewers = _viewers.Values.ToList();

        foreach (var viewer in viewers)
            _ = SendToViewerAsync(viewer, packet);
    }

    private async Task SendToViewerAsync(Viewer viewer, byte[] packet)
    {
        try
        {
            await viewer.SendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await Protocol.WriteAsync(viewer.Stream, packet, _cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                viewer.SendLock.Release();
            }
        }
        catch
        {
            RemoveViewer(viewer.Id);
        }
    }

    private void NotifyBroadcastState()
    {
        List<Viewer> viewers;
        lock (_gate)
            viewers = _viewers.Values.ToList();

        foreach (var viewer in viewers)
            _ = SendBroadcastStateAsync(viewer, _cts?.Token ?? CancellationToken.None);
    }

    private async Task SendBroadcastStateAsync(Viewer viewer, CancellationToken cancellationToken)
    {
        bool broadcasting;
        lock (_gate)
            broadcasting = _broadcasting;

        var packet = Protocol.Encode(
            broadcasting ? Protocol.MessageType.Start : Protocol.MessageType.Stop,
            0,
            []);

        try
        {
            await viewer.SendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Protocol.WriteAsync(viewer.Stream, packet, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                viewer.SendLock.Release();
            }
        }
        catch
        {
            RemoveViewer(viewer.Id);
        }
    }

    private void RemoveViewer(string id)
    {
        Viewer? viewer;
        lock (_gate)
        {
            if (!_viewers.Remove(id, out viewer))
                return;
        }

        viewer.Dispose();
        ViewersChanged?.Invoke();
    }

    private void RemoveSource(string id)
    {
        Source? source;
        lock (_gate)
        {
            if (!_sources.Remove(id, out source))
                return;
        }

        source.Dispose();
        SourcesChanged?.Invoke();
        SourceDisconnected?.Invoke(id);
        StatusChanged?.Invoke($"{source.Nickname} 님의 화면 연결이 끊어졌습니다.");
    }

    private sealed class Viewer : IDisposable
    {
        public Viewer(string id, string nickname, TcpClient client, NetworkStream stream)
        {
            Id = id;
            Nickname = nickname;
            Client = client;
            Stream = stream;
        }

        public string Id { get; }
        public string Nickname { get; }
        public TcpClient Client { get; }
        public NetworkStream Stream { get; }
        public SemaphoreSlim SendLock { get; } = new(1, 1);

        public void Dispose()
        {
            try { Stream.Dispose(); } catch { /* ignore */ }
            try { Client.Close(); } catch { /* ignore */ }
            SendLock.Dispose();
        }
    }

    private sealed class Source : IDisposable
    {
        public Source(string id, string nickname, TcpClient client, NetworkStream stream)
        {
            Id = id;
            Nickname = nickname;
            Client = client;
            Stream = stream;
        }

        public string Id { get; }
        public string Nickname { get; }
        public TcpClient Client { get; }
        public NetworkStream Stream { get; }

        public void Dispose()
        {
            try { Stream.Dispose(); } catch { /* ignore */ }
            try { Client.Close(); } catch { /* ignore */ }
        }
    }
}

internal readonly record struct RemotePeer(string Id, string Nickname);
