import type { WorkBrief } from '../../workBrief'

export function questionCoverage(scan: WorkBrief['questionScan']) {
  if (!scan) return null
  const counts: string[] = []
  for (const [provider, unit] of [['Gmail', 'thread'], ['Slack', 'message']]) {
    const count = scan[provider]
    if (Number.isInteger(count) && count >= 0)
      counts.push(`${count} ${provider} ${unit}${count === 1 ? '' : 's'}`)
  }
  return counts.length ? 'Older search this refresh · ' + counts.join(' · ') : 'Older search unavailable this refresh.'
}

export function youOwe(brief?: WorkBrief | null) {
  if (!brief) return []
  const first = brief.first
  if (!first?.isTrackedQuestion) return brief.owe
  return [first, ...brief.owe.filter(item => item.key !== first.key)]
}

export function withoutDoneItem(brief: WorkBrief | null | undefined, key: string) {
  if (!brief) return brief
  const owe = brief.owe.filter(item => item.key !== key)
  const waiting = brief.waiting.filter(item => item.key !== key)
  if (brief.first?.key !== key) return { ...brief, owe, waiting }
  return { ...brief, first: owe[0] ?? null, owe: owe.slice(1), waiting }
}
