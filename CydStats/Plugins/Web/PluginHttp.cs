using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;

namespace CydStats;

sealed class PluginHttp
{
    const int MaxBody = 32768;
    static readonly UTF8Encoding Utf8 = new(false, true);
    internal Func<string, CancellationToken, Task<IPAddress[]>> Resolve { get; init; } = PluginNetwork.Resolve;
    internal Func<IPAddress[], CancellationToken, ValueTask<Stream>> Connect { get; init; } = PluginNetwork.Connect;
    internal Func<HttpMessageHandler>? TestHandler { get; init; }

    static bool ValidText(string text) => text.Length <= 2048 &&
        !text.Any(c => c is '\\' or '#' || char.IsControl(c) || char.IsWhiteSpace(c)) &&
        Encoding.UTF8.GetByteCount(text) <= 2048;

    public static Uri? Parse(string url)
    {
        if (!ValidText(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Port != 443 ||
            uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.') ||
            uri.Host.EndsWith('.') || uri.UserInfo.Length != 0) return null;

        // Uri normalizes some authority characters, including an empty user name.
        var end = url.IndexOfAny(['/', '?'], 8);
        var authority = url[8..(end < 0 ? url.Length : end)];
        return authority.Equals(uri.Host, StringComparison.OrdinalIgnoreCase) ||
               authority.Equals(uri.Host + ":443", StringComparison.OrdinalIgnoreCase) ? uri : null;
    }

    SocketsHttpHandler Handler(IPAddress[] addresses, Action checkDeadline, CancellationToken deadline) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        Credentials = null,
        ActivityHeadersPropagator = null,
        AutomaticDecompression = DecompressionMethods.All,
        MaxResponseHeadersLength = 16,
        MaxResponseDrainSize = 0,
        // Keep the URI for SNI and certificate validation. Never resolve it again.
        ConnectCallback = async (_, token) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline, token);
            checkDeadline();
            return await Connect(addresses, linked.Token);
        }
    };

    public async Task<PluginWebResult?> Get(Uri uri, HashSet<string> allowed, string? secret,
        Action checkDeadline, CancellationToken token)
    {
        for (int hop = 0; hop <= 3; hop++)
        {
            checkDeadline();
            if (!allowed.Contains(uri.Host)) return null;
            var addresses = await Resolve(uri.Host, token);
            if (addresses.Length == 0 || !addresses.All(PluginNetwork.IsPublic)) return null;

            using var client = new HttpClient(TestHandler?.Invoke() ?? Handler(addresses, checkDeadline, token));
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (secret != null && !request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + secret))
                return null;
            checkDeadline();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            checkDeadline();
            int status = (int)response.StatusCode;
            if (status is 300 or 301 or 302 or 303 or 307 or 308 && response.Headers.Contains("Location"))
            {
                var location = response.Headers.Location?.OriginalString;
                if (location == null || !ValidText(location) || !Uri.TryCreate(uri, location, out var next))
                    return null;
                var target = Parse(next.OriginalString);
                if (target == null || secret != null && target.Host != uri.Host) return null;
                uri = target;
                continue;
            }

            if (status is < 100 or > 599 || response.Content.Headers.ContentLength > MaxBody ||
                response.Content.Headers.ContentEncoding.Count != 0) return null;
            using var stream = await response.Content.ReadAsStreamAsync(token);
            var bytes = new byte[MaxBody + 1];
            int count = 0;
            while (count < bytes.Length)
            {
                checkDeadline();
                int read = await stream.ReadAsync(bytes.AsMemory(count), token);
                if (read == 0) break;
                count += read;
            }
            if (count > MaxBody) return null;
            var body = Utf8.GetString(bytes, 0, count);
            return secret != null && body.Contains(secret, StringComparison.Ordinal) ? null : new(status, body);
        }
        return null;
    }
}
