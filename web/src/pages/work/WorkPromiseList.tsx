import { useMutation, useQueryClient } from '@tanstack/react-query'
import { oweDetailKey, workBriefApi, workResultKey, type WorkPromise } from '../../workBrief'

export function WorkPromiseList({ promises, openItem }: { promises: WorkPromise[]; openItem?: (key: string) => void }) {
  const cache = useQueryClient()
  const finish = useMutation({
    mutationFn: (promise: WorkPromise) => workBriefApi.finishPromise(promise.id),
    retry: false, networkMode: 'always',
    onSuccess: (_result, promise) => Promise.all([
      cache.invalidateQueries({ queryKey: workResultKey }),
      cache.invalidateQueries({ queryKey: oweDetailKey(promise.itemKey) }),
    ]),
  })
  if (!promises.length) return null
  return <section className="wb-promises" aria-label="My promises">
    <h3>My promises</h3>
    <ul>{promises.map(p => <li key={p.id}>
      <label className="wb-tick" title={p.completedAt ? 'Promise completed' : 'Complete promise'}>
        <input type="checkbox" aria-label={`Complete promise: ${p.title}`} checked={!!p.completedAt || (finish.isPending && finish.variables.id === p.id)}
          disabled={!!p.completedAt || finish.isPending} onChange={() => finish.mutate(p)} />
      </label>
      <div><span className={p.completedAt ? 'wb-promise-done' : undefined}>{p.title}</span>
        {openItem && <button type="button" className="wb-promise-origin" onClick={() => openItem(p.itemKey)}
          aria-label={`Open source item: ${p.sourceTitle}`}>{p.sourceTitle}</button>}
      </div>
    </li>)}</ul>
    {finish.isError && <p className="wb-error" role="alert">{finish.error.message}</p>}
  </section>
}
