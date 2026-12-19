// Wires Ghostie Writing to the browser: the owner's IndexedDB, the v2 endpoints,
// and the moments to sync (open, back to the foreground, reconnect, after a write,
// every 30 s while visible). Signing in as someone else switches to that owner's
// own database; the earlier owner's work stays where it was and is never sent.
import { useCallback, useEffect, useRef, useState } from 'react'
import type { CopyworkCard } from './model.ts'
import { MemoryDb, dbName, lastOwner, openIndexedDb, rememberOwner, type LocalDb, type OwnerRef } from './store.ts'
import {
  WritingSync,
  type Capture,
  type Draft,
  type LocalBookState,
  type LocalCompletion,
  type LocalDrillRecord,
  type OutboxItem,
  type Reply,
  type SyncStatus,
  type Transport,
} from './sync.ts'
import type { Capabilities, CommandEnvelope, PreferenceView, RunView, WritingHistoryResponse } from './types.ts'

const BASE = '/api/practise-hub/v2'

async function reply(res: Response): Promise<Reply> {
  let body: unknown = null
  try { body = await res.json() } catch { /* empty or not JSON */ }
  return { status: res.status, body, retryAfter: res.headers.get('Retry-After') }
}

const tzHeaders = () => ({
  'X-Tz-Offset': String(new Date().getTimezoneOffset()),
  'X-Tz-Zone': Intl.DateTimeFormat().resolvedOptions().timeZone || '',
})

export const fetchTransport: Transport = {
  capabilities: () => fetch(`${BASE}/capabilities`, { credentials: 'include', cache: 'no-store' }).then(reply),
  changes: (scope, cursor) => {
    const q = new URLSearchParams({ scope })
    if (cursor) q.set('cursor', cursor)
    return fetch(`${BASE}/changes?${q}`, { credentials: 'include', cache: 'no-store' }).then(reply)
  },
  command: (env: CommandEnvelope) => fetch(`${BASE}/commands`, {
    method: 'POST', credentials: 'include', cache: 'no-store',
    headers: { 'Content-Type': 'application/json', 'X-Dashboard-Action': '1', ...tzHeaders() },
    body: JSON.stringify(env),
  }).then(reply),
}

export async function fetchWritingHistory(): Promise<WritingHistoryResponse | null> {
  try {
    const res = await fetch(`${BASE}/writing/history`, {
      credentials: 'include',
      cache: 'no-store',
      headers: tzHeaders(),
    })
    if (!res.ok) return null
    return (await res.json()) as WritingHistoryResponse
  } catch {
    return null
  }
}

export function newUuid(): string {
  if (typeof crypto.randomUUID === 'function') return crypto.randomUUID()
  // Not a secure context (a phone on the LAN over http): build a v4 UUID by hand.
  const b = crypto.getRandomValues(new Uint8Array(16))
  b[6] = (b[6] & 0x0f) | 0x40; b[8] = (b[8] & 0x3f) | 0x80
  const h = [...b].map(x => x.toString(16).padStart(2, '0')).join('')
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`
}

const DEVICE = 'pd:ghostie-writing:device'
function deviceId() {
  try {
    let id = localStorage.getItem(DEVICE)
    if (!id) { id = `phone-${newUuid().slice(0, 18)}`; localStorage.setItem(DEVICE, id) }
    return id
  } catch { return 'phone-unsaved' }
}

const zone = () => Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
export const browserClock = {
  now: () => new Date(),
  timeZone: zone,
  localDate: () => new Intl.DateTimeFormat('en-CA', { timeZone: zone(), year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date()),
}

export type Snapshot = {
  runs: (RunView & { pendingOp?: string })[]
  locals: LocalCompletion[]
  captures: Capture[]
  outbox: OutboxItem[]
  drafts: Draft[]
  preferences: PreferenceView[]
  books: LocalBookState[]
  drills: LocalDrillRecord[]
  copywork: CopyworkCard[]
  history: WritingHistoryResponse | null
  status: SyncStatus
}

export type Writing =
  | { phase: 'loading' }
  | { phase: 'no-owner' }
  | { phase: 'ready'; sync: WritingSync; durable: boolean; offlineCopy: boolean; snap: Snapshot }

async function openOwner(owner: OwnerRef): Promise<{ db: LocalDb; durable: boolean }> {
  try { return { db: await openIndexedDb(dbName(owner.ownerId, owner.destinationId)), durable: true } } catch {
    // No browser storage (blocked or private mode): every save fails visibly instead of pretending.
    const db = new MemoryDb('unavailable')
    db.failWrites = Number.POSITIVE_INFINITY
    return { db, durable: false }
  }
}

export function useWriting(): Writing & { setOfflineCopy: (on: boolean) => Promise<void>; syncNow: () => Promise<void> } {
  const [state, setState] = useState<Writing>({ phase: 'loading' })
  const ref = useRef<{ sync: WritingSync; db: LocalDb; durable: boolean; offlineCopy: boolean; history: WritingHistoryResponse | null } | null>(null)
  const [generation, setGeneration] = useState(0)

  const publish = useCallback(async () => {
    const cur = ref.current
    if (!cur) return
    const s = cur.sync
    const [runs, locals, captures, outbox, drafts, preferences, books, drills, copywork] = await Promise.all([
      s.runs(), s.locals(), s.captures(), s.outbox(), s.drafts(), s.preferences(), s.books(), s.drills(), s.copyworkCards(),
    ])
    if (ref.current !== cur) return
    setState({
      phase: 'ready',
      sync: s,
      durable: cur.durable,
      offlineCopy: cur.offlineCopy,
      snap: {
        runs, locals, captures, outbox, drafts, preferences, books, drills, copywork,
        history: cur.history,
        status: s.status,
      },
    })
  }, [])

  const refreshHistory = useCallback(async () => {
    const cur = ref.current
    if (!cur) return
    const hist = await fetchWritingHistory()
    if (hist && ref.current === cur) {
      cur.history = hist
      if (cur.offlineCopy && cur.durable) {
        await cur.db.write([{ store: 'meta', key: 'cachedHistory', value: hist }]).catch(() => {})
      }
      await publish()
    }
  }, [publish])

  // Open the signed-in owner's storage (or, offline, the last owner seen on this phone).
  useEffect(() => {
    let cancelled = false
    let unsubscribe = () => {}
    void (async () => {
      let owner: OwnerRef | null = null
      let caps: Capabilities | null = null
      try {
        const r = await fetchTransport.capabilities()
        if (r.status === 200) { caps = r.body as Capabilities; owner = { ownerId: caps.ownerId, destinationId: caps.destinationId } }
      } catch { /* offline */ }
      owner ??= lastOwner()
      if (cancelled) return
      if (!owner) { setState({ phase: 'no-owner' }); return }
      rememberOwner(owner)
      const { db, durable } = await openOwner(owner)
      if (cancelled) { db.close(); return }
      const offlineCopy = durable && (await db.get<boolean>('meta', 'offline')) === true
      const cachedHistory = durable ? ((await db.get<WritingHistoryResponse>('meta', 'cachedHistory')) ?? null) : null
      const sync = new WritingSync({ db, cache: offlineCopy ? db : new MemoryDb('runs'), transport: fetchTransport, owner, deviceId: deviceId(), clock: browserClock, newId: newUuid })
      await sync.load()
      if (caps) { sync.grantVersion = caps.grantVersion; sync.catalogueVersion = caps.catalogueVersion; sync.grantedScopes = caps.scopes }
      ref.current = { sync, db, durable, offlineCopy, history: cachedHistory }
      unsubscribe = sync.subscribe(() => void publish())
      await publish()
      if (caps) {
        await sync.flush()
        await sync.pullAll()
        await refreshHistory()
      }
    })()
    return () => { cancelled = true; unsubscribe(); ref.current?.db.close(); ref.current = null }
  }, [generation, publish, refreshHistory])

  const syncNow = useCallback(async () => {
    const cur = ref.current
    if (!cur) return
    const r = await cur.sync.refreshCapabilities()
    if (r === 'owner_changed') { setState({ phase: 'loading' }); setGeneration(g => g + 1); return }
    if (r === 'ok') {
      await cur.sync.flush()
      await cur.sync.pullAll()
      await refreshHistory()
    }
    await publish()
  }, [publish, refreshHistory])

  // Foreground, reconnect and every 30 s while visible.
  useEffect(() => {
    const onVisible = () => { if (document.visibilityState === 'visible') void syncNow() }
    const onOnline = () => void syncNow()
    document.addEventListener('visibilitychange', onVisible)
    window.addEventListener('online', onOnline)
    const timer = window.setInterval(() => { if (document.visibilityState === 'visible') void syncNow() }, 30_000)
    return () => { document.removeEventListener('visibilitychange', onVisible); window.removeEventListener('online', onOnline); clearInterval(timer) }
  }, [syncNow])

  const setOfflineCopy = useCallback(async (on: boolean) => {
    const cur = ref.current
    if (!cur || !cur.durable || on === cur.offlineCopy) return
    await cur.db.write([{ store: 'meta', key: 'offline', value: on }])
    if (on) await cur.sync.useCache(cur.db)
    else {
      await cur.sync.useCache(new MemoryDb('runs'))
      // Stop keeping the service's copy on this phone; runs started here and not yet sent stay.
      const kept = await cur.db.all<RunView & { pendingOp?: string }>('runs')
      const pending = new Set((await cur.sync.outbox()).map(i => i.operationId))
      await cur.db.write([
        ...kept.filter(r => !(r.pendingOp && pending.has(r.pendingOp))).map(r => ({ store: 'runs' as const, key: r.id })),
        { store: 'meta', key: 'cachedHistory' },
        ...['prompts', 'candidates', 'writing_progress', 'coaching_summaries'].map(s => ({ store: 'cursors' as const, key: s })),
      ])
    }
    cur.offlineCopy = on
    await publish()
  }, [publish])

  return { ...state, setOfflineCopy, syncNow }
}
