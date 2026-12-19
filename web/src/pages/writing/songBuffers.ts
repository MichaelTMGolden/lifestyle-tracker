// Independent per-song editor buffers for Song Anvil (M14, M15).
// Pure functions with zero DOM/network imports so Node tests can verify buffer isolation,
// refresh preservation, undo, recoverable backups and exact-revision critique gating directly.

export type SongFields = {
  title: string
  centralLine: string
  lyrics: string
  humanNotes: string
}

export type SongSaveState = 'clean' | 'dirty' | 'pending' | 'saved' | 'conflict' | 'failed'

export type ServerSongSnapshot = {
  id: number
  revision?: number
  stage: string
  title: string
  centralLine: string | null
  currentLyricsText: string
  notes: string | null
  humanNotes?: string | null
  dossierRevision?: number
}

export type SongBuffer = {
  songId: number
  baseRevision: number
  fields: SongFields
  serverFields: SongFields
  dirty: boolean
  saveState: SongSaveState
  history: SongFields[]
  error: string | null
  conflictReason: string | null
  conflictServer: ServerSongSnapshot | null
  critiqueApprovedForRevision: number | null
  updatedAt: string
}

export type SongBackup = {
  songId: number
  baseRevision: number
  fields: SongFields
  reason: string
  savedAt: string
}

export function fieldsFromSong(s: ServerSongSnapshot): SongFields {
  return {
    title: s.title,
    centralLine: s.centralLine ?? '',
    lyrics: s.currentLyricsText ?? '',
    humanNotes: (s.humanNotes !== undefined ? s.humanNotes : s.notes) ?? '',
  }
}

export function sameFields(a: SongFields, b: SongFields): boolean {
  return a.title === b.title && a.centralLine === b.centralLine && a.lyrics === b.lyrics && a.humanNotes === b.humanNotes
}

export function createBuffer(song: ServerSongSnapshot, now = new Date().toISOString()): SongBuffer {
  const f = fieldsFromSong(song)
  return {
    songId: song.id,
    baseRevision: song.revision ?? 1,
    fields: f,
    serverFields: f,
    dirty: false,
    saveState: 'clean',
    history: [],
    error: null,
    conflictReason: null,
    conflictServer: null,
    critiqueApprovedForRevision: null,
    updatedAt: now,
  }
}

/** Edit one song's buffer without touching any other song's buffer. Records an undo snapshot. */
export function editSongBuffer(
  buffers: Record<number, SongBuffer>,
  song: ServerSongSnapshot,
  patch: Partial<SongFields>,
  now = new Date().toISOString(),
): Record<number, SongBuffer> {
  const cur = buffers[song.id] ?? createBuffer(song, now)
  const nextFields: SongFields = { ...cur.fields, ...patch }
  if (sameFields(cur.fields, nextFields)) return buffers
  const dirty = !sameFields(nextFields, cur.serverFields)
  const history = [...cur.history.slice(-19), cur.fields]
  return {
    ...buffers,
    [song.id]: {
      ...cur,
      fields: nextFields,
      dirty,
      saveState: cur.saveState === 'conflict' ? 'conflict' : dirty ? 'dirty' : 'clean',
      history,
      error: null,
      critiqueApprovedForRevision: null, // Any edit invalidates prior critique approval until saved!
      updatedAt: now,
    },
  }
}

/** Undo the last edit on one song's buffer. */
export function undoSongBuffer(
  buffers: Record<number, SongBuffer>,
  songId: number,
  now = new Date().toISOString(),
): Record<number, SongBuffer> {
  const cur = buffers[songId]
  if (!cur || cur.history.length === 0) return buffers
  const prev = cur.history[cur.history.length - 1]
  const dirty = !sameFields(prev, cur.serverFields)
  return {
    ...buffers,
    [songId]: {
      ...cur,
      fields: prev,
      history: cur.history.slice(0, -1),
      dirty,
      saveState: cur.saveState === 'conflict' && !dirty ? 'clean' : dirty ? 'dirty' : 'clean',
      conflictServer: !dirty ? null : cur.conflictServer,
      conflictReason: !dirty ? null : cur.conflictReason,
      error: null,
      critiqueApprovedForRevision: null,
      updatedAt: now,
    },
  }
}

/**
 * Merge a fresh server overview without wiping another song's unsaved edits!
 * - Clean songs update to the server's latest fields & revision.
 * - Dirty songs keep their unsaved local buffer intact! If the server's revision moved ahead
 *   while this song was dirty, the song enters 'conflict' with both versions preserved.
 */
export function reconcileSongBuffers(
  buffers: Record<number, SongBuffer>,
  serverSongs: ServerSongSnapshot[],
  justSavedSongId: number | null = null,
  now = new Date().toISOString(),
): Record<number, SongBuffer> {
  const next: Record<number, SongBuffer> = {}
  for (const s of serverSongs) {
    const rev = s.revision ?? 1
    const serverFields = fieldsFromSong(s)
    const existing = buffers[s.id]
    if (!existing || s.id === justSavedSongId) {
      next[s.id] = {
        ...createBuffer(s, now),
        saveState: s.id === justSavedSongId ? 'saved' : existing?.saveState === 'saved' && existing.baseRevision === rev ? 'saved' : 'clean',
        critiqueApprovedForRevision: existing?.critiqueApprovedForRevision === rev ? rev : null,
      }
      continue
    }
    if (!existing.dirty && existing.saveState !== 'conflict' && existing.saveState !== 'failed') {
      next[s.id] = {
        ...existing,
        baseRevision: rev,
        fields: serverFields,
        serverFields,
        saveState: existing.saveState === 'saved' && existing.baseRevision === rev ? 'saved' : 'clean',
        critiqueApprovedForRevision: existing.critiqueApprovedForRevision === rev ? rev : null,
      }
      continue
    }
    // Unsaved dirty buffer! Protect it across refreshes.
    if (rev !== existing.baseRevision || s.stage === 'archived') {
      if (sameFields(existing.fields, serverFields) && s.stage !== 'archived') {
        next[s.id] = { ...createBuffer(s, now), saveState: 'saved' }
      } else {
        next[s.id] = {
          ...existing,
          serverFields,
          saveState: 'conflict',
          conflictReason: s.stage === 'archived' ? 'archived' : 'stale_revision',
          conflictServer: s,
          critiqueApprovedForRevision: null,
        }
      }
    } else {
      next[s.id] = existing
    }
  }
  // Also preserve any dirty buffer whose song disappeared from the list so work is never lost silently.
  for (const [idStr, b] of Object.entries(buffers)) {
    const id = Number(idStr)
    if (!next[id] && (b.dirty || b.saveState === 'conflict' || b.saveState === 'failed')) {
      next[id] = { ...b, saveState: 'conflict', conflictReason: b.conflictReason ?? 'removed_elsewhere' }
    }
  }
  return next
}

export function markBufferPending(buffers: Record<number, SongBuffer>, song: ServerSongSnapshot): Record<number, SongBuffer> {
  const cur = buffers[song.id] ?? createBuffer(song)
  return { ...buffers, [song.id]: { ...cur, saveState: 'pending', error: null } }
}

export function markBufferFailed(buffers: Record<number, SongBuffer>, song: ServerSongSnapshot, message: string): Record<number, SongBuffer> {
  const cur = buffers[song.id] ?? createBuffer(song)
  return { ...buffers, [song.id]: { ...cur, saveState: 'failed', error: message } }
}

export function markBufferConflict(
  buffers: Record<number, SongBuffer>,
  song: ServerSongSnapshot,
  reason: string,
  message: string,
  serverCurrent: ServerSongSnapshot | null,
): Record<number, SongBuffer> {
  const cur = buffers[song.id] ?? createBuffer(song)
  return {
    ...buffers,
    [song.id]: {
      ...cur,
      saveState: 'conflict',
      conflictReason: reason,
      error: message,
      conflictServer: serverCurrent ?? cur.conflictServer ?? song,
      serverFields: serverCurrent ? fieldsFromSong(serverCurrent) : cur.serverFields,
      critiqueApprovedForRevision: null,
    },
  }
}

export function setCritiqueApproval(
  buffers: Record<number, SongBuffer>,
  song: ServerSongSnapshot,
  approved: boolean,
): Record<number, SongBuffer> {
  const cur = buffers[song.id] ?? createBuffer(song)
  const rev = song.revision ?? 1
  return {
    ...buffers,
    [song.id]: {
      ...cur,
      critiqueApprovedForRevision: approved && !cur.dirty && cur.baseRevision === rev ? rev : null,
    },
  }
}

/** Critique requires the exact saved draft (not dirty, no conflict) AND explicit approval for this revision. */
export function canCritiqueSong(buffer: SongBuffer | undefined, song: ServerSongSnapshot): { ok: boolean; reason: string | null } {
  const rev = song.revision ?? 1
  if (!buffer) return { ok: false, reason: 'Approve this saved revision before running critique.' }
  if (buffer.dirty || buffer.saveState === 'dirty' || buffer.saveState === 'pending')
    return { ok: false, reason: 'Save your unsaved edits before running critique.' }
  if (buffer.saveState === 'conflict' || buffer.saveState === 'failed' || buffer.baseRevision !== rev)
    return { ok: false, reason: 'Resolve save state before running critique.' }
  if (buffer.critiqueApprovedForRevision !== rev)
    return { ok: false, reason: `Tick approval for saved Rev ${rev} first.` }
  return { ok: true, reason: null }
}

const BUFFERS_KEY = 'pd:song-anvil:buffers:v1'
const BACKUPS_KEY = 'pd:song-anvil:backups:v1'

export function loadPersistedBuffers(): Record<number, SongBuffer> {
  if (typeof localStorage === 'undefined') return {}
  try {
    const raw = JSON.parse(localStorage.getItem(BUFFERS_KEY) ?? 'null') as Record<string, SongBuffer> | null
    if (!raw || typeof raw !== 'object') return {}
    const out: Record<number, SongBuffer> = {}
    for (const [k, v] of Object.entries(raw)) {
      const id = Number(k)
      if (Number.isInteger(id) && v && typeof v === 'object' && v.fields) {
        out[id] = { ...v, saveState: v.saveState === 'pending' ? 'dirty' : v.saveState }
      }
    }
    return out
  } catch { return {} }
}

export function persistBuffers(buffers: Record<number, SongBuffer>): void {
  if (typeof localStorage === 'undefined') return
  try {
    // Persist any song that is dirty, conflicted or failed so unsaved work survives refresh/navigation.
    const keep: Record<number, SongBuffer> = {}
    for (const [k, v] of Object.entries(buffers)) {
      const id = Number(k)
      if (v.dirty || v.saveState === 'conflict' || v.saveState === 'failed') keep[id] = v
    }
    if (Object.keys(keep).length === 0) localStorage.removeItem(BUFFERS_KEY)
    else localStorage.setItem(BUFFERS_KEY, JSON.stringify(keep))
  } catch { /* private mode */ }
}

export function recordSongBackup(backup: SongBackup): void {
  if (typeof localStorage === 'undefined') return
  try {
    const prev = JSON.parse(localStorage.getItem(BACKUPS_KEY) ?? '[]') as SongBackup[]
    const list = [backup, ...(Array.isArray(prev) ? prev : [])].slice(0, 20)
    localStorage.setItem(BACKUPS_KEY, JSON.stringify(list))
  } catch { /* private mode */ }
}
