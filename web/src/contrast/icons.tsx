import mark from './assets/Ghostie.webp'

const paths = {
  trend: 'M3 17 10 10l4 4 7-9m-6 0h6v6',
  cal: 'M4 5h16v16H4Zm4-3v6m8-6v6M4 10h16',
  pin: 'M5 3h14m-12 0 1 7-4 5h16l-4-5 1-7m-5 12v7',
  plus: 'M12 5v14M5 12h14',
  arrow: 'M4 12h16m-7-7 7 7-7 7',
  right: 'm9 6 6 6-6 6',
  down: 'm6 9 6 6 6-6',
  play: 'M6 4.5v15a1 1 0 0 0 1.5.87l12-7.5a1 1 0 0 0 0-1.74l-12-7.5A1 1 0 0 0 6 4.5Z',
  pause: 'M8 5v14M16 5v14',
  stop: 'M6 6H18V18H6Z',
  check: 'm5 12 4 4L19 6',
  cross: 'm6 6 12 12M6 18 18 6',
  flag: 'M5 21V4C10 0 14 8 20 4V14C14 18 10 10 5 14',
  star: 'm12 2 2.8 7.2L22 12l-7.2 2.8L12 22l-2.8-7.2L2 12l7.2-2.8Z',
  music: 'M9 18V5l12-2v13M9 18c0 3-7 4.5-7 1s7-5 7-1Zm12-2c0 3-7 4.5-7 1s7-5 7-1ZM9 9l12-2',
  clock: 'M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0M12 6v6l4 2',
  guitar: 'm14 10 6-6m-2 0 2 2m-5 2 1 1m-4 0c-2-2-6 0-6 3-6 2-4 8 1 9 2 0 4-1 5-4 4 0 5-5 2-6ZM9 13a1.5 1.5 0 1 0 .1.1M6 16l2 2',
  mic: 'M9 5a3 3 0 0 1 6 0v7a3 3 0 0 1-6 0ZM5 10v2a7 7 0 0 0 14 0v-2m-7 9v3m-3 0h6',
  pen: 'm4 15 12-12c2-2 7 2 5 4L9 19l-6 2Zm10-9 4 4M4 15l5 4',
  send: 'M12 20V4m-7 7 7-7 7 7',
  info: 'M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0ZM12 11v6M12 7v.25',
  home: 'M3 10 12 3l9 7v11h-7v-7h-4v7H3Z',
  habit: 'M4 13a8 8 0 1 0 6-8M3 3v6h6M8 13l3 3 6-7',
  chain: 'M10 14a5 5 0 0 0 7 0l4-4a5 5 0 0 0-7-7l-2 2M14 10a5 5 0 0 0-7 0l-4 4a5 5 0 0 0 7 7l2-2',
  more: 'M3 12a1 1 0 1 0 2 0 1 1 0 0 0-2 0m8 0a1 1 0 1 0 2 0 1 1 0 0 0-2 0m8 0a1 1 0 1 0 2 0 1 1 0 0 0-2 0',
  stats: 'M4 20V10h3v10Zm7 0V4h3v16Zm7 0v-7h3v7Z',
  heart: 'M12 21 3 12C-2 4 7-1 12 6c5-7 14-2 9 6Z',
  list: 'M9 5h12m-12 7h12M9 19h12M2 5l1 1 2-2M2 12l1 1 2-2M2 19l1 1 2-2',
  settings: 'M3 6h5m5 0h8M3 18h10m5 0h3M8 3h5v6H8Zm5 12h5v6h-5Z',
  chat: 'M20 3H4Q2 3 2 5v12h5v5l6-5h7q2 0 2-2V5q0-2-2-2ZM7 8h10M7 12h6',
  left: 'M15 5 8 12l7 7',
  moreUp: 'M6 15l6-6 6 6',
  book: 'M12 6Q8 3 2 4v15q5-1 10 2 5-3 10-2V4q-5-1-10 2v15',
  health: 'M2 12h5l4-9 4 18 2-9h5',
  target: 'M21 12a9 9 0 1 1-9-9M17 12a5 5 0 1 1-5-5m0 5 9-9m-4 0v4h4',
} as const

export type IconName = keyof typeof paths

export function Ico({ name, size = 16 }: { name: IconName; size?: number }) {
  const filled = name === 'star' || name === 'play' || name === 'stop'
  return <svg aria-hidden="true" className="ico" style={{ ['--size' as string]: size + 'px' }} viewBox="0 0 24 24" fill={filled ? 'currentColor' : 'none'} stroke="currentColor" strokeWidth={name === 'pause' ? 4 : 1.75} strokeLinecap="round" strokeLinejoin="round"><path d={paths[name]} /></svg>
}

export function GhostMark({ className = 'glyph' }: { className?: string }) {
  return <img className={className} alt="" src={mark} />
}

export function SlackMark() {
  const colors = ['#36c5f0', '#2eb67d', '#ecb22e', '#e01e5a']
  return <span className="provider" aria-hidden="true"><svg viewBox="0 0 24 24">{colors.map((col, i) => <g key={col} fill={col} transform={`rotate(${i * 90} 12 12)`}><rect x="1" y="7" width="10" height="4.3" rx="2.15" /><path d="M11 5.3H8.9A2.15 2.15 0 1 1 11 3.15Z" /></g>)}</svg></span>
}

export function GmailMark() {
  return <span className="provider" aria-hidden="true"><svg viewBox="0 0 24 20"><path fill="#4285f4" d="M0 5h4v14H1a1 1 0 0 1-1-1Z" /><path fill="#34a853" d="M20 5h4v13a1 1 0 0 1-1 1h-3Z" /><path fill="#ea4335" d="M0 3q0-3 3-2l9 7 9-7q3-1 3 2v3L12 14 0 6Z" /><path fill="#fbbc04" d="M20 2q4-3 4 1v3l-4 3Z" /><path fill="#b31412" d="M4 2Q0-1 0 3v3l4 3Z" /></svg></span>
}
