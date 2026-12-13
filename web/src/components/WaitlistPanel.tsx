import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { WaitlistEntry } from '../api/types'
import { formatDate } from '../format'

export const MAX_WAITLIST_SEATS = 4

const seatsLabel = (n: number) => `${n} ${n === 1 ? 'miejsce' : 'miejsca'}`

interface Props {
  eventId: string
  /** No seat of the event is Available - joining the waitlist is only allowed then. */
  soldOut: boolean
  loggedIn: boolean
  /** Changing this value re-fetches the entry (position changes when seats are offered or people leave). */
  refreshKey?: number
}

/**
 * Waitlist for a sold-out event. Shown when the event is sold out, or whenever the user already has an
 * active entry (seats may become available while they wait - they still need to see their position).
 */
export default function WaitlistPanel({ eventId, soldOut, loggedIn, refreshKey = 0 }: Props) {
  // undefined = still loading, null = not on the list
  const [entry, setEntry] = useState<WaitlistEntry | null | undefined>(undefined)
  const [seats, setSeats] = useState(1)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const headingId = useId()
  // Joining/leaving swaps the clicked button for another one - focus follows to the new button (or the heading).
  const actionRef = useRef<HTMLButtonElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const restoreFocus = useRef(false)
  useEffect(() => {
    if (!restoreFocus.current || busy) return
    restoreFocus.current = false
    ;(actionRef.current ?? headingRef.current)?.focus()
  })

  const load = useCallback(async () => {
    try {
      setEntry(await api.myWaitlistEntry(eventId))
    } catch (e) {
      setError((e as Error).message)
    }
  }, [eventId])

  // Refreshes overlap (live seat changes) - a response that arrives after a newer request was started is dropped.
  useEffect(() => {
    if (!loggedIn) return
    let stale = false
    api.myWaitlistEntry(eventId)
      .then(fresh => { if (!stale) setEntry(fresh) })
      .catch((e: Error) => { if (!stale) setError(e.message) })
    return () => { stale = true }
  }, [eventId, loggedIn, refreshKey])

  const run = async (action: () => Promise<unknown>) => {
    setBusy(true)
    setError(null)
    try {
      await action()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      await load()
      restoreFocus.current = true
      setBusy(false)
    }
  }

  if (!soldOut && !(loggedIn && entry)) return null

  return (
    <section className="card waitlist-panel" aria-labelledby={headingId}>
      <h2 id={headingId} ref={headingRef} tabIndex={-1}>Lista oczekujących</h2>

      {!loggedIn && (
        <p>
          Wszystkie miejsca są zajęte. <Link to="/login" state={{ from: `/events/${eventId}` }}>Zaloguj się</Link>,
          aby dołączyć do listy oczekujących.
        </p>
      )}

      {loggedIn && entry === undefined && !error && <p className="muted">Ładowanie…</p>}

      {loggedIn && entry === null && (
        <>
          <p className="muted">
            Wszystkie miejsca są zajęte. Gdy ktoś zwolni miejsca, zarezerwujemy je automatycznie dla pierwszej osoby
            w kolejce i damy jej kilka minut na płatność.
          </p>
          <div className="waitlist-actions">
            <label>
              Liczba miejsc{' '}
              <select value={seats} onChange={e => setSeats(Number(e.target.value))} disabled={busy}>
                {Array.from({ length: MAX_WAITLIST_SEATS }, (_, i) => i + 1).map(n => (
                  <option key={n} value={n}>{n}</option>
                ))}
              </select>
            </label>
            <button ref={actionRef} className="primary" disabled={busy} onClick={() => run(() => api.joinWaitlist(eventId, seats))}>
              {busy ? 'Dołączam…' : 'Dołącz do listy oczekujących'}
            </button>
          </div>
        </>
      )}

      {/* Always rendered while logged in, so a position change or an offer is announced politely (WCAG 4.1.3). */}
      {loggedIn && (
        <div className="waitlist-actions">
          <div role="status">
            {entry?.status === 'Waiting' && (
              <p>
                Jesteś na liście: <strong>pozycja {entry.position}</strong> z {entry.waitingCount} · czekasz
                na {seatsLabel(entry.requestedSeats)}
              </p>
            )}
            {entry?.status === 'Offered' && (
              <p>
                <strong>Mamy dla Ciebie {seatsLabel(entry.requestedSeats)}!</strong>
                {entry.offerExpiresAt && <> Oferta ważna do {formatDate(entry.offerExpiresAt)}.</>}{' '}
                <Link to="/reservations">Przejdź do rezerwacji</Link>
              </p>
            )}
          </div>
          {entry?.status === 'Waiting' && (
            <button ref={actionRef} disabled={busy} onClick={() => run(() => api.leaveWaitlist(eventId))}>Opuść listę</button>
          )}
        </div>
      )}

      {error && <p className="alert error" role="alert">{error}</p>}
    </section>
  )
}
