import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { WaitlistEntry } from '../api/types'
import WaitlistPanel from './WaitlistPanel'

const api = vi.hoisted(() => ({
  myWaitlistEntry: vi.fn(),
  joinWaitlist: vi.fn(),
  leaveWaitlist: vi.fn(),
}))
vi.mock('../api/client', () => ({ api }))

const entry = (overrides: Partial<WaitlistEntry> = {}): WaitlistEntry => ({
  id: 'w1',
  eventId: 'e1',
  status: 'Waiting',
  requestedSeats: 2,
  joinedAt: '2026-11-09T10:00:00Z',
  position: 3,
  waitingCount: 5,
  offeredReservationId: null,
  offerExpiresAt: null,
  ...overrides,
})

const renderPanel = (props: Partial<Parameters<typeof WaitlistPanel>[0]> = {}) =>
  render(
    <MemoryRouter>
      <WaitlistPanel eventId="e1" soldOut loggedIn {...props} />
    </MemoryRouter>,
  )

describe('WaitlistPanel', () => {
  beforeEach(() => vi.resetAllMocks())

  it('renders nothing when seats are available and the user is not waiting', async () => {
    api.myWaitlistEntry.mockResolvedValue(null)

    const { container } = renderPanel({ soldOut: false })

    await vi.waitFor(() => expect(api.myWaitlistEntry).toHaveBeenCalled())
    expect(container).toBeEmptyDOMElement()
  })

  it('asks anonymous users to log in without calling the API', () => {
    renderPanel({ loggedIn: false })

    expect(screen.getByRole('link', { name: 'Zaloguj się' })).toBeTruthy()
    expect(api.myWaitlistEntry).not.toHaveBeenCalled()
  })

  it('joins with the selected seat count and then shows the position', async () => {
    api.myWaitlistEntry.mockResolvedValueOnce(null).mockResolvedValue(entry({ requestedSeats: 3, position: 1, waitingCount: 1 }))
    api.joinWaitlist.mockResolvedValue(entry())
    const user = userEvent.setup()
    renderPanel()

    await user.selectOptions(await screen.findByLabelText(/Liczba miejsc/), '3')
    await user.click(screen.getByRole('button', { name: 'Dołącz do listy oczekujących' }))

    expect(api.joinWaitlist).toHaveBeenCalledWith('e1', 3)
    expect(await screen.findByText('pozycja 1')).toBeTruthy()
    expect(screen.getByText(/czekasz na 3 miejsca/)).toBeTruthy()
  })

  it('lets a waiting user leave the list', async () => {
    api.myWaitlistEntry.mockResolvedValueOnce(entry()).mockResolvedValue(null)
    api.leaveWaitlist.mockResolvedValue(undefined)
    const user = userEvent.setup()
    renderPanel()

    expect(await screen.findByText('pozycja 3')).toBeTruthy()
    await user.click(screen.getByRole('button', { name: 'Opuść listę' }))

    expect(api.leaveWaitlist).toHaveBeenCalledWith('e1')
    expect(await screen.findByRole('button', { name: 'Dołącz do listy oczekujących' })).toBeTruthy()
  })

  it('keeps showing the entry after seats became available', async () => {
    api.myWaitlistEntry.mockResolvedValue(entry({ position: 1 }))

    renderPanel({ soldOut: false })

    expect(await screen.findByText('pozycja 1')).toBeTruthy()
  })

  it('points to the reservation when seats were offered', async () => {
    api.myWaitlistEntry.mockResolvedValue(entry({
      status: 'Offered', position: null, offeredReservationId: 'r1', offerExpiresAt: '2026-11-09T10:05:00Z',
    }))

    renderPanel()

    expect(await screen.findByText('Mamy dla Ciebie 2 miejsca!')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Przejdź do rezerwacji' }).getAttribute('href')).toBe('/reservations')
    expect(screen.queryByRole('button', { name: 'Opuść listę' })).toBeNull()
  })

  it('shows API errors', async () => {
    api.myWaitlistEntry.mockResolvedValue(null)
    api.joinWaitlist.mockRejectedValue(new Error('Seats are still available for this event - reserve them directly.'))
    const user = userEvent.setup()
    renderPanel()

    await user.click(await screen.findByRole('button', { name: 'Dołącz do listy oczekujących' }))

    expect(await screen.findByText(/reserve them directly/)).toBeTruthy()
  })

  it('keeps focus on the panel when joining swaps the button and announces the position', async () => {
    api.myWaitlistEntry.mockResolvedValueOnce(null).mockResolvedValue(entry({ position: 2 }))
    api.joinWaitlist.mockResolvedValue(entry())
    const user = userEvent.setup()
    renderPanel()

    await user.click(await screen.findByRole('button', { name: 'Dołącz do listy oczekujących' }))

    expect(await screen.findByRole('button', { name: 'Opuść listę' })).toHaveFocus()
    expect(screen.getByRole('status')).toHaveTextContent('Jesteś na liście: pozycja 2')
    expect(screen.getByRole('region', { name: 'Lista oczekujących' })).toBeInTheDocument()
  })
})

