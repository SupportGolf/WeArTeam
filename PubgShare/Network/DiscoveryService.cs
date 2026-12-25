using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PubgShare.Network;

internal sealed class DiscoveryService : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DiscoveredPlayer> _players = new();
    private UdpClient? _socket;
    private CancellationTokenSource? _cts;
    private string _playerId = string.Empty;
    private string _nickname = "Player";
    private int _tcpPort = Protocol.SessionPort;
    private PlayerGameStatus _gameStatus = PlayerGameStatus.NotRunning;
    private bool _disposed;

    public event Action? PlayersChanged;

    public IReadOnlyList<DiscoveredPlayer> GetPlayers()
    {
        lock (_gate)
        {
            var cutoff = DateTime.UtcNow.AddSeconds(-5);
            var stale = _players.Where(kv => kv.Value.LastSeenUtc < cutoff).Select(kv => kv.Key).ToList();
            foreach (var key in stale)
                _players.Remove(key);
            return _players.Values.OrderBy(p => p.Nickname).ToList();
        }
    }

    public void Start(string playerId, string nickname, int tcpPort = Protocol.SessionPort, PlayerGameStatus gameStatus = PlayerGameStatus.NotRunning)
    {
        Stop();
        _playerId = playerId;
        _nickname = AppSettings.Sanitize(nickname);
        _tcpPort = tcpPort;
        _gameStatus = gameStatus;
        _cts = new CancellationTokenSource();
        _socket = new UdpClient(AddressFamily.InterNetwork);
        _socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _socket.Client.Bind(new IPEndPoint(IPAddress.Any, Protocol.DiscoveryPort));
        _socket.EnableBroadcast = true;
        _ = ListenLoopAsync(_cts.Token);
        _ = AnnounceLoopAsync(_cts.Token);
        _ = ExpireLoopAsync(_cts.Token);
    }

    public void UpdateNickname(string nickname)
    {
        _nickname = AppSettings.Sanitize(nickname);
        _ = AnnounceOnceAsync();
    }

    public void UpdateGameStatus(PlayerGameStatus gameStatus)
    {
        if (_gameStatus == gameStatus)
            return;

        _gameStatus = gameStatus;
        _ = AnnounceOnceAsync();
    }

    public async Task SearchAsync()
    {
        await SendAsync(BuildQuery()).ConfigureAwait(false);
        await AnnounceOnceAsync().ConfigureAwait(false);
        await Task.Delay(1200).ConfigureAwait(false);
        PlayersChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }

    private void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _socket?.Dispose(); } catch { /* ignore */ }
        _socket = null;
        _cts?.Dispose();
        _cts = null;
        lock (_gate)
            _players.Clear();
    }

    private async Task ListenLoopAsync(CancellationToken cancellationToken)
    {
        var socket = _socket;
        if (socket is null)
            return;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (!LanGuard.IsLanAddress(result.RemoteEndPoint.Address))
                    continue;

                var text = Encoding.UTF8.GetString(result.Buffer);
                var parts = text.Split('|');
                if (parts.Length < 2 || parts[0] != Protocol.DiscoveryPrefix)
                    continue;

                if (parts[1] == "QUERY")
                {
                    await ReplyAsync(result.RemoteEndPoint).ConfigureAwait(false);
                    continue;
                }

                if (parts.Length < 5 || parts[1] != "PLAYER")
                    continue;
                if (string.Equals(parts[2], _playerId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var player = new DiscoveredPlayer
                {
                    PlayerId = parts[2],
                    Nickname = AppSettings.Sanitize(parts[3]),
                    Address = result.RemoteEndPoint.Address,
                    Port = int.TryParse(parts[4], out var port) ? port : Protocol.SessionPort,
                    GameStatus = ParseGameStatus(parts),
                    LastSeenUtc = DateTime.UtcNow
                };

                lock (_gate)
                    _players[player.PlayerId] = player;

                PlayersChanged?.Invoke();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Keep listening through malformed packets.
            }
        }
    }

    private async Task AnnounceLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await AnnounceOnceAsync().ConfigureAwait(false);
            try
            {
                await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ExpireLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
                PlayersChanged?.Invoke();
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private Task AnnounceOnceAsync() => SendAsync(BuildAnnounce());

    private async Task ReplyAsync(IPEndPoint target)
    {
        var socket = _socket;
        if (socket is null)
            return;

        var payload = Encoding.UTF8.GetBytes(BuildAnnounce());
        await socket.SendAsync(payload, payload.Length, target).ConfigureAwait(false);
    }

    private async Task SendAsync(string message)
    {
        var socket = _socket;
        if (socket is null)
            return;

        try
        {
            var payload = Encoding.UTF8.GetBytes(message);
            foreach (var endpoint in LanGuard.GetBroadcastEndPoints(Protocol.DiscoveryPort))
                await socket.SendAsync(payload, payload.Length, endpoint).ConfigureAwait(false);
        }
        catch
        {
            // Broadcast can fail briefly when adapters change.
        }
    }

    private string BuildAnnounce()
        => $"{Protocol.DiscoveryPrefix}|PLAYER|{_playerId}|{_nickname}|{_tcpPort}|{(int)_gameStatus}";

    private static PlayerGameStatus ParseGameStatus(string[] parts)
    {
        if (parts.Length < 6 || !int.TryParse(parts[5], out var code))
            return PlayerGameStatus.NotRunning;

        return code switch
        {
            (int)PlayerGameStatus.Ready => PlayerGameStatus.Ready,
            (int)PlayerGameStatus.Unavailable => PlayerGameStatus.Unavailable,
            _ => PlayerGameStatus.NotRunning
        };
    }

    private string BuildQuery()
        => $"{Protocol.DiscoveryPrefix}|QUERY|{_playerId}";
}
