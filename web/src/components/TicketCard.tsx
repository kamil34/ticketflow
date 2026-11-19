import type { Ticket } from '../api/types'
import { formatDate, formatMoney } from '../format'
import QrCode from './QrCode'

interface Props {
  ticket: Ticket
  eventTitle: string
  eventStartsAt: string
}

/** Printable-looking ticket stub with the QR code shown at the venue gate. */
export default function TicketCard({ ticket, eventTitle, eventStartsAt }: Props) {
  const used = ticket.checkedInAt !== null

  return (
    <li className={`ticket-card${used ? ' used' : ''}`}>
      <div className="ticket-info">
        <span className="ticket-kicker">Bilet wstępu</span>
        <strong className="ticket-title">{eventTitle}</strong>
        <span className="muted small">{formatDate(eventStartsAt)}</span>
        <dl className="ticket-meta">
          <div><dt>Miejsce</dt><dd>{ticket.seatLabel}</dd></div>
          <div><dt>Cena</dt><dd>{formatMoney(ticket.price)}</dd></div>
          <div><dt>Kod</dt><dd><code>{ticket.code}</code></dd></div>
        </dl>
        {used && <span className="ticket-stamp">Wykorzystany {formatDate(ticket.checkedInAt!)}</span>}
        <details className="ticket-token">
          <summary>Kod tekstowy (gdy skaner nie działa)</summary>
          <code>{ticket.qrToken}</code>
        </details>
      </div>
      <div className="ticket-qr">
        <QrCode value={ticket.qrToken} label={`Kod QR biletu ${ticket.seatLabel}`} />
      </div>
    </li>
  )
}
