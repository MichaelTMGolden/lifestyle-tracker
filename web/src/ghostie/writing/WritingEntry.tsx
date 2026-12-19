// The one-tap way into Ghostie Writing from Today, Challenges and the mapped
// Writing habit. It opens the current exercise directly; the Writing skin is
// confined to this card and the page it opens.
import { Link, useLocation } from 'react-router-dom'
import './writing-entry.css'

export function WritingEntry() {
  const { pathname } = useLocation()
  return <Link className="gw-entry" to={`/ghostie/writing?open=card&from=${encodeURIComponent(pathname)}`}>
    <img className="gw-entry__mark" src="/art/ghostie/ghostie-compact-36.webp" srcSet="/art/ghostie/ghostie-compact-36.webp 1x, /art/ghostie/ghostie-compact-72.webp 2x, /art/ghostie/ghostie-compact-108.webp 3x" width="36" height="36" alt="" />
    <span className="gw-entry__text"><span className="gw-entry__name">Ghostie Writing</span><span className="gw-entry__sub">Open the current exercise</span></span>
    <svg className="gw-entry__chev" viewBox="0 0 24 24" width="20" height="20" aria-hidden="true"><path d="M9 5l7 7-7 7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" /></svg>
  </Link>
}
