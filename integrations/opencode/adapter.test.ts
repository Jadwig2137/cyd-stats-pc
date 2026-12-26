import assert from "node:assert/strict"
import { setTimeout as sleep } from "node:timers/promises"
import { test } from "node:test"
import { createAdapter } from "./index.ts"

const lookup = async () => ({ project: "demo", subagent: true })
type Send = Parameters<typeof createAdapter>[0]["send"]
type Update = Parameters<Send>[0]

async function until(condition: () => boolean) {
  const end = Date.now() + 2000
  while (!condition()) {
    if (Date.now() >= end) throw new Error("Timed out waiting for an adapter update")
    await sleep(5)
  }
}

test("aggregates documented permission and form pairs without transmitting their content", async (t) => {
  const sent: Update[] = []
  const adapter = createAdapter({ lookup, send: async (item) => { sent.push(item); return 204 } })
  t.after(() => adapter.close())
  adapter.event({ type: "permission.asked", data: { sessionID: "s", id: "shared" } })
  await until(() => sent.length === 1)
  adapter.event({ type: "permission.asked", data: { sessionID: "s", id: "shared" } })
  adapter.event({ type: "form.created", data: { form: { sessionID: "s", id: "shared" } } })
  await until(() => sent.length === 2)
  adapter.event({ type: "permission.replied", data: { sessionID: "s", requestID: "shared" } })
  await until(() => sent.length === 3)
  adapter.event({ type: "session.execution.started", data: { sessionID: "s" } })
  await until(() => sent.length === 4)
  adapter.event({ type: "form.cancelled", data: { sessionID: "s", id: "shared" } })
  await until(() => sent.length === 5)
  adapter.event({ type: "form.replied", data: { sessionID: "s", id: "shared" } })
  adapter.event({ type: "session.execution.other", data: { sessionID: "s" } })
  await sleep(25)
  assert.deepEqual(sent.map((item) => item.status), ["needs_you", "needs_you", "needs_you", "needs_you", "working"])
  assert.deepEqual(Object.keys(sent[0]).sort(), ["project", "revision", "session", "status", "subagent"])
  assert.equal(sent[0].subagent, true)
  assert.ok(sent.slice(1).every((item, i) => item.revision > sent[i].revision))
})

test("retries a lost resolution with its original revision after the receiver returns", async (t) => {
  const sent: Update[] = []
  let restored = false
  const adapter = createAdapter({ lookup, retryDelays: [20], send: async (item) => {
    sent.push(item)
    if (item.status === "working" && !restored) throw new Error("Receiver is closed")
    return 204
  } })
  t.after(() => adapter.close())
  adapter.event({ type: "permission.asked", data: { sessionID: "s", id: "a" } })
  await until(() => sent.length === 1)
  adapter.event({ type: "permission.replied", data: { sessionID: "s", requestID: "a" } })
  await until(() => sent.length === 2)
  restored = true
  await until(() => sent.length === 3)
  assert.deepEqual(sent[2], sent[1])
  assert.equal(sent[2].status, "working")
})

test("an older in-flight completion cannot drop newer work or revive its retry", async (t) => {
  const sent: Update[] = []
  let complete!: (status: number) => void
  const first = new Promise<number>((resolve) => { complete = resolve })
  const adapter = createAdapter({ lookup, retryDelays: [5], send: async (item) => {
    sent.push(item)
    return sent.length === 1 ? first : 204
  } })
  t.after(() => { complete(503); adapter.close() })
  adapter.event({ type: "permission.asked", data: { sessionID: "s", id: "a" } })
  await until(() => sent.length === 1)
  adapter.event({ type: "session.execution.succeeded", data: { sessionID: "s" } })
  adapter.event({ type: "session.execution.interrupted", data: { sessionID: "s" } })
  await sleep(25)
  assert.equal(sent.length, 1)
  complete(503)
  await until(() => sent.length === 2)
  await sleep(25)
  assert.deepEqual(sent.map((item) => item.status), ["needs_you", "clear"])
  assert.ok(sent[1].revision > sent[0].revision)
})

test("overflow stays urgent until execution ends", async (t) => {
  const sent: Update[] = []
  const adapter = createAdapter({ lookup, send: async (item) => { sent.push(item); return 204 } })
  t.after(() => adapter.close())
  for (let i = 0; i < 129; i++)
    adapter.event({ type: "permission.asked", data: { sessionID: "s", id: String(i) } })
  for (let i = 0; i < 129; i++)
    adapter.event({ type: "permission.replied", data: { sessionID: "s", requestID: String(i) } })
  await until(() => sent.length === 1)
  assert.equal(sent[0].status, "needs_you")
  adapter.event({ type: "session.execution.failed", data: { sessionID: "s" } })
  await until(() => sent.length === 2)
  assert.equal(sent[1].status, "failed")
  adapter.event({ type: "session.execution.started", data: { sessionID: "s" } })
  await until(() => sent.length === 3)
  assert.equal(sent[2].status, "working")
})

test("keeps at most 64 queued sessions and ignores replies for evicted pairs", async (t) => {
  const sent: Update[] = []
  const adapter = createAdapter({ lookup, send: async (item) => { sent.push(item); return 204 } })
  t.after(() => adapter.close())
  for (let i = 0; i < 65; i++)
    adapter.event({ type: "form.created", data: { form: { sessionID: `s${i}`, id: "form" } } })
  adapter.event({ type: "form.replied", data: { sessionID: "s0", id: "form" } })
  adapter.event({ type: "form.replied", data: { sessionID: "s64", id: "form" } })
  await until(() => sent.length === 64)
  assert.ok(sent.every((item) => item.session !== "s0"))
  assert.equal(sent.find((item) => item.session === "s64")?.status, "working")
})
