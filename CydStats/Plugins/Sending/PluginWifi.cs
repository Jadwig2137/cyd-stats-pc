using System.Net.Sockets;

namespace CydStats;

// HttpClient may split a request, repeat it or leave a spare connection open, and the display
// serves one connection at a time. This sends each request once, in one write, and then hangs up.
internal static class PluginWifi
{
    const int MaxReply = 16384;

    public static byte[] Request(string host, Op type, byte[] body, string token) => type switch
    {
        Op.StatusRequest => Encoding.ASCII.GetBytes($"GET /status HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"),
        // The web server of the display blocks for seconds when it receives raw bytes.
        Op.Lyric => Post(host, "/api/v2/media/lyric", "text/plain", Encoding.ASCII.GetBytes(Convert.ToBase64String(body)), token),
        _ => Post(host, "/api/v2/plugin", "application/json", body, token)
    };

    static byte[] Post(string host, string path, string content, byte[] body, string token) =>
        [..Encoding.ASCII.GetBytes($"POST {path} HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n" +
            $"Authorization: Bearer {token}\r\nContent-Type: {content}\r\nContent-Length: {body.Length}\r\n\r\n"), ..body];

    public static Task<byte[]> Exchange(string host, byte[] request, CancellationToken ct) => Exchange(host, 80, request, ct);

    internal static async Task<byte[]> Exchange(string host, int port, byte[] request, CancellationToken ct)
    {
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(host, port, ct);
        var stream = client.GetStream();
        await stream.WriteAsync(request, ct);
        var reply = new byte[MaxReply];
        int length = 0;
        while (length < reply.Length)
        {
            int count = await stream.ReadAsync(reply.AsMemory(length), ct);
            length += count;
            if (Body(reply.AsSpan(0, length), count == 0) is { } body) return body;
            if (count == 0) break;
        }
        throw new IOException("The display sent an incomplete reply.");
    }

    // Null while more is to come. A refusal is an InvalidDataException, as over USB.
    static byte[]? Body(ReadOnlySpan<byte> reply, bool ended)
    {
        int head = reply.IndexOf("\r\n\r\n"u8);
        if (head < 0) return null;
        var lines = Encoding.ASCII.GetString(reply[..head]).Split("\r\n");
        if (lines[0].Split(' ') is not [_, var code, ..] || code != "200")
            throw new InvalidDataException("The display refused the message.");
        var body = reply[(head + 4)..];
        foreach (string line in lines)
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) && int.TryParse(line[15..], out int size))
                return size >= 0 && body.Length >= size ? body[..size].ToArray() : null;
        return ended ? body.ToArray() : null;
    }
}
