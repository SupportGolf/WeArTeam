using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace PubgShare.Network;

internal static class Protocol
{
    public const uint Magic = 0x50534852; // 'PSHR'
    public const int HeaderSize = 16;
    public const int MaxPayload = 8 * 1024 * 1024;
    public const int DiscoveryPort = 47800;
    public const int SessionPort = 47801;
    public const int MaxPlayers = 4;
    public const string DiscoveryPrefix = "WEARTEAM1";

    public enum MessageType : byte
    {
        Hello = 1,
        Welcome = 2,
        Roster = 3,
        Frame = 4,
        Start = 5,
        Stop = 6,
        Heartbeat = 7,
        Reject = 8,
        Goodbye = 9
    }

    public readonly record struct Message(
        MessageType Type,
        byte Slot,
        ushort Width,
        ushort Height,
        byte[] Payload);

    public static byte[] Encode(MessageType type, byte slot, ReadOnlySpan<byte> payload, ushort width = 0, ushort height = 0)
    {
        if (payload.Length > MaxPayload)
            throw new InvalidOperationException("페이로드가 너무 큽니다.");

        var buffer = new byte[HeaderSize + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), Magic);
        buffer[4] = (byte)type;
        buffer[5] = slot;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6, 2), width);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8, 2), height);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(10, 4), payload.Length);
        payload.CopyTo(buffer.AsSpan(HeaderSize));
        return buffer;
    }

    public static byte[] EncodeText(MessageType type, byte slot, string text)
        => Encode(type, slot, Encoding.UTF8.GetBytes(text));

    public static async Task WriteAsync(NetworkStream stream, byte[] packet, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(packet, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<Message?> ReadAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var header = new byte[HeaderSize];
        if (!await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false))
            return null;

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
        if (magic != Magic)
            throw new InvalidOperationException("잘못된 패킷입니다.");

        var type = (MessageType)header[4];
        var slot = header[5];
        var width = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6, 2));
        var height = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8, 2));
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(10, 4));
        if (length < 0 || length > MaxPayload)
            throw new InvalidOperationException("잘못된 패킷 길이입니다.");

        var payload = length == 0 ? Array.Empty<byte>() : new byte[length];
        if (length > 0 && !await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false))
            return null;

        return new Message(type, slot, width, height, payload);
    }

    public static string ReadText(byte[] payload) => Encoding.UTF8.GetString(payload);

    public static string FormatRoster(IReadOnlyList<string?> names)
        => string.Join('\n', names.Select(n => n ?? string.Empty));

    public static string?[] ParseRoster(string text)
    {
        var parts = text.Split('\n');
        var names = new string?[MaxPlayers];
        for (var i = 0; i < MaxPlayers; i++)
        {
            if (i < parts.Length && !string.IsNullOrWhiteSpace(parts[i]))
                names[i] = parts[i].Trim();
        }
        return names;
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }
}
