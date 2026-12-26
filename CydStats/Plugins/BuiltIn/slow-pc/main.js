const HOLD = 30000;
const QUIET = 600000;
const MAX_GAP = 5000;
const LOST = 60000 + MAX_GAP;
const REFRESH = 5000;
const GB = 1024 ** 3;

// "limit" names both the reading and its limit. "use" is what programs are compared by.
const RESOURCES = [
    { limit: "cpu_percent", use: "cpu_percent", name: "CPU", icon: "cpu" },
    { limit: "gpu_percent", use: "gpu_percent", name: "GPU", icon: "gpu" },
    { limit: "memory_percent", use: "memory_bytes", name: "Memory", icon: "memory" },
    { limit: "gpu_temperature_c", use: "gpu_percent", name: "GPU", icon: "gpu", heat: true }
];

const since = {};
let last = null;
let started = false;
let activated = null;
let active = null;
let measuredAt = null;
let list = [];
let askedAt = null;

// The app turns some characters into longer text, such as Japanese into Latin letters. Count those as 12 bytes.
function shorten(name, max) {
    if (!/[!-~\u00a1-\u017f\u3041-\u3096\u30a1-\u30fa\u4e00-\u9fff]/.test(name)) return "Unreadable name";
    let size = 0, kept = "", short = "";
    for (const c of name) {
        size += c < "\u0080" ? 1 : c < "\u2000" ? 2 : 12;
        if (size > max) return short.trim() + "...";
        kept += c;
        if (size <= max - 3) short = kept;
    }
    return name;
}

function amount(resource, program) {
    const value = program[resource.use];
    if (resource.use !== "memory_bytes") return Math.round(value) + "% " + resource.name;
    return value >= GB ? (value / GB).toFixed(1) + " GB" : Math.round(value / 1024 ** 2) + " MB";
}

function ranked(resource) {
    return list.filter(program => program[resource.use] !== null)
        .sort((a, b) => b[resource.use] - a[resource.use] || (a.name < b.name ? -1 : 1));
}

// A program is only named when it uses a real share and clearly more than the next one.
function standsOut(resource, programs, reading) {
    const first = programs[0][resource.use];
    const share = resource.use === "memory_bytes" ? GB : resource.heat ? 25 : reading / 3;
    return first >= share && (programs.length < 2 || first >= 1.5 * programs[1][resource.use]);
}

function describe(resource, reading, limit) {
    const programs = ranked(resource);
    const known = programs.length > 0 && standsOut(resource, programs, reading);
    const unclear = programs.length ? "No single program stands out." : "No program data, so the cause is unknown.";
    if (resource.heat) return {
        title: `GPU is hot: ${Math.round(reading)} °C`,
        detail: known ? `Likely cause: ${shorten(programs[0].name, 36)}, using ${amount(resource, programs[0])}.` : unclear
    };
    if (!known) return { title: `${resource.name} use is high: ${Math.round(reading)}%`, detail: unclear };
    return {
        title: `${shorten(programs[0].name, 16)} is using ${amount(resource, programs[0])}`,
        detail: `${resource.name} use is over the ${limit}% limit.`
    };
}

function programRows(resource, count) {
    const all = ranked(resource);
    const top = all.filter(program => program[resource.use] >= 1).slice(0, count);
    if (!top.length)
        return [{ type: "pair", label: resource.name, value: all.length ? "Idle" : "No data", icon: resource.icon, color: "muted" }];
    return top.map(program => ({
        type: "pair", label: shorten(program.name, 40), value: amount(resource, program), icon: resource.icon
    }));
}

function page() {
    const [cpu, gpu, memory] = RESOURCES;
    const line = { type: "divider" };
    if (active) {
        const rows = [
            { type: "text", text: active.title, color: "warning" },
            { type: "text", text: active.detail },
            line
        ];
        if (list.length) for (const resource of [cpu, gpu, memory]) rows.push(...programRows(resource, 1));
        return { title: "Slowing the PC", rows };
    }
    if (!list.length) return { title: "Busiest programs", rows: [{ type: "text", text: "Waiting for program data", color: "muted" }] };
    return {
        title: "Busiest programs",
        rows: [...programRows(cpu, 2), line, ...programRows(gpu, 2), line, ...programRows(memory, 2)]
    };
}

// Saved, so that a restart does not cut the quiet time short.
function start(now) {
    started = true;
    try {
        const saved = Number(storage.get("activated") ?? NaN);
        if (Number.isFinite(saved)) activated = saved;
    } catch { }
}

function activate(resource, now) {
    active = { resource, key: String(now) };
    activated = measuredAt = now;
    try { storage.set("activated", String(now)); } catch { }
}

onUpdate(now => {
    if (!started) start(now);
    // The clock was set back. Waiting for the old time could take hours.
    if (activated > now) activated = now;
    if (measuredAt > now) measuredAt = now;
    // After sleep or a long pause nobody knows what happened in between.
    const paused = last === null || now < last || now - last > MAX_GAP;
    last = now;

    const current = readings();
    const limits = current.limits;
    for (const { limit } of RESOURCES) {
        const over = limits !== null && current[limit] !== null && current[limit] > limits[limit];
        since[limit] = !over ? null : paused ? now : since[limit] ?? now;
    }

    const before = active;
    // A short gap is not a recovery. After a long one, such as sleep, the alert says nothing about now.
    const measured = active && limits !== null && current[active.resource.limit] !== null;
    if (active && now - measuredAt >= LOST || measured && since[active.resource.limit] === null) active = null;
    if (measured) measuredAt = now;
    if (!active && (activated === null || now - activated >= QUIET)) {
        const ready = RESOURCES.filter(({ limit }) => since[limit] !== null && now - since[limit] >= HOLD)
            .sort((a, b) => since[a.limit] - since[b.limit]);
        if (ready.length) activate(ready[0], now);
    }

    const changed = active !== before;
    // The first sample has no CPU use yet, because that takes two.
    const wait = list.some(program => program.cpu_percent !== null) ? REFRESH : 1000;
    if (!changed && askedAt !== null && now >= askedAt && now - askedAt < wait) return;
    askedAt = now;
    list = programs();

    if (active && (changed || measured && list.length)) {
        const { limit } = active.resource;
        Object.assign(active, describe(active.resource, current[limit], limits[limit]));
        alert({ key: active.key, level: "slow", title: active.title, detail: active.detail, wake: true });
    } else if (!active && before) clearAlert();
    show(page());
});
