# Lyrics from Cider as a second source

Asked for by the user on 2027-01-01: some songs have no lyrics in LRCLIB but have them in Apple Music, and Cider, the user's player, gives them with word times. Cider is a niche player, so this works by itself and has no setting.

## What was measured

Cider 4.1.0 on `127.0.0.1:10767`, read only, with **Require API tokens** off:

- `GET /api/v1/playback/now-playing` names the playing track, with `playParams.catalogId`, `playParams.id` and `durationInMillis`.
- `GET /api/v2/lyrics/{id}?words=true` answers within about a second. `/api/v1/lyrics/{id}` always answers 401. Without `words=true` the word times are missing.
- Of 14 songs from the queue, 12 had lyrics and 7 of them word times. In three songs with word times, all 1,076 words matched their lines.
- The address has to be `127.0.0.1`. With `localhost` each request took 2 s longer, because Windows tries IPv6 first.
- Requests for songs that are not playing sometimes get no answer for more than 12 s.

## Approaches

| Approach | Trade-off |
| --- | --- |
| **LRCLIB and Cider at the same time, the better answer wins** (chosen) | No extra wait for songs LRCLIB knows with word times. Others may wait for Cider, for 5 s at most. |
| Cider first | LRCLIB has word times for songs where Apple Music has only lines. Everyone would wait for Cider. |
| A setting with a token field | One more thing to explain, for very few people. |

## Behaviour

- Only while **Synced lyrics** is on. The app talks to this PC only and sends nothing but the number of the song.
- Both sources are asked together. LRCLIB's answer wins at once if it has word times for at least three quarters of its lines. Otherwise Cider's answer wins if LRCLIB has no lyrics or failed, or if Cider has word times for more lines and is as complete: at least three quarters of LRCLIB's lines, and word times for a quarter of its own.
- Cider's track has to be the one Windows reports: same title, artist and kind of version, length within 3 s. After a track change Cider can be late, so the app looks three times, 500 ms apart.
- Lines go through the same steps as LRCLIB's: cleaning, romanization, Japanese script, breaks and word limits. A backing line that starts before the line above it has ended is left out, because the display shows one current line.
- Nothing from Cider is saved on disk.
- Everything that goes wrong is silent: no Cider, a token required (401), another program on the port, bad data, no answer in 5 s. Then the app behaves as before. Connecting may take 500 ms at most, so PCs without Cider do not wait.

## First run with real songs

Nine songs, the real services, nothing saved. This run showed two things to change:

- LRCLIB won with word times for 3 of 70 lines, or 14 of 42, while Cider had nearly all. So the source with more timed lines wins.
- LRCLIB had word times that the app threw away. One entry holds two sets of line times, usually less than half a second apart, and 5.5.0 accepted 0.02 s. Now a line has to have the same text and be at most 1 s away.

Not in scope: a token, the queue, controlling Cider, other players.
