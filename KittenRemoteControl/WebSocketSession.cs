using System.Security.Cryptography;
using System.Text;

namespace KittenRemoteControl;

/// <summary>
/// Minimal RFC 6455 server-side WebSocket session used by the Telemachus datalink stream.
/// Only text frames are surfaced to callers; ping/pong and close are handled here.
/// </summary>
public sealed class WebSocketSession
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private readonly Stream _stream;
    private readonly List<byte> _fragments = new();

    public WebSocketSession(Stream stream) => _stream = stream;

    public async Task HandshakeAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!request.Headers.TryGetValue("Sec-WebSocket-Key", out var key) || string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("WebSocket upgrade requires Sec-WebSocket-Key");
        if (!request.Headers.TryGetValue("Sec-WebSocket-Version", out var version) || version.Trim() != "13")
            throw new InvalidOperationException("Only WebSocket version 13 is supported");

        var hash = SHA1.HashData(Encoding.ASCII.GetBytes(key.Trim() + WebSocketGuid));
        var head =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {Convert.ToBase64String(hash)}\r\n" +
            "\r\n";
        var bytes = Encoding.ASCII.GetBytes(head);
        await _stream.WriteAsync(bytes, cancellationToken);
        await _stream.FlushAsync(cancellationToken);
    }

    /// <summary>Reads the next complete text message, or null when the peer closes/EOF.</summary>
    public async Task<string?> ReceiveTextAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var header = new byte[2];
            if (!await ReadExactlyAsync(header, cancellationToken)) return null;

            var fin = (header[0] & 0x80) != 0;
            var opcode = header[0] & 0x0F;
            var masked = (header[1] & 0x80) != 0;
            var length = header[1] & 0x7F;

            if (length == 126)
            {
                var extended = new byte[2];
                if (!await ReadExactlyAsync(extended, cancellationToken)) return null;
                length = (extended[0] << 8) | extended[1];
            }
            else if (length == 127)
            {
                var extended = new byte[8];
                if (!await ReadExactlyAsync(extended, cancellationToken)) return null;
                var value = 0L;
                foreach (var b in extended) value = (value << 8) | b;
                if (value > int.MaxValue)
                    throw new InvalidOperationException("WebSocket frame is too large");
                length = (int)value;
            }

            byte[]? mask = null;
            if (masked)
            {
                mask = new byte[4];
                if (!await ReadExactlyAsync(mask, cancellationToken)) return null;
            }

            var payload = new byte[length];
            if (!await ReadExactlyAsync(payload, cancellationToken)) return null;
            if (mask != null)
                for (var i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];

            switch (opcode)
            {
                case 0x8: // close
                    await SendFrameAsync(0x8, payload, cancellationToken);
                    return null;
                case 0x9: // ping
                    await SendFrameAsync(0xA, payload, cancellationToken);
                    continue;
                case 0xA: // pong
                    continue;
                case 0x0: // continuation
                    _fragments.AddRange(payload);
                    if (!fin) continue;
                    var continued = _fragments.ToArray();
                    _fragments.Clear();
                    return Encoding.UTF8.GetString(continued);
                case 0x1: // text
                    if (!fin)
                    {
                        _fragments.AddRange(payload);
                        continue;
                    }
                    return _fragments.Count == 0
                        ? Encoding.UTF8.GetString(payload)
                        : Encoding.UTF8.GetString(_fragments.Concat(payload).ToArray());
                default:
                    // Binary frames and reserved opcodes are not part of the Telemachus protocol.
                    continue;
            }
        }
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken)
        => SendFrameAsync(0x1, Encoding.UTF8.GetBytes(text), cancellationToken);

    private async Task SendFrameAsync(int opcode, byte[] payload, CancellationToken cancellationToken)
    {
        byte[] header;
        if (payload.Length < 126)
            header = new[] { (byte)(0x80 | opcode), (byte)payload.Length };
        else if (payload.Length <= ushort.MaxValue)
            header = new[]
            {
                (byte)(0x80 | opcode), (byte)126,
                (byte)(payload.Length >> 8), (byte)payload.Length
            };
        else
        {
            header = new byte[10];
            header[0] = (byte)(0x80 | opcode);
            header[1] = 127;
            var length = (long)payload.Length;
            for (var i = 0; i < 8; i++) header[9 - i] = (byte)(length >> (8 * i));
        }

        await _stream.WriteAsync(header, cancellationToken);
        await _stream.WriteAsync(payload, cancellationToken);
        await _stream.FlushAsync(cancellationToken);
    }

    private async Task<bool> ReadExactlyAsync(byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }
}
