using System.Net;

namespace PubgShare.Network;

internal enum PlayerGameStatus
{
    NotRunning = 0,
    Ready = 1,
    Unavailable = 2
}

internal sealed class DiscoveredPlayer
{
    public required string PlayerId { get; init; }
    public required string Nickname { get; init; }
    public required IPAddress Address { get; init; }
    public required int Port { get; init; }
    public PlayerGameStatus GameStatus { get; init; } = PlayerGameStatus.NotRunning;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;

    public string DisplayText => $"{Nickname}  ·  {Address}";

    public string StatusHint => GameStatus switch
    {
        PlayerGameStatus.Ready => "PUBG 감지됨 · 게임 화면 송출 가능",
        PlayerGameStatus.Unavailable => "PUBG 실행 중 · 지금은 송출할 수 없음",
        _ => "PUBG를 찾지 못함"
    };
}
