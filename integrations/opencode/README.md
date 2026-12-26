# OpenCode V2 agent status

CYD Stats Connect previews adding `plugins/cyd-stats/index.ts` to the OpenCode settings folder, normally `~/.config/opencode`. Accept the preview to write it. OpenCode V2 discovers the plugin there for every project. Disconnect previews backing up and removing that managed file. Neither action edits `opencode.json(c)` or other plugins.

The generated file and its backups contain the local receiver token. Keep them private and out of version control. The plugin sends the project folder name, opaque session ID, status, subagent flag and update revision to the PC app on `127.0.0.1:8766`. It never sends prompts, tool data or request IDs. If the receiver is closed, agent work continues while delivery retries in the background.

When OpenCode closes the plugin, it clears its sessions on the PC. This takes at most half a second and is tried once. If OpenCode is killed, its last state stays for up to 24 hours, or until **Agent status** is turned off.

For development, copy `index.ts` and `adapter.test.ts` to a temporary directory with `@opencode/plugin` 2.6.7 and run `node --test adapter.test.ts` with Node 24. The test uses fake events and a fake receiver. See the [server plugin API](https://opencode.ai/docs/build/plugins/server) and [event schemas](https://opencode.ai/docs/openapi.json).
