import { useEffect, useRef, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useNavigate } from 'react-router-dom'
import { api, get, send, type TodayBundle } from '../../api'
import { dateKey } from '../../dailyPlanning'
import { useContrast } from '../../contrast/release'
import { useToast } from '../../ui/hooks'
import { openQuestionsApi, openQuestionsKey } from '../../openQuestions'
import { workBriefApi, workResultKey, type WorkBrief } from '../../workBrief'
import { useTimer } from '../../timer/useTimer'
import { useBriefCompletion } from '../work/useWorkBrief'
import { youOwe } from '../work/briefQuestions'

export type DayItem = {
  id: string; kind: 'habit' | 'task' | 'backlog' | 'daily' | 'brief' | 'promise' | 'open_question'; sourceId: string
  title: string; detail: string; minutes: number; reason: string; when: string
  pinned: boolean; urgent: boolean; fits: boolean; tracksTime: boolean; goalId?: number | null; ai: boolean
  checkIn: boolean; pauseUntil?: string | null; outsideWork: boolean; sourceUrl?: string | null
}
export type PlanEvent = { title: string; startsAt: string; endsAt: string; source: string }
type PlanView = {
  day: string; current?: DayItem | null; later: DayItem[]; aside: DayItem[]; events: PlanEvent[]
  calendarNotice?: string; generatedAt?: string; lastAttempt?: string; needsPlan: boolean
  lightDayMode?: string; lighter: boolean; short: boolean; available: number
  busyUntil?: string; activeTimer?: string; message?: string; gentle: boolean
}
type Command = 'pin' | 'unpin' | 'defer' | 'restore' | 'choose' | 'short' | 'unlimit' | 'call' |
  'free' | 'light' | 'usual' | 'replan' | 'ensure' | 'pause'
type Panel = 'swap' | 'adjust' | { id: string } | { event: PlanEvent } | { log: number } | { starter: string }
const endpoint = '/api/day-plan'
const failure = (err: unknown) => err instanceof Error ? err.message : 'Couldn’t update your plan.'

export function useDayPlan(bundle: TodayBundle | undefined, brief?: WorkBrief | null) {
  const toast = useToast()
  const qc = useQueryClient()
  const navigate = useNavigate()
  const contrast = useContrast()
  const { start, timers } = useTimer()
  const tick = useBriefCompletion()
  const [panel, show] = useState<Panel | null>(null)
  const [working, setWorking] = useState(false)
  const locked = useRef(false)
  const day = dateKey()
  const key = ['day-plan', day] as const
  const query = useQuery({
    queryKey: key, queryFn: ({ signal }) => get<PlanView>(endpoint, { signal, cache: 'no-store' }),
    enabled: !!bundle, refetchOnMount: 'always', refetchOnWindowFocus: 'always',
    refetchInterval: 60_000, retry: false, networkMode: 'always',
  })

  // Focus, the brief, Quick log and chat all write through the dashboard cache.
  // Refresh from the saved plan after those writes settle, never re-run AI on a tap.
  const signature = JSON.stringify([bundle?.habits.map(h => [h.id, h.doneToday, h.minutesToday]),
    bundle?.todos.map(t => [t.id, t.plannedFor, t.completedAt, t.title, t.dueAt, t.isPriority]), bundle?.dailyTodos,
    bundle?.lightDayMode, timers.map(t => t.habitId), brief?.agentLogRevision, brief?.refreshedAt,
    brief?.first?.key, brief?.owe.map(t => t.key), brief?.promises?.map(t => t.id)])
  const last = useRef(signature)
  useEffect(() => {
    if (signature === last.current) return
    const handle = window.setTimeout(() => {
      last.current = signature
      void qc.invalidateQueries({ queryKey: ['day-plan', day] })
    }, 350)
    return () => window.clearTimeout(handle)
  }, [signature, qc, day])

  const { mutate, isPending: updating, variables } = useMutation({
    mutationFn: ({ action, id }: { action: Command; id?: string }) =>
      send<PlanView>('POST', endpoint, { action, day, id }, { cache: 'no-store' }),
    retry: false, networkMode: 'always',
    onSuccess: async (result, { action }) => {
      await qc.cancelQueries({ queryKey: key })
      qc.setQueryData(['day-plan', result.day], result)
      if (result.message && action !== 'ensure') toast.show({ message: result.message })
      if (action === 'choose') navigate('/')
      if (action === 'ensure' || action === 'replan') void qc.invalidateQueries({ queryKey: key })
    },
    onError: (err, { action }) => {
      if (action !== 'ensure') toast.show({ message: failure(err), tone: 'error' })
      void qc.invalidateQueries({ queryKey: key })
    },
  })
  const tried = useRef('')
  useEffect(() => {
    if (query.data?.needsPlan && !updating && tried.current !== day) {
      tried.current = day
      mutate({ action: 'ensure' })
    }
  }, [day, query.data?.needsPlan, updating, mutate])
  const command = (action: Command, id?: string) => {
    if (updating) return
    show(null)
    mutate({ action, id })
  }
  async function perform(fn: () => Promise<void>) {
    if (locked.current) return
    locked.current = true
    setWorking(true)
    try { await fn() } catch (e) { toast.show({ message: failure(e), tone: 'error' }) }
    finally { locked.current = false; setWorking(false) }
  }
  const refresh = () => Promise.all(['today-bundle', 'day-plan', 'todos', 'daily', 'goals', 'daily-pending']
    .map(name => qc.invalidateQueries({ queryKey: [name] })))
  const begin = (item: DayItem) => void perform(async () => {
    const habit = bundle?.habits.find(h => String(h.id) === item.sourceId)
    if (!habit || !habit.tracksTime || timers.length || !item.fits) {
      throw new Error('Your focus window has changed. Check the latest plan.')
    }
    await start(habit.id, habit.name, item.goalId ?? undefined, item.minutes)
    show(null)
    if (!contrast) navigate(`/focus/${habit.id}`)
  })
  const complete = (item: DayItem) => {
    const id = Number(item.sourceId)
    show(null)
    if (item.kind === 'brief') {
      if (!brief || (brief.first?.key !== item.sourceId && !brief.owe.some(b => b.key === item.sourceId))) {
        void qc.invalidateQueries({ queryKey: workResultKey })
        toast.show({ message: 'Updating the brief. Check the latest request before marking it handled.' })
        return
      }
      tick.complete({ key: item.sourceId, title: item.title }, false,
        youOwe(brief).some(b => b.key === item.sourceId))
      return
    }
    if (item.kind === 'habit' && item.tracksTime) { show({ log: id }); return }
    void perform(async () => {
      if (item.kind === 'open_question') {
        await openQuestionsApi.triage(id, { action: 'resolve' })
        await qc.invalidateQueries({ queryKey: openQuestionsKey })
      } else if (item.kind === 'promise') {
        await workBriefApi.finishPromise(item.sourceId)
        void qc.invalidateQueries({ queryKey: workResultKey })
      } else {
        const todo = item.kind === 'task' || item.kind === 'backlog'
        const exists = todo ? bundle?.todos.some(x => x.id === id && !x.completedAt)
          : item.kind === 'daily' ? bundle?.dailyTodos.some(x => x.id === id && !x.done)
          : bundle?.habits.some(x => x.id === id && !x.doneToday)
        if (!exists) { await refresh(); throw new Error('This item has changed. Check the latest plan.') }
        if (item.kind === 'habit') await api.setHabitDone(id, day, true)
        else await send('POST', `/api/${todo ? 'todos' : 'daily-todos'}/${id}/toggle?done=true`)
      }
      toast.show({ message: 'Done · ' + item.title })
      await refresh()
    })
  }
  return { data: query.data, asOf: query.dataUpdatedAt, error: query.error, isPending: query.isPending, panel, show,
    busy: working || updating, generating: updating && (variables?.action === 'ensure' || variables?.action === 'replan'),
    pending: tick.pending, retry: query.refetch, command, refresh, complete, begin, brief }
}
export type DayPlan = ReturnType<typeof useDayPlan>
