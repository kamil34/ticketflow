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
  useDocumentTitle('Wydarzenia')

  useEffect(() => {
    // Debounce typing so we do not fire a request per keystroke.
    const handle = setTimeout(() => {
      api.getEvents(search, page)
        .then(r => { setResult(r); setError(null) })
        .catch((e: Error) => setError(e.message))
    }, 250)
    return () => clearTimeout(handle)
  }, [search, page])

  const changeSearch = (value: string) => {
    setSearch(value)
    setPage(1) // a new search starts from the first page
  }

  return (
    <section>
      <div className="page-header">
        <h1>Nadchodzące wydarzenia</h1>
        <input type="search" placeholder="Szukaj po nazwie lub miejscu…" value={search}
          onChange={e => changeSearch(e.target.value)} aria-label="Szukaj wydarzeń" />
      </div>
      {/* Results change while typing / paging without a page load - announce the count politely (WCAG 4.1.3). */}
      <p className="sr-only" role="status">
        {result && `Znaleziono ${result.totalCount} ${pluralize(result.totalCount, ['wydarzenie', 'wydarzenia', 'wydarzeń'])}`
          + (result.totalPages > 1 ? `, strona ${result.page} z ${result.totalPages}` : '')}
      </p>
      {error && <p className="alert error" role="alert">{error}</p>}
      {!events && !error && <p className="muted">Ładowanie…</p>}
      {events?.length === 0 && <p className="muted">Brak wydarzeń.</p>}
      <div className="grid">
        {events?.map(e => (
          <Link key={e.id} to={`/events/${e.id}`} className="card event-card">
            <h2>{e.title}</h2>
            <p className="muted">{e.venue}</p>
            <p>{formatDate(e.startsAt)}</p>
            <div className="event-card-footer">
              <span>od {formatMoney(e.minPrice)}</span>
              <span className={e.availableSeats === 0 ? 'badge sold' : 'badge'}>
                {e.availableSeats === 0 ? 'Wyprzedane' : `${e.availableSeats}/${e.totalSeats} wolnych`}
              </span>
            </div>
          </Link>
        ))}
      </div>
      {result && result.totalPages > 1 && (
        <nav className="pager" aria-label="Strony wydarzeń">
          <button disabled={page <= 1} onClick={() => setPage(p => p - 1)}>← Poprzednia</button>
          <span className="muted">Strona {result.page} z {result.totalPages}</span>
          <button disabled={page >= result.totalPages} onClick={() => setPage(p => p + 1)}>Następna →</button>
        </nav>
      )}
    </section>
  )
}
