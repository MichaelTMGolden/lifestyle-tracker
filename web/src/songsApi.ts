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
  criticEnabled: boolean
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
  }) => send<SongProject>('POST', '/api/songs', body),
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
    },
  ) => send<SongProject>('PUT', `/api/songs/${id}`, body),
  critiqueSong: (id: number) => send<SongProject>('POST', `/api/songs/${id}/critique`),
  deleteSong: (id: number) => send<void>('DELETE', `/api/songs/${id}`),
}
