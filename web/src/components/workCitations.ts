type Citation = { label: string; href: string }

const permalink = /^https:\/\/[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.slack\.com\/archives\/([CDG][A-Z0-9]+)\/p\d{16}(?:\?thread_ts=\d{10}\.\d{6}(?:&cid=\1)?)?$/

export function workCitations(text: string, sources: readonly { label: string; url: string }[] = []): (string | Citation)[] {
  const parts: (string | Citation)[] = []
  let end = 0
  for (const match of text.matchAll(/\[([^[\]\n]+)\]\((https?:\/\/[^\s()]+)\)|(?<![^\s(<>])https?:\/\/[^\s()<>"']+/g)) {
    const href = match[2] ?? match[0].replace(/[.,!:;]+$/, '')
    const saved = sources.find(source => source.url === href && source.url.startsWith('https://'))
    if (!saved && !permalink.test(href)) continue
    parts.push(text.slice(end, match.index), { label: match[1] ?? saved?.label ?? 'Open Slack message', href })
    end = match.index + (match[2] ? match[0].length : href.length)
  }
  parts.push(text.slice(end))
  return parts
}
