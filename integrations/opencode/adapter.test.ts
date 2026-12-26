import assert from "node:assert/strict"
import { once } from "node:events"
import { createServer } from "node:http"
import type { AddressInfo } from "node:net"
import { setTimeout as sleep } from "node:timers/promises"
import { test } from "node:test"
import { createAdapter, postAgentUpdate } from "./index.ts"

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

test("closing clears every session that the PC still shows", async () => {
  const sent: Update[] = []
  let busy = 0, most = 0, refuse = true
  const adapter = createAdapter({ lookup, retryDelays: [], send: async (item) => {
    sent.push(item)
    most = Math.max(most, ++busy)
    await sleep(1)
    busy--
    return refuse && item.session === "lost" ? 503 : 204
  } })
  for (let i = 0; i < 60; i++) adapter.event({ type: "permission.asked", data: { sessionID: `s${i}`, id: "a" } })
  await until(() => sent.length === 60)
  for (const sessionID of ["done", "lost"]) adapter.event({ type: "session.execution.interrupted", data: { sessionID } })
  await until(() => sent.length === 62 && busy === 0)
  await sleep(5)
  const before = Math.max(...sent.map((item) => item.revision))
  refuse = false
  sent.length = most = 0
  await Promise.all([adapter.close(), adapter.close()])
  adapter.event({ type: "permission.asked", data: { sessionID: "late", id: "a" } })
  await sleep(10)
  assert.deepEqual(sent.map((item) => item.session).sort(),
    [...Array.from({ length: 60 }, (_, i) => `s${i}`), "lost"].sort())
  assert.ok(sent.every((item) => item.status === "clear" && item.revision > before && item.project === "demo"))
  assert.equal(new Set(sent.map((item) => item.revision)).size, sent.length)
  assert.ok(most <= 8)
})

test("closing is quick and quiet when the receiver hangs or fails", async () => {
  for (const reply of [() => new Promise<number>(() => {}), () => { throw new Error("Receiver is closed") }]) {
    let sent = 0
    const adapter = createAdapter({ lookup, send: async (item) => {
      sent++
      return item.status === "clear" ? reply() : 204
    } })
    adapter.event({ type: "permission.asked", data: { sessionID: "s", id: "a" } })
    await until(() => sent === 1)
    const start = Date.now()
    await adapter.close()
    assert.ok(Date.now() - start < 1000)
    assert.equal(sent, 2)
  }
})

test("sends the token and event directly to loopback with an ambient proxy configured", async (t) => {
  const token = "a".repeat(64)
  const body = JSON.stringify({ session: "s", project: "démonstration", status: "needs_you",
    subagent: false, revision: 1790000000000 })
  const received: unknown[] = []
  let proxied = 0
  const receiver = createServer((request, response) => {
    let payload = ""
    request.setEncoding("utf8")
    request.on("data", (chunk: string) => { payload += chunk })
    request.on("end", () => {
      received.push({ url: request.url, authorization: request.headers.authorization, payload })
      response.writeHead(204).end()
    })
  })
  const proxy = createServer((request, response) => {
    proxied++
    request.resume()
    response.writeHead(502).end()
  })
  receiver.listen(0, "127.0.0.1")
  proxy.listen(0, "127.0.0.1")
  t.after(() => { receiver.close(); proxy.close() })
  await Promise.all([once(receiver, "listening"), once(proxy, "listening")])
  const proxyUrl = `http://127.0.0.1:${(proxy.address() as AddressInfo).port}`
  const env = { HTTP_PROXY: proxyUrl, http_proxy: proxyUrl, NO_PROXY: "", no_proxy: "" }
  const previous = Object.entries(env).map(([key]) => [key, process.env[key]] as const)
  Object.assign(process.env, env)
  t.after(() => {
    for (const [key, value] of previous) {
      if (value === undefined) delete process.env[key]
      else process.env[key] = value
    }
  })
  const status = await postAgentUpdate(body, token, AbortSignal.timeout(2000), (receiver.address() as AddressInfo).port)
  assert.equal(proxied, 0)
  assert.equal(status, 204)
  assert.deepEqual(received, [{ url: "/agent", authorization: `Bearer ${token}`, payload: body }])
})
