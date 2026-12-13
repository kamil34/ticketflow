import type { ReactNode } from 'react'
import type { Ticket } from '../api/types'
import { formatDate, formatMoney } from '../format'
import CalendarButton from './CalendarButton'
import QrCode from './QrCode'

/** The ticket fields the card shows - shared by reservation tickets and the "my tickets" list. */
export type TicketStub = Pick<Ticket, 'code' | 'seatLabel' | 'price' | 'checkedInAt' | 'qrToken'> &
  Partial<Pick<Ticket, 'transferredAt'>>

interface Props {
  ticket: TicketStub
  eventTitle: string
  eventStartsAt: string
  venue?: string
  /** Display name of the person who passed the ticket on to the user. */
  receivedFrom?: string | null
  /** The event was called off - the ticket is void, so no QR code. */
  eventCancelled?: boolean
  /** Extra controls under the ticket details (e.g. passing the ticket on). */
  children?: ReactNode
  /** Id of the ticket, for "add to calendar" (shown on valid, unused tickets). */
  ticketId?: string
}

/** Printable-looking ticket stub with the QR code shown at the venue gate. */
export default function TicketCard({ ticket, eventTitle, eventStartsAt, venue, receivedFrom, eventCancelled = false, children, ticketId }: Props) {
  const used = ticket.checkedInAt !== null
  const transferred = !!ticket.transferredAt
  // A passed-on ticket has no token any more, and one for a cancelled event must not be scanned.
  const showQr = !transferred && !eventCancelled && ticket.qrToken !== ''
  const inactive = used || transferred || eventCancelled

  return (
    <li className={`ticket-card${inactive ? ' used' : ''}`}>
      <div className="ticket-info">
        <span className="ticket-kicker">Bilet wstępu</span>
        <strong className="ticket-title">{eventTitle}</strong>
        <span className="muted small">{formatDate(eventStartsAt)}{venue && ` · ${venue}`}</span>
        {receivedFrom && <span className="small">Od: {receivedFrom}</span>}
        <dl className="ticket-meta">
          <div><dt>Miejsce</dt><dd>{ticket.seatLabel}</dd></div>
          <div><dt>Cena</dt><dd>{formatMoney(ticket.price)}</dd></div>
          <div><dt>Kod</dt><dd><code>{ticket.code}</code></dd></div>
        </dl>
        {used && <span className="ticket-stamp">Wykorzystany {formatDate(ticket.checkedInAt!)}</span>}
        {transferred && <span className="ticket-stamp">Przekazany {formatDate(ticket.transferredAt!)}</span>}
        {eventCancelled && <span className="ticket-stamp cancelled">Wydarzenie odwołane</span>}
        {showQr && (
          <details className="ticket-token">
            <summary>Kod tekstowy (gdy skaner nie działa)</summary>
            <code>{ticket.qrToken}</code>
          </details>
        )}
        {ticketId && showQr && !used && <CalendarButton ticketId={ticketId} seatLabel={ticket.seatLabel} />}
        {children}
      </div>
      {showQr && (
        <div className="ticket-qr">
          <QrCode value={ticket.qrToken} label={`Kod QR biletu ${ticket.seatLabel}`} />
        </div>
      )}
    </li>
  )
}
