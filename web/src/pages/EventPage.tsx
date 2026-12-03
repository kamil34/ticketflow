import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { fromDateTimeLocal, TITLE_MAX_LENGTH, toDateTimeLocal, VENUE_MAX_LENGTH } from '../admin/eventDraft'
import { api, ApiError } from '../api/client'
import type { EventSeatMap, Seat } from '../api/types'
import { useAuth } from '../auth/useAuth'
import OfferBanner from '../components/OfferBanner'
import WaitlistPanel from '../components/WaitlistPanel'
import { formatDate, formatMoney } from '../format'
import { useEventsHub, type EventCancelled, type SeatsChanged, type WaitlistOffer } from '../realtime/useEventsHub'

const MAX_SEATS = 6
const CONCURRENT_UPDATE = 'Event.ConcurrentUpdate'

/** Edit form state; `startsAt` is a datetime-local value in the browser's time zone. */
interface EditDraft {
  title: string
  venue: string
  startsAt: string
}

export default function EventPage() {
  const { eventId = '' } = useParams()
  const { user } = useAuth()
  const navigate = useNavigate()
  const [map, setMap] = useState<EventSeatMap | null>(null)
  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [offer, setOffer] = useState<WaitlistOffer | null>(null)
  // Bumped on every live seat change, so the waitlist panel refreshes the user's position.
  const [waitlistRefresh, setWaitlistRefresh] = useState(0)
  // Admin: inline "cancel the event" form.
  const [cancelFormOpen, setCancelFormOpen] = useState(false)
  const [cancelReason, setCancelReason] = useState('')
  const [cancelling, setCancelling] = useState(false)
  // Admin: inline "edit the event" form; null while closed.
  const [editDraft, setEditDraft] = useState<EditDraft | null>(null)
  const [saving, setSaving] = useState(false)

  // Several loads can overlap (initial load, hub subscribed, reconnect) - only the newest one may win.
  const latestLoad = useRef(0)
  const loadMap = useCallback(async () => {
    const id = ++latestLoad.current
    try {
      const fresh = await api.getSeatMap(eventId)
      if (id === latestLoad.current) setMap(fresh)
    } catch (e) {
      if (id === latestLoad.current) setError((e as Error).message)
    }
  }, [eventId])

  // Initial load also covers browsers where the WebSocket cannot connect.
  // State is only set after the awaited fetch resolves, so this is not a synchronous setState in an effect.
  // oxlint-disable-next-line react/set-state-in-effect
  useEffect(() => { void loadMap() }, [loadMap])

  // Live updates: other users' holds/purchases change the map without a refresh.
  const onSeatsChanged = useCallback((n: SeatsChanged) => {
    const changed = new Set(n.seatIds)
    setMap(m => m && { ...m, seats: m.seats.map(s => (changed.has(s.id) ? { ...s, status: n.status } : s)) })
    setSelected(sel => {
      if (n.status === 'Available') return sel
      const next = new Set([...sel].filter(id => !changed.has(id)))
      return next.size === sel.size ? sel : next
    })
    setWaitlistRefresh(k => k + 1)
  }, [])
  const onWaitlistOffer = useCallback((n: WaitlistOffer) => {
    setOffer(n)
    setWaitlistRefresh(k => k + 1)
  }, [])
  const onEventCancelled = useCallback((n: EventCancelled) => {
    setMap(m => m && { ...m, status: 'Cancelled', cancellationReason: n.reason })
    setSelected(new Set())
  }, [])
  useEventsHub({ eventId, onSeatsChanged, onSubscribed: loadMap, onWaitlistOffer, onEventCancelled })

  const rows = useMemo(() => {
    const grouped = new Map<string, Seat[]>()
    map?.seats.forEach(s => grouped.set(s.row, [...(grouped.get(s.row) ?? []), s]))
    return [...grouped.entries()]
  }, [map])

  const cancelled = map?.status === 'Cancelled'
  const isAdmin = user?.role === 'Admin'
  const soldOut = !!map && !map.seats.some(s => s.status === 'Available')
  const selectedSeats = map?.seats.filter(s => selected.has(s.id)) ?? []
  const total = selectedSeats.reduce((sum, s) => sum + s.price, 0)

  const toggle = (seat: Seat) => {
    if (seat.status !== 'Available' || cancelled) return
    setSelected(sel => {
      const next = new Set(sel)
      if (next.has(seat.id)) next.delete(seat.id)
      else if (next.size < MAX_SEATS) next.add(seat.id)
      return next
    })
  }

  const reserve = async () => {
    if (!user) {
      navigate('/login', { state: { from: `/events/${eventId}` } })
      return
    }
    setBusy(true)
    setError(null)
    try {
      await api.reserve(eventId, [...selected])
      navigate('/reservations')
    } catch (e) {
      setError(e instanceof ApiError && e.status === 409 ? `Ktoś był szybszy: ${e.message}` : (e as Error).message)
      setSelected(new Set())
      await loadMap()
    } finally {
      setBusy(false)
    }
  }

  const cancelEvent = async () => {
    const reason = cancelReason.trim()
    if (!reason) return
    setCancelling(true)
    setError(null)
    try {
      await api.cancelEvent(eventId, reason)
      setMap(m => m && { ...m, status: 'Cancelled', cancellationReason: reason })
      setSelected(new Set())
      setCancelFormOpen(false)
    } catch (e) {
      setError((e as Error).message)
      // E.g. another admin cancelled it first (409) - show the event as it is now.
      void loadMap()
    } finally {
      setCancelling(false)
    }
  }

  const openEditForm = () => {
    if (!map) return
    setEditDraft({ title: map.title, venue: map.venue, startsAt: toDateTimeLocal(map.startsAt) })
    setCancelFormOpen(false)
  }

  // The input has minute precision: an untouched start time keeps the original instant, so it is not reported as changed.
  const editStartChanged = !!map && !!editDraft && editDraft.startsAt !== toDateTimeLocal(map.startsAt)
  const editChanged = !!map && !!editDraft && (editStartChanged
    || editDraft.title.trim() !== map.title || editDraft.venue.trim() !== map.venue)
  const editValid = !!editDraft && !!editDraft.title.trim() && !!editDraft.venue.trim() && !!editDraft.startsAt

  const saveEvent = async () => {
    if (!map || !editDraft || !editChanged || !editValid) return
    setSaving(true)
    setError(null)
    try {
      await api.updateEvent(eventId, {
        title: editDraft.title.trim(),
        venue: editDraft.venue.trim(),
        startsAt: editStartChanged ? fromDateTimeLocal(editDraft.startsAt) : map.startsAt,
        version: map.version,
      })
      setEditDraft(null)
      await loadMap()
    } catch (e) {
      setError(e instanceof ApiError && e.problem.code === CONCURRENT_UPDATE
        ? 'Wydarzenie zmienił w międzyczasie ktoś inny - sprawdź aktualne dane i spróbuj ponownie.'
        : (e as Error).message)
      // E.g. cancelled, already started or changed by another admin (409) - show the event as it is now.
      if (e instanceof ApiError && e.status === 409) void loadMap()
    } finally {
      setSaving(false)
    }
  }

  if (!map) return <p className="muted">{error ?? 'Ładowanie…'}</p>

  return (
    <section>
      <h1>{map.title}</h1>
      <p className="muted">{map.venue} · {formatDate(map.startsAt)}</p>
      {cancelled && (
        <div className="card event-cancelled" role="alert">
          <h2>Wydarzenie odwołane</h2>
          {map.cancellationReason && <p>Powód: {map.cancellationReason}</p>}
          <p className="muted">Rezerwacja nie jest już możliwa. Opłacone bilety tracą ważność, a pieniądze wracają do kupujących.</p>
        </div>
      )}
      {offer && !cancelled && <OfferBanner offer={offer} onClose={() => setOffer(null)} />}
      {!cancelled && <WaitlistPanel eventId={eventId} soldOut={soldOut} loggedIn={!!user} refreshKey={waitlistRefresh} />}

      {isAdmin && !cancelled && (
        <div className="admin-cancel">
          {editDraft ? (
            <div className="card">
              <label>
                Nazwa
                <input value={editDraft.title} maxLength={TITLE_MAX_LENGTH} disabled={saving}
                  onChange={e => setEditDraft(d => d && { ...d, title: e.target.value })} />
              </label>
              <label>
                Miejsce
                <input value={editDraft.venue} maxLength={VENUE_MAX_LENGTH} disabled={saving}
                  onChange={e => setEditDraft(d => d && { ...d, venue: e.target.value })} />
              </label>
              <label>
                Data i godzina
                <input type="datetime-local" value={editDraft.startsAt} disabled={saving}
                  onChange={e => setEditDraft(d => d && { ...d, startsAt: e.target.value })} />
              </label>
              <p className="muted">Zmiana daty lub miejsca wyśle e-mail do osób z opłaconymi biletami.</p>
              <div className="actions">
                <button className="primary" disabled={!editChanged || !editValid || saving} onClick={saveEvent}>
                  {saving ? 'Zapisuję…' : 'Zapisz zmiany'}
                </button>
                <button disabled={saving} onClick={() => setEditDraft(null)}>Anuluj</button>
              </div>
            </div>
          ) : !cancelFormOpen ? (
            <div className="actions">
              <button onClick={openEditForm}>Edytuj wydarzenie</button>
              <button className="danger" onClick={() => setCancelFormOpen(true)}>Odwołaj wydarzenie</button>
            </div>
          ) : (
            <div className="card">
              <label>
                Powód odwołania (zobaczą go kupujący)
                <textarea value={cancelReason} maxLength={500} rows={3} disabled={cancelling}
                  onChange={e => setCancelReason(e.target.value)} />
              </label>
              <div className="actions">
                <button className="danger" disabled={!cancelReason.trim() || cancelling} onClick={cancelEvent}>
                  {cancelling ? 'Odwołuję…' : 'Potwierdź odwołanie'}
                </button>
                <button disabled={cancelling} onClick={() => setCancelFormOpen(false)}>Anuluj</button>
              </div>
            </div>
          )}
        </div>
      )}

      <div className="stage">SCENA</div>
      <div className="seat-map" role="grid" aria-label="Mapa miejsc">
        {rows.map(([row, seats]) => (
          <div key={row} className="seat-row" role="row">
            <span className="row-label">{row}</span>
            {seats.map(seat => (
              <button key={seat.id} role="gridcell"
                className={`seat ${seat.status.toLowerCase()} ${selected.has(seat.id) ? 'selected' : ''}`}
                disabled={seat.status !== 'Available' || cancelled}
                title={`${seat.row}${seat.number} · ${formatMoney(seat.price)}`}
                aria-pressed={selected.has(seat.id)}
                onClick={() => toggle(seat)}>
                {seat.number}
              </button>
            ))}
          </div>
        ))}
      </div>

      <div className="legend">
        <span><i className="seat available" /> wolne</span>
        <span><i className="seat selected" /> wybrane</span>
        <span><i className="seat held" /> zarezerwowane</span>
        <span><i className="seat sold" /> sprzedane</span>
      </div>

      {error && <p className="alert error">{error}</p>}

      {!cancelled && <div className="summary card">
        <div>
          <strong>{selectedSeats.length ? selectedSeats.map(s => `${s.row}${s.number}`).join(', ') : 'Wybierz miejsca'}</strong>
          <p className="muted">Maks. {MAX_SEATS} miejsc · miejsca są trzymane przez 10 minut</p>
        </div>
        <div className="summary-actions">
          <span className="total">{formatMoney(total)}</span>
          <button className="primary" disabled={!selected.size || busy} onClick={reserve}>
            {busy ? 'Rezerwuję…' : 'Zarezerwuj'}
          </button>
        </div>
      </div>}
    </section>
  )
}
