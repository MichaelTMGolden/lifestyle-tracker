// Today's Chains strip: one small card per running daily challenge, opening the
// Challenges tab. Shows the chain length and whether today is logged.
import { Link } from 'react-router-dom'
import type { Challenge } from '../../api'
import { chainOf } from '../../challengeChain'
import { SectionHead } from '../../ui'

export function TodayChains({ chains, today }: { chains: Challenge[]; today: string }) {
  if (!chains.length) return null
  return <section aria-labelledby="td-chains">
    <SectionHead id="td-chains" title="Chains" aside={<Link to="/challenges">All challenges →</Link>} />
    <div className="td-chains">
      {chains.map(c => {
        const chain = chainOf(c, today)
        const pct = Math.min(100, Math.round((chain.current / Math.max(1, c.target)) * 100))
        const mark = chain.today === 'clean' ? '✓' : chain.today === 'slip' ? '✕' : ''
        return <Link key={c.id} to={`/challenges#challenge-${c.id}`} className={`td-chain td-chain--${chain.today}`}
          aria-label={`${c.name}: ${chain.current} ${chain.current === 1 ? 'day' : 'days'}${chain.today === 'slip' ? ', slipped today' : chain.today === 'clean' ? ', logged today' : ''}`}>
          <span className="td-chain__top"><span className="td-chain__name">{c.name}</span><span className="td-chain__mark" aria-hidden="true">{mark}</span></span>
          <span className="td-chain__days">{chain.current}<small> {chain.current === 1 ? 'day' : 'days'}</small></span>
          <span className="ui-progress" aria-hidden="true"><span style={{ width: `${pct}%` }} /></span>
        </Link>
      })}
    </div>
  </section>
}
