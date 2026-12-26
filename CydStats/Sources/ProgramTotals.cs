using System.Text;

namespace CydStats;

internal sealed class ProgramTotals(long timestampFrequency, int processorCount)
{
    const long MaxMemory = 9007199254740991;
    const int MaxPrograms = 32;
    Dictionary<int, ProgramProcess> previous = [];
    long lastTime;

    sealed class Group
    {
        public double? Cpu;
        public long Memory;
        public readonly Dictionary<string, double> Engines = new(StringComparer.Ordinal);
    }

    public IReadOnlyList<ProgramUsage> Combine(ProgramSample sample, long timestamp)
    {
        var groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        var running = new Dictionary<int, ProgramProcess>();
        var comparable = new Dictionary<int, Group>();
        double elapsed = (timestamp - lastTime) / (double)timestampFrequency;
        foreach (var process in sample.Processes)
        {
            string name = CleanName(process.Name);
            if (name.Length == 0) continue;
            running.Add(process.Id, process);
            if (!groups.TryGetValue(name, out var group)) groups.Add(name, group = new Group());
            group.Memory = Math.Min(MaxMemory, group.Memory + Math.Clamp(process.WorkingSet, 0, MaxMemory));

            if (!previous.TryGetValue(process.Id, out var old) || old.Started != process.Started) continue;
            comparable.Add(process.Id, group);
            if (elapsed > 0 && process.CpuTicks >= old.CpuTicks)
            {
                double cpu = 100d * (process.CpuTicks - old.CpuTicks) / TimeSpan.TicksPerSecond / elapsed / processorCount;
                group.Cpu = Math.Min(100, (group.Cpu ?? 0) + cpu);
            }
        }
        previous = running;
        lastTime = timestamp;

        if (sample.Engines != null)
            foreach (var engine in sample.Engines)
                if (comparable.TryGetValue(engine.ProcessId, out var group))
                    group.Engines[engine.Engine] = group.Engines.GetValueOrDefault(engine.Engine) + engine.Percent;

        // Different engines can run in parallel. Use the busiest engine rather than adding them all.
        var programs = groups.Select(pair => new ProgramUsage(ShortName(pair.Key), pair.Value.Cpu,
            pair.Value.Engines.Count == 0 ? null : Math.Min(100, pair.Value.Engines.Values.Max()),
            pair.Value.Memory)).ToArray();
        return Leaders(programs);
    }

    static IReadOnlyList<ProgramUsage> Leaders(ProgramUsage[] programs)
    {
        if (programs.Length == 0) return [];
        var cpu = programs.OrderByDescending(p => p.CpuPercent).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
        var gpu = programs.OrderByDescending(p => p.GpuPercent).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
        var memory = programs.OrderByDescending(p => p.MemoryBytes).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
        var leaders = new List<ProgramUsage>();
        var added = new HashSet<ProgramUsage>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < programs.Length && leaders.Count < MaxPrograms; i++)
        {
            if (cpu[i].CpuPercent != null) Add(cpu[i]);
            Add(memory[i]);
            if (gpu[i].GpuPercent != null) Add(gpu[i]);
        }
        return leaders.AsReadOnly();

        void Add(ProgramUsage program)
        {
            if (leaders.Count < MaxPrograms && added.Add(program)) leaders.Add(program);
        }
    }

    static string CleanName(string name) =>
        name.Any(IsControl) ? string.Concat(name.Select(c => IsControl(c) ? ' ' : c)).Trim() : name.Trim();

    static bool IsControl(char c) => c < ' ' || c == '\x7f';

    static string ShortName(string name)
    {
        if (Encoding.UTF8.GetByteCount(name) <= 96) return name;
        int bytes = 0, chars = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > 96) break;
            chars += rune.Utf16SequenceLength;
        }
        return name[..chars].TrimEnd();
    }
}
