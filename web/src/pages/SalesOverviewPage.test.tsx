import { screen, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import type { SalesOverviewItem } from '../api/types'
import { formatMoney } from '../format'
import { admin, renderWithProviders } from '../test/render'
import SalesOverviewPage from './SalesOverviewPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { adminSales: vi.fn() },
}))

// toHaveTextContent collapses whitespace in the element (incl. the NBSP Intl puts before "zł"), so do the same here.
const money = (value: number) => formatMoney(value).replace(/\s/g, ' ')

const item = (overrides: Partial<SalesOverviewItem> = {}): SalesOverviewItem => ({
  eventId: 'e1', title: 'Koncert jesienny', venue: 'Hala Stulecia', startsAt: '2030-06-01T18:00:00Z', status: 'Scheduled',
  totalSeats: 200, soldSeats: 120, revenue: 12345, checkedIn: 0, ...overrides,
})

const renderPage = () => renderWithProviders(<SalesOverviewPage />, { route: '/admin/sales', authUser: admin })

/** The list row of an event, found by its title link. */
const rowOf = async (title: string) => (await screen.findByRole('link', { name: title })).closest('li') as HTMLElement
/** The value shown under a label in a row. */
const stat = (row: HTMLElement, label: string) => within(row).getByText(label, { selector: 'dt' }).nextElementSibling

describe('SalesOverviewPage', () => {
  beforeEach(() => { vi.mocked(api.adminSales).mockReset() })

  it('lists sold seats, revenue and check-ins of every event', async () => {
    vi.mocked(api.adminSales).mockResolvedValue([
      item(),
      item({ eventId: 'e2', title: 'Jazz nocą', startsAt: '2026-11-01T19:00:00Z', totalSeats: 50, soldSeats: 50, revenue: 5000, checkedIn: 41 }),
    ])
    renderPage()

    const upcoming = await rowOf('Koncert jesienny')
    expect(stat(upcoming, 'Sprzedane')).toHaveTextContent('120 / 200 60%')
    expect(stat(upcoming, 'Przychód')).toHaveTextContent(money(12345))
    expect(stat(upcoming, 'Wejścia')).toHaveTextContent(/^0$/)
    expect(upcoming).toHaveTextContent('Zaplanowane')

    const past = await rowOf('Jazz nocą')
    expect(stat(past, 'Sprzedane')).toHaveTextContent('50 / 50 100%')
    expect(stat(past, 'Przychód')).toHaveTextContent(money(5000))
    expect(stat(past, 'Wejścia')).toHaveTextContent(/^41$/)
    expect(past).toHaveTextContent('Odbyło się')
  })

  it('links every event to its sales report', async () => {
    vi.mocked(api.adminSales).mockResolvedValue([item()])
    const { user } = renderPage()

    const link = await screen.findByRole('link', { name: 'Koncert jesienny' })
    expect(link).toHaveAttribute('href', '/admin/sales/e1')

    await user.click(link)
    expect(screen.getByTestId('location')).toHaveTextContent('/admin/sales/e1')
  })

  it('marks cancelled events, whose payments were refunded', async () => {
    vi.mocked(api.adminSales).mockResolvedValue([item({ status: 'Cancelled', revenue: 0 })])
    renderPage()

    const row = await rowOf('Koncert jesienny')
    expect(row).toHaveClass('cancelled')
    expect(within(row).getByText('Odwołane')).toHaveClass('badge', 'danger')
    expect(stat(row, 'Przychód')).toHaveTextContent(`${money(0)} po zwrotach`)
  })

  it('says when there is nothing to show', async () => {
    vi.mocked(api.adminSales).mockResolvedValue([])
    renderPage()

    expect(await screen.findByText('Brak nadchodzących wydarzeń i wydarzeń z ostatnich 30 dni.')).toBeInTheDocument()
    expect(screen.queryByRole('list')).not.toBeInTheDocument()
  })

  it('shows API errors', async () => {
    vi.mocked(api.adminSales).mockRejectedValue(new ApiError(403, { title: 'Forbidden' }))
    renderPage()

    expect(await screen.findByText('Raporty sprzedaży są dostępne tylko dla administratorów.')).toHaveClass('alert', 'error')
    expect(screen.queryByText('Ładowanie…')).not.toBeInTheDocument()
  })
})
