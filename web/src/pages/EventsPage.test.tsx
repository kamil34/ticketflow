import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api } from '../api/client'
import type { EventSummary, PagedResult } from '../api/types'
import { renderWithProviders } from '../test/render'
import EventsPage from './EventsPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { getEvents: vi.fn() },
}))

const event = (n: number): EventSummary => ({
  id: `e${n}`, title: `Koncert ${n}`, venue: 'Hala', startsAt: '2030-06-01T18:00:00Z', totalSeats: 10, availableSeats: 5, minPrice: 50,
})

const pageOf = (page: number, totalPages: number): PagedResult<EventSummary> =>
  ({ items: [event(page)], page, pageSize: 20, totalCount: totalPages * 20, totalPages })

describe('EventsPage paging', () => {
  beforeEach(() => {
    vi.mocked(api.getEvents).mockImplementation(async (_search = '', page = 1) => pageOf(page, 3))
  })

  it('moves between pages and goes back to page 1 on a new search', async () => {
    const { user } = renderWithProviders(<EventsPage />)
    expect(await screen.findByText('Koncert 1')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: '← Poprzednia' })).toBeDisabled()

    await user.click(screen.getByRole('button', { name: 'Następna →' }))
    expect(await screen.findByText('Koncert 2')).toBeInTheDocument()
    expect(screen.getByText('Strona 2 z 3')).toBeInTheDocument()

    await user.type(screen.getByLabelText('Szukaj wydarzeń'), 'rock')
    expect(await screen.findByText('Koncert 1')).toBeInTheDocument()
    expect(api.getEvents).toHaveBeenLastCalledWith('rock', 1)
  })

  it('hides the pager when everything fits on one page', async () => {
    vi.mocked(api.getEvents).mockResolvedValue(pageOf(1, 1))
    renderWithProviders(<EventsPage />)

    expect(await screen.findByText('Koncert 1')).toBeInTheDocument()
    expect(screen.queryByRole('navigation', { name: 'Strony wydarzeń' })).not.toBeInTheDocument()
  })
})
