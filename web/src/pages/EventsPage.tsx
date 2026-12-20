import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { EventSummary, PagedResult } from '../api/types'
import { formatDate, formatMoney, pluralize } from '../format'
import { useDocumentTitle } from '../useDocumentTitle'

export default function EventsPage() {
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const [result, setResult] = useState<PagedResult<EventSummary> | null>(null)
  const [error, setError] = useState<string | null>(null)
  const events = result?.items ?? null
  useDocumentTitle('Events')

  useEffect(() => {
    // Debounce typing so we do not fire a request per keystroke. A slow answer for an older search must not
    // replace the newer one, so answers arriving after the next search started are dropped.
    let stale = false
    const handle = setTimeout(() => {
      api.getEvents(search, page)
        .then(r => { if (!stale) { setResult(r); setError(null) } })
        .catch((e: Error) => { if (!stale) setError(e.message) })
    }, 250)
    return () => {
      stale = true
      clearTimeout(handle)
    }
  }, [search, page])

  const changeSearch = (value: string) => {
    setSearch(value)
    setPage(1) // a new search starts from the first page
  }

  return (
    <section>
      <div className="page-header">
        <h1>Upcoming events</h1>
        <input type="search" placeholder="Search by name or venue…" value={search}
          onChange={e => changeSearch(e.target.value)} aria-label="Search events" />
      </div>
      {/* Results change while typing / paging without a page load - announce the count politely (WCAG 4.1.3). */}
      <p className="sr-only" role="status">
        {result && `Found ${result.totalCount} ${pluralize(result.totalCount, ['event', 'events'])}`
          + (result.totalPages > 1 ? `, page ${result.page} of ${result.totalPages}` : '')}
      </p>
      {error && <p className="alert error" role="alert">{error}</p>}
      {!events && !error && <p className="muted">Loading…</p>}
      {events?.length === 0 && <p className="muted">No events.</p>}
      <div className="grid">
        {events?.map(e => (
          <Link key={e.id} to={`/events/${e.id}`} className="card event-card">
            <h2>{e.title}</h2>
            <p className="muted">{e.venue}</p>
            <p>{formatDate(e.startsAt)}</p>
            <div className="event-card-footer">
              <span>from {formatMoney(e.minPrice)}</span>
              <span className={e.availableSeats === 0 ? 'badge sold' : 'badge'}>
                {e.availableSeats === 0 ? 'Sold out' : `${e.availableSeats}/${e.totalSeats} free`}
              </span>
            </div>
          </Link>
        ))}
      </div>
      {result && result.totalPages > 1 && (
        <nav className="pager" aria-label="Event pages">
          <button disabled={page <= 1} onClick={() => setPage(p => p - 1)}>← Previous</button>
          <span className="muted">Page {result.page} of {result.totalPages}</span>
          <button disabled={page >= result.totalPages} onClick={() => setPage(p => p + 1)}>Next →</button>
        </nav>
      )}
    </section>
  )
}
