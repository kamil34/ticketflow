import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { eventBadge, salesErrorMessage } from '../admin/sales'
import { api } from '../api/client'
import type { SalesOverviewItem } from '../api/types'
import Meter from '../components/Meter'
import { formatDate, formatMoney, formatShare } from '../format'
import { useDocumentTitle } from '../useDocumentTitle'

export default function SalesOverviewPage() {
  const [items, setItems] = useState<SalesOverviewItem[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  useDocumentTitle('Sales')

  useEffect(() => {
    api.adminSales().then(setItems).catch((e: unknown) => setError(salesErrorMessage(e)))
  }, [])

  return (
    <section>
      <h1>Sales</h1>
      <p className="muted">Upcoming events and those from the last 30 days. Choose an event to see the details.</p>
      {error && <p className="alert error" role="alert">{error}</p>}
      {!items && !error && <p className="muted">Loading…</p>}
      {items?.length === 0 && <p className="muted">No upcoming events and none from the last 30 days.</p>}
      {items && items.length > 0 && (
        <ul className="sales-list">
          {items.map(item => <SalesRow key={item.eventId} item={item} />)}
        </ul>
      )}
    </section>
  )
}

function SalesRow({ item }: { item: SalesOverviewItem }) {
  const badge = eventBadge(item.status, item.startsAt)
  const cancelled = item.status === 'Cancelled'

  return (
    <li className={`card sales-row${cancelled ? ' cancelled' : ''}`}>
      <div className="sales-row-head">
        <div>
          <h2><Link to={`/admin/sales/${item.eventId}`}>{item.title}</Link></h2>
          <p className="muted small">{item.venue} · {formatDate(item.startsAt)}</p>
        </div>
        <span className={badge.className}>{badge.label}</span>
      </div>
      <dl className="sales-stats">
        <div>
          <dt>Sold</dt>
          <dd>
            {item.soldSeats} / {item.totalSeats} <span className="muted small">{formatShare(item.soldSeats, item.totalSeats)}</span>
            <Meter value={item.soldSeats} max={item.totalSeats} />
          </dd>
        </div>
        <div>
          <dt>Revenue</dt>
          {/* A cancelled event keeps its seats sold, but every payment goes back to the buyer. */}
          <dd>{formatMoney(item.revenue)}{cancelled && <span className="muted small"> after refunds</span>}</dd>
        </div>
        <div>
          <dt>Admitted</dt>
          <dd>{item.checkedIn}</dd>
        </div>
      </dl>
    </li>
  )
}
