using System.Buffers;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace CydStats;

public sealed class AgentEventReceiver : IAsyncDisposable
{
    public const string Address = "http://127.0.0.1:8766/agent";
    const int MaxBody = 65_536;

    readonly AgentStateTracker tracker;
    readonly byte[] authorization;
    readonly int port;
    readonly SemaphoreSlim lifecycle = new(1, 1);
    WebApplication? app;
    bool disposed;

    public AgentEventReceiver(AgentStateTracker tracker, string token) : this(tracker, token, 8766) { }

    // Port zero gives tests a private ephemeral endpoint.
    public AgentEventReceiver(AgentStateTracker tracker, string token, int port)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ValidateToken(token);
        this.tracker = tracker;
        this.port = port;
        authorization = Encoding.ASCII.GetBytes("Bearer " + token);
    }

    public static string CreateToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    internal static void ValidateToken(string token)
    {
        if (token is not { Length: 64 } || token.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new ArgumentException("The agent token must contain 64 lowercase hex characters.", nameof(token));
    }

    public async Task<Uri> StartAsync()
    {
        await lifecycle.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (app is not null && !app.Lifetime.ApplicationStopping.IsCancellationRequested)
                return Endpoint(app);
            await StopCore();

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                Args = [],
                ContentRootPath = AppContext.BaseDirectory
            });
            builder.Configuration.Sources.Clear();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Listen(IPAddress.Loopback, port, listener => listener.Protocols = HttpProtocols.Http1);
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = MaxBody;
                options.Limits.MaxConcurrentConnections = 32;
                options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(2);
            });
            var host = builder.Build();
            var gate = new object();
            var stopping = host.Lifetime.ApplicationStopping;
            stopping.Register(() =>
            {
                lock (gate)
                    tracker.DropNativeNeedsYou();
            });
            host.Run(context => Receive(context, stopping, input =>
            {
                lock (gate)
                {
                    // A connector must be able to retry an update that did not reach the tracker.
                    if (stopping.IsCancellationRequested)
                        return 503;
                    return tracker.Accept(input.Session, input.Project, input.Status, input.Subagent, input.Revision)
                        ? 204 : 400;
                }
            }));

            try
            {
                await host.StartAsync();
                app = host;
                return Endpoint(host);
            }
            catch
            {
                await host.StopAsync();
                await host.DisposeAsync();
                throw;
            }
        }
        finally { lifecycle.Release(); }
    }

    static Uri Endpoint(WebApplication host) => new(new Uri(host.Urls.Single()), "/agent");

    public async Task StopAsync()
    {
        await lifecycle.WaitAsync();
        try { await StopCore(); }
        finally { lifecycle.Release(); }
    }

    async Task StopCore()
    {
        if (app is not { } host)
            return;
        app = null;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        host.Lifetime.StopApplication();
        try { await host.StopAsync(limit.Token); }
        finally { await host.DisposeAsync(); }
    }

    public async ValueTask DisposeAsync()
    {
        await lifecycle.WaitAsync();
        try
        {
            disposed = true;
            await StopCore();
        }
        finally { lifecycle.Release(); }
    }

    async Task Receive(HttpContext context, CancellationToken stopping, Func<AgentEventInput, int> accept)
    {
        var request = context.Request;
        if (context.Features.Get<IHttpRequestFeature>()?.RawTarget != "/agent")
            context.Response.StatusCode = 404;
        else if (request.Method != "POST")
        {
            context.Response.Headers.Allow = "POST";
            context.Response.StatusCode = 405;
        }
        else if (request.Headers.Authorization.Count != 1 || !Authorized(request.Headers.Authorization[0]))
            context.Response.StatusCode = 401;
        else if (request.ContentLength > MaxBody)
            context.Response.StatusCode = 413;
        else if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ||
            !type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            context.Response.StatusCode = 400;
        else
            context.Response.StatusCode = await ReadEvent(request, stopping, accept);
        if (context.Response.StatusCode is 413 or 408 or 503)
            context.Response.Headers.Connection = "close";
    }

    bool Authorized(string? header)
    {
        if (header?.Length != authorization.Length)
            return false;
        Span<byte> supplied = stackalloc byte[authorization.Length];
        for (int i = 0; i < supplied.Length; i++)
        {
            if (header[i] > 127)
                return false;
            supplied[i] = (byte)header[i];
        }
        return CryptographicOperations.FixedTimeEquals(supplied, authorization);
    }

    static async Task<int> ReadEvent(HttpRequest request, CancellationToken stopping, Func<AgentEventInput, int> accept)
    {
        // The application limit counts decoded body bytes, excluding chunk framing.
        if (request.ContentLength is null &&
            request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            size.MaxRequestBodySize = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.HttpContext.RequestAborted, stopping);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MaxBody);
        try
        {
            int length = 0;
            while (length < MaxBody)
            {
                int count = await request.Body.ReadAsync(buffer.AsMemory(length, MaxBody - length), timeout.Token);
                if (count == 0) break;
                length += count;
            }
            if (length == MaxBody && await request.Body.ReadAsync(new byte[1], timeout.Token) != 0)
                return 413;
            stopping.ThrowIfCancellationRequested();
            var input = AgentEventInput.Parse(buffer.AsMemory(0, length));
            return input is null ? 204 : accept(input);
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException error) { return error.StatusCode; }
        catch (OperationCanceledException) { return stopping.IsCancellationRequested ? 503 : 408; }
        catch (IOException) { return stopping.IsCancellationRequested ? 503 : 400; }
        catch (System.Text.Json.JsonException) { return 400; }
        catch (DecoderFallbackException) { return 400; }
        catch (InvalidOperationException) { return 400; }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}
