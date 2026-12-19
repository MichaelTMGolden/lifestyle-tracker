import { get, send } from './api'

export interface LyricAnalysis {
  wordCount: number
  lineCount: number
  stanzaCount: number
  mattr: number
  concreteness: number
  clichePenalty: number
  syllableSymmetry: number
  rhymeDensity: number
  sectionContrast: number
  editRatio: number
  hookStrength: number
  overallBaseScore: number
  spokeScores: Record<string, number>
  clichesFound: string[]
}

export interface LegacySongDisagreement {
  embeddedLyrics: string | null
  sharedLyrics: string
  embeddedCentralLine: string | null
  humanNotes: string | null
}

export interface SongProject {
  id: number
  title: string
  stage: 'vault' | 'anvil' | 'campaign' | 'shipped' | 'archived' | string
  inAnvil: boolean
  inCampaign: boolean
  bandLocked: boolean
  initialDraftText: string
  currentLyricsText: string
  centralLine: string | null
  notes: string | null
  humanNotes?: string | null
  dossierRevision?: number
  dossier?: Record<string, unknown> | null
  legacyDisagreement?: LegacySongDisagreement | null
  pendingCandidates?: number
  deterministicScore: number
  criticScore: number | null
  criticFeedback: string | null
  analysis: LyricAnalysis
  createdAt: string
  updatedAt: string
  shippedAt: string | null
  /** Stable id shared with Practise Hub. */
  uid?: string | null
  /** Expected revision: sent back on save so a Practise Hub edit is never overwritten. */
  revision?: number
}

export interface SongsOverview {
  songs: SongProject[]
  anvilCount: number
  anvilMax: number
  vaultCount: number
  vaultMax: number
  campaignCount: number
  campaignMax: number
  shippedCount: number
  archivedCount?: number
  criticEnabled: boolean
}

export interface SongConflictPayload {
  error?: string
  message?: string
  refreshRequired?: boolean
  archived?: boolean
  currentRevision?: number | null
  current?: SongProject | null
  submitted?: unknown
}

export type SongApiError = Error & {
  status: number
  conflict?: SongConflictPayload
}

const tzHeaders = () => ({
  'X-Tz-Offset': String(new Date().getTimezoneOffset()),
  'X-Tz-Zone': Intl.DateTimeFormat().resolvedOptions().timeZone || '',
})

async function sendSong<T>(method: string, url: string, body?: unknown): Promise<T> {
  const res = await fetch(url, {
    method,
    credentials: 'include',
    headers: { 'Content-Type': 'application/json', ...tzHeaders() },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  })
  if (res.ok) {
    if (res.status === 204) return undefined as T
    return res.json() as Promise<T>
  }
  let parsed: SongConflictPayload | null = null
  try { parsed = (await res.json()) as SongConflictPayload } catch { /* non-json */ }
  const msg = parsed?.message || parsed?.error || `Request failed (${res.status})`
  const err = Object.assign(new Error(msg), { status: res.status, conflict: res.status === 409 && parsed ? parsed : undefined }) as SongApiError
  throw err
}

export const songsApi = {
  songs: () => get<SongsOverview>('/api/songs'),
  createSong: (body: {
    title: string
    stage?: string
    inAnvil?: boolean
    inCampaign?: boolean
    centralLine?: string | null
    currentLyricsText?: string
    notes?: string | null
  }) => sendSong<SongProject>('POST', '/api/songs', body),
  updateSong: (
    id: number,
    body: {
      title?: string
      stage?: string
      inAnvil?: boolean
      inCampaign?: boolean
      bandLocked?: boolean
      centralLine?: string | null
      currentLyricsText?: string
      notes?: string | null
      revision?: number
      resolveLegacy?: boolean
      dossier?: Record<string, unknown> | null
      dossierBaseRevision?: number | null
    },
  ) => sendSong<SongProject>('PUT', `/api/songs/${id}`, body),
  critiqueSong: (id: number, body: { expectedRevision: number; approved: boolean }) =>
    sendSong<SongProject>('POST', `/api/songs/${id}/critique`, body),
  deleteSong: (id: number) => send<void>('DELETE', `/api/songs/${id}`),
}
