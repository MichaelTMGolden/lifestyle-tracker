import type { BriefWorkCalendar } from '../../workBrief'

const dateFormat = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Dublin', year: 'numeric', month: '2-digit', day: '2-digit' })
const clockFormat = new Intl.DateTimeFormat('en-GB', { timeZone: 'Europe/Dublin', hour: '2-digit', minute: '2-digit' })
const dayFormat = new Intl.DateTimeFormat('en-IE', { timeZone: 'Europe/Dublin', day: 'numeric', month: 'short' })

export const dublinDay = (instant = new Date()) => dateFormat.format(instant)
export const dublinTime = (instant: string) => clockFormat.format(new Date(instant))
export const briefDate = (day: string) => dayFormat.format(new Date(day + 'T12:00:00Z'))

export function visibleWorkMeetings(calendar: BriefWorkCalendar | null | undefined, day: string, now: Date) {
  if (day !== dublinDay(now)) return { meetings: [], notice: 'Refresh the brief for today’s work meetings.' }
  if (!calendar) return { meetings: [], notice: 'Refresh the brief to load work meeting times.' }
  if (!calendar.checkedAt) return { meetings: [], notice: 'The work calendar could not be read.' }
  const meetings = calendar.meetings.filter(m => Date.parse(m.startsAt) > now.getTime())
  const notes: string[] = []
  if (calendar.isStale) notes.push(`Latest calendar read failed. Last checked ${briefTimestamp(calendar.checkedAt)}.`)
  if (calendar.isPartial) notes.push('Only part of the work calendar was available.')
  if (!meetings.length && !calendar.isPartial && !calendar.isStale) notes.push('No upcoming work meetings today.')
  return { meetings, notice: notes.join(' ') }
}

export function briefTimestamp(instant: string) {
  const date = new Date(instant)
  return `${dayFormat.format(date)}, ${clockFormat.format(date)} Dublin time`
}

// At noon UTC, the Dublin offset for that morning is already in effect,
// including on the Sundays when the clocks change.
function morning(noonUtc: number) {
  const dublinHourAtNoon = Number(clockFormat.format(noonUtc).slice(0, 2))
  return noonUtc - (dublinHourAtNoon - 8) * 3_600_000
}

export function nextBriefRead(savedAt?: string | null, now = new Date()) {
  const noonUtc = Date.parse(dublinDay(now) + 'T12:00:00Z')
  const today = morning(noonUtc)
  const time = now.getTime()
  if (time < today) return today - time + 10_000
  // Give the server time to finish its morning run if Today is already open.
  if (time < today + 10 * 60_000 && (!savedAt || Date.parse(savedAt) < today)) return 45_000
  return morning(noonUtc + 86_400_000) - time + 10_000
}
