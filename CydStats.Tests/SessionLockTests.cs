using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Win32;
using static Microsoft.Win32.SessionSwitchReason;

namespace CydStats.Tests;

public class SessionLockTests
{
    // Windows as the tests need it: it raises events and answers whether the session is locked.
    sealed class FakeWindows
    {
        public SessionSwitchEventHandler? Handlers;
        public Func<bool?> Answer = () => false;
        public int Asked;
        public readonly List<string> Log = [];
        public SessionLock Open() => new(() => { Asked++; return Answer(); }, h => Handlers += h, h => Handlers -= h, Log.Add);
        public void Raise(SessionSwitchReason reason) => Handlers?.Invoke(this, new(reason));
    }

    [Fact]
    public void FollowsLockingAndUnlocking()
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        var seen = new List<bool>();
        session.Changed += () => seen.Add(session.Locked);
        Assert.False(session.Locked);
        windows.Answer = () => null; // These two events need no answer.
        windows.Raise(SessionSwitchReason.SessionLock);
        Assert.True(session.Locked);
        windows.Raise(SessionSwitchReason.SessionLock);
        windows.Raise(SessionRemoteControl);
        Assert.True(session.Locked);
        windows.Raise(SessionUnlock);
        windows.Raise(SessionUnlock);
        Assert.Equal([true, false], seen);
    }

    [Theory]
    [InlineData(ConsoleDisconnect, ConsoleConnect)]
    [InlineData(RemoteDisconnect, RemoteConnect)]
    [InlineData(ConsoleDisconnect, RemoteConnect)]
    [InlineData(RemoteDisconnect, ConsoleConnect)]
    public void AnotherUserCountsAsLockedUntilThisOneIsBack(SessionSwitchReason away, SessionSwitchReason back)
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        // Back at the lock screen, and then signed in.
        windows.Answer = () => true;
        windows.Raise(away);
        Assert.True(session.Locked);
        windows.Raise(back);
        Assert.True(session.Locked);
        windows.Raise(SessionUnlock);
        Assert.False(session.Locked);
        // Back without a lock screen: no unlock follows.
        windows.Raise(away);
        Assert.True(session.Locked);
        windows.Answer = () => false;
        windows.Raise(back);
        Assert.False(session.Locked);
        // Signing in always means that somebody is there.
        windows.Raise(away);
        windows.Answer = () => true;
        windows.Raise(SessionLogon);
        Assert.False(session.Locked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnknownAnswerCountsAsUnlocked(bool throws)
    {
        var windows = new FakeWindows { Answer = () => throws ? throw new EntryPointNotFoundException() : null };
        using var session = windows.Open();
        Assert.False(session.Locked);
        windows.Raise(SessionSwitchReason.SessionLock);
        windows.Raise(ConsoleDisconnect);
        Assert.True(session.Locked);
        // It does not contradict the event that said locked.
        for (int i = 0; i < 5; i++) session.Refresh();
        Assert.True(session.Locked);
        windows.Raise(ConsoleConnect);
        Assert.False(session.Locked);
    }

    [Fact]
    public void StartAsksWindows()
    {
        var windows = new FakeWindows { Answer = () => true };
        using var session = windows.Open();
        Assert.True(session.Locked);
        windows.Raise(SessionUnlock);
        Assert.False(session.Locked);
    }

    // The answer may be older than an event that arrives on another thread meanwhile.
    [Fact]
    public void EventDuringTheQuestionWins()
    {
        var windows = new FakeWindows();
        windows.Answer = () => { windows.Raise(SessionUnlock); return true; };
        using var session = windows.Open();
        Assert.False(session.Locked);
        windows.Raise(ConsoleConnect);
        Assert.False(session.Locked);
        windows.Raise(SessionSwitchReason.SessionLock);
        session.Refresh();
        Assert.False(session.Locked);
    }

    [Theory]
    [InlineData(SessionSwitchReason.SessionLock)]
    [InlineData(ConsoleDisconnect)]
    public void LostUnlockIsNoticedByAsking(SessionSwitchReason reason)
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        windows.Raise(reason);
        // The first answer may still be from before the lock.
        session.Refresh();
        Assert.True(session.Locked);
        session.Refresh();
        Assert.False(session.Locked);
        // Windows says locked again, although no event came.
        windows.Answer = () => true;
        session.Refresh();
        Assert.True(session.Locked);
        windows.Answer = () => false;
        session.Refresh();
        windows.Answer = () => true;
        session.Refresh();
        windows.Answer = () => false;
        session.Refresh();
        Assert.True(session.Locked); // Never two in a row.
        session.Refresh();
        Assert.False(session.Locked);
        windows.Raise(reason);
        Assert.True(session.Locked);
    }

    [Fact]
    public void UnlockedPcIsNeverAskedAndCannotBecomeLockedByAnAnswer()
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        windows.Answer = () => true;
        int asked = windows.Asked;
        for (int i = 0; i < 5; i++) session.Refresh();
        Assert.False(session.Locked);
        Assert.Equal(asked, windows.Asked);
    }

    // These lines have to explain on a real PC why the clock came or went.
    [Fact]
    public void LogsTheCauseOfEveryChangeOnce()
    {
        var windows = new FakeWindows { Answer = () => true };
        using var session = windows.Open();
        windows.Raise(SessionUnlock);
        windows.Raise(SessionUnlock);
        windows.Raise(SessionSwitchReason.SessionLock);
        windows.Raise(ConsoleDisconnect);
        windows.Raise(ConsoleConnect);
        for (int i = 0; i < 5; i++) session.Refresh();
        windows.Answer = () => false;
        for (int i = 0; i < 5; i++) session.Refresh();
        windows.Answer = () => true;
        for (int i = 0; i < 5; i++) session.Refresh();
        windows.Answer = () => null;
        windows.Raise(RemoteConnect);
        windows.Raise(RemoteDisconnect);
        windows.Answer = () => false;
        windows.Raise(ConsoleConnect);
        Assert.Equal(["PC locked (app start, Windows says locked).",
            "PC unlocked (SessionUnlock).",
            "PC locked (SessionLock).",
            "PC unlocked (no event, Windows said unlocked twice).",
            "PC locked (no event, Windows says locked again).",
            "PC unlocked (RemoteConnect, Windows says unknown).",
            "PC locked (RemoteDisconnect).",
            "PC unlocked (ConsoleConnect, Windows says unlocked)."], windows.Log);
    }

    [Fact]
    public void HandlerIsRemovedAtTheEnd()
    {
        var windows = new FakeWindows();
        var session = windows.Open();
        Assert.Single(windows.Handlers!.GetInvocationList());
        session.Dispose();
        session.Dispose();
        Assert.Null(windows.Handlers);
    }

    [Fact]
    public void WithoutEventsThePcStaysUnlocked()
    {
        var log = new List<string>();
        using var session = new SessionLock(() => true, _ => throw new InvalidOperationException("no window"), _ => { }, log.Add);
        Assert.False(session.Locked);
        Assert.Single(log);
    }

    [Theory]
    [InlineData(1, 0, 0, true)]
    [InlineData(1, 0, 1, false)]
    [InlineData(1, 0, -1, null)]
    [InlineData(1, 4, 1, true)] // Disconnected: another user has the screen.
    [InlineData(1, 4, -1, true)]
    [InlineData(1, 1, 1, null)] // Connected, but nobody is signed in.
    [InlineData(2, 0, 0, null)]
    public void ReadsTheAnswerOfWindows(int level, int state, int flags, bool? locked) =>
        Assert.Equal(locked, SessionLock.Meaning(level, state, flags));

    // Whether this session is locked depends on the PC, but its number proves that the fields are where they should be.
    [Fact]
    public void AsksTheRealWindows()
    {
        var (level, session, state, flags) = Assert.IsType<(int, int, int, int)>(SessionLock.Query());
        Assert.Equal(1, level);
        Assert.Equal(System.Diagnostics.Process.GetCurrentProcess().SessionId, session);
        Assert.InRange(state, 0, 9);
        Assert.InRange(flags, -1, 1);
        Assert.Equal(SessionLock.Meaning(level, state, flags), SessionLock.AskWindows());
    }

    sealed class Board(Action<bool> telemetry) : IUsb
    {
        public string Port => "COM3";
        public byte[] Request(Op type, byte[] data, CancellationToken ct)
        {
            if (type == Op.Telemetry) telemetry((bool)JsonNode.Parse(data)!["locked"]!);
            return [];
        }
        public void Dispose() { }
    }

    static Settings Quiet(bool whileLocked = true) => new() { Connection = { Mode = "usb_only" }, Sensors = { LhmEnabled = false },
        Music = { Spectrum = false }, Time = { WhileLocked = whileLocked } };

    // Runs the real loop for five simulated seconds. At is called whenever the clock has moved, during is called while a packet is sent.
    static async Task<List<(long At, bool Locked)>> Loop(SessionLock? session, Settings settings, Action<long>? at = null, Action<long>? during = null,
        Action<long>? attempt = null)
    {
        long now = 0;
        var packets = new List<(long, bool)>();
        using var stop = new CancellationTokenSource();
        var sender = new Sender(settings, _ => { }, _ => { }, () => null)
        {
            Session = session,
            Player = _ => Task.FromResult(new Track(new())),
            Connect = command => new Transport(settings, command, factory: _ =>
            {
                attempt?.Invoke(now);
                return new Board(locked =>
                {
                    packets.Add((now, locked));
                    during?.Invoke(now);
                });
            }),
            Pace = new(() => now, async (ms, ct) =>
            {
                // An event ends the pause.
                bool changed = false;
                void Woken() => changed = true;
                if (session != null) session.Changed += Woken;
                for (int i = 0; i < ms && !changed; i++) at?.Invoke(++now);
                if (at == null) now += ms;
                if (session != null) session.Changed -= Woken;
                if (now >= 5000) stop.Cancel();
                await Task.Yield();
            })
        };
        await sender.Run(stop.Token).WaitAsync(TimeSpan.FromSeconds(30));
        return packets;
    }

    [Fact]
    public async Task ChangeGoesOutAtOnceAndTheRegularClockContinues()
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        windows.Answer = () => true;
        var packets = await Loop(session, Quiet(), at: now =>
        {
            if (now == 1300) windows.Raise(SessionSwitchReason.SessionLock);
            if (now == 3400) windows.Raise(SessionUnlock);
        });
        Assert.Equal([(0, false), (1000, false), (1300, true), (2000, true), (3000, true), (3400, false), (4000, false)], packets);
    }

    [Fact]
    public async Task ChangeDuringAnotherPacketFollowsIt()
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        windows.Answer = () => true;
        var packets = await Loop(session, Quiet(), during: now =>
        {
            if (now == 1000) windows.Raise(SessionSwitchReason.SessionLock);
            if (now == 3000) windows.Raise(SessionUnlock);
        });
        Assert.Equal([(0, false), (1000, false), (1000, true), (2000, true), (3000, true), (3000, false), (4000, false)], packets);
    }

    [Fact]
    public async Task LostUnlockDoesNotReachTheDisplayForLong()
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        windows.Answer = () => true;
        var packets = await Loop(session, Quiet(), at: now =>
        {
            if (now == 500) windows.Raise(SessionSwitchReason.SessionLock);
            if (now == 1500) windows.Answer = () => false;
        });
        Assert.Equal([(0, false), (500, true), (1000, true), (2000, true), (3000, false), (4000, false)], packets);
    }

    [Fact]
    public async Task MissingBoardIsSearchedOnlyOnceMoreForAChange()
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        windows.Answer = () => true;
        var attempts = new List<long>();
        await Loop(session, Quiet(), at: now =>
        {
            if (now == 1300) windows.Raise(SessionSwitchReason.SessionLock);
            if (now == 3400) windows.Raise(SessionUnlock);
        }, attempt: now => { attempts.Add(now); throw new IOException("CYD not found."); });
        Assert.Equal([0, 1000, 1300, 2000, 3000, 3400, 4000], attempts);
    }

    [Fact]
    public async Task TurnedOffTheDisplayNeverHearsOfIt()
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        windows.Answer = () => true;
        var packets = await Loop(session, Quiet(false), at: now => { if (now == 1300) windows.Raise(SessionSwitchReason.SessionLock); });
        Assert.True(session.Locked);
        Assert.Equal([0, 1000, 2000, 3000, 4000], packets.Select(x => x.At));
        Assert.All(packets, x => Assert.False(x.Locked));
        Assert.All(await Loop(null, Quiet()), x => Assert.False(x.Locked));
    }

    // Saving restarts the sender, and the lock outlives it.
    [Fact]
    public async Task SettingChangedWhileLockedCountsFromTheFirstPacket()
    {
        var windows = new FakeWindows { Answer = () => true };
        using var session = windows.Open();
        Assert.All(await Loop(session, Quiet()), x => Assert.True(x.Locked));
        Assert.All(await Loop(session, Quiet(false)), x => Assert.False(x.Locked));
        Assert.All(await Loop(session, Quiet()), x => Assert.True(x.Locked));
        windows.Raise(SessionUnlock);
        Assert.All(await Loop(session, Quiet()), x => Assert.False(x.Locked));
    }

    // With the real clock: the event ends the wait for the next regular packet.
    [Fact]
    public async Task EventWakesTheSender()
    {
        var windows = new FakeWindows();
        using var session = windows.Open();
        var packets = Channel.CreateUnbounded<(bool Locked, long At)>();
        var settings = Quiet();
        int polls = 0;
        var sender = new Sender(settings, _ => { }, _ => { }, () => null)
        {
            Session = session,
            // A finished poll would wake the sender too. The sender cancels a hanging one, which wakes nobody.
            Player = async ct =>
            {
                if (Interlocked.Increment(ref polls) > 1) await Task.Delay(Timeout.Infinite, ct);
                return new(new());
            },
            Connect = command => new Transport(settings, command, factory: _ => new Board(locked =>
                packets.Writer.TryWrite((locked, Environment.TickCount64))))
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var running = Task.Run(() => sender.Run(stop.Token));
        await packets.Reader.ReadAsync(stop.Token);
        long fastest = long.MaxValue;
        // A busy machine may delay some of the attempts.
        for (int i = 0; i < 8 && fastest > 400; i++)
        {
            bool locked = i % 2 == 0;
            await packets.Reader.ReadAsync(stop.Token);
            windows.Answer = () => locked;
            long raised = Environment.TickCount64;
            windows.Raise(locked ? SessionSwitchReason.SessionLock : SessionUnlock);
            while (true)
            {
                var packet = await packets.Reader.ReadAsync(stop.Token);
                if (packet.Locked != locked) continue;
                fastest = Math.Min(fastest, packet.At - raised);
                break;
            }
        }
        stop.Cancel();
        await running;
        Assert.InRange(fastest, 0, 400);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MessageCarriesTheLockAtItsTop(bool locked)
    {
        var message = JsonNode.Parse(Sender.Payload(Sample.Empty, new(), new(), 1, null, locked))!.AsObject();
        Assert.Equal(locked, (bool)message["locked"]!);
        Assert.Equal(2, (int)message["version"]!);
    }
}
