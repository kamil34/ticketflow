import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { EventSummary } from '../api/types'
import { formatDate, formatMoney } from '../format'

export default function EventsPage() {
  const [search, setSearch] = useState('')
  const [events, setEvents] = useState<EventSummary[] | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    // Debounce typing so we do not fire a request per keystroke.
    const handle = setTimeout(() => {
      api.getEvents(search)
        .then(page => { setEvents(page.items); setError(null) })
        .catch((e: Error) => setError(e.message))
    }, 250)
    return () => clearTimeout(handle)
  }, [search])

  return (
    <section>
      <div className="page-header">
        <h1>Nadchodzące wydarzenia</h1>
        <input type="search" placeholder="Szukaj po nazwie lub miejscu…" value={search}
          onChange={e => setSearch(e.target.value)} aria-label="Szukaj wydarzeń" />
      </div>
      {error && <p className="alert error">{error}</p>}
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
    </section>
  )
}
