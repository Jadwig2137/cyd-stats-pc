using System.Collections.Concurrent;
using System.Windows.Threading;

namespace CydStats;

// Sends the lyric pictures that the display orders. The sender loop calls all of it, and nothing here waits:
// the lines are drawn on a thread of their own. Without a picture the display shows romaji.
public sealed class PictureDelivery : IDisposable
{
    const int Soon = 50, Idle = 1000, Deadline = 1500, Kept = 64;
    // The largest picture takes 42 ms on the wire, and the gap between two spectrum frames is often shorter
    // because Windows wakes the loop late. A frame that comes up to 20 ms later does not show, a missing line does.
    const int Enough = 25;
    readonly Transport link;
    readonly Func<long> clock;
    readonly Action<string> log;
    readonly Action<Action> run;
    readonly Func<uint, string, PictureOrder, int, byte[]> draw;
    readonly BlockingCollection<Action> jobs = [];
    // Oldest first. A chorus and a jump back in the song find their pictures here.
    readonly List<(Key Key, Task<byte[]> Picture)> drawn = [];
    readonly HashSet<Key> unusable = [];
    List<Key> queue = [];
    Thread? thread;
    Task<byte[]>? pending;
    Key sending;
    int? connection;
    long started;
    bool held = true, failed;

    // What makes two pictures the same.
    record struct Key(uint Id, int Kind, int Set, int Width, int Size, int Height, int Small, bool Center);

    public PictureDelivery(Transport link, Func<long> clock, Action<string> log, Action<Action>? run = null,
        Func<uint, string, PictureOrder, int, byte[]>? draw = null)
    {
        (this.link, this.clock, this.log) = (link, clock, log);
        this.run = run ?? Enqueue;
        this.draw = draw ?? LyricArt.Draw;
    }

    public bool Busy => pending != null;
    internal Task? Pending => pending;
    public bool Waiting => !held && queue.Count > 0;
    // A picture could go out right now.
    public bool Ready => Waiting && queue.Any(x => Find(x)?.IsCompleted == true);

    // The display repeats its order with every answer, so an older one no longer counts.
    public void Accepted(byte[] reply, IReadOnlyList<LyricLine>? lines)
    {
        if (connection != link.Connection)
        {
            Drop();
            unusable.Clear();
            connection = link.Connection;
        }
        held = false;
        queue = [];
        if (lines == null || PictureOrder.Read(reply) is not { } order) return;
        foreach (var (id, kind) in order.Need)
        {
            var key = new Key(id, kind, order.Set, order.Width, order.Size, order.Height, order.Small, order.Center);
            if (unusable.Contains(key) || queue.Contains(key) || pending != null && key == sending
                || lines.FirstOrDefault(x => x.Id == id)?.Original is not { } text) continue;
            queue.Add(key);
            if (Find(key) != null) continue;
            var picture = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (drawn.Count == Kept) drawn.RemoveAt(0);
            drawn.Add((key, picture.Task));
            run(() =>
            {
                try { picture.SetResult(draw(id, text, order, kind)); }
                catch (Exception ex) { picture.SetException(ex); }
            });
        }
    }

    public void Failed()
    {
        Drop();
        (queue, held) = ([], true);
    }

    // Called with the time left before the next scheduled write. Returns when to call again at the latest.
    public int Pump(int free)
    {
        if (pending != null) Finish(pending);
        if (pending == null && !held && connection == link.Connection) Next(free);
        return pending != null || Waiting ? Soon : Idle;
    }

    void Next(int free)
    {
        while (queue.FindIndex(x => Find(x) is null or { IsCompleted: true }) is >= 0 and var at)
        {
            var key = queue[at];
            var picture = Find(key);
            if (picture is not { IsCompletedSuccessfully: true })
            {
                queue.RemoveAt(at);
                if (picture == null) continue; // Pushed out by newer ones. The display will order it again.
                unusable.Add(key);
                // The exception could contain the line.
                if (!failed) log($"Lyrics: a line could not be drawn ({picture.Exception!.InnerException!.GetType().Name}).");
                failed = true;
                continue;
            }
            if (free < Math.Min(Enough, PluginDelivery.Room(picture.Result.Length))) return;
            queue.RemoveAt(at);
            (sending, started) = (key, clock());
            // Telemetry finds a lost connection by itself.
            try { pending = link.Begin(Op.Lyric, picture.Result); }
            catch (Exception) { Failed(); }
            return;
        }
    }

    void Finish(Task<byte[]> task)
    {
        link.Poll();
        if (!task.IsCompleted && clock() - started < Deadline) return;
        // The display would refuse it again. A lost one stays in its next order.
        if (task.Exception?.InnerException is InvalidDataException) unusable.Add(sending);
        Drop();
    }

    void Drop()
    {
        if (pending != null) link.Abandon();
        pending = null;
    }

    Task<byte[]>? Find(Key key)
    {
        foreach (var (known, picture) in drawn) if (known == key) return picture;
        return null;
    }

    void Enqueue(Action job)
    {
        if (thread == null)
        {
            thread = new Thread(() =>
            {
                foreach (var next in jobs.GetConsumingEnumerable()) next();
                // WPF ties a dispatcher to every thread that draws.
                Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
            }) { IsBackground = true, Name = "Lyric pictures" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        jobs.Add(job);
    }

    public void Dispose()
    {
        Drop();
        jobs.CompleteAdding();
    }
}
