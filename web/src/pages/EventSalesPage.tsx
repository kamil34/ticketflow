import { useEffect, useState, type ReactNode } from 'react'
import { Link, useParams } from 'react-router-dom'
import DailySalesChart from '../admin/DailySalesChart'
import { eventBadge, salesErrorMessage } from '../admin/sales'
import { api } from '../api/client'
import type { EventSales, ReservationCounts } from '../api/types'
import Meter from '../components/Meter'
import { formatDate, formatMoney, formatShare, pluralize } from '../format'
import { useDocumentTitle } from '../useDocumentTitle'

const RESERVATION_STATUSES: { key: keyof ReservationCounts; label: string }[] = [
  { key: 'pending', label: 'Awaiting payment' },
  { key: 'confirmed', label: 'Paid' },
  { key: 'expired', label: 'Expired' },
  { key: 'cancelled', label: 'Cancelled' },
  { key: 'refunded', label: 'Refunded' },
]

/** Result of the last request, tagged with its event: the URL may change while a request is still in flight. */
interface Loaded {
  eventId: string
  sales: EventSales | null
  error: string | null
}

export default function EventSalesPage() {
  const { eventId = '' } = useParams()
  const [loaded, setLoaded] = useState<Loaded | null>(null)

  useEffect(() => {
    let stale = false
    api.adminEventSales(eventId)
      .then(sales => { if (!stale) setLoaded({ eventId, sales, error: null }) })
      .catch((e: unknown) => { if (!stale) setLoaded({ eventId, sales: null, error: salesErrorMessage(e) }) })
    return () => { stale = true }
  }, [eventId])

  // Never show the previous event's numbers while the next one loads.
  const current = loaded?.eventId === eventId ? loaded : null
  useDocumentTitle(current?.sales ? `Sales: ${current.sales.title}` : 'Sales')
  const backLink = <Link to="/admin/sales" className="back-link">← Sales overview</Link>

  if (!current?.sales) {
    return (
      <section>
        {backLink}
        {current?.error ? <p className="alert error" role="alert">{current.error}</p> : <p className="muted">Loading…</p>}
      </section>
    )
  }

  const { sales } = current
  const cancelled = sales.status === 'Cancelled'
  const badge = eventBadge(sales.status, sales.startsAt)
  const soldShare = formatShare(sales.soldSeats, sales.totalSeats)
  const availableShare = formatShare(sales.availableSeats, sales.totalSeats)
  const checkedInShare = formatShare(sales.checkedIn, sales.soldSeats)
  const reservationsTotal = Object.values(sales.reservations).reduce((sum, n) => sum + n, 0)

  return (
    <section>
      {backLink}
      <div className="page-header sales-header">
        <div>
          <h1>{sales.title}</h1>
          <p className="muted">{sales.venue} · {formatDate(sales.startsAt)}</p>
        </div>
        <span className={badge.className}>{badge.label}</span>
      </div>

      {cancelled && (
        <div className="card event-cancelled">
          <h2>Event cancelled</h2>
          {sales.cancellationReason && <p>Reason: {sales.cancellationReason}</p>}
          <p className="muted">Paid reservations are refunded to the buyers.</p>
        </div>
      )}

      <dl className="stat-grid">
        <StatTile wide label="Seats sold" value={`${sales.soldSeats} / ${sales.totalSeats}`}
          meter={{ value: sales.soldSeats, max: sales.totalSeats }} note={soldShare && `${soldShare} of the hall`} />
        <StatTile label="Revenue" value={formatMoney(sales.revenue)} note="paid, without refunds" />
        <StatTile label="Refunds" value={formatMoney(sales.refunded)} note="returned to buyers" />
        <StatTile label="Admitted" value={`${sales.checkedIn} / ${sales.soldSeats}`}
          meter={{ value: sales.checkedIn, max: sales.soldSeats }}
          note={checkedInShare ? `${checkedInShare} of sold tickets` : 'no tickets sold'} />
        <StatTile label="Reserved" value={sales.heldSeats} note="being paid for" />
        <StatTile label="Free seats" value={sales.availableSeats} note={availableShare && `${availableShare} of the hall`} />
        <StatTile label="Waitlist" value={sales.waitlistWaiting}
          note={`${pluralize(sales.waitlistWaiting, ['person', 'people'])} waiting for seats`} />
      </dl>

      <div className="sales-panels">
        <section className="card" aria-labelledby="daily-sales-title">
          <h2 id="daily-sales-title">Daily sales</h2>
          <p className="muted small">Paid seats by day of payment</p>
          {sales.salesByDay.length > 0
            ? <DailySalesChart days={sales.salesByDay} />
            : (
              <p className="muted">
                {cancelled ? 'No paid seats - after the cancellation the payments go back to the buyers.' : 'No seats sold yet.'}
              </p>
            )}
        </section>

        <section className="card" aria-labelledby="reservations-title">
          <h2 id="reservations-title">Reservations by status</h2>
          <p className="muted small">
            {reservationsTotal} {pluralize(reservationsTotal, ['reservation', 'reservations'])} in total
          </p>
          {reservationsTotal === 0
            ? <p className="muted">No reservations.</p>
            : (
              <ul className="breakdown" aria-labelledby="reservations-title">
                {RESERVATION_STATUSES.map(({ key, label }) => (
                  <li key={key}>
                    <span>{label}</span>
                    <span className="breakdown-value">
                      {sales.reservations[key]} <span className="muted small">{formatShare(sales.reservations[key], reservationsTotal)}</span>
                    </span>
                    <Meter value={sales.reservations[key]} max={reservationsTotal} />
                  </li>
                ))}
              </ul>
            )}
        </section>
      </div>
    </section>
  )
}

/** Key number with its label; the optional meter and note sit under the value. */
function StatTile({ label, value, note, meter, wide = false }: {
  label: string
  value: ReactNode
  note?: ReactNode
  meter?: { value: number; max: number }
  wide?: boolean
}) {
  return (
    <div className={`card stat-tile${wide ? ' wide' : ''}`}>
      <dt>{label}</dt>
      <dd className="stat-value">{value}</dd>
      {(meter || note) && (
        <dd className="stat-note">
          {meter && <Meter value={meter.value} max={meter.max} />}
          {note}
        </dd>
      )}
    </div>
  )
}
