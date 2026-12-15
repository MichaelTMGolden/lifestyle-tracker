import type { CalendarEvent } from '../../api'
import type { BriefItem, BriefWorkCalendar } from '../../workBrief'

export type TodayLayout = 'focus' | 'plan'
export type DayEvent = { title: string; startsAt: string; endsAt?: string; source: string }

// Separate keys also allow the same browser to remember both a wide and a narrow layout.
export const layoutKey = (desktop: boolean) => desktop ? 'today.layout.desktop' : 'today.layout.phone'

// Keep a single optional long-term idea visible without crowding out commitments.
// The full plan still holds the other options, including work outside working hours.
export function alternatives<T extends { kind: string; urgent: boolean; pinned: boolean; outsideWork: boolean }>(
  later: T[], current?: { kind: string } | null,
) {
  const visible = later.filter(x => !x.outsideWork || x.pinned || x.urgent)
  const options = visible.filter(x => x.kind !== 'backlog' || x.pinned)
  const first = visible.find(x => x.kind === 'backlog')
  if (current?.kind !== 'backlog' && first && !first.pinned && !options.slice(0, 3).some(x => x.kind === 'backlog')) {
    const position = Math.min(2, visible.indexOf(first))
    if (!options.slice(position, 3).some(x => x.urgent || x.pinned)) options.splice(position, 0, first)
  }
  return options.slice(0, 3)
}

export function nextCommitment(
  now: Date, events: readonly DayEvent[] | undefined, calendar: readonly CalendarEvent[],
  meetings: BriefWorkCalendar['meetings'] = [],
) {
  // While Plan is loading, the saved work brief only knows meeting starts. Don't
  // infer an end or show a past start as if it were the upcoming meeting.
  const entries: readonly DayEvent[] = events ?? [
    ...calendar.filter(e => !e.allDay).map(e => ({ ...e, source: 'personal' })),
    ...meetings.map(e => ({ ...e, source: 'work' })),
  ]
  const instant = now.getTime()
  const end = new Date(now).setHours(24, 0, 0, 0)
  return entries.filter(e => Date.parse(e.startsAt) < end && Date.parse(e.endsAt ?? e.startsAt) > instant)
    .sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt))[0]
}

export function previewOwed(owed: BriefItem[], visible: (null | undefined | { kind: string; sourceId: string })[]) {
  const planned = new Set(visible.flatMap(item => item?.kind === 'brief' ? [item.sourceId] : []))
  return owed.filter(item => !item.agentLog && !planned.has(item.key)).slice(0, 2)
}
