// Thin typed client over the C# API. In dev, Vite proxies "/api" to :5080.
import type { DashboardSettings } from './settings'
import type { SeasonRow } from './seasons'
export type { SeasonRow }
export type HevySyncResult = { ok: boolean; error: string | null; created: number; updated: number; deleted: number }
export type WorkoutHabits = { strength: number | null; run: number | null; other: number | null }
export type PractiseHabits = { voice: number | null; guitar: number | null; writing?: number | null }

// ---- Practise Hub protocol v2 (owner side) ----
/** Separately grantable scopes; no scope implies another. Mirrors V2Protocol.Scopes on the server. */
export const PRACTICE_SCOPES = [
  'session_time', 'coaching_summaries', 'commitments', 'writing_progress', 'prompts',
  'responses', 'note_references', 'candidates', 'songs', 'profile_summaries',
] as const
export type PracticeScope = typeof PRACTICE_SCOPES[number]
export type GrantChoices = { backgroundAi: boolean; selectedText: boolean; deviceCaching: boolean; externalCritique: boolean }
export type PracticePairing = {
  pairingId: string; name: string; deviceId: string | null; destinationId: string; scopes: PracticeScope[]; choices: GrantChoices
  songIds: string[]; grantVersion: number; createdAt: string; revokedAt: string | null; lastUsedAt: string | null
}
export type PairingCreateRequest = { name: string; deviceId?: string | null; scopes: PracticeScope[]; choices?: GrantChoices | null; songIds?: string[] | null }
export type PairingGrantsRequest = { grantVersion: number; scopes: PracticeScope[]; choices?: GrantChoices | null; songIds?: string[] | null }
/** The secret is in this response only. */
export type PairingCreated = { pairing: PracticePairing; secret: string }
/** Every field starts unset; nothing is sent until the owner consents and chooses a channel and timing. */
export type CommitmentReminderSettings = {
  consented: boolean; channel: 'push' | null; leadMinutes: number | null; quietStartMinutes: number | null; quietEndMinutes: number | null
}
export type PracticeWeekSession = { sessionId: string; instrument: string; recordedSeconds: number | null; estimated: boolean; creditedMinutes: number; state: string; reasons: string[] }
export type PracticeWeekDay = { date: string; recordedSeconds: number; unknownSessions: number; creditedMinutes: number; sessions: PracticeWeekSession[] }
export type PracticeWeek = { from: string; to: string; recordedSeconds: number; creditedMinutes: number; days: PracticeWeekDay[] }
const dashboardAction = { headers: { 'X-Dashboard-Action': '1' } }
export type PractiseHubStatus = { hasKey: boolean; lastReceivedAt: string | null; sessions: number; path: string; habits: PractiseHabits; ghostEnabled: boolean; ghostReceivedAt: string | null }
export type PractiseInstrument = 'voice' | 'guitar' | 'writing'
export type PractiseCompare = { minutes: number; sessions: number; days: number }
export type PractisePoint = { date: string; value: number; display: string | null }
export type PractiseSkill = {
  activity: string; name: string; area: string; kind: string; unit: string | null; higherIsBetter: boolean
  runs: number; days: number; firstDisplay: string | null; latestDisplay: string | null; bestDisplay: string | null
  /** + = better, % of where it started; null until there are two days of scores. */
  changePct: number | null; lastPractised: string; points: PractisePoint[]
}
export type PractiseProgress = {
  instrument: PractiseInstrument; hasData: boolean; lastSessionAt: string | null
  totals: { minutes: number; sessions: number; activeDays: number; firstDay: string | null }
  thisWeek: PractiseCompare; lastWeek: PractiseCompare
  weeks: { weekStart: string; minutes: number; sessions: number }[]
  areas: { area: string; minutes30: number; minutesPrev30: number; sessions30: number; lastPractised: string | null }[]
  focusArea: string | null; quietAreas: string[]
  skills: PractiseSkill[]
  recentBests: { kind: string; activity: string; name: string; display: string | null; previousDisplay: string | null; date: string }[]
  /** Every record broken in the last 30 days; recentBests lists only the latest per activity. */
  personalBests30: number
}
export type RecentWorkout = {
  id: number; type: string; title: string | null; startedAt: string; endedAt: string | null; durationMinutes: number
  distanceMeters: number | null; calories: number | null; averageHeartRate: number | null; source: string
  sets: number; volumeKg: number; exercises: string[]
}
export type DayNoteRow = { date: string; mood: number | null; note: string | null }

export interface CalendarEvent {
  id: number
  title: string
  startsAt: string
  endsAt: string
  allDay: boolean
  location: string | null
}

export interface SleepNight {
  date: string
  deep: number
  light: number
  rem: number
  awake: number
  score: number | null
  hasCompleteStages?: boolean
  sources?: string[]
}

export interface MetricPoint {
  recordedAt: string
  value: number
  unit: string | null
  sourceName?: string
  sourceKind?: string
  isDerived?: boolean
}

export interface TimerRow {
  id: number; habitId: number; habitName: string; startedAt: number
  skillGoalId: number | null; goalTitle: string | null
}
export interface FocusSession {
  id: number; skillGoalId: number | null; goalTitle: string | null
  startedAt: string | null; endedAt: string; minutes: number
}

export interface Habit {
  id: number
  name: string
  cadence: string
  targetPerPeriod: number
  tracksTime: boolean
  showInQuickActions: boolean
  last30Completed: number
  doneToday: boolean
  minutesToday: number
  totalMinutes: number
  totalCompletions: number
  currentStreak: number
  /** Longest run in the past ~13 months (days, or weeks for weekly habits). */
  bestStreak: number
  /** Local minutes after midnight for a reminder if not done yet; null = none. */
  reminderMinutes: number | null
  /** #rrggbb, or null for the default from the habit's id. */
  colorHex: string | null
  /** The first day it was ever done (YYYY-MM-DD); null if never. */
  firstLoggedOn: string | null
}

export interface Todo {
  id: number
  title: string
  notes: string | null
  priority: number
  createdAt: string
  dueAt: string | null
  completedAt: string | null
  plannedFor: string | null
  isPriority: boolean
  sortOrder: number
  scope?: 'personal' | 'work'
}

export interface Workout {
  id: number
  type: string
  startedAt: string
  durationMinutes: number
  distanceMeters: number | null
  calories: number | null
  averageHeartRate: number | null
}

export interface CurrentBlock {
  activity: string
  startMinutes: number
  durationMinutes: number | null
  category: string
}
export interface NextBlock {
  activity: string
  startMinutes: number
  category: string
}

export interface Today {
  stepsToday: number | null
  caloriesInToday: number | null
  restingHr: number | null
  hrv?: number | null
  bodyBattery: number | null
  lastSleepScore: number | null
  sleepAvg14: number | null
  sleepSpark: number[]
  rhrSpark: number[]
  hrvSpark?: number[]
  stepsSpark: number[]
  readiness: number | null
  readinessLabel: string
  readinessComponents: { key: string; label: string; value: number | null; recordedAt: string | null; status: string; score: number | null }[]
  settings: DashboardSettings
  habitsCompletedToday: number
  habitsTotal: number
  todosDueToday: number
  todosOverdue: number
  nowMinutes: number
  current: CurrentBlock | null
  next: NextBlock | null
  tomorrowFirst: { activity: string; startMinutes: number } | null
}

export interface ScheduleBlock {
  id: number
  startMinutes: number
  durationMinutes: number | null
  activity: string
  notes: string | null
  details?: string | null
  weekOverride?: string | null
  restWeek?: string | null
  category: string
  protected: boolean
  ghostProtected?: boolean
  overlapped?: boolean
}

export interface HabitLogEntry { id: number; date: string; minutes: number; completed: boolean }

export interface ScheduleToday {
  day: string
  blocks: ScheduleBlock[]
  events: CalendarEvent[]
}

export interface ScheduleDay {
  day: string
  blocks: ScheduleBlock[]
}

export interface MetricKey {
  key: string
  unit: string | null
  count: number
}

export interface HabitHeatmap {
  id: number
  name: string
  tracksTime: boolean
  cadence: string
  targetPerPeriod: number
  /** active days with their accumulated minutes (drives intensity shading) */
  days: { date: string; minutes: number }[]
  /** kept for backward compatibility */
  completedDates: string[]
}

export interface GoalSource {
  habitId: number
  name: string
  minutes: number
}

export interface Goal {
  id: number
  name: string
  targetMinutes: number
  colorHex: string | null
  startDate: string | null
  targetDate: string | null
  accumulatedMinutes: number
  progress: number
  remainingMinutes: number
  weeklyMinutes: number
  sevenDayMinutes?: number
  dailyRateMinutes: number
  lifetimeDailyRateMinutes: number
  projectedDate: string | null
  requiredDailyRateMinutes: number | null
  paceStatus: 'ahead' | 'behind' | null
  paceDeltaMinutesPerDay: number | null
  expectedFraction: number | null
  projectedVsTargetDays: number | null
  paceGapDays: number | null
  /** "setup": the owner has not chosen a target and start date yet; never paced or completed. */
  state: 'active' | 'complete' | 'overdue' | 'stalled' | 'setup'
  completedOn: string | null
  archived: boolean
  countAllTime: boolean
  sources: GoalSource[]
  setupPending?: boolean
  /** Hour-target display pin. Absent on older servers. */
  pinned?: boolean
}

export interface GoalInput {
  name: string
  targetHours: number
  colorHex?: string | null
  startDate?: string | null
  targetDate?: string | null
  sourceHabitIds: number[]
  countAllTime?: boolean
  /** Exact stored target. Whole hours stay in targetHours when this is omitted. */
  targetMinutes?: number
  /** Protected edit. A conflicting source or metadata change must not be overwritten. */
  expected?: Pick<Goal, 'name' | 'targetMinutes' | 'startDate' | 'targetDate' | 'colorHex' | 'countAllTime' | 'archived'> &
    { sourceHabitIds: number[]; setupPending: boolean }
  /** Create with target, period and start date left unset until the owner chooses them. */
  setupPending?: boolean
}

export interface BingoSquare {
  id: number
  position: number
  label: string
  note: string | null
  completed: boolean
  completedAt: string | null
}

export interface BingoBoard {
  year: number
  title: string | null
  squares: BingoSquare[]
  completedCount: number
  completedLines: number[]
  blackout: boolean
}

export interface Alert {
  id: number
  kind: string
  severity: 'Info' | 'Watch' | 'Urgent'
  subjectType: 'Metric' | 'Goal' | 'Habit'
  subjectKey: string
  title: string
  detail: string
  value: number | null
  expectedLow: number | null
  expectedHigh: number | null
  forDate: string
  detectedAt: string
  status: string
}

export interface Connection {
  kind: string
  name: string
  mode: string
  configured: boolean
  status: string
  lastSyncedAt: string | null
  records: number
}
export interface SyncResult { ok: boolean; records: number; message: string }

export interface DailyTodo {
  id: number
  date: string
  title: string
  done: boolean
  createdAt: string
  sortOrder: number
  scope?: 'personal' | 'work'
}

// --- Weekly review (LLM synthesis over the deterministic digest) ---
// Every fact in the digest carries a stable id; the synthesis references those
// ids so each win/miss/recommendation is traceable to a real, computed number.
export interface DigestGoal {
  id: string; name: string; minutesThisWeek: number; minutesLastWeek: number
  accumulatedHours: number; targetHours: number; paceStatus: string
  projectedDate: string | null; targetDate: string | null; countAllTime: boolean
}
export interface DigestSkill {
  id: string; name: string; minutesThisWeek: number; minutesLastWeek: number
  currentStreak: number; daysCompletedThisWeek: number
  cadence?: string; targetPerPeriod?: number
}
export interface DigestMetric {
  id: string; key: string; label: string
  avgThisWeek: number | null; avgLastWeek: number | null; delta: number | null; unit: string
}
export interface DigestNutrition {
  id: string; avgCalories: number | null; calorieTarget: number
  avgProtein: number | null; proteinTarget: number; daysLogged: number; proteinDaysOnTarget: number
}
export interface DigestAlert { id: string; kind: string; severity: string; title: string; detail: string }
export interface DigestTasks { id: string; completedThisWeek: number; overdue: number }
export interface WeeklyDigest {
  weekStart: string; weekEnd: string
  goals: DigestGoal[]; skills: DigestSkill[]; health: DigestMetric[]
  nutrition: DigestNutrition; alerts: DigestAlert[]; tasks: DigestTasks
}

export interface ReviewFact { factId: string; text: string }
export interface ReviewRecommendation { text: string; priority: 'high' | 'medium' | 'low' | null; relatedFactIds: string[] | null }
export interface ReviewOutput {
  narrative: string | null
  wins: ReviewFact[] | null
  misses: ReviewFact[] | null
  recommendations: ReviewRecommendation[] | null
}
export interface WeeklyReview {
  weekStart: string
  status: 'Generated' | 'Failed'
  model: string
  createdAt: string
  narrative: string | null
  output: ReviewOutput | { error: string; raw?: string } | null
  digest: WeeklyDigest | null
}
export interface ReviewListItem { weekStart: string; status: string; createdAt: string }

// Manual Spotify-for-Artists KPI snapshot summary (one per metric key).
export interface ArtistKpi {
  key: string
  latest: number | null
  asOf: string | null
  previous: number | null
  change: number | null
  target: number | null
}
export interface ArtistKpiInput {
  date?: string
  monthlyListeners?: number
  followers?: number
  totalStreams?: number
}

// --- Challenges (finite, target-bound trackers: Daily chain or Quantity count) ---
export interface ChallengeEntry { id: number; date: string; amount: number; label: string | null; isSlip?: boolean }
export interface Challenge {
  id: number
  name: string
  mode: 'Daily' | 'Quantity'
  kind?: 'do' | 'avoid'
  target: number
  unit: string | null
  strict: boolean
  startDate: string
  targetDate: string | null
  completed: boolean
  completedAt: string | null
  archived: boolean
  colorHex: string | null
  daysDone: number      // distinct dated days
  currentStreak: number // consecutive run ending today/yesterday
  bestStreak?: number
  total: number         // summed amount (Quantity)
  progress: number      // 0..1
  isComplete: boolean
  entries: ChallengeEntry[]
}
export interface ChallengeInput {
  name: string
  mode: 'Daily' | 'Quantity'
  kind?: 'do' | 'avoid'
  target: number
  unit?: string | null
  strict?: boolean
  startDate?: string | null
  targetDate?: string | null
  colorHex?: string | null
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

export interface MacroSet { kcal: number; protein: number; carbs: number; fat: number }
export interface MicroSet {
  fiberG: number; sugarG: number; satFatG: number
  sodiumMg: number; potassiumMg: number; calciumMg: number; ironMg: number
}

export interface FoodSearchResult {
  name: string
  brand: string | null
  source: string // SourceKind name: "OpenFoodFacts" | "Usda"
  externalRef: string | null
  servingDescription: string | null
  per100g: MacroSet
  perServing: MacroSet | null
  microsPer100g: MicroSet
  microsPerServing: MicroSet | null
}

export interface FoodEntry {
  id: number
  dataSourceId: number
  date: string
  loggedAt: string
  name: string
  brand: string | null
  externalRef: string | null
  servingDescription: string | null
  quantity: number
  grams: number | null
  meal: string // MealType name
  source: string // SourceKind name of the originating food DB
  calories: number
  proteinG: number
  carbsG: number
  fatG: number
  fiberG: number
  sugarG: number
  satFatG: number
  sodiumMg: number
  potassiumMg: number
  calciumMg: number
  ironMg: number
}

export interface NutritionTotals {
  calories: number; proteinG: number; carbsG: number; fatG: number
  fiberG: number; sugarG: number; satFatG: number
  sodiumMg: number; potassiumMg: number; calciumMg: number; ironMg: number
}

export interface SavedFood {
  id: number
  name: string
  brand: string | null
  dataSourceId: number | null
  externalRef: string | null
  servingDescription: string | null
  defaultQuantity: number
  grams: number | null
  calories: number
  proteinG: number
  carbsG: number
  fatG: number
  favorite: boolean
  useCount: number
  lastUsedAt: string | null
}

export interface QuickMealItem {
  id?: number
  name: string
  brand?: string | null
  dataSourceId?: number | null
  externalRef?: string | null
  servingDescription?: string | null
  quantity: number
  grams?: number | null
  calories: number
  proteinG: number
  carbsG: number
  fatG: number
}

export interface QuickMeal {
  id: number
  name: string
  defaultMeal: string | null
  useCount: number
  lastUsedAt: string | null
  itemCount: number
  totalCalories: number
  totalProteinG: number
  totalCarbsG: number
  totalFatG: number
}

export interface QuickMealDetail {
  id: number
  name: string
  defaultMeal: string | null
  items: QuickMealItem[]
}

export interface NutritionDay {
  date: string
  entries: FoodEntry[]
  totals: NutritionTotals
  activeCalories: number | null
  targets: { proteinG: number; calories: number; carbsG: number; fatG: number; restingCaloriesEstimate: number }
}

export interface FoodEntryInput {
  date?: string
  meal?: string
  name: string
  brand?: string | null
  source: string
  externalRef?: string | null
  servingDescription?: string | null
  quantity: number
  grams?: number | null
  calories: number
  proteinG: number
  carbsG: number
  fatG: number
  fiberG?: number
  sugarG?: number
  satFatG?: number
  sodiumMg?: number
  potassiumMg?: number
  calciumMg?: number
  ironMg?: number
}

// Send the device's current UTC offset so the API resolves "today/now" in the
// user's local timezone — correct even while travelling.
const tzHeaders = () => ({ 'X-Tz-Offset': String(new Date().getTimezoneOffset()), 'X-Tz-Zone': Intl.DateTimeFormat().resolvedOptions().timeZone || '' })

/** An error the API answered with; `status` is the HTTP status code. */
export type ApiError = Error & { status: number }
const withStatus = (message: string, status: number): ApiError => Object.assign(new Error(message), { status })

async function errorFrom(res: Response): Promise<Error> {
  return withStatus((await errorMessage(res)).message, res.status)
}
async function errorMessage(res: Response): Promise<Error> {
  try { const j = await res.json(); if (j?.error || j?.message) return new Error(j.error || j.message) } catch { /* not json */ }
  if (res.status === 401) return new Error('Your session has expired. Sign in again to continue.')
  if (res.status === 404) return new Error('This item is no longer available. Refresh and try again.')
  if (res.status === 429) return new Error('Too many requests. Please wait a moment and try again.')
  if (res.status >= 500) return new Error('The dashboard is temporarily unavailable. Please try again.')
  return new Error('The request could not be completed. Please check your entries and try again.')
}

type ApiRequestOptions = { headers?: Record<string, string>; cache?: RequestCache; signal?: AbortSignal }

export async function get<T>(url: string, options: ApiRequestOptions = {}): Promise<T> {
  const res = await fetch(url, { ...options, headers: { ...tzHeaders(), ...options.headers }, credentials: 'include' })
  if (!res.ok) throw await errorFrom(res)
  if (res.status === 204) return null as T
  return res.json() as Promise<T>
}

export async function send<T>(method: string, url: string, body?: unknown, options: ApiRequestOptions = {}): Promise<T> {
  const res = await fetch(url, {
    ...options,
    method,
    credentials: 'include',
    headers: { 'Content-Type': 'application/json', ...tzHeaders(), ...options.headers },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  })
  if (!res.ok) throw await errorFrom(res)
  if (res.status === 204) return undefined as T
  return res.json() as Promise<T>
}
const post = <T>(url: string, body?: unknown) => send<T>('POST', url, body)

// Auth (shared-password gate). login returns false on a wrong password rather than throwing.
export interface AuthState { required: boolean; authed: boolean }
async function login(password: string): Promise<boolean> {
  const res = await fetch('/api/auth/login', {
    method: 'POST', credentials: 'include',
    headers: { 'Content-Type': 'application/json', ...tzHeaders() },
    body: JSON.stringify({ password }),
  })
  return res.ok
}

/** A habit log write. `habit` is the habit's refreshed row (streak included), or null when archived. */
export interface HabitLogChange { habitId: number; date: string; completed: boolean; minutes: number; habit: Habit | null }

/** Everything the Today page shows, in one request (GET /api/today/bundle). */
export interface TodayBundle {
  today: Today
  lightDayMode?: 'sick' | 'travel' | 'light' | null
  schedule: ScheduleToday
  habits: Habit[]
  heatmap: HabitHeatmap[]
  todos: Todo[]
  dailyTodos: DailyTodo[]
  pending: DailyTodo[]
  alerts: Alert[]
  review: { enabled: boolean; review: WeeklyReview | null }
}

export interface TodoInput {
  title: string
  notes?: string | null
  priority: number
  dueAt?: string | null
  scope?: 'personal' | 'work'
}

export const api = {
  authStatus: () => get<AuthState>('/api/auth/status'),
  login,
  logout: () => post('/api/auth/logout'),

  metric: (key: string, days = 90) => get<MetricPoint[]>(`/api/metrics/${key}?days=${days}`),
  metricKeys: () => get<MetricKey[]>('/api/metrics'),
  sleep: (days = 30) => get<SleepNight[]>(`/api/sleep?days=${days}`),
  today: () => get<Today>('/api/today'),
  todayBundle: () => get<TodayBundle>('/api/today/bundle'),
  healthTrajectory: () => get<HealthTrajectoryResponse>('/api/health/trajectory'),
  scheduleToday: () => get<ScheduleToday>('/api/schedule/today'),
  scheduleWeek: () => get<ScheduleDay[]>('/api/schedule/week'),
  setGhostProtection: (id: number, enabled: boolean) =>
    send<{ id: number; ghostProtected: boolean }>('PUT', `/api/schedule/blocks/${id}/ghost-protection`, { enabled }),
  importSchedule: async (file: File, mode: 'default' | 'temporary', revertOn?: string) => {
    const fd = new FormData()
    fd.append('file', file)
    fd.append('mode', mode)
    if (revertOn) fd.append('revertOn', revertOn)
    const res = await fetch('/api/schedule/import', { method: 'POST', headers: tzHeaders(), credentials: 'include', body: fd })
    if (!res.ok) throw await errorFrom(res)
    return res.json() as Promise<{ blocks: number; days: number; mode: string; revertOn: string | null }>
  },
  setBlockWeekNote: (id: number, details: string) => send<{ id: number; weekOverride: string | null }>('PUT', `/api/schedule/blocks/${id}/week-note`, { details }),
  restoreRoutineBlock: (id: number, week: string) => send<void>('DELETE', `/api/schedule/blocks/${id}/rest/${week}`),
  scheduleStatus: () => get<{ hasDefault: boolean; revertOn: string | null }>('/api/schedule/status'),
  restoreDefaultSchedule: () => post<{ blocks: number }>('/api/schedule/restore-default'),
  workouts: () => get<Workout[]>('/api/workouts'),
  habits: () => get<Habit[]>('/api/habits'),
  habitsHeatmap: (days = 182) => get<HabitHeatmap[]>(`/api/habits/heatmap?days=${days}`),
  toggleHabit: (id: number) => post<HabitLogChange>(`/api/habits/${id}/toggle`),
  createHabit: (name: string, tracksTime: boolean) => post<Habit>('/api/habits', { name, tracksTime }),
  deleteHabit: (id: number) => send<void>('DELETE', `/api/habits/${id}`),
  logHabitTime: (id: number, minutes: number) => post<HabitLogChange>(`/api/habits/${id}/log-time`, { minutes }),
  /** Replay-safe writes for taps that may be queued offline (see offline/habitSync.ts). */
  logHabitMinutesOn: (id: number, minutes: number, date: string, requestId: string) =>
    post<HabitLogChange & { duplicate?: boolean }>(`/api/habits/${id}/log-time`, { minutes, date, requestId }),
  // Workouts from Hevy (pulled) and Apple Health (pushed from the phone).
  hevyStatus: () => get<{ connected: boolean; lastSyncedAt: string | null; workouts: number }>('/api/connections/hevy'),
  hevyConnect: (key: string) => send<HevySyncResult>('PUT', '/api/connections/hevy/key', { key }),
  hevySync: () => post<HevySyncResult>('/api/connections/hevy/sync'),
  hevyDisconnect: () => send<void>('DELETE', '/api/connections/hevy/key'),
  stravaStatus: () => get<StravaStatus>('/api/connections/strava'),
  stravaConnect: (body: { clientId: string; clientSecret: string; refreshToken: string }) =>
    send<{ ok: boolean; error: string | null; created: number; updated: number }>('PUT', '/api/connections/strava/credentials', body),
  stravaSync: () => post<{ ok: boolean; error: string | null; created: number; updated: number }>('/api/connections/strava/sync'),
  stravaDisconnect: () => send<void>('DELETE', '/api/connections/strava/credentials'),
  healthStatus: () => get<{ hasKey: boolean; lastReceivedAt: string | null; workouts: number; path: string }>('/api/connections/health'),
  /** A new upload key, returned this once. */
  healthNewKey: () => post<{ key: string; path: string }>('/api/connections/health/key'),
  healthRevokeKey: () => send<void>('DELETE', '/api/connections/health/key'),
  practiseHubStatus: () => get<PractiseHubStatus>('/api/connections/practise-hub', { cache: 'no-store' }),
  setSharedGhost: (enabled: boolean) => send<void>('PUT', '/api/connections/practise-hub/ghost', { enabled }, { headers: { 'X-Dashboard-Action': '1' } }),
  /** A new key for the Practise Hub desktop app, returned this once. */
  practiseHubNewKey: () => post<{ key: string; path: string }>('/api/connections/practise-hub/key'),
  practiseHubRevokeKey: () => send<void>('DELETE', '/api/connections/practise-hub/key'),
  setPractiseHabits: (h: PractiseHabits) => send<PractiseHabits>('PUT', '/api/connections/practise-hub/habits', h),
  practicePairings: () => get<PracticePairing[]>('/api/connections/practise-hub/v2/pairings', { cache: 'no-store' }),
  createPracticePairing: (body: PairingCreateRequest) => send<PairingCreated>('POST', '/api/connections/practise-hub/v2/pairings', body, dashboardAction),
  updatePracticeGrants: (id: string, body: PairingGrantsRequest) =>
    send<PracticePairing>('PUT', `/api/connections/practise-hub/v2/pairings/${encodeURIComponent(id)}/grants`, body, dashboardAction),
  revokePracticePairing: (id: string) => send<void>('DELETE', `/api/connections/practise-hub/v2/pairings/${encodeURIComponent(id)}`, undefined, dashboardAction),
  commitmentReminders: () => get<CommitmentReminderSettings>('/api/practise-hub/v2/reminders', { cache: 'no-store' }),
  setCommitmentReminders: (body: CommitmentReminderSettings) => send<CommitmentReminderSettings>('PUT', '/api/practise-hub/v2/reminders', body, dashboardAction),
  practiceWeek: () => get<PracticeWeek>('/api/practise-hub/v2/week', { cache: 'no-store' }),
  writingHistory: () => get<import('./ghostie/writing/types').WritingHistoryResponse>('/api/practise-hub/v2/writing/history', { cache: 'no-store' }),
  practiseProgress: (instrument: PractiseInstrument) => get<PractiseProgress>(`/api/practise-hub/progress?instrument=${instrument}`),
  workoutHabits: () => get<WorkoutHabits>('/api/connections/workouts/habits'),
  setWorkoutHabits: (h: WorkoutHabits) => send<void>('PUT', '/api/connections/workouts/habits', h),
  recentWorkouts: (days = 90) => get<RecentWorkout[]>(`/api/workouts/recent?days=${days}`),
  seasons: () => get<SeasonRow[]>('/api/seasons'),
  /** Evening check-ins (mood 1–5 and a line) for the last `days` days, oldest first. */
  dayNotes: (days = 371) => get<DayNoteRow[]>(`/api/day-notes?days=${days}`),
  /** Saves a day's check-in; both empty clears it. */
  saveDayNote: (date: string, input: { mood: number | null; note: string | null }) => send<void>('PUT', `/api/day-notes/${date}`, input),
  /** Sets the season from today (edits it if it started today). */
  setSeason: (input: { name: string | null; habitIds: number[]; endsOn: string | null }) => send<void>('PUT', '/api/seasons/current', input),
  endSeason: () => send<void>('DELETE', '/api/seasons/current'),
  setHabitColor: (id: number, colorHex: string | null) => send<{ habit: Habit }>('PUT', `/api/habits/${id}/color`, { colorHex }),
  setHabitReminder: (id: number, minutes: number | null) => send<{ habit: Habit }>('PUT', `/api/habits/${id}/reminder`, { minutes }),
  setHabitDone: (id: number, date: string, done: boolean) => send<{ habit?: Habit | null }>('PUT', `/api/habits/${id}/done/${date}`, { done }),

  // Server-side running timers (sync across devices). startedAt is epoch ms (server clock).
  activeTimers: () => get<TimerRow[]>('/api/timers'),
  startTimer: (habitId: number, skillGoalId?: number | null) => {
    const target = skillGoalId === null ? '?generalPractice=true' : skillGoalId === undefined ? '' : '?skillGoalId=' + skillGoalId
    return post<TimerRow>(`/api/timers/${habitId}${target}`)
  },
  stopTimer: (habitId: number, timerId: number) => send<{ habitId: number; minutes: number; habit?: Habit | null }>(
    'DELETE', `/api/timers/${habitId}?timerId=${timerId}`),
  focusSessions: (habitId: number) => get<FocusSession[]>(`/api/habits/${habitId}/focus-practice`),
  logFocusPractice: (habitId: number, minutes: number, skillGoalId: number | null, requestId: string) =>
    send<void>('POST', `/api/habits/${habitId}/focus-practice`, { minutes, skillGoalId, requestId }),
  setHabitToday: (id: number, minutes: number) => send('PUT', `/api/habits/${id}/today`, { minutes }),
  habitLogs: (id: number, days = 30) => get<HabitLogEntry[]>(`/api/habits/${id}/logs?days=${days}`),
  setHabitLog: (id: number, date: string, minutes: number) => send('PUT', `/api/habits/${id}/logs/${date}`, { minutes }),
  deleteHabitLog: (id: number, date: string) => send<void>('DELETE', `/api/habits/${id}/logs/${date}`),
  toggleHabitTracksTime: (id: number) => post<{ id: number; tracksTime: boolean }>(`/api/habits/${id}/tracks-time`),
  toggleHabitQuickActions: (id: number) => post<{ id: number; showInQuickActions: boolean }>(`/api/habits/${id}/quick-actions`),

  goals: () => get<Goal[]>('/api/goals'),
  createGoal: (input: GoalInput) => post<{ id: number }>('/api/goals', input),
  updateGoal: (id: number, input: GoalInput) => send<{ id: number }>('PUT', `/api/goals/${id}`, input),
  deleteGoal: (id: number) => send<void>('DELETE', `/api/goals/${id}`),
  pinGoal: (id: number, pinned: boolean) => send<{ goalId: number; pinned: boolean }>('PUT', `/api/goals/${id}/pin`, { pinned }),
  previewGoal: (input: { goalId?: number | null; habitIds: number[]; countAllTime: boolean; startDate?: string | null; targetMinutes: number }) =>
    post<{ totalMinutes: number; recentMinutes: number; remainingMinutes: number; progress: number; sources: GoalSource[] }>('/api/goals/preview', input),
  archiveGoal: (id: number) => send<{ id: number; archived: boolean }>('PUT', `/api/goals/${id}/archive`),
  unarchiveGoal: (id: number) => send<{ id: number; archived: boolean }>('PUT', `/api/goals/${id}/unarchive`),
  todos: () => get<Todo[]>('/api/todos'),
  /** Events overlapping today and the next days (local), including ones under way and all-day events. */
  calendarDays: (days = 7) => get<CalendarEvent[]>(`/api/calendar/days?days=${days}`),
  toggleTodo: (id: number) => post<Todo>(`/api/todos/${id}/toggle`),
  setTodoDone: (id: number, done: boolean) => post<Todo>(`/api/todos/${id}/toggle?done=${done}`),
  createTodo: (input: TodoInput) => post<Todo>('/api/todos', input),
  updateTodo: (id: number, input: TodoInput) => send<Todo>('PUT', `/api/todos/${id}`, input),
  deleteTodo: (id: number) => send<void>('DELETE', `/api/todos/${id}`),
  reorderTodos: (ids: number[]) => send<void>('PUT', '/api/todos/reorder', { ids }),

  addWeight: (value: number) => post<{ ok: boolean; value: number }>('/api/weight', { value }),

  connections: () => get<Connection[]>('/api/connections'),
  syncConnection: (kind: string) => post<SyncResult>(`/api/connections/${kind}/sync`),

  // Garmin live connection (credentials stored server-side; sync runs via the sidecar)
  garminStatus: () => get<{ configured: boolean; email: string | null; lastSyncedAt: string | null; sampleCount: number }>('/api/connections/garmin'),
  garminConnect: (email: string, password: string) => post<{ configured: boolean }>('/api/connections/garmin/credentials', { email, password }),
  garminSync: (days?: number) => post<{ written: number; days: number }>('/api/connections/garmin/sync', { days }),
  garminDisconnect: () => send<{ configured: boolean }>('DELETE', '/api/connections/garmin/credentials'),
  garminClearSamples: () => post<{ deleted: number }>('/api/connections/garmin/clear-samples'),

  // Google Calendar (read-only; one or more calendars via their secret iCal URLs)
  googleStatus: () => get<{ configured: boolean; calendars: { id: string; label: string }[]; lastSyncedAt: string | null; eventCount: number }>('/api/connections/google'),
  googleAddCalendar: (icsUrl: string, label?: string) => post<{ id: string; label: string }>('/api/connections/google/calendars', { icsUrl, label }),
  googleRemoveCalendar: (id: string) => send<{ calendars: number }>('DELETE', `/api/connections/google/calendars/${id}`),
  googleSync: () => post<{ events: number; calendars: number; failures: string[] }>('/api/connections/google/sync'),
  googleDisconnect: () => send<{ configured: boolean }>('DELETE', '/api/connections/google/credentials'),
  importGarmin: async (files: File[]) => {
    const fd = new FormData()
    files.forEach((f) => fd.append('files', f))
    const res = await fetch('/api/connections/garmin/import', { method: 'POST', headers: tzHeaders(), credentials: 'include', body: fd })
    if (!res.ok) throw await errorFrom(res)
    return res.json() as Promise<{ ok: boolean; filesSaved: number; records: number; message: string }>
  },

  foodSearch: (q: string, country = 'ie') =>
    get<FoodSearchResult[]>(`/api/food/search?q=${encodeURIComponent(q)}&country=${encodeURIComponent(country)}`),
  nutritionDay: (date?: string) => get<NutritionDay>(`/api/nutrition/day${date ? `?date=${date}` : ''}`),

  rememberedFoods: (tab?: string, q?: string) => {
    const p = new URLSearchParams()
    if (tab) p.set('tab', tab)
    if (q) p.set('q', q)
    const qs = p.toString()
    return get<SavedFood[]>(`/api/foods/remembered${qs ? `?${qs}` : ''}`)
  },
  logSavedFood: (id: number, body: { date?: string; meal?: string; quantity?: number }) => post<FoodEntry>(`/api/foods/${id}/log`, body),
  favoriteSavedFood: (id: number) => post<{ id: number; favorite: boolean }>(`/api/foods/${id}/favorite`),
  deleteSavedFood: (id: number) => send<void>('DELETE', `/api/foods/${id}`),

  quickMeals: () => get<QuickMeal[]>('/api/quick-meals'),
  quickMeal: (id: number) => get<QuickMealDetail>(`/api/quick-meals/${id}`),
  createQuickMeal: (body: { name: string; defaultMeal?: string | null; items: QuickMealItem[] }) => post<{ id: number }>('/api/quick-meals', body),
  quickMealFromLog: (body: { name: string; date: string; meal: string }) => post<{ id: number }>('/api/quick-meals/from-log', body),
  updateQuickMeal: (id: number, body: { name: string; defaultMeal?: string | null; items?: QuickMealItem[] }) => send<{ id: number }>('PUT', `/api/quick-meals/${id}`, body),
  deleteQuickMeal: (id: number) => send<void>('DELETE', `/api/quick-meals/${id}`),
  logQuickMeal: (id: number, body: { date?: string; meal?: string }) => post<{ logged: number; date: string }>(`/api/quick-meals/${id}/log`, body),
  createFoodEntry: (input: FoodEntryInput) => post<FoodEntry>('/api/nutrition/entries', input),
  updateFoodEntry: (id: number, input: FoodEntryInput) => send<FoodEntry>('PUT', `/api/nutrition/entries/${id}`, input),
  deleteFoodEntry: (id: number) => send<void>('DELETE', `/api/nutrition/entries/${id}`),

  bingo: (year?: number) => get<BingoBoard>(`/api/bingo${year ? `?year=${year}` : ''}`),
  bingoYears: () => get<number[]>('/api/bingo/years'),
  editBingoSquare: (id: number, input: { label?: string; note?: string }) => send<BingoBoard>('PUT', `/api/bingo/squares/${id}`, input),
  toggleBingoSquare: (id: number) => post<BingoBoard>(`/api/bingo/squares/${id}/toggle`),
  renameBingoBoard: (year: number, title: string) => send<BingoBoard>('PUT', `/api/bingo/board/${year}`, { title }),

  alerts: (status?: string) => get<Alert[]>(`/api/alerts${status ? `?status=${status}` : ''}`),
  refreshAlerts: () => post<Alert[]>('/api/alerts/refresh'),
  dismissAlert: (id: number) => post<void>(`/api/alerts/${id}/dismiss`),

  // Weekly review (LLM synthesis). generateReview omits weekStart for the current week.
  generateReview: (weekStart?: string) => post<WeeklyReview>('/api/review/generate', weekStart ? { weekStart } : {}),
  latestReview: () => get<{ enabled: boolean; review: WeeklyReview | null }>('/api/review/latest'),
  review: (week: string) => get<WeeklyReview>(`/api/review?week=${week}`),
  reviews: () => get<ReviewListItem[]>('/api/reviews'),

  // Manual artist KPIs (Spotify for Artists — no public API). Charts reuse api.metric().
  artistSummary: () => get<ArtistKpi[]>('/api/artist/summary'),
  saveArtistKpis: (body: ArtistKpiInput) => post<{ written: number; date: string }>('/api/artist/kpis', body),

  dailyTodos: (date?: string) => get<DailyTodo[]>(`/api/daily-todos${date ? `?date=${date}` : ''}`),
  createDailyTodo: (title: string, date?: string, scope?: 'personal' | 'work') => post<DailyTodo>('/api/daily-todos', { title, date, scope }),
  toggleDailyTodo: (id: number) => post<DailyTodo>(`/api/daily-todos/${id}/toggle`),
  deleteDailyTodo: (id: number) => send<void>('DELETE', `/api/daily-todos/${id}`),
  reorderDailyTodos: (ids: number[]) => send<void>('PUT', '/api/daily-todos/reorder', { ids }),

  // Challenges (Daily chain / Quantity count). All mutations return the recomputed challenge.
  challenges: () => get<Challenge[]>('/api/challenges'),
  challenge: (id: number) => get<Challenge>(`/api/challenges/${id}`),
  createChallenge: (input: ChallengeInput) => post<Challenge>('/api/challenges', input),
  updateChallenge: (id: number, input: ChallengeInput) => send<Challenge>('PUT', `/api/challenges/${id}`, input),
  deleteChallenge: (id: number) => send<void>('DELETE', `/api/challenges/${id}`),
  toggleChallengeDay: (id: number, date: string) => post<Challenge>(`/api/challenges/${id}/day/toggle`, { date }),
  setChallengeDay: (id: number, date: string, state: 'done' | 'clean' | 'slip' | 'none', label?: string | null) =>
    send<Challenge>('PUT', `/api/challenges/${id}/days/${date}`, { state, label }),
  incrementChallenge: (id: number, body: { amount?: number; label?: string; date?: string }) =>
    post<Challenge>(`/api/challenges/${id}/increment`, body),
  deleteChallengeEntry: (entryId: number) => send<Challenge>('DELETE', `/api/challenges/entries/${entryId}`),
}
