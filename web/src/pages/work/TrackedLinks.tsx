import { useMutation, useQueryClient } from '@tanstack/react-query'
import { workBriefApi, workResultKey, type TrackedLink, type WorkBrief } from '../../workBrief'

export function TrackedLinks({ links }: { links: TrackedLink[] }) {
  const cache = useQueryClient()
  const finish = useMutation({
    mutationFn: workBriefApi.finishTrackedLink, retry: false, networkMode: 'always',
    onSuccess: async (_result, id) => {
      await cache.cancelQueries({ queryKey: workResultKey })
      cache.setQueryData<WorkBrief | null>(workResultKey, old =>
        old && { ...old, trackedLinks: old.trackedLinks?.filter(link => link.id !== id) })
      void cache.invalidateQueries({ queryKey: workResultKey })
    },
  })
  if (!links.length) return null
  return <section className="wb-promises" aria-label="Tracked links">
    <h3>Tracked links</h3>
    <ul>{links.map(link => <li key={link.id}>
      <label className="wb-tick" title="Mark handled">
        <input type="checkbox" aria-label={'Mark tracked link handled: ' + link.title}
          checked={finish.isPending && finish.variables === link.id} disabled={finish.isPending}
          onChange={() => finish.mutate(link.id)} />
      </label>
      <div><a className="wb-inline-link" href={link.url} target="_blank" rel="noopener noreferrer">{link.title} ↗</a></div>
    </li>)}</ul>
    {finish.isError && <p className="wb-error" role="alert">{finish.error.message}</p>}
  </section>
}
