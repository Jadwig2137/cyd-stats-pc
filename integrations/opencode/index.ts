// Managed by CYD Stats: OpenCode V2 agent status.
import { Agent, request } from "node:http"
import { Plugin } from "@opencode/plugin"

const token = "__CYD_STATS_AGENT_TOKEN__"
const capacity = 64
const expiry = 86_400_000
const delays = [1000, 2000, 4000, 8000, 16000, 32000]
const eventTypes = [
  "permission.asked", "permission.replied", "form.created", "form.replied", "form.cancelled",
  "session.execution.started", "session.execution.succeeded", "session.execution.failed",
  "session.execution.interrupted",
] as const

type Status = "working" | "needs_you" | "finished" | "failed" | "clear"
type Identity = { project: string; subagent: boolean }
type Session = { pairs: Set<string>; overflow: boolean; seen: number; cleared: boolean; identity?: Identity }
type Update = { status: Status; revision: number; session: Session; due: number; retries: number }
type Event = {
  type: string
  location?: { directory: string }
  data: { sessionID?: string; id?: string; requestID?: string; form?: { sessionID: string; id: string } }
}
type Options = {
  lookup: (session: string, signal: AbortSignal) => Promise<Identity | undefined>
  send: (event: Identity & { session: string; status: Status; revision: number }, signal: AbortSignal) => Promise<number>
  now?: () => number
  retryDelays?: readonly number[]
  closeLimit?: number
}

const utf8 = new TextEncoder()
const directAgent = new Agent()

export function postAgentUpdate(body: string, credential: string, signal: AbortSignal, port = 8766) {
  return new Promise<number>((resolve, reject) => {
    // Use a dedicated direct agent so runtime proxy settings cannot see the token.
    const post = request({
      hostname: "127.0.0.1",
      port,
      path: "/agent",
      method: "POST",
      agent: directAgent,
      signal,
      headers: {
        Authorization: `Bearer ${credential}`,
        "Content-Type": "application/json",
        "Content-Length": utf8.encode(body).length,
      },
    }, (response) => {
      resolve(response.statusCode!)
      response.destroy()
    })
    post.on("error", reject)
    post.end(body)
  })
}

function valid(value: unknown, length: number): value is string {
  return typeof value === "string" && value.length > 0 && value.length <= length &&
    !/[\x00-\x1f\x7f]/.test(value) && utf8.encode(value).length <= length
}

function directoryPath(path: string) {
  const normalized = path.replace(/\\/g, "/").replace(/\/+$/, "")
  return /^[a-z]:\//i.test(normalized) ? normalized.toLowerCase() : normalized
}

export function createAdapter({ lookup, send, now = Date.now, retryDelays = delays, closeLimit = 500 }: Options) {
  const stop = new AbortController()
  const sessions = new Map<string, Session>()
  const pending = new Map<string, Update>()
  const inFlight = new Set<string>()
  let revision = -1
  let timer: ReturnType<typeof setTimeout> | undefined
  let closing: Promise<void> | undefined

  function expire() {
    const time = now()
    for (const [id, session] of sessions) {
      if (time - session.seen < expiry) continue
      sessions.delete(id)
      pending.delete(id)
    }
  }

  function schedule() {
    clearTimeout(timer)
    if (stop.signal.aborted) return
    let next = Infinity
    for (const session of sessions.values()) next = Math.min(next, session.seen + expiry)
    if (inFlight.size < 4) {
      for (const [id, work] of pending) {
        if (!inFlight.has(id)) next = Math.min(next, work.due)
      }
    }
    if (next !== Infinity) timer = setTimeout(pump, Math.max(0, next - now()))
  }

  function pump() {
    expire()
    for (const [id, work] of pending) {
      if (inFlight.size >= 4) break
      if (inFlight.has(id) || work.due > now()) continue
      inFlight.add(id)
      void deliver(id, work)
    }
    schedule()
  }

  async function deliver(id: string, work: Update) {
    let retry = false
    try {
      const deadline = () => AbortSignal.any([stop.signal, AbortSignal.timeout(2000)])
      const identity = work.session.identity ?? await lookup(id, deadline())
      if (!identity || stop.signal.aborted || pending.get(id) !== work) return
      work.session.identity = identity
      const code = await send({ session: id, project: identity.project, status: work.status,
        subagent: identity.subagent, revision: work.revision }, deadline())
      retry = code >= 500 && code <= 599
      if (pending.get(id) === work) work.session.cleared = work.status === "clear" && code === 204
    } catch {
      retry = true
    } finally {
      inFlight.delete(id)
      if (pending.get(id) === work) {
        const delay = retryDelays[work.retries]
        if (retry && !stop.signal.aborted && delay !== undefined) {
          work.retries++
          work.due = now() + delay
        } else {
          pending.delete(id)
        }
      }
      schedule()
    }
  }

  function event({ type, data }: Event) {
    if (stop.signal.aborted) return
    const payload = type === "form.created" ? data.form : data
    const id = payload?.sessionID
    if (!valid(id, 128)) return

    let status: Status
    let pair: string | undefined
    let adding = false
    switch (type) {
      case "permission.asked":
      case "permission.replied":
      case "form.created":
      case "form.replied":
      case "form.cancelled": {
        const request = type === "permission.replied" ? data.requestID : payload?.id
        if (!valid(request, 256)) return
        pair = (type.startsWith("permission.") ? "p:" : "f:") + request
        adding = type === "permission.asked" || type === "form.created"
        status = "working"
        break
      }
      case "session.execution.started": status = "working"; break
      case "session.execution.succeeded": status = "finished"; break
      case "session.execution.failed": status = "failed"; break
      case "session.execution.interrupted": status = "clear"; break
      default: return
    }

    expire()
    let session = sessions.get(id)
    if (!session) {
      if (pair && !adding) return
      if (sessions.size >= capacity) {
        const oldest = sessions.keys().next().value!
        sessions.delete(oldest)
        pending.delete(oldest)
      }
      session = { pairs: new Set(), overflow: false, seen: now(), cleared: false }
    }
    if (pair) {
      if (adding) {
        if (session.pairs.has(pair)) return
        if (session.pairs.size < 128) session.pairs.add(pair)
        else if (session.overflow) return
        else session.overflow = true
      } else if (!session.pairs.delete(pair)) return
    }
    if (status !== "working") {
      session.pairs.clear()
      session.overflow = false
    } else if (session.overflow || session.pairs.size) {
      status = "needs_you"
    }
    session.seen = now()
    session.cleared = false
    sessions.delete(id)
    sessions.set(id, session)
    revision = Math.max(session.seen, revision + 1)
    pending.set(id, { session, status, revision, due: session.seen, retries: 0 })
    schedule()
  }

  // Nobody reports these sessions any more, so the PC must not keep waiting for an answer.
  async function clearAll() {
    // Without an identity nothing was ever sent.
    const open = [...sessions].filter(([, session]) => session.identity && !session.cleared)
    stop.abort()
    clearTimeout(timer)
    pending.clear()
    sessions.clear()
    if (!open.length) return
    const limit = new AbortController()
    const worker = async () => {
      for (let next = open.pop(); next && !limit.signal.aborted; next = open.pop()) {
        const [id, { identity }] = next
        revision = Math.max(now(), revision + 1)
        try {
          await send({ session: id, project: identity!.project, status: "clear",
            subagent: identity!.subagent, revision }, limit.signal)
        } catch {}
      }
    }
    let end: ReturnType<typeof setTimeout> | undefined
    await Promise.race([
      Promise.all(Array.from({ length: 8 }, worker)),
      new Promise((resolve) => { end = setTimeout(resolve, closeLimit) }),
    ])
    clearTimeout(end)
    limit.abort()
  }

  return {
    event,
    // Takes at most closeLimit and never fails.
    close: () => closing ??= clearAll(),
  }
}

export default Plugin.define({
  id: "cyd-stats.agent-status",
  setup(ctx) {
    if (!/^[0-9a-f]{64}$/.test(token)) return
    const controller = new AbortController()
    const location = directoryPath(ctx.location.directory)
    const adapter = createAdapter({
      async lookup(sessionID, signal) {
        const data = await ctx.session.get({ sessionID }, { signal })
        if (directoryPath(data.location.directory) !== location) return
        const project = data.location.directory.replace(/[\\/]+$/, "").split(/[\\/]/).pop()
        if (valid(project, 96) && project !== "." && project !== ".." && !/^[a-z]:$/i.test(project)) {
          return { project, subagent: Boolean(data.parentID) }
        }
      },
      send(event, signal) {
        return postAgentUpdate(JSON.stringify(event), token, signal)
      },
    })
    const close = () => {
      controller.abort()
      return adapter.close()
    }
    void (async () => {
      for await (const event of ctx.event.subscribe({ types: [...eventTypes], signal: controller.signal })) {
        if (!event.location || directoryPath(event.location.directory) === location) adapter.event(event)
      }
    })().catch(() => {}).finally(close)
    return close
  },
})
