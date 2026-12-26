# Plugin format 1

The Windows app owns permissions, rotation and alert selection. A helper runs JavaScript. The display receives only the selected snapshot. Examples for both implementations are in `tests/fixtures/plugins/`. `valid-*` must be accepted and `invalid-*` rejected. All examples are syntactically valid JSON.

## Conventions

Use one UTF-8 JSON object without BOM, comments or trailing data. Keys and enum strings are case-sensitive. Use unique keys. Reject duplicates in packages and helper messages. For the display use the last value if a key repeats, as in ArduinoJson 6. Count all occurrences against input limits. Missing fields are errors unless a default is given. Null is allowed only where specified. No coercion. Integers use decimal integer notation. All numbers are finite. Ranges include both ends. String limits are bytes after JSON decoding. Strings are nonempty, single-line and free of C0 and DEL controls unless specified otherwise. Reject unknown fields except on the display wire and in native hook input, where extra fields are ignored. Depth counts open arrays and objects, including the root.

## Display transport

Keep protocol **2**. Add `plugin_pages` to the `capabilities` string array in USB STATUS and `GET /status`. Remove `extended_trends` but retain `trend_seconds` (60 or 300) in display config and status. Check capabilities anew per connection and transport before sending. With an absent capability, unknown status or older firmware send no plugin messages. Older senders need no changes.

* USB `PLUGIN = 13`: existing v2 framing, CRC, normal request sequence, authenticated HELLO required. Reply ACK on success, NACK `unauthorized` or `invalid plugin` on failure, same sequence. Existing frame size and CRC rejection rules still apply.
* Wi-Fi `POST http://<display>:8767/api/v2/plugin`, `Content-Type: application/json`, `Authorization: Bearer <telemetry token>`, `X-Plugin-Ticket` as below. Same host and authentication as telemetry; only this endpoint uses TCP port 8767. Return 200 `{"status":"ok","protocol":2}`, 401 `{"error":"unauthorized"}`, 400 `{"error":"invalid plugin"}`, 409 `{"error":"expired ticket"}` or 413 `{"error":"too large"}` for excess length.
* Same body both ways: **1..4096 bytes** including whitespace, depth at most 5 and at most 128 object members plus array elements combined, recursively. Reject malformed, oversized, out-of-range or incomplete snapshots atomically. Keep the previous state. No plugin packet updates telemetry freshness, settings or authentication.

### Wi-Fi reception and ordering

Leave the port 80 WebServer unchanged for existing routes. Its raw callback still blocks inside `readBytes` on Arduino-ESP32 2.0.17. Run the separate plugin listener only while Wi-Fi service is active. Use nonblocking socket I/O throughout, including replies, one active client, one HTTP/1.1 request per connection, `Connection: close`, no redirects. A loop pass services at most 512 available bytes, yielding to serial, telemetry, touch and sleep work between passes. Never wait for missing bytes, writable space or peer close. Abort after 250 ms without progress or 1200 ms total from accept, on disconnect or service shutdown. Discard partial state. A timeout may close without a reply.

Bound the request line and headers together to 1024 bytes including CRLFs. Reject invalid headers, path, method, content type, authentication and length **before** waiting for the body. Require one decimal Content-Length, no transfer encoding or Expect header. Reject missing, duplicate or invalid required headers with 400 (bad or missing credentials: 401); reject lengths above 4096 with 413, including decimal overflow. Check each chunk against remaining space before copying. Never reserve from an unchecked length. For USB check the type-specific cap before allocating payload storage. Test lengths 4096, 4097, a huge declared length and overflow split across chunks. In a firmware fake pause after the first body chunk across a telemetry deadline. Assert telemetry, USB, touch and sleep still run, partial data never applies and body storage stays within 4096 bytes.

On **every** accepted Wi-Fi telemetry POST, firmware generates a fresh random 128-bit ticket and includes it as `plugin_ticket` (32 lowercase hex digits) in the existing telemetry success JSON. Invalidate the previous ticket even within the same session. Also invalidate on stale telemetry, transport change or session reset. Older apps ignore the extra field. The sender still requires `plugin_pages`. It takes the ticket from the latest successful telemetry response and sends it verbatim in `X-Plugin-Ticket` at most once. Without an unused ticket retain only the newest pending snapshot until telemetry supplies one. Never send a ticket over USB.

Check ticket syntax before body reception. Compare the ticket against the current unused ticket for the fresh sender IP **again at commit**, serialized with telemetry updates. Atomically consume it and replace the snapshot only on a match. For an otherwise valid request with a superseded or used ticket in a fresh matching session return 409 and leave all state untouched. For no fresh matching session follow the ignored-snapshot rule below. No new request may reuse the ticket even after a timeout. On timeout, disconnect or 409 queue the latest desired state with the next unused ticket, without replaying an obsolete request or retrying within the same telemetry interval. Test delaying alert A past its deadline, accepting new telemetry, committing a null alert with the new ticket, then delivering A's old completion: no banner or wake may return. Also test duplicate delivery and same-IP reconnect.

### Snapshot

`{"version":2,"page":null,"alert":null}` is the explicit empty snapshot. All three keys are required. `version` is integer 2. Each accepted message replaces both parts. `page:null` clears page content; `alert:null` clears banner and wake override. They work independently, including alerts with no page.

| Page field | Type and meaning |
| --- | --- |
| `id` | Plugin id as in the manifest |
| `title` | String, 48 bytes |
| `position` | Integer 1..`count`, one-based position in normal order even when pinned |
| `count` | Integer 1..16, number of enabled plugins with a page |
| `rows` | Array of 1..8 row objects |

The app runs visible strings through `Media.Text`, trims and checks the decoded byte limits before sending. Reject oversized output; never cut a UTF-8 sequence. Preserve ids verbatim. On the display fit each line to its pixel box with `fitText()`. Keep the `PLUGINS` header at y 0..27. At x 8..311, y 28..51, use 240 px for the page title and 64 px for `position/count`, right aligned. Rows stack at y 52..203, width 304 px, **152 px total** including dividers. Clear remaining space and redraw changed regions only.

Each row has `type` (string up to 24 bytes), optional `color` (`primary` default, `good`, `warning`, `danger`, `muted`) and optional `icon` (absent by default, `cpu`, `gpu`, `memory`, `agent`, `check`, `warning`, `clock`, `music`). Icons are 14×14 px in a 20 px leading column, leaving 284 px; without one use all 304 px. Reject icons on dividers. Apply the theme role to the main text, value, fill, trace or rule and icon. Use theme text for labels.

| `type` | Other required fields | Height | Layout |
| --- | --- | ---: | --- |
| `text` | `text`: string ≤96 | 20 | Body 14 px |
| `number` | `label`: string ≤40, `value`: string ≤20 | 36 | Body label left, hero 30 px value right |
| `progress` | `label`: string ≤40, `value`: integer 0..100 | 28 | Body label and percent above a 6 px bar |
| `pair` | `label`: string ≤40, `value`: string ≤56 | 20 | Body label left, body value right |
| `chart` | `values`: array of 2..24 integers 0..100 | 40 | Line, oldest left, equal spacing, fixed scale 0 bottom to 100 top |
| `divider` | None | 8 | Centered 1 px horizontal rule |

Split paired text columns evenly. Unknown row types with a valid `type` string consume an array slot but no height; skip the entire row, even if all are unknown (show title only). Reject invalid known rows, unknown icons or colors on known rows, and stacks over 152 px. Scripts may emit only known types.

### Alerts and lifetime

| Alert field | Type and meaning |
| --- | --- |
| `id` | String of exactly 32 lowercase hexadecimal digits, a fresh random 128-bit occurrence id issued by the app |
| `slot` | Integer 0..79, required. Stable dismissal storage index assigned by the app |
| `level` | `needs_you` (danger), `slow` (warning) or `finished` (good) |
| `title` | String ≤48 bytes |
| `detail` | String ≤96 bytes, empty allowed, default `""` |
| `wake` | Boolean, default false. Always false for `finished`; reject true for that level |

The app maps `(plugin id, script key)` to an id and slot for the full active occurrence. Keep both through refreshes, changes to detail, preemption, reordering and transport reconnects. Assign each non-agent plugin a free slot 0..15 while installed. It can have one active occurrence. Replacing or clearing it ends the old occurrence. New occurrences need fresh keys. For `agent-status`, reserve slots 16..79, one per tracked session, including sessions hidden by aggregation. Retain the assignment and id until that session's alert resolves, expires or is evicted. An intervening request from another session only preempts it. Reuse a released slot only with a fresh id. Neither wire field is script-controlled.

The highest active level wins: `needs_you`, then `slow`, then `finished`. Within a level newest activation wins, then earlier plugin in configured order. Updating an existing id does not advance its time. Pin the winner's page if present, otherwise continue ordinary rotation. On release resume ordinary rotation with a fresh interval. Rotate in configured order, skipping null pages, every 15 seconds by default (integer 5..300). With 0 pages send null, with 1 stay on it.

### Sending and resynchronization

Send changes, resends after reconnect and refreshes every 30 seconds, including empty snapshots. Nudge on alert changes. Coalesce pending snapshots to the latest. A display session starts with the first accepted telemetry after boot, staleness, change of transport, new authenticated USB HELLO or change of Wi-Fi sender IP. Individual TCP connections from the same IP do not reset it. At session start discard previous live plugin state. Until a valid snapshot is applied, include the additive boolean `plugin_sync:true` in each successful **telemetry** USB ACK or HTTP 200 object (absent means false). Keep all existing response fields. Older senders ignore it. A capable app queues the latest snapshot on this flag even if unchanged, immediately after telemetry at the next free send opportunity. Coalesce repeated flags. Never infer capability from this flag. A valid snapshot outside a fresh matching session receives normal ACK/200 but has no effect and cannot clear the sync request. Test an unchanged alert through a 10 s telemetry gap with the default 5 s stale threshold on the same connection.

Plugin sends and their status probes get one attempt, a 1500 ms reply deadline and at most one outstanding plugin operation per transport. Never wait for them on the pacing loop. On USB use a single writer and a single reply parser: enqueue a whole frame with a distinct nonzero sequence, route its matching reply separately and discard late replies. Continue dispatching media commands and regular replies. Prioritize due telemetry and spectrum writes. At 921600 baud, 8N1, a maximum snapshot occupies under 45 ms. Start it only with 45 ms free before the next scheduled write, just after a spectrum frame when active. Use independent cancellable HTTP tasks on Wi-Fi. On timeout, rejection or probe failure release the operation without normal request retries, failover, port closure or telemetry backoff. Retry unknown capability at the next 30 s refresh or reconnect. In sender tests silence only plugin replies, then only discovery replies, on fake transports. Verify that 1000 ms telemetry and 50 ms USB spectrum scheduling stay unchanged and a late ACK cannot satisfy another request.

On Home, Media and Settings cover the tabs at x 0..319, y 204..239 with a static banner. Use 20 px title and 10 px detail, fitting their ink inside the 36 px band. On Plugins leave tabs visible. A banner tap consumes the touch, restores tabs and stores the dismissed id in its slot in RAM. Suppress banner and wake whenever that slot matches the incoming id. Only another dismissal in the same slot overwrites it. Retain across page changes, nulls, preemption, reconnect and stale periods until reboot. A different undismissed id can show immediately. Dismissal does not resolve a PC alert or unpin its page. Test a dismissed slow alert returning after 17 successive dismissed agent requests.

Only a fresh, undismissed alert with `wake:true` overrides scheduled sleep, on every page, in both wake and sleep checks. Resume ordinary sleep immediately on dismissal, replacement without wake, clearing or stale telemetry. Before first telemetry show `Waiting for the PC`. With fresh telemetry but no snapshot in this connection show `Use the latest Windows app`; with explicit null page show `No plugins installed`. On stale telemetry freeze the last page, mark offline and clear the alert. Ignore snapshot effects while stale; require a new snapshot after telemetry resumes. Send telemetry first on reconnect.

### ESP32 budget

ArduinoJson 6 on 32-bit ESP32 uses 16-byte variant slots. With a writable, length-bounded USB payload or HTTP body, zero-copy parsing needs at most 128 × 16 = 2048 bytes for slots. With read-only input allow 6144 bytes total for the pool: decoded strings including terminators fit within the 4096 source bytes (each string loses two quotes). Bound nesting at 5. Check full consumption, strict syntax, lengths and embedded NULs; ArduinoJson alone accepts some non-JSON input. Never retain pointers into a discarded buffer.

For example, one fixed snapshot fits in 1536 bytes: eight 112-byte row records (two terminated strings totaling at most 98 bytes or 24 chart samples, plus tags), 96 bytes for page metadata, 224 for alert and 320 spare. Validate first and copy once. Dismissals take 80 × 33 = 2640 bytes as terminated strings, or 1280 bytes plus 10 validity bytes in binary. Mutable input + pool + snapshot + binary dismissals + headers = 9994 bytes plus bookkeeping, below the 9 × 300 × 4 = 10800 bytes of removed history. Reuse the body buffer across transports or release partial HTTP data when switching to USB. Even a 4096-byte body plus a 6144-byte read-only pool is smaller than the existing telemetry pool alone (12288 bytes). Use heap or static storage for large buffers, avoid HTTP body copies and fail cleanly on allocation errors. These are storage budgets; measure actual heap with the firmware.

## Package and consent

A folder or `.cydplugin` ZIP contains exactly two regular files at its root, named literally `manifest.json` (1..16384 bytes) and `main.js` (1..50000 bytes UTF-8 JavaScript, multiline). Maximum expanded total 66384 bytes, ZIP file 131072 bytes. Enforce lengths while reading, including compressed entries. Reject extra entries, duplicate names even by case, paths, links, reparse points, encrypted entries and corrupt archives. Read the two validated files directly and install those same bytes after approval. Keep package files separate from private data under the app's `v3/plugins` area.

| Manifest field | Type and limits |
| --- | --- |
| `format` | Integer 1 |
| `id` | String matching `^[a-z][a-z0-9-]{0,31}$`. Reject Windows device names `con`, `prn`, `aux`, `nul`, `com1`..`com9`, `lpt1`..`lpt9` |
| `name`, `author` | Strings ≤64 bytes each |
| `version` | String `major.minor.patch`, each decimal 0..65535 without leading zeros |
| `permissions` | Object below, default `{}` |
| `settings` | Array of 0..16 field objects, default `[]` |

Limit 16 installed including two reserved built-ins `agent-status` and `slow-pc`. Only bundled code can be built-in. Reject duplicate ids except an explicitly confirmed update to a higher numeric version. Show identity, author, version, all requested data, each host and wake permission before install. Require renewed consent for additions; never retain removed grants. Removal clears grants, settings, secrets, storage and output. Default newly approved installs to enabled and append to rotation.

`permissions` has booleans `readings`, `programs`, `agents`, `track`, `wake` (each false by default) and `hosts` (default `[]`, at most 8 distinct strings). Each host is an exact lowercase ASCII DNS name of 2 or more labels, ≤253 bytes total. Labels are 1..63 letters, digits or hyphens, beginning and ending alphanumeric. No IP literals, wildcards, trailing dot, scheme, port or path. The app checks current grants on every call, including data reads and wake requests. A built-in alone may wake without a grant. Warn that code with both data and host access can transmit that data.

Settings fields have `key` (unique `^[a-z][a-z0-9_]{0,31}$`, exclude `constructor` and `prototype`), `label` (string ≤64), `type` and optional `default`:

* `text`: string 0..256 bytes, default `""`.
* `boolean`: boolean, default false.
* `integer`: integer, optional `min` and `max` default -1000000 and 1000000, within that range, min ≤ max. Default 0. Enforce range including the default.
* `secret`: no `default` field. Initially unset. User input is 1..512 printable ASCII bytes without spaces, empty clears it. Requires at least one approved host. Mask input, protect with current-user DPAPI and bind to the plugin and field. Never export, log, include in diagnostics or pass the value to the helper. Require new entry on host expansion or field type change.

Manifest depth ≤5. Reject unknown permissions, malformed settings and nonapplicable fields. Use defaults for missing user values. Only the plugin's own nonsecret values and secret presence booleans appear in `settings`.

## JavaScript and app broker

`main.js` runs once in strict mode and calls `onUpdate(fn)` exactly once to register a synchronous function. No other API calls during load. Call `fn(now)` with UTC Unix milliseconds (integer 0..9007199254740991) about once per second while enabled. Skip missed ticks. No timers, modules, promises as results, DOM, console, file, process or .NET access. Ignore the callback's ordinary return value. Globals persist until reload. Recreate the engine on configuration change.

| Global | Contract during an update |
| --- | --- |
| `settings` | Frozen object keyed as above; initialize before running the script |
| `show(page)` | Page with only `title` and `rows`, or null to withdraw. App adds id and rotation |
| `alert(a)` | Alert object as above with `id` and `slot` replaced by `key` matching `^[a-z0-9][a-z0-9_-]{0,30}$`. App supplies id and slot and forces wake false without permission or for finished |
| `clearAlert()` | Withdraw current alert |
| `readings()`, `programs()`, `agents()`, `track()` | Fresh JSON copies of the corresponding permitted snapshots below |
| `storage.get(key)` | Own stored string or null. Key as for settings |
| `storage.set(key,value)` | String 0..1024 bytes or null to delete. At most 32 keys and 8192 UTF-8 bytes of compact JSON object per plugin, persisted by the app |
| `fetch(url, secretKey)` | App-managed HTTPS GET. Optional second argument is the declared secret field name. Returns cached result or null while unavailable; never waits for network I/O in JavaScript |

Mutators return undefined. Allow at most one show and one alert operation (set or clear) per tick. Omitting either operation preserves its prior output, initially null. Commit both outputs together after success. An alert replaces that plugin's previous one. Expire `finished` after 300 seconds from first activation, ignoring repeats of the same key until withdrawn or replaced. Clear all output when disabled, removed or failed. Check page and alert independently in the app, reserving room for any combination: compact UTF-8 page including added fields ≤3072 bytes and alert ≤768 bytes; check final wire limits too. Invalid output fails the tick.

### Data

* `readings`: object with `cpu_percent`, `gpu_percent`, `memory_percent` (numbers 0..100), `gpu_temperature_c` (number -50..200) and `limits`. Missing measurements are null. `limits` is null until current device status is known, then the four integer fields from `display.alert_thresholds` (same names, percentages 1..100, temperature 1..120). No saved substitute.
* `programs`: array of up to 32 entries `{name,cpu_percent,gpu_percent,memory_bytes}`. Name is the executable base name without path or `.exe`, ≤96 bytes. Percentages as above, memory integer 0..9007199254740991 bytes; unavailable metrics null. Combine by name ignoring case, skip inaccessible processes, cap totals at 100%, include leaders for each metric. Sample only on demand. For `slow-pc`, require continuous readings strictly over a reported limit for 30 seconds, reset on missing data or recovery. Identify the leading program for that resource, describe GPU heat attribution as likely. Wake on activation, clear on recovery and allow no new activation for 600 seconds from activation.
* `agents`: array of up to 16 `{project,status,time}` from the tracker below. No raw event or session id. `agent-status` shows project and status only. Alert for the first needs-you project with wake or, if none, the newest finished or failed project at `finished` level without wake. Clear when neither remains. Use the decimal occurrence time as the key. Assign unique times in the tracker by taking the larger of receipt time and previous assigned time plus 1 ms. The app maps these keys to active sessions internally. Drop expired keys even if a tick finishes late.
* `track`: null or `{title,artist,album,state}`. Each metadata string 0..192 bytes, `state` is `playing`, `paused` or `stopped`. No lyrics, artwork or control access.

Empty lists return `[]`. Truncate source strings on UTF-8 boundaries. Denied reads throw a generic JS error.

### Web

URL string ≤2048 bytes. Only absolute HTTPS on port 443, approved DNS hosts, no userinfo, fragment or backslashes. Validate before lookup and on each of at most 3 redirects. Resolve all addresses, reject any non-public destination including local, private, reserved, link-local and mapped forms. Connect to a checked address with TLS verification for the original hostname. Disable proxies, automatic redirects, cookies and default credentials. Send no identifying headers.

An undeclared, wrong-type or unset secret key returns broker error `denied` before cache access or network activity. For a configured secret the app alone sets `Authorization: Bearer <value>` on the approved host. Reject cross-host redirects for that request. **Trust boundary:** the app never supplies the stored value directly to JS or IPC. Any approved host receiving a key must be trusted with it. Its response is visible to the plugin, and the host can disclose the key in encoded or transformed data. There is no confidentiality guarantee against that host. Reject literal echoes as an accidental disclosure precaution only. Explain this risk and list every eligible host before accepting a key or expanding grants. Never use app or agent credentials here.

One in-flight GET per plugin, at most one start per 60 seconds per plugin, 5 seconds total including redirects, 32768 bytes maximum response body after decoding, UTF-8 text. Cache one result per plugin keyed by exact URL and secret field for 60 seconds from completion. First eligible miss schedules a request and returns null. Pending, throttled or failed requests return null. Hits return `{status,body}` (HTTP integer 100..599 and string, empty and multiline allowed). Cancel and discard on disable, update, removal or grant/settings change. Reject invalid or denied requests with generic errors. Never pass headers, app credentials or exception details to scripts.

### Helper protocol

Launch one `CydStats.exe --plugin-host` in a kill-on-close Windows job with 256 MiB process memory limit. Use private redirected stdin/stdout, one compact JSON object per LF, maximum 524288 bytes before LF, depth ≤10. Bound reads before allocating. No stdout diagnostics. Serialize operations: one app command outstanding, zero or more synchronous broker exchanges during `tick`, then one final reply. No unsolicited messages. The app binds every exchange to the outstanding plugin and current grants; the helper cannot select another identity. Reject malformed, oversized or out-of-sequence messages and terminate the helper.

| Direction | JSON shape |
| --- | --- |
| App to helper | `{"op":"load","id":"sample","source":"...","settings":{}}` creates a new engine. `source` is main.js text. `settings` as exposed to JS. No app settings, tokens, private keys or manifest grants |
| App to helper | `{"op":"tick","id":"sample","now":0}` or `{"op":"unload","id":"sample"}` for a loaded id |
| Helper to app | `{"op":"call","method":"storage.get","args":["key"]}`. Only the four data functions, `storage.get`, `storage.set` and `fetch`. `args` is the exact positional array above, 0..2 items. At most 32 calls per tick |
| App to helper | `{"op":"result","value":null}` with the API result (null for void), or `{"op":"error","code":"denied"}`. Broker codes: `denied`, `invalid`, `unavailable` |
| Helper to app | `{"op":"done"}` for success. For tick only, optional `page` and `alert` fields contain the script arguments, null to withdraw, omission for unchanged |
| Helper to app | `{"op":"failed","code":"limit"}` ends command. Codes: `script`, `limit`, `invalid`. No script error text |

Use pinned Jint 4.x ≥4.16 and its [untrusted code settings](https://sebastienros.github.io/jint/4.x/guide/untrusted-code/). Disable string compilation, agent suspension, CLR access and writes, reflection, debugging and module loading. Copy arrays, enable stack guard and cancellation. Per load or tick: 2 seconds, 50000 statements, 16000000 allocated bytes, recursion 64, array length 100000, regex timeout 250 ms, promise timeout 2 seconds, whole operation deadline 3 seconds. App watchdog 5 seconds per command including parsing and IPC. Apply input limits before parsing.

Implementation mapping: `Execute` a trusted JS bootstrap before main.js. A closure retains the registered callback, stages show/alert/clear and freezes settings parsed from JSON. `Invoke` the tick wrapper with a primitive timestamp. Bind only a bounded string-in/string-out broker function for reads, storage and fetch. Parse/stringify inside the engine under limits, verify primitive result types and lengths, then validate again in the app. No CLR service objects, native collections, tasks, user source interpolation or unrestricted `ToObject()` needed.

On a fault stop the affected engine, mark its error and clear output. On hang or exit kill and restart the helper, reloading unaffected plugins. Suspend the failing plugin for 30 seconds before a fresh attempt. Reset consecutive failures on a successful tick. At 3 consecutive failures keep disabled until manually re-enabled. Keep all helper work off the telemetry path.

## Agent input

Separate receiver: `POST http://127.0.0.1:8766/agent`, loopback IPv4 only, JSON, `Authorization: Bearer <token>` with its own random 32 bytes encoded as 64 lowercase hex characters. No query credentials. Limit body to 65536 bytes, depth 32, read timeout 2 seconds. Return empty 401 for bad auth, 413 for excess length, 400 for malformed JSON, 404 for wrong route and 405 for wrong method. Return empty 204 immediately after accepting or ignoring an event. No decision or wait for plugin execution. Connectors use a 2 second timeout per attempt. Delivery failure must never affect the agent's decision or progress.

OpenCode adapter sends `{"session":"s1","project":"demo","status":"working","subagent":false}`. `session` is an opaque string ≤128 bytes, `project` a folder basename ≤96 bytes without slash, backslash, `.` or `..` path components. `subagent` defaults false. `status` is `working`, `needs_you`, `finished`, `failed` or `clear`.

Aggregate inside the OpenCode adapter before posting, in event order per session. In memory only, track up to 64 sessions and 128 outstanding `(kind, request id)` pairs per session (kind permission or form, opaque id 1..256 bytes). Add on `permission.asked` or `form.created`, remove only the matching pair on `permission.replied`, `form.replied` or `form.cancelled`. Ignore duplicates and unmatched replies. Emit `needs_you` while any remain, even on execution start or resume, and `working` when the last is answered. On pair overflow keep needs_you until session termination or expiry. Evict oldest session at capacity, expire after 24 hours. Known `session.execution.*` start/resume events otherwise mean working. Completion, failure and interruption clear pending pairs and emit finished, failed and clear respectively. Ignore unknown events. Never transmit request ids. Test concurrent permission A and form B: answering A leaves needs_you until B is answered or cancelled.

OpenCode delivery runs in the background. Return from the event handler after updating the aggregate and queuing its latest normalized state. Keep at most one pending state per session in memory (64 total), including terminal and clear events. Serialize POSTs per session. A newer event replaces pending retries and runs immediately after any in-flight attempt. A completion for an older state cannot remove the newer one. On timeout, network failure or HTTP 5xx retry the latest state after 1, 2, 4, 8, 16 and 32 seconds from each failed attempt, stopping at first 204, other HTTP response, adapter shutdown or exhaustion. Cancel superseded timers. Never persist the queue or block shutdown. Test dropping the final working POST after permission A and form B are answered. With no further events, restore the receiver and advance the fake clock: the retry must clear the alert. Also test that a scheduled needs_you retry cannot replace a later resolution.

Claude Code HTTP hooks send their native JSON directly. Detect by `hook_event_name` (string ≤64 bytes), take `session_id` as session and only the final folder name of `cwd` (string ≤4096 bytes, either separator). A nonempty `agent_id` denotes a subagent. Map `PermissionRequest` and `Notification` to needs_you, `UserPromptSubmit` to working, `Stop` to finished, `StopFailure` to failed and `PostToolUse`, `PostToolUseFailure`, `Interrupt`, `SessionEnd` to clear. Ignore missing or invalid required data and unknown events. Discard all other data immediately, including prompts, tool contents and paths. Never log request bodies. Native Claude HTTP hooks are best effort; they have no adapter retry queue. After OpenCode retry exhaustion or a lost native hook the tracker relies on later events or expiry.

Track at most 64 sessions keyed by session id, replacing in receipt order, evicting oldest first. Retain only session id, project, status and receipt time (UTC Unix ms as above). Clear deletes a session. Ignore subagent completion and failure as notifications but remove its pending request. Honor subagent needs_you. Repeated identical state preserves occurrence time. Expire working and needs_you after 24 hours, finished and failed after 300 seconds. Merge projects case-insensitively for output: needs_you first, then finished/failed, then working; within a group newest first then project name ordinal, one entry per project. Keep the first 16. No writes to agent settings without preview, approval and backup.
