// Owner-scoped local storage for Ghostie Writing. One IndexedDB database per
// owner and destination, so a different signed-in owner never sees, or sends,
// another owner's pending work. Every write is one atomic batch: a pulled page and
// its cursor, or a completion and its pending command, land together or not at all.
//
// The interface is small so the node tests can run the same client against an
// in-memory store (with injectable failures).

export const STORES = [
  'runs', 'local', 'drafts', 'outbox', 'cursors', 'captures', 'meta',
  'preferences', 'responses', 'books', 'drills',
] as const
export type StoreName = typeof STORES[number]
export type Op = { store: StoreName; key: string; value?: unknown } // value undefined = delete

export interface LocalDb {
  readonly name: string
  get<T>(store: StoreName, key: string): Promise<T | undefined>
  all<T>(store: StoreName): Promise<T[]>
  /** All or nothing. Rejects when the browser refuses the write (quota, private mode, blocked). */
  write(ops: Op[]): Promise<void>
  close(): void
}

export const dbName = (ownerId: string, destinationId: string) => `ghostie-writing:${ownerId}:${destinationId}`

export class MemoryDb implements LocalDb {
  readonly name: string
  data = new Map<StoreName, Map<string, unknown>>(STORES.map(s => [s, new Map()]))
  /** Fail the next N writes, as a full or blocked browser store would. */
  failWrites = 0
  constructor(name: string) { this.name = name }
  async get<T>(store: StoreName, key: string) { return structuredClone(this.data.get(store)!.get(key)) as T | undefined }
  async all<T>(store: StoreName) { return [...this.data.get(store)!.values()].map(v => structuredClone(v)) as T[] }
  async write(ops: Op[]) {
    if (this.failWrites > 0) { this.failWrites--; throw new Error('QuotaExceededError') }
    for (const op of ops) {
      const s = this.data.get(op.store)!
      if (op.value === undefined) s.delete(op.key)
      else s.set(op.key, structuredClone(op.value))
    }
  }
  close() { /* nothing to release */ }
}

const req = <T>(r: IDBRequest<T>) => new Promise<T>((resolve, reject) => { r.onsuccess = () => resolve(r.result); r.onerror = () => reject(r.error) })

export async function openIndexedDb(name: string): Promise<LocalDb> {
  if (typeof indexedDB === 'undefined') throw new Error('IndexedDB unavailable')
  const open = indexedDB.open(name, 2)
  open.onupgradeneeded = () => { for (const s of STORES) if (!open.result.objectStoreNames.contains(s)) open.result.createObjectStore(s) }
  const db = await req(open)
  // Another tab upgrading or the owner deleting site data: let go rather than block it.
  db.onversionchange = () => db.close()
  return {
    name,
    async get<T>(store: StoreName, key: string) { return await req(db.transaction(store).objectStore(store).get(key)) as T | undefined },
    async all<T>(store: StoreName) { return await req(db.transaction(store).objectStore(store).getAll()) as T[] },
    write(ops: Op[]) {
      return new Promise<void>((resolve, reject) => {
        const names = [...new Set(ops.map(o => o.store))]
        if (names.length === 0) { resolve(); return }
        let tx: IDBTransaction
        try { tx = db.transaction(names, 'readwrite', { durability: 'strict' }) } catch (e) { reject(e); return }
        // Resolve only on commit: a quota failure aborts the whole batch.
        tx.oncomplete = () => resolve()
        tx.onabort = () => reject(tx.error ?? new Error('write aborted'))
        tx.onerror = () => { /* surfaces as abort */ }
        for (const op of ops) {
          const s = tx.objectStore(op.store)
          if (op.value === undefined) s.delete(op.key)
          else s.put(op.value, op.key)
        }
      })
    },
    close() { db.close() },
  }
}

// The last owner this phone saw, so an offline reopen finds its own database.
const LAST_OWNER = 'pd:ghostie-writing:owner'
export type OwnerRef = { ownerId: string; destinationId: string }
export function lastOwner(): OwnerRef | null {
  try { const v = JSON.parse(localStorage.getItem(LAST_OWNER) ?? 'null'); return v?.ownerId && v?.destinationId ? v : null } catch { return null }
}
export function rememberOwner(o: OwnerRef) { try { localStorage.setItem(LAST_OWNER, JSON.stringify(o)) } catch { /* private mode: online only */ } }
