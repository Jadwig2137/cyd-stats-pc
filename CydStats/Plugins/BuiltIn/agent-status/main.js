const looks = {
  needs_you: { text: "Needs you", color: "danger", icon: "warning" },
  working: { text: "Working", color: "primary", icon: "agent" },
  finished: { text: "Finished", color: "good", icon: "check" },
  failed: { text: "Failed", color: "warning", icon: "warning" }
};

// How long the banner of an ended run covers the tabs. The page shows the run for 5 minutes.
const bannerTime = { finished: 30000, failed: 300000 };

// A row label holds 40 bytes of UTF-8.
function label(project) {
  let text = "", bytes = 0;
  for (const letter of project) {
    const code = letter.codePointAt(0);
    bytes += code < 0x80 ? 1 : code < 0x800 ? 2 : code < 0x10000 ? 3 : 4;
    if (bytes > 40) break;
    text += letter;
  }
  return text;
}

onUpdate(now => {
  const list = agents();
  // The display has room for 7 rows. The app puts the most urgent projects first.
  const rows = list.slice(0, 7).map(agent => {
    const look = looks[agent.status];
    return { type: "pair", label: label(agent.project), value: look.text, color: look.color, icon: look.icon };
  });
  show({ title: "Agents", rows: rows.length ? rows : [{ type: "text", text: "No active agents", color: "muted" }] });

  const waiting = list.find(agent => agent.status === "needs_you");
  const ended = list.filter(agent => now - agent.time < bannerTime[agent.status])
    .sort((a, b) => b.time - a.time)[0];
  const current = waiting || ended;
  if (!current) return clearAlert();
  alert({
    key: String(current.time),
    level: waiting ? "needs_you" : "finished",
    title: looks[current.status].text,
    detail: current.project,
    wake: Boolean(waiting)
  });
});