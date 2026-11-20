import { act, screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api } from '../api/client'
import type { EventSeatMap, Seat } from '../api/types'
import { formatMoney } from '../format'
import { useEventsHub } from '../realtime/useEventsHub'
import { customer, renderWithProviders } from '../test/render'
import EventPage from './EventPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { getSeatMap: vi.fn(), reserve: vi.fn(), myWaitlistEntry: vi.fn() },
}))
vi.mock('../realtime/useEventsHub', () => ({ useEventsHub: vi.fn() }))

// toHaveTextContent collapses whitespace in the element (incl. the NBSP Intl puts before "zł"), so do the same here.
const money = (value: number) => formatMoney(value).replace(/\s/g, ' ')

const seat = (number: number, status: Seat['status'] = 'Available'): Seat =>
  ({ id: `a${number}`, row: 'A', number, price: 100 + number, status })

const seatMap: EventSeatMap = {
  id: 'e1',
  title: 'Koncert testowy',
  venue: 'Hala Stulecia',
  startsAt: '2030-06-01T18:00:00Z',
  seats: [...Array.from({ length: 8 }, (_, i) => seat(i + 1)), seat(9, 'Held')],
}

/** The latest handlers EventPage passed to the (mocked) SignalR hook. */
const hub = () => vi.mocked(useEventsHub).mock.calls.at(-1)![0]

async function renderEventPage(authUser = customer) {
  const view = renderWithProviders(<EventPage />, { route: '/events/e1', path: '/events/:eventId', authUser })
  await screen.findByRole('heading', { name: 'Koncert testowy' })
  return view
}

const seatButton = (number: number) => screen.getByRole('gridcell', { name: String(number) })
const summary = () => screen.getByText(/Maks\. 6 miejsc/).closest('.summary') as HTMLElement

describe('EventPage seat selection', () => {
  beforeEach(() => {
    vi.mocked(api.getSeatMap).mockResolvedValue(structuredClone(seatMap))
    vi.mocked(api.reserve).mockReset()
    vi.mocked(api.myWaitlistEntry).mockResolvedValue(null)
  })

  it('updates the selected seats and the total price', async () => {
    const { user } = await renderEventPage()
    expect(api.getSeatMap).toHaveBeenCalledWith('e1')
    expect(summary()).toHaveTextContent('Wybierz miejsca')
    expect(screen.getByRole('button', { name: 'Zarezerwuj' })).toBeDisabled()

    await user.click(seatButton(1))
    await user.click(seatButton(3))

    expect(seatButton(1)).toHaveAttribute('aria-pressed', 'true')
    expect(summary()).toHaveTextContent('A1, A3')
    expect(summary()).toHaveTextContent(money(101 + 103))

    await user.click(seatButton(1)) // toggle off
    expect(summary()).toHaveTextContent('A3')
    expect(summary()).toHaveTextContent(money(103))
  })

  it('does not allow selecting more than 6 seats or a held seat', async () => {
    const { user } = await renderEventPage()

    for (const n of [1, 2, 3, 4, 5, 6, 7]) await user.click(seatButton(n))

    expect(seatButton(7)).toHaveAttribute('aria-pressed', 'false')
    expect(summary()).toHaveTextContent('A1, A2, A3, A4, A5, A6')
    expect(seatButton(9)).toBeDisabled()
  })

  it('marks seats held by someone else and drops them from the selection', async () => {
    const { user } = await renderEventPage()
    await user.click(seatButton(1))
    await user.click(seatButton(2))

    act(() => hub().onSeatsChanged?.({ eventId: 'e1', seatIds: ['a1'], status: 'Held' }))

    expect(seatButton(1)).toBeDisabled()
    expect(seatButton(1)).toHaveClass('held')
    expect(summary()).toHaveTextContent('A2')
    expect(summary()).not.toHaveTextContent('A1')
    expect(summary()).toHaveTextContent(money(102))
  })

  it('reserves the selected seats and goes to the reservations page', async () => {
    vi.mocked(api.reserve).mockResolvedValue({} as Awaited<ReturnType<typeof api.reserve>>)
    const { user } = await renderEventPage()
    await user.click(seatButton(4))
    await user.click(seatButton(5))

    await user.click(screen.getByRole('button', { name: 'Zarezerwuj' }))

    expect(api.reserve).toHaveBeenCalledWith('e1', ['a4', 'a5'])
    expect(screen.getByTestId('location')).toHaveTextContent('/reservations')
  })

  it('offers the waitlist only when the event is sold out', async () => {
    await renderEventPage()
    expect(screen.queryByRole('region', { name: 'Lista oczekujących' })).not.toBeInTheDocument()

    act(() => hub().onSeatsChanged?.({ eventId: 'e1', seatIds: seatMap.seats.map(s => s.id), status: 'Sold' }))

    expect(await screen.findByRole('button', { name: 'Dołącz do listy oczekujących' })).toBeInTheDocument()
  })

  it('shows a banner when a waitlist offer arrives live', async () => {
    await renderEventPage()

    act(() => hub().onWaitlistOffer?.({ eventId: 'e1', reservationId: 'r1', seatCount: 2, expiresAt: '2030-06-01T17:00:00Z' }))

    expect(screen.getByText(/Zwolniły się miejsca z listy oczekujących \(2\)/)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Zapłać teraz' })).toHaveAttribute('href', '/reservations')
  })
})
