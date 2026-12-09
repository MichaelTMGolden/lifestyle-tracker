import { get, send } from './api'

export interface SpokeScore {
  key: string
  label: string
  objectiveBase: number
  momentum: number
  total: number
  minutes28d: number
  sourceSummary: string
  lockedLadderCount: number
  provisionalLadderCount: number
}

export interface PillarSummary {
  key: 'singing' | 'guitar' | 'writing' | 'athleticism' | string
  name: string
  subtitle: string
  habitId: number | null
  averageScore: number
  totalMinutes28d: number
  spokes: SpokeScore[]
  activeBossesCount: number
}

export interface LadderTierState {
  code: string
  pillarKey: string
  spokeKey: string
  chain: string
  chainLabel: string
  level: number
  label: string
  criteria: string
  baseFloor: number
  status: 'open' | 'provisional' | 'locked' | string
  distinctDays: number
  passedDates: string[]
  passIds: number[]
}

export interface TelemetrySummaryRow {
  id: number
  pillarKey: string
  spokeKey: string
  score: number
  exerciseName: string | null
  durationMinutes: number | null
  recordedOn: string
}

export interface PillarsOverview {
  asOf: string
  bodyweightKg: number
  bodyweightIsFallback: boolean
  bodyweightDate: string | null
  ironMarksCount: number
  lockedTiersTotal: number
  pillars: PillarSummary[]
  ladders: LadderTierState[]
  recentTelemetry: TelemetrySummaryRow[]
}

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

export interface DeckCardView {
  id: number
  title: string
  pillarKey: string | null
  habitId: number | null
  autoMatchKind: string
  targetCount: number
  effectiveTarget: number
  targetMinutes: number
  autoClaimedCount: number
  manualClaimedCount: number
  completedCount: number
  isComplete: boolean
  inSeason: boolean
}

export interface WeeklyDeckResponse {
  weekStart: string
  weekEnd: string
  mode: 'normal' | 'travel' | 'deload'
  notes: string | null
  completedSessions: number
  totalTargetSessions: number
  cards: DeckCardView[]
}

export interface MetricTrajectory {
  key: string
  label: string
  unit: string
  betterWhenHigher: boolean
  startingBaseline: number | null
  ninetyDaysAgo: number | null
  current14d: number | null
  rolling28dMedian: number | null
  deltaFromStart: number | null
  deltaFrom90d: number | null
  direction: 'improving' | 'steady' | 'declining' | string
  sampleCount: number
  target: number | null
}

export interface HealthTrajectoryResponse {
  asOf: string
  metrics: MetricTrajectory[]
}

export interface StravaStatus {
  connected: boolean
  lastSyncedAt: string | null
  workouts: number
}

export interface StudioStatus {
  hasKey: boolean
  records: number
  lastReceivedAt: string | null
  path: string
}

export const pillarsApi = {
  pillars: () => get<PillarsOverview>('/api/pillars'),
  logSpokePractice: (
    pillarKey: string,
    spokeKey: string,
    body: { minutes: number; date?: string; habitId?: number; skillGoalId?: number; note?: string; alsoLogHabit?: boolean },
  ) => send<{ id: number; overview: PillarsOverview }>('POST', `/api/pillars/${pillarKey}/spokes/${spokeKey}/practice`, body),

  logLadderPass: (body: { tierCode: string; date?: string; note?: string }) =>
    send<{ id: number; status: string; distinctDays: number; overview: PillarsOverview }>('POST', '/api/pillars/ladders/pass', body),
  deleteLadderPass: (id: number) => send<PillarsOverview>('DELETE', `/api/pillars/ladders/pass/${id}`),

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
    },
  ) => send<SongProject>('PUT', `/api/songs/${id}`, body),
  critiqueSong: (id: number) => send<SongProject>('POST', `/api/songs/${id}/critique`),
  deleteSong: (id: number) => send<void>('DELETE', `/api/songs/${id}`),

  weeklyDeck: (weekStart?: string) => get<WeeklyDeckResponse>(`/api/deck/week${weekStart ? `?weekStart=${weekStart}` : ''}`),
  setDeckMode: (mode: 'normal' | 'travel' | 'deload', weekStart?: string, notes?: string) =>
    send<WeeklyDeckResponse>('PUT', '/api/deck/week/mode', { mode, weekStart, notes }),
  claimDeckCard: (templateId: number, delta = 1, weekStart?: string) =>
    send<WeeklyDeckResponse>('POST', '/api/deck/week/claim', { templateId, delta, weekStart }),
  createDeckTemplate: (body: {
    title: string
    pillarKey?: string | null
    habitId?: number | null
    autoMatchKind?: string
    targetCount?: number
    targetMinutes?: number
    travelTargetCount?: number
    deloadTargetCount?: number
  }) => send<unknown>('POST', '/api/deck/templates', body),
  deleteDeckTemplate: (id: number) => send<void>('DELETE', `/api/deck/templates/${id}`),

  healthTrajectory: () => get<HealthTrajectoryResponse>('/api/health/trajectory'),

  investSkillGoal: (id: number, minutes: number, spokeKey?: string | null, note?: string) =>
    send<unknown>('POST', `/api/skill-goals/${id}/invest`, { minutes, spokeKey, note }),

  stravaStatus: () => get<StravaStatus>('/api/connections/strava'),
  stravaConnect: (body: { clientId: string; clientSecret: string; refreshToken: string }) =>
    send<{ ok: boolean; error: string | null; created: number; updated: number }>('PUT', '/api/connections/strava/credentials', body),
  stravaSync: () => send<{ ok: boolean; error: string | null; created: number; updated: number }>('POST', '/api/connections/strava/sync'),
  stravaDisconnect: () => send<void>('DELETE', '/api/connections/strava/credentials'),

  studioStatus: () => get<StudioStatus>('/api/connections/studio'),
  studioNewKey: () => send<{ key: string; path: string }>('POST', '/api/connections/studio/key'),
  studioRevokeKey: () => send<void>('DELETE', '/api/connections/studio/key'),
}
