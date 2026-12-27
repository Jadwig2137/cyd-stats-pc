# Writing a plugin

A plugin is a small JavaScript program that runs on the PC and describes what the display should draw. It can add a page to the **Plugins** page of the display and raise alerts. It has no buttons, pictures or animation.

This guide covers everything you need for a normal plugin. [format.md](format.md) is the exact contract.

## Your first plugin

You need the CYD Stats app 5.0.0 or newer and a text editor. To see the result you also need a display with firmware 5.0.0 or newer and a running sender.

1. Create an empty folder named `break-timer`.
2. Save this as `manifest.json` in it:

   ```json
   {
     "format": 1,
     "id": "break-timer",
     "name": "Break timer",
     "author": "Your name",
     "version": "1.0.0",
     "settings": [
       { "key": "minutes", "label": "Minutes between breaks", "type": "integer", "default": 50, "min": 5, "max": 240 }
     ]
   }
   ```

3. Save this as `main.js` in the same folder:

   ```js
   const length = settings.minutes * 60000;
   let start = null;

   onUpdate(now => {
     if (start === null || now < start) start = now;
     if (now - start >= length) {
       start = now;
       alert({ key: "break-" + now, level: "finished", title: "Time for a break" });
     }
     const passed = now - start;
     show({
       title: "Break timer",
       rows: [
         { type: "number", label: "Next break in", value: Math.ceil((length - passed) / 60000) + " min", icon: "clock" },
         { type: "progress", label: "Done", value: Math.floor(passed / length * 100) }
       ]
     });
   });
   ```

4. In the app open **Plugins → Install from folder** and choose the folder. It must contain only these two files.
5. Read what the plugin may do and choose **Allow and install**. It starts at once.
6. Open **Plugins** on the display. With several plugins, wait for its turn.
7. Choose **Details** on the plugin's card to change the setting, then **Apply plugin settings**.

To try a change, raise `version` in the manifest and install the folder again. The app does not replace a plugin with the same or an older version. You can also remove the plugin first, but that deletes its settings, keys and storage.

For web requests, storage and a chart, read the [exchange rate sample](../../examples/plugins/exchange-rate/main.js). It asks [Frankfurter](https://frankfurter.dev), a free public service, for currency rates.

## Manifest

| Field | Value |
| --- | --- |
| `format` | `1` |
| `id` | 1 to 32 characters: lowercase letters, digits and hyphens, starting with a letter. It must stay the same in every version. |
| `name`, `author` | Up to 64 bytes each |
| `version` | Three numbers, such as `1.0.0` |
| `permissions` | Optional, see [Permissions](#permissions) |
| `settings` | Optional, up to 16 fields |

Each setting has a `key`, a `label` and a `type`:

| `type` | Extra fields | In `settings` |
| --- | --- | --- |
| `text` | `default`, up to 256 bytes | The text |
| `boolean` | `default` | `true` or `false` |
| `integer` | `default`, `min`, `max` | The number |
| `secret` | None. Needs at least one web host. | Only `true` or `false`: whether a key is saved |

Keys use lowercase letters, digits and `_`, start with a letter and have up to 32 characters. An `integer` without a `default` starts at 0, so set one when 0 is outside your range. Unknown fields are rejected.

## Script

`main.js` runs once. It must call `onUpdate` once with a normal function, not an `async` one. The app then calls that function about once per second with the current time in Unix milliseconds. Updates can be late or skipped, so measure time with `now` instead of counting them.

`settings` can be read at any time. Everything else works only inside the update function.

| Call | What it does |
| --- | --- |
| `show(page)` | Shows a page. `show(null)` removes it. |
| `alert(alert)` | Raises or updates the plugin's alert |
| `clearAlert()` | Removes the alert |
| `storage.get(key)` | Returns saved text or `null` |
| `storage.set(key, text)` | Saves text. `null` deletes it. |
| `fetch(url)`, `fetch(url, secretKey)` | Returns `{status, body}` or `null`. This is not the browser's `fetch`. |
| `readings()`, `programs()`, `agents()`, `track()` | Return data that needs a [permission](#permissions) |

Variables keep their values between updates. They are lost when the app restarts, the plugin fails, its settings change, or another plugin stops the shared plugin process. Use `storage` for anything that must last.

Call `show` at most once per update, and `alert` or `clearAlert` at most once. Without a call, the previous page or alert stays.

There are no timers, modules, `console`, files, programs or Windows access. To look at a value while you test, show it in a `text` row.

## Pages and rows

A page is `{title, rows}` with 1 to 8 rows. The title has up to 48 bytes. The row heights must add up to at most **152 px**.

| `type` | Fields | Height |
| --- | --- | ---: |
| `text` | `text` up to 96 bytes | 20 |
| `number` | `label` up to 40 bytes, `value` up to 20 bytes | 36 |
| `progress` | `label` up to 40 bytes, `value` 0 to 100 | 28 |
| `pair` | `label` up to 40 bytes, `value` up to 56 bytes | 20 |
| `chart` | `values`: 2 to 24 numbers from 0 to 100, oldest first | 40 |
| `divider` | None | 8 |

- `value` is text in `number` and `pair`. In `progress` and `chart` it is a whole number, so round it.
- `color` is optional: `primary`, `good`, `warning`, `danger` or `muted`. The look of the display decides how they look.
- `icon` is optional: `cpu`, `gpu`, `memory`, `agent`, `check`, `warning`, `clock` or `music`. A divider cannot have one.
- Text that is too wide for the display ends in `...`. In `number`, `progress` and `pair`, the label and the value get half of the width each.
- Text must be one line and cannot be empty, except for the detail of an alert.

The display font has Latin letters only. The app replaces typographic quotes and dashes and writes Japanese in Latin letters. Other characters, such as emoji or Cyrillic, become `?`. Limits apply to the result. Check text from the web before you show it.

## Alerts

```js
alert({ key: "disk-1790000000000", level: "slow", title: "Disk is almost full", detail: "3 GB left", wake: true });
```

| Field | Value |
| --- | --- |
| `key` | Up to 31 lowercase letters, digits, `-` or `_`, starting with a letter or digit |
| `level` | `needs_you`, `slow` or `finished` |
| `title` | Up to 48 bytes |
| `detail` | Optional, up to 96 bytes |
| `wake` | Optional. `true` asks to wake a sleeping display. |

- On Home, Media and Settings the alert shows a banner at the bottom. On Plugins, the plugin's page comes to the front and stays there while its alert is the most important one.
- A tap on the banner hides it. Repeating the alert with the same `key` does not bring it back. Use a new `key` for each new event, for example with the time in it.
- A plugin has one alert at a time. A new `key` replaces the old alert.
- `needs_you` comes before `slow`, and `slow` before `finished`. Within a level the newest comes first.
- `finished` disappears after 5 minutes and never wakes the display. The other levels stay until you call `clearAlert()`.
- `wake` works only with the `wake` permission. Without it the alert still shows.

## Permissions

The app shows every permission before it installs the plugin. An update that asks for more shows what is new. An update that adds a host also deletes the plugin's storage and saved keys.

```json
"permissions": { "readings": true, "wake": true, "hosts": ["api.example.com"] }
```

| Permission | What it allows |
| --- | --- |
| `readings` | `readings()`: `cpu_percent`, `gpu_percent`, `memory_percent`, `gpu_temperature_c`, and the display's alert `limits` under the same names |
| `programs` | `programs()`: up to 32 of `{name, cpu_percent, gpu_percent, memory_bytes}` |
| `agents` | `agents()`: up to 16 of `{project, status, time}` for connected coding agents. The status is `working`, `needs_you`, `finished` or `failed`. |
| `track` | `track()`: `{title, artist, album, state}` or `null`. The state is `playing`, `paused` or `stopped`. |
| `wake` | Waking the display during scheduled sleep |
| `hosts` | `fetch()` to up to 8 exact host names, without wildcards or ports |

Any reading can be `null`. All readings, `limits` and `track()` are `null` while the sender is off. `limits` is also `null` until the display has reported it. `programs()` and `agents()` can return empty lists.

A call without the permission throws the text `denied`. Page, alert, settings and storage need no permission.

## Web requests

`fetch` does not wait. Call it with the same URL in each update until it returns a result:

```js
const reply = fetch("https://api.example.com/value");
if (reply !== null && reply.status === 200) last = reply.body;
```

- `null` means there is no result yet, the request failed, or the last request started less than 60 seconds ago.
- A result is kept for 60 seconds. After that `fetch` returns `null` again while it asks for a new one, so keep the last good value yourself.
- Each plugin can start one request per minute, for all its URLs together, and keeps only the newest result.
- Requests are HTTPS `GET` only. They time out after 5 seconds. The body can have up to 32768 bytes of UTF-8 text.
- The host must be listed in `hosts`. Up to 3 redirects are followed, only to listed hosts. Addresses in a local or private network are blocked.
- The app sends no `User-Agent`. Some services refuse such requests.
- A host that is not listed throws `denied`. A URL that is not allowed throws `invalid`.

For a private key, declare a `secret` setting and pass its name: `fetch(url, "token")`. The app sends the key as `Authorization: Bearer <key>`, and your script never sees it. Without a saved key the call throws `denied`. The website that gets the key could still reveal it, so list only hosts you trust.

## Limits

| What | Limit |
| --- | --- |
| Installed plugins | 16, including the 2 built-in ones |
| `manifest.json` | 16384 bytes |
| `main.js` | 50000 bytes of UTF-8 |
| `.cydplugin` file | 131072 bytes |
| One update | 2 seconds, 50000 statements, 16 MB of memory, 64 nested calls |
| Calls for data, storage and web in one update | 32 |
| Page and alert | 3072 and 768 bytes as JSON |
| Storage | 32 keys, 1024 bytes of one-line text each, 8192 bytes together |

Storage keys follow the same rules as setting keys. `JSON.stringify` gives one-line text, so it is a simple way to save an object.

## When something goes wrong

An update fails when the script throws an error, reaches a limit, or sends a page or alert that breaks a rule. Then:

1. Its page and alert disappear. Other plugins and the PC readings carry on.
2. The card in the app shows **Paused after an error** and the kind of problem. It does not show the text of the error.
3. After 30 seconds the script starts again from the top, with its storage kept.
4. After 3 failures in a row the plugin is turned off until you turn it on again.

All plugins share one process. When a script hangs so badly that the app must stop that process, the pages and alerts of all plugins disappear until their next update. A plugin that causes this 3 times is turned off, even if it worked in between. Turning it on by hand, an update or an app restart starts the count again.

You can catch `denied` and `invalid` with `try`. Breaking a limit or calling a function in the wrong way fails the update even inside `try`.

## Package and share

A `.cydplugin` file is a ZIP with `manifest.json` and `main.js` at the top level and nothing else. In PowerShell, from the folder that contains `break-timer`:

```powershell
Compress-Archive -Path break-timer\manifest.json, break-timer\main.js -DestinationPath break-timer.zip
Rename-Item break-timer.zip break-timer.cydplugin
```

Install it with **Plugins → Install from file**. Try this yourself before you share the file.

There is no plugin store and nobody reviews plugins. People get the file from you and decide whether to trust it, so ask only for the permissions you need.
