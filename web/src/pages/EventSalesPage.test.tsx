import { screen, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import type { EventSales } from '../api/types'
import { formatMoney } from '../format'
import { admin, renderWithProviders } from '../test/render'
import EventSalesPage from './EventSalesPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { adminEventSales: vi.fn() },
}))

// getByText and toHaveTextContent collapse whitespace (incl. the NBSP Intl puts before the amount), so do the same here.
const money = (value: number) => formatMoney(value).replace(/\s/g, ' ')

const report: EventSales = {
  eventId: 'e1',
  title: 'Koncert jesienny',
  venue: 'Hala Stulecia',
  startsAt: '2030-06-01T18:00:00Z',
  status: 'Scheduled',
  cancellationReason: null,
  totalSeats: 200,
  soldSeats: 120,
  heldSeats: 6,
  availableSeats: 74,
  revenue: 12000,
  refunded: 300,
  reservations: { pending: 2, confirmed: 40, expired: 5, cancelled: 2, refunded: 1 },
  checkedIn: 30,
  waitlistWaiting: 3,
  // Nothing was sold on 3 and 4 November.
  salesByDay: [
    { date: '2026-11-01', seats: 50, revenue: 5000 },
    { date: '2026-11-02', seats: 20, revenue: 2000 },
    { date: '2026-11-05', seats: 50, revenue: 5000 },
  ],
}

const renderPage = (route = '/admin/sales/e1') =>
  renderWithProviders(<EventSalesPage />, { route, path: '/admin/sales/:eventId', authUser: admin })

async function renderReport(sales: EventSales = report) {
  vi.mocked(api.adminEventSales).mockResolvedValue(structuredClone(sales))
  const view = renderPage()
  await screen.findByRole('heading', { level: 1, name: sales.title })
  return view
}

/** Queries scoped to the stat tile with this label. */
const tile = (label: string) => within(screen.getByText(label, { selector: 'dt' }).parentElement!)
const cellsOf = (row: HTMLElement) => [...row.querySelectorAll('th, td')].map(c => c.textContent?.replace(/\s/g, ' '))

describe('EventSalesPage', () => {
  beforeEach(() => { vi.mocked(api.adminEventSales).mockReset() })

  it('shows the key numbers as tiles', async () => {
    await renderReport()

    expect(api.adminEventSales).toHaveBeenCalledWith('e1')
    expect(screen.getByText('Scheduled')).toHaveClass('badge')
    expect(tile('Seats sold').getByText('120 / 200')).toBeInTheDocument()
    expect(tile('Seats sold').getByText('60% of the hall')).toBeInTheDocument()
    expect(tile('Revenue').getByText(money(12000))).toBeInTheDocument()
    expect(tile('Refunds').getByText(money(300))).toBeInTheDocument()
    expect(tile('Reserved').getByText('6')).toBeInTheDocument()
    expect(tile('Free seats').getByText('74')).toBeInTheDocument()
    expect(tile('Free seats').getByText('37% of the hall')).toBeInTheDocument()
    expect(tile('Admitted').getByText('30 / 120')).toBeInTheDocument()
    expect(tile('Admitted').getByText('25% of sold tickets')).toBeInTheDocument()
    expect(tile('Waitlist').getByText('3')).toBeInTheDocument()
    expect(tile('Waitlist').getByText('people waiting for seats')).toBeInTheDocument()
  })

  it('breaks the reservations down by status', async () => {
    await renderReport()

    const list = screen.getByRole('list', { name: 'Reservations by status' })
    expect(within(list).getAllByRole('listitem').map(li => li.textContent)).toEqual([
      'Awaiting payment2 4%',
      'Paid40 80%',
      'Expired5 10%',
      'Cancelled2 4%',
      'Refunded1 2%',
    ])
    expect(screen.getByText('50 reservations in total')).toBeInTheDocument()
  })

  it('draws one bar per sales day and offers the numbers as a table', async () => {
    const { user } = await renderReport()

    const chart = screen.getByRole('img', { name: /^Daily sales/ })
    expect(chart).toHaveAccessibleName(
      'Daily sales: 120 seats over 3 days, from 1 Nov 2026 to 5 Nov 2026. Best day: 1 Nov 2026 (50 seats).',
    )
    expect(chart.querySelectorAll('.chart-bar')).toHaveLength(report.salesByDay.length)
    // The two days without sales keep their place on the time axis.
    expect(chart.querySelectorAll('.day-chart-col')).toHaveLength(5)

    await user.click(screen.getByText('Show the data as a table'))
    const rows = within(screen.getByRole('table', { name: 'Daily sales' })).getAllByRole('row')
    expect(rows.map(cellsOf)).toEqual([
      ['Day', 'Seats', 'Revenue'],
      ['1 Nov 2026', '50', money(5000)],
      ['2 Nov 2026', '20', money(2000)],
      ['5 Nov 2026', '50', money(5000)],
      ['Total', '120', money(12000)],
    ])
  })

  it('shows an empty state instead of the chart when nothing was sold', async () => {
    await renderReport({ ...report, soldSeats: 0, availableSeats: 194, revenue: 0, checkedIn: 0, salesByDay: [] })

    expect(screen.getByText('No seats sold yet.')).toBeInTheDocument()
    expect(screen.queryByRole('img')).not.toBeInTheDocument()
    expect(screen.queryByText('Show the data as a table')).not.toBeInTheDocument()
    expect(tile('Admitted').getByText('no tickets sold')).toBeInTheDocument()
  })

  it('shows that the event was cancelled and why', async () => {
    await renderReport({
      ...report, status: 'Cancelled', cancellationReason: 'The artist is ill', revenue: 0, refunded: 12000, salesByDay: [],
    })

    expect(screen.getByRole('heading', { name: 'Event cancelled' })).toBeInTheDocument()
    expect(screen.getByText('Reason: The artist is ill')).toBeInTheDocument()
    expect(screen.getByText('Cancelled', { selector: '.badge' })).toHaveClass('badge', 'danger')
    expect(tile('Refunds').getByText(money(12000))).toBeInTheDocument()
    expect(screen.getByText(/after the cancellation the payments go back to the buyers/)).toBeInTheDocument()
  })

  it('tells the admin when the event does not exist', async () => {
    vi.mocked(api.adminEventSales).mockRejectedValue(new ApiError(404, { title: 'Not Found' }))
    renderPage('/admin/sales/missing')

    expect(await screen.findByText('Event not found.')).toHaveClass('alert', 'error')
    expect(api.adminEventSales).toHaveBeenCalledWith('missing')
    expect(screen.getByRole('link', { name: '← Sales overview' })).toHaveAttribute('href', '/admin/sales')
  })
})
