using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CydStats;

// Knows whether this Windows user is away behind the lock screen. The worst mistake would be to stay on locked
// while somebody works, so every doubt counts as unlocked, and a lost event is noticed by asking Windows.
public sealed class SessionLock : IDisposable
{
    readonly Lock gate = new();
    readonly Func<bool?> ask;
    readonly Action<SessionSwitchEventHandler> detach;
    readonly Action<string>? log;
    volatile bool away, locked; // What the events say, and what the display is told.
    volatile int events;
    int contradictions;

    public bool Locked => locked;
    // Raised on the thread that noticed it.
    public event Action? Changed;

    // The parameters replace Windows in tests. A true answer means locked, null means unknown.
    public SessionLock(Func<bool?>? ask = null, Action<SessionSwitchEventHandler>? attach = null,
        Action<SessionSwitchEventHandler>? detach = null, Action<string>? log = null)
    {
        this.ask = ask ?? AskWindows;
        this.log = log;
        this.detach = detach ?? (x => SystemEvents.SessionSwitch -= x);
        try { (attach ?? (x => SystemEvents.SessionSwitch += x))(Switched); }
        catch (Exception ex) when (ex is InvalidOperationException or ExternalException)
        {
            // Without events nobody would report the unlock.
            log?.Invoke("Clock while locked is unavailable: " + ex.Message);
            return;
        }
        Update("app start");
    }

    void Switched(object sender, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            // After a disconnect the screen belongs to another user or to nobody.
            case SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect:
                Set(true, e.Reason.ToString());
                break;
            case SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLogon:
                Set(false, e.Reason.ToString());
                break;
            // Back, but maybe still at the lock screen.
            case SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect:
                Update(e.Reason.ToString());
                break;
        }
    }

    // An answer of Windows is dropped if an event arrived during the question, because the event is newer.
    void Set(bool value, string cause, int? asked = null)
    {
        lock (gate)
        {
            if (asked != null && asked != events) return;
            events++;
            contradictions = 0;
            away = value;
            if (locked == value) return;
            locked = value;
        }
        Report(value, cause);
    }

    void Update(string cause)
    {
        var (answer, asked) = Ask();
        Set(answer == true, $"{cause}, Windows says {answer switch { true => "locked", false => "unlocked", _ => "unknown" }}", asked);
    }

    // The log has to explain later why the clock came or went.
    void Report(bool value, string cause)
    {
        Changed?.Invoke();
        log?.Invoke($"PC {(value ? "locked" : "unlocked")} ({cause}).");
    }

    // Called about once per second. While the events say locked, Windows may know better: an unlock can get lost.
    public void Refresh()
    {
        if (!away) return;
        var (answer, asked) = Ask();
        bool value;
        lock (gate)
        {
            if (asked != events || answer == null) return;
            contradictions = answer == true ? 0 : contradictions + 1;
            // Right after the event Windows may still give the old answer once.
            value = answer == true || locked && contradictions < 2;
            if (locked == value) return;
            locked = value;
        }
        Report(value, value ? "no event, Windows says locked again" : "no event, Windows said unlocked twice");
    }

    (bool? Answer, int Asked) Ask()
    {
        int asked = events;
        try { return (ask(), asked); }
        catch (Exception) { return (null, asked); }
    }

    // The event is static and would keep this object alive.
    public void Dispose() => detach(Switched);

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", ExactSpelling = true)]
    static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr memory);

    // The first fields of WTSINFOEXW. Its data starts at 8, because it contains 64-bit times.
    internal static (int Level, int Session, int State, int Flags)? Query()
    {
        const int currentSession = -1, sessionInfoEx = 25;
        if (!WTSQuerySessionInformation(IntPtr.Zero, currentSession, sessionInfoEx, out var buffer, out int bytes)) return null;
        try
        {
            return bytes < 20 ? null : (Marshal.ReadInt32(buffer), Marshal.ReadInt32(buffer, 8),
                Marshal.ReadInt32(buffer, 12), Marshal.ReadInt32(buffer, 16));
        }
        finally { WTSFreeMemory(buffer); }
    }

    // Windows 7 had the two flags the wrong way round, but .NET 10 does not run there.
    internal static bool? Meaning(int level, int state, int flags)
    {
        const int active = 0, disconnected = 4, lockedFlag = 0, unlockedFlag = 1;
        if (level != 1) return null;
        if (state == disconnected || flags == lockedFlag) return true;
        return state == active && flags == unlockedFlag ? false : null;
    }

    public static bool? AskWindows() => Query() is { } x ? Meaning(x.Level, x.State, x.Flags) : null;
}
