import { useCallback, useEffect, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { MyTicket } from '../api/types'
import TicketCard from '../components/TicketCard'
import TicketTransfer from '../components/TicketTransfer'
import { formatDate } from '../format'
import { groupByEvent } from '../tickets/grouping'
import { useDocumentTitle } from '../useDocumentTitle'

export default function MyTicketsPage() {
  const [tickets, setTickets] = useState<MyTicket[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  // The passed-on ticket (and the focused form) disappears - say what happened (WCAG 4.1.3).
  const [announcement, setAnnouncement] = useState('')
  useDocumentTitle('My tickets')

  const load = useCallback(() => {
    api.myTickets().then(setTickets).catch((e: Error) => setError(e.message))
  }, [])

  useEffect(load, [load])

  const transferred = (seatLabel: string) => {
    setAnnouncement(`Ticket ${seatLabel} was passed on.`)
    load()
  }

  const groups = useMemo(() => groupByEvent(tickets ?? []), [tickets])

  if (!tickets) return error ? <p className="alert error" role="alert">{error}</p> : <p className="muted">Loading…</p>

  return (
    <section>
      <h1>My tickets</h1>
      <p className="sr-only" role="status">{announcement}</p>
      {tickets.length === 0 && (
        <p className="muted">You don’t have any active tickets. <Link to="/">Browse events</Link></p>
      )}
      <div className="stack">
        {groups.map(g => (
          <article key={g.eventId} className="card ticket-group">
            <header>
              <div>
                <h2><Link to={`/events/${g.eventId}`}>{g.title}</Link></h2>
                <p className="muted">{formatDate(g.startsAt)} · {g.venue}</p>
              </div>
              {g.cancelled && <span className="badge status-cancelled">Cancelled</span>}
            </header>
            {g.cancelled && <p className="alert error">The event was cancelled - these tickets are no longer valid.</p>}
            <ul className="tickets">
              {g.tickets.map(t => (
                <TicketCard
                  key={t.ticketId}
                  ticketId={t.ticketId}
                  ticket={t}
                  eventTitle={t.eventTitle}
                  eventStartsAt={t.startsAt}
                  venue={t.venue}
                  receivedFrom={t.receivedFrom}
                  eventCancelled={g.cancelled}
                >
                  {/* A passed-on ticket disappears from this list after the reload. */}
                  {!g.cancelled && t.checkedInAt === null && (
                    <TicketTransfer ticketId={t.ticketId} seatLabel={t.seatLabel} onTransferred={() => transferred(t.seatLabel)} />
                  )}
                </TicketCard>
              ))}
            </ul>
          </article>
        ))}
      </div>
    </section>
  )
}
