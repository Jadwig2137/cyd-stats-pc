// Shows one currency rate and how it moved in the last weeks.
// The rates come from https://frankfurter.dev, a free public service that needs no key.
// The only thing it is told is the two currency codes and a start date.
const HOUR = 3600000;
const DAYS = 24; // A chart holds at most 24 values.

const base = settings.base.trim().toUpperCase();
const quote = settings.quote.trim().toUpperCase();
const pair = base + "/" + quote;
const valid = /^[A-Z]{3}$/.test(base) && /^[A-Z]{3}$/.test(quote) && base !== quote;

let started = false;
let last = null; // { pair, time, date, rates }, oldest rate first
let nextRequest = 0;
let problem = "Waiting for the first rate";

// After a restart the page shows the saved rate at once.
function start(now) {
  started = true;
  const saved = JSON.parse(storage.get("last") ?? "null");
  if (saved === null || saved.pair !== pair) return;
  last = saved;
  if (saved.time <= now) nextRequest = saved.time + HOUR;
}

function refresh(now) {
  const from = new Date(now - (DAYS - 1) * 24 * HOUR).toISOString().slice(0, 10);
  // Null means not yet: the request is running, it failed, or the last one was less than a minute ago.
  const reply = fetch(`https://api.frankfurter.dev/v2/rates?base=${base}&quotes=${quote}&from=${from}`);
  if (reply === null) return;
  nextRequest = now + HOUR;
  try {
    if (reply.status !== 200) throw "status";
    const list = JSON.parse(reply.body).slice(-DAYS);
    const rates = list.map(item => item.rate);
    const date = list[list.length - 1].date;
    if (!rates.every(rate => Number.isFinite(rate) && rate > 0) || !/^\d{4}-\d\d-\d\d$/.test(date)) throw "data";
    last = { pair, time: now, date, rates };
    storage.set("last", JSON.stringify(last));
  } catch {
    problem = "No rate for " + pair;
  }
}

function format(rate) {
  return rate < 1 ? rate.toPrecision(4) : rate.toFixed(rate < 100 ? 4 : 2);
}

function message(text) {
  show({ title: "Exchange rate", rows: [{ type: "text", text, color: "muted" }] });
}

onUpdate(now => {
  if (!valid) return message("Use two codes such as EUR and USD");
  if (!started) start(now);
  if (now >= nextRequest) refresh(now);
  if (last === null) return message(problem);

  const { rates, date } = last;
  const newest = rates[rates.length - 1];
  const rows = [{ type: "number", label: `1 ${base} in ${quote}`, value: format(newest) }];
  if (rates.length > 1) {
    const low = Math.min(...rates), high = Math.max(...rates);
    const change = (newest / rates[0] - 1) * 100;
    rows.push(
      // The display draws 0 at the bottom and 100 at the top.
      { type: "chart", values: rates.map(rate => high === low ? 50 : Math.round((rate - low) / (high - low) * 100)) },
      { type: "pair", label: "Change on the chart", value: (change > 0 ? "+" : "") + change.toFixed(2) + "%" }
    );
  }
  rows.push({ type: "pair", label: "Rate from", value: date, icon: "clock", color: "muted" });
  show({ title: "Exchange rate", rows });
});
