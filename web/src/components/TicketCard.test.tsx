import { render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Ticket } from '../api/types'
import TicketCard from './TicketCard'

const ticket: Ticket = {
  id: 't1',
  code: 'ABCDEFGH2345',
  seatLabel: 'A3',
  price: 120,
  issuedAt: '2026-11-01T10:00:00Z',
  checkedInAt: null,
  qrToken: 'AZmT2X8h3x5vT0n4b8sH1QGaJ5Y5vQ7kM2wq1n3c9Kx0.Qk7v0xZr8mA1nX3c5bT9eA',
  transferredAt: null,
}

describe('TicketCard', () => {
  it('renders a scannable QR code and the text fallback of the token', () => {
    render(<TicketCard ticket={ticket} eventTitle="Koncert" eventStartsAt="2026-11-20T19:00:00Z" />)

    const qr = screen.getByRole('img', { name: 'Kod QR biletu A3' })
    expect(qr.querySelector('path')?.getAttribute('d')).toMatch(/^M\d+ \d+h1v1h-1z/)
    expect(screen.getByText(ticket.qrToken)).toBeInTheDocument()
    expect(screen.queryByText(/Wykorzystany/)).not.toBeInTheDocument()
  })

  it('marks a ticket that was already used at the gate', () => {
    render(<TicketCard ticket={{ ...ticket, checkedInAt: '2026-11-20T18:30:00Z' }} eventTitle="Koncert" eventStartsAt="2026-11-20T19:00:00Z" />)

    expect(screen.getByText(/Wykorzystany/)).toBeInTheDocument()
  })

  it('shows a passed-on ticket without the QR code', () => {
    render(<TicketCard ticket={{ ...ticket, qrToken: '', transferredAt: '2026-11-10T12:00:00Z' }} eventTitle="Koncert" eventStartsAt="2026-11-20T19:00:00Z" />)

    expect(screen.getByText(/^Przekazany /)).toBeInTheDocument()
    expect(screen.queryByRole('img', { name: /Kod QR/ })).not.toBeInTheDocument()
    expect(screen.queryByText(/Kod tekstowy/)).not.toBeInTheDocument()
  })

  it('hides the QR code of a ticket for a cancelled event and shows who passed the ticket on', () => {
    render(<TicketCard ticket={ticket} eventTitle="Koncert" eventStartsAt="2026-11-20T19:00:00Z" receivedFrom="Anna" eventCancelled />)

    expect(screen.getByText('Wydarzenie odwołane')).toBeInTheDocument()
    expect(screen.getByText('Od: Anna')).toBeInTheDocument()
    expect(screen.queryByRole('img', { name: /Kod QR/ })).not.toBeInTheDocument()
  })

  it('offers "add to calendar" on a valid, unused ticket only', () => {
    const { rerender } = render(<TicketCard ticketId="t1" ticket={ticket} eventTitle="Koncert" eventStartsAt="2026-11-20T19:00:00Z" />)
    expect(screen.getByRole('button', { name: 'Dodaj do kalendarza: bilet A3' })).toBeInTheDocument()

    rerender(<TicketCard ticketId="t1" ticket={{ ...ticket, checkedInAt: '2026-11-20T18:00:00Z' }} eventTitle="Koncert" eventStartsAt="2026-11-20T19:00:00Z" />)
    expect(screen.queryByRole('button', { name: /Dodaj do kalendarza/ })).not.toBeInTheDocument()

    rerender(<TicketCard ticketId="t1" ticket={{ ...ticket, transferredAt: '2026-11-19T10:00:00Z', qrToken: '' }} eventTitle="Koncert" eventStartsAt="2026-11-20T19:00:00Z" />)
    expect(screen.queryByRole('button', { name: /Dodaj do kalendarza/ })).not.toBeInTheDocument()
  })
})
