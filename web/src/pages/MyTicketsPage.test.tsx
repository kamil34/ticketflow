import { screen, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api } from '../api/client'
import type { MyTicket } from '../api/types'
import { customer, renderWithProviders } from '../test/render'
import MyTicketsPage from './MyTicketsPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { myTickets: vi.fn(), transferTicket: vi.fn() },
}))

const base: MyTicket = {
  ticketId: 't1', eventId: 'e1', eventTitle: 'Concert', venue: 'Hala Stulecia', startsAt: '2030-06-01T18:00:00Z',
  eventStatus: 'Scheduled', code: 'ABCDEFGH2345', seatLabel: 'A10', price: 100, checkedInAt: null,
  qrToken: 'token-1', receivedFrom: null,
}

describe('MyTicketsPage', () => {
  beforeEach(() => {
    vi.mocked(api.myTickets).mockReset()
    vi.mocked(api.transferTicket).mockReset()
  })

  it('lists active tickets grouped by event, with who passed them on', async () => {
    vi.mocked(api.myTickets).mockResolvedValue([
      { ...base, ticketId: 't3', eventId: 'e2', eventTitle: 'Theatre', venue: 'Small stage', startsAt: '2030-07-01T18:00:00Z', seatLabel: 'B1', qrToken: 'token-3' },
      { ...base, receivedFrom: 'Anna Nowak' },
    ])
    renderWithProviders(<MyTicketsPage />, { authUser: customer })

    const headings = await screen.findAllByRole('heading', { level: 2 })
    expect(headings.map(h => h.textContent)).toEqual(['Concert', 'Theatre'])
    expect(screen.getAllByText('From: Anna Nowak')).toHaveLength(1)
    expect(screen.getByRole('img', { name: 'QR code of ticket A10' })).toBeInTheDocument()
    expect(screen.getByRole('img', { name: 'QR code of ticket B1' })).toBeInTheDocument()
  })

  it('marks tickets of a cancelled event and hides their QR codes', async () => {
    vi.mocked(api.myTickets).mockResolvedValue([{ ...base, eventStatus: 'Cancelled' }])
    renderWithProviders(<MyTicketsPage />, { authUser: customer })

    const group = (await screen.findByRole('heading', { level: 2, name: 'Concert' })).closest('article')!
    expect(within(group).getByText('Cancelled')).toBeInTheDocument()
    expect(within(group).getByText(/these tickets are no longer valid/)).toBeInTheDocument()
    expect(screen.queryByRole('img', { name: /QR code/ })).not.toBeInTheDocument()
  })

  it('shows an empty state', async () => {
    vi.mocked(api.myTickets).mockResolvedValue([])
    renderWithProviders(<MyTicketsPage />, { authUser: customer })

    expect(await screen.findByText(/You don’t have any active tickets/)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Browse events' })).toHaveAttribute('href', '/')
  })

  it('shows the error when loading fails', async () => {
    vi.mocked(api.myTickets).mockRejectedValue(new Error('Server not responding'))
    renderWithProviders(<MyTicketsPage />, { authUser: customer })

    expect(await screen.findByText('Server not responding')).toBeInTheDocument()
  })

  it('passes a received ticket on and reloads the list', async () => {
    vi.mocked(api.myTickets).mockResolvedValueOnce([{ ...base, receivedFrom: 'Anna Nowak' }]).mockResolvedValueOnce([])
    vi.mocked(api.transferTicket).mockResolvedValue(undefined)
    const { user } = renderWithProviders(<MyTicketsPage />, { authUser: customer })

    await user.click(await screen.findByRole('button', { name: 'Pass on ticket A10' }))
    await user.type(screen.getByLabelText('Recipient’s e-mail'), 'jan@example.com')
    await user.click(screen.getByRole('button', { name: 'Pass on ticket' }))

    expect(api.transferTicket).toHaveBeenCalledWith('t1', 'jan@example.com')
    expect(await screen.findByText(/You don’t have any active tickets/)).toBeInTheDocument()
    expect(api.myTickets).toHaveBeenCalledTimes(2)
  })

  it('offers no transfer for used tickets or cancelled events', async () => {
    vi.mocked(api.myTickets).mockResolvedValue([
      { ...base, checkedInAt: '2030-06-01T17:30:00Z' },
      { ...base, ticketId: 't2', eventId: 'e2', eventTitle: 'Theatre', eventStatus: 'Cancelled', seatLabel: 'B1' },
    ])
    renderWithProviders(<MyTicketsPage />, { authUser: customer })

    expect(await screen.findByText(/^Used /)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Pass on/ })).not.toBeInTheDocument()
  })
})
