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
})
