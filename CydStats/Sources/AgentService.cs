namespace CydStats;

// Receives agent events while the agent status plugin is on.
// A problem here is only shown on the Plugins page. Everything else in the app keeps working.
public sealed class AgentService : IAsyncDisposable
{
    readonly string tokenFile;
    readonly int port;
    readonly SemaphoreSlim single = new(1, 1);
    AgentEventReceiver? receiver;
    string? token;
    volatile string error = "";
    volatile bool wanted;
    bool closed;

    // Creating it touches no files.
    public AgentService(string tokenFile, string claudeFolder, string openCodeFolder, int port = 8766)
    {
        this.tokenFile = tokenFile;
        this.port = port;
        Connections = [new ClaudeConnection(claudeFolder), new OpenCodeLink(openCodeFolder)];
    }

    public AgentStateTracker Tracker { get; init; } = new();
    public string Address => $"http://127.0.0.1:{port}/agent";
    public string Error => error;
    internal IReadOnlyList<AgentConnection> Connections { get; }

    // Raised on a background thread when the error changed.
    public event Action? Changed;

    // Never throws. Calling it again with the same value retries after a failure.
    public Task SetEnabledAsync(bool enabled)
    {
        wanted = enabled;
        return Task.Run(Update);
    }

    async Task Update()
    {
        await single.WaitAsync();
        string before = error;
        bool changed;
        try
        {
            // A quick off and on leaves two updates waiting. Both follow the latest choice.
            if (wanted && !closed) await Start();
            else await Stop();
            error = "";
        }
        catch (Exception ex) { error = Explain(ex); }
        finally
        {
            changed = error != before;
            single.Release();
        }
        if (changed) Changed?.Invoke();
    }

    async Task Start()
    {
        if (receiver != null) return;
        var next = new AgentEventReceiver(Tracker, Token(), port);
        try { await next.StartAsync(); }
        catch
        {
            await next.DisposeAsync();
            throw;
        }
        receiver = next;
    }

    async Task Stop()
    {
        if (receiver is not { } current) return;
        receiver = null;
        try { await current.DisposeAsync(); }
        finally { Tracker.DropUnfinished(); }
    }

    string Token() => token ??= AgentToken.LoadOrCreate(tokenFile);

    string Explain(Exception ex) => "Agent status cannot receive updates. " + (InUse(ex)
        ? $"Another program is using port {port} on this PC. Close it, then choose Try again."
        : ex is IOException or UnauthorizedAccessException
            ? "Windows could not open its key file or the local port. Choose Try again."
            : "The local connection could not start. Choose Try again.");

    static bool InUse(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse
                or System.Net.Sockets.SocketError.AccessDenied }) return true;
        return false;
    }

    // These read files of the tools, so call them away from the window's thread.
    internal async Task<IReadOnlyList<AgentLinkStatus>> StatusAsync() => await WithToken(key =>
        Connections.Select(connection => connection.Status(Address, key)).ToArray());
    internal Task<AgentEdit> PreviewConnectAsync(AgentConnection connection) =>
        WithToken(key => connection.PreviewConnect(Address, key));

    // The backup keeps the old key, so that key ends with the last connection. Returns the path of the backup.
    internal Task<string?> DisconnectAsync(AgentEdit edit) => Task.Run(async () =>
    {
        string? backup = edit.Apply();
        await single.WaitAsync();
        try
        {
            if (Connections.Any(connection => connection.MayHoldKey)) return backup;
            try { token = AgentToken.Create(tokenFile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("Disconnected, but Windows could not save a new key, so the key in the backup still works. " +
                    "To try again, choose Connect and then Disconnect.", ex);
            }
            try { await Stop(); }
            catch (Exception) { } // The old receiver is gone anyway, and Update reports a port that stays taken.
        }
        finally { single.Release(); }
        await Update();
        return backup;
    });

    Task<T> WithToken<T>(Func<string, T> work) => Task.Run(async () =>
    {
        string key;
        await single.WaitAsync();
        try { key = Token(); }
        finally { single.Release(); }
        return work(key);
    });

    public async ValueTask DisposeAsync()
    {
        await single.WaitAsync();
        try
        {
            closed = true;
            await Stop();
        }
        finally { single.Release(); }
    }
}