import { useCallback, useEffect, useId, useMemo, useRef, useState, type FormEvent, type KeyboardEvent, type RefObject } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { fromDateTimeLocal, TITLE_MAX_LENGTH, toDateTimeLocal, VENUE_MAX_LENGTH } from '../admin/eventDraft'
import { api, ApiError } from '../api/client'
import type { EventSeatMap, Seat } from '../api/types'
import { useAuth } from '../auth/useAuth'
import OfferBanner from '../components/OfferBanner'
import WaitlistPanel from '../components/WaitlistPanel'
import { formatDate, formatMoney } from '../format'
import { useEventsHub, type EventCancelled, type SeatsChanged, type WaitlistOffer } from '../realtime/useEventsHub'
import { useDocumentTitle } from '../useDocumentTitle'

const MAX_SEATS = 6
const CONCURRENT_UPDATE = 'Event.ConcurrentUpdate'
/** Live seat changes are collected for this long and announced as one message, so a burst is not read seat by seat. */
const ANNOUNCE_BATCH_MS = 1500
/** Longer lists are announced as a count. */
const ANNOUNCE_MAX_LABELS = 6

const STATUS_NAME: Record<Seat['status'], string> = { Available: 'wolne', Held: 'zarezerwowane', Sold: 'sprzedane' }

const seatLabel = (s: Seat) => `${s.row}${s.number}`

/** Accessible name of a seat button: row, number, price and status - the visible "1" alone says nothing. */
const seatName = (s: Seat, selected: boolean) =>
  `Rząd ${s.row}, miejsce ${s.number}, ${formatMoney(s.price)}, ${selected ? 'wybrane' : STATUS_NAME[s.status]}`

const listSeats = (labels: string[]) => labels.length > ANNOUNCE_MAX_LABELS ? `${labels.length} miejsc` : labels.join(', ')

/** Pending live-region message parts, keyed by what happened to the seats. */
interface SeatNews {
  lost: string[]
  taken: string[]
  freed: string[]
}
const noNews = (): SeatNews => ({ lost: [], taken: [], freed: [] })

function describeNews({ lost, taken, freed }: SeatNews) {
  const parts: string[] = []
  if (lost.length) parts.push(`Ktoś inny zajął wybrane przez Ciebie miejsca: ${listSeats(lost)} - usunięto je z wyboru.`)
  if (taken.length) parts.push(`Zajęte przez innych: ${listSeats(taken)}.`)
  if (freed.length) parts.push(`Zwolnione: ${listSeats(freed)}.`)
  return parts.join(' ')
}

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
  // Polite live region: seats taken by others in real time, the seat limit.
  const [announcement, setAnnouncement] = useState('')
  // Roving tabindex: the seat map is one Tab stop, arrows move between seats.
  const [activeSeatId, setActiveSeatId] = useState<string | null>(null)
  const seatRefs = useRef(new Map<string, HTMLButtonElement>())
  const helpId = useId()

  // Focus to restore after an inline form opens/closes; applied once the next render has the target in the DOM.
  const pendingFocus = useRef<RefObject<HTMLElement | null> | null>(null)
  const editButtonRef = useRef<HTMLButtonElement>(null)
  const cancelButtonRef = useRef<HTMLButtonElement>(null)
  const cancelledBannerRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const target = pendingFocus.current?.current
    if (!target) return
    target.focus()
    pendingFocus.current = null
  })

  useDocumentTitle(map?.title ?? 'Wydarzenie')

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

  // The hub callbacks read the latest map / selection without being re-created on every change.
  const mapRef = useRef(map)
  const selectedRef = useRef(selected)
  useEffect(() => {
    mapRef.current = map
    selectedRef.current = selected
  })

  // Seat changes are batched into one polite announcement (WCAG 4.1.3) instead of one per SignalR message.
  const news = useRef(noNews())
  const newsTimer = useRef<number | undefined>(undefined)
  useEffect(() => () => window.clearTimeout(newsTimer.current), [])
  const queueNews = useCallback((add: SeatNews) => {
    const n = news.current
    n.lost.push(...add.lost)
    n.taken.push(...add.taken)
    n.freed.push(...add.freed)
    if (newsTimer.current !== undefined) return
    newsTimer.current = window.setTimeout(() => {
      newsTimer.current = undefined
      const message = describeNews(news.current)
      news.current = noNews()
      if (message) setAnnouncement(message)
    }, ANNOUNCE_BATCH_MS)
  }, [])

  // Live updates: other users' holds/purchases change the map without a refresh.
  const onSeatsChanged = useCallback((n: SeatsChanged) => {
    const changed = new Set(n.seatIds)
    const before = mapRef.current?.seats.filter(s => changed.has(s.id) && s.status !== n.status) ?? []
    const taking = n.status !== 'Available'
    const lost = taking ? before.filter(s => selectedRef.current.has(s.id)) : []
    queueNews({
      lost: lost.map(seatLabel),
      // Held -> Sold is the same person paying - not news for the others.
      taken: taking ? before.filter(s => s.status === 'Available' && !lost.includes(s)).map(seatLabel) : [],
      freed: taking ? [] : before.map(seatLabel),
    })
    setMap(m => m && { ...m, seats: m.seats.map(s => (changed.has(s.id) ? { ...s, status: n.status } : s)) })
    setSelected(sel => {
      if (n.status === 'Available') return sel
      const next = new Set([...sel].filter(id => !changed.has(id)))
      return next.size === sel.size ? sel : next
    })
    setWaitlistRefresh(k => k + 1)
  }, [queueNews])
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
    if (!selected.has(seat.id) && selected.size >= MAX_SEATS) {
      setAnnouncement(`Możesz wybrać maksymalnie ${MAX_SEATS} miejsc.`)
      return
    }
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
      pendingFocus.current = cancelledBannerRef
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
  const closeEditForm = () => {
    setEditDraft(null)
    pendingFocus.current = editButtonRef
  }
  const closeCancelForm = () => {
    setCancelFormOpen(false)
    pendingFocus.current = cancelButtonRef
  }

  // The input has minute precision: an untouched start time keeps the original instant, so it is not reported as changed.
  const editStartChanged = !!map && !!editDraft && editDraft.startsAt !== toDateTimeLocal(map.startsAt)
  const editChanged = !!map && !!editDraft && (editStartChanged
    || editDraft.title.trim() !== map.title || editDraft.venue.trim() !== map.venue)
  const editValid = !!editDraft && !!editDraft.title.trim() && !!editDraft.venue.trim() && !!editDraft.startsAt

  const saveEvent = async (e: FormEvent) => {
    e.preventDefault()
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
      closeEditForm()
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

  const submitCancel = (e: FormEvent) => {
    e.preventDefault()
    void cancelEvent()
  }

  // The seat holding the map's single Tab stop: the last focused one, else the first selected / free / any seat.
  const tabStopId = map?.seats.some(s => s.id === activeSeatId)
    ? activeSeatId
    : (selectedSeats[0] ?? map?.seats.find(s => s.status === 'Available') ?? map?.seats[0])?.id

  // Grid keyboard pattern: arrows move by one seat / row, Home/End to the row ends, Ctrl+Home/End to the corners.
  const onSeatKeyDown = (e: KeyboardEvent<HTMLButtonElement>, rowIndex: number, colIndex: number) => {
    let r = rowIndex
    let c = colIndex
    switch (e.key) {
      case 'ArrowRight': c++; break
      case 'ArrowLeft': c--; break
      case 'ArrowDown': r++; break
      case 'ArrowUp': r--; break
      case 'Home': c = 0; if (e.ctrlKey) r = 0; break
      case 'End': c = Number.MAX_SAFE_INTEGER; if (e.ctrlKey) r = rows.length - 1; break
      default: return
    }
    e.preventDefault()
    const rowSeats = rows[Math.min(Math.max(r, 0), rows.length - 1)][1]
    const next = rowSeats[Math.min(Math.max(c, 0), rowSeats.length - 1)]
    setActiveSeatId(next.id)
    seatRefs.current.get(next.id)?.focus()
  }

  if (!map) return error ? <p className="alert error" role="alert">{error}</p> : <p className="muted">Ładowanie…</p>

  return (
    <section>
      <h1>{map.title}</h1>
      <p className="muted">{map.venue} · {formatDate(map.startsAt)}</p>
      {cancelled && (
        <div className="card event-cancelled" role="alert" ref={cancelledBannerRef} tabIndex={-1}>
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
            <form className="card" aria-label="Edycja wydarzenia" onSubmit={saveEvent}>
              <label>
                Nazwa
                <input value={editDraft.title} maxLength={TITLE_MAX_LENGTH} disabled={saving} required autoFocus
                  onChange={e => setEditDraft(d => d && { ...d, title: e.target.value })} />
              </label>
              <label>
                Miejsce
                <input value={editDraft.venue} maxLength={VENUE_MAX_LENGTH} disabled={saving} required
                  onChange={e => setEditDraft(d => d && { ...d, venue: e.target.value })} />
              </label>
              <label>
                Data i godzina
                <input type="datetime-local" value={editDraft.startsAt} disabled={saving} required
                  onChange={e => setEditDraft(d => d && { ...d, startsAt: e.target.value })} />
              </label>
              <p className="muted">Zmiana daty lub miejsca wyśle e-mail do osób z opłaconymi biletami.</p>
              <div className="actions">
                <button type="submit" className="primary" disabled={!editChanged || !editValid || saving}>
                  {saving ? 'Zapisuję…' : 'Zapisz zmiany'}
                </button>
                <button type="button" disabled={saving} onClick={closeEditForm}>Anuluj</button>
              </div>
            </form>
          ) : !cancelFormOpen ? (
            <div className="actions">
              <button ref={editButtonRef} onClick={openEditForm}>Edytuj wydarzenie</button>
              <button ref={cancelButtonRef} className="danger" onClick={() => setCancelFormOpen(true)}>Odwołaj wydarzenie</button>
            </div>
          ) : (
            <form className="card" aria-label="Odwołanie wydarzenia" onSubmit={submitCancel}>
              <label>
                Powód odwołania (zobaczą go kupujący)
                <textarea value={cancelReason} maxLength={500} rows={3} disabled={cancelling} required autoFocus
                  onChange={e => setCancelReason(e.target.value)} />
              </label>
              <div className="actions">
                <button type="submit" className="danger" disabled={!cancelReason.trim() || cancelling}>
                  {cancelling ? 'Odwołuję…' : 'Potwierdź odwołanie'}
                </button>
                <button type="button" disabled={cancelling} onClick={closeCancelForm}>Anuluj</button>
              </div>
            </form>
          )}
        </div>
      )}

      <div className="stage" aria-hidden="true">SCENA</div>
      <p id={helpId} className="sr-only">
        Scena jest na górze mapy. Strzałki przenoszą między miejscami, spacja lub Enter wybiera miejsce.
        Możesz wybrać do {MAX_SEATS} miejsc.
      </p>
      {/* Unavailable seats stay focusable (aria-disabled, not disabled), so arrow keys reach and announce them. */}
      <div className="seat-map" role="grid" aria-label="Mapa miejsc" aria-describedby={helpId}>
        {rows.map(([row, seats], rowIndex) => (
          <div key={row} className="seat-row" role="row" aria-label={`Rząd ${row}`}>
            <span className="row-label" aria-hidden="true">{row}</span>
            {seats.map((seat, colIndex) => {
              const isSelected = selected.has(seat.id)
              return (
                <div key={seat.id} role="gridcell" className="seat-cell">
                  <button type="button"
                    ref={el => { if (el) seatRefs.current.set(seat.id, el); else seatRefs.current.delete(seat.id) }}
                    className={`seat ${seat.status.toLowerCase()} ${isSelected ? 'selected' : ''}`}
                    aria-disabled={seat.status !== 'Available' || cancelled || undefined}
                    tabIndex={seat.id === tabStopId ? 0 : -1}
                    title={`${seatLabel(seat)} · ${formatMoney(seat.price)}`}
                    aria-label={seatName(seat, isSelected)}
                    aria-pressed={isSelected}
                    onFocus={() => setActiveSeatId(seat.id)}
                    onKeyDown={e => onSeatKeyDown(e, rowIndex, colIndex)}
                    onClick={() => toggle(seat)}>
                    {seat.number}
                  </button>
                </div>
              )
            })}
          </div>
        ))}
      </div>
      <p className="sr-only" role="status">{announcement}</p>

      <div className="legend" aria-hidden="true">
        <span><i className="seat available" /> wolne</span>
        <span><i className="seat selected" /> wybrane</span>
        <span><i className="seat held" /> zarezerwowane</span>
        <span><i className="seat sold" /> sprzedane</span>
      </div>

      {error && <p className="alert error" role="alert">{error}</p>}

      {!cancelled && <div className="summary card">
        <div>
          <strong>{selectedSeats.length ? selectedSeats.map(seatLabel).join(', ') : 'Wybierz miejsca'}</strong>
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
