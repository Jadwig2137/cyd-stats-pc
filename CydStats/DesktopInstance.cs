namespace CydStats;

// Creating the named event elects one dashboard and also gives later launches
// a way to request activation, even before the first window has loaded.
public sealed class DesktopInstance : IDisposable
{
    readonly EventWaitHandle activation;
    RegisteredWaitHandle? listener;
    public bool IsPrimary { get; }

    public DesktopInstance(bool tray, string name = "CydStats.v3.Desktop")
    {
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, name,
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true },
            out bool created);
        IsPrimary = created;
        if (!created && !tray) activation.Set();
    }

    public void Listen(Action restore)
    {
        if (!IsPrimary || listener != null) throw new InvalidOperationException();
        listener = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => restore(),
            null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        listener?.Unregister(null);
        activation.Dispose();
    }
}
