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
  id: `e${n}`, title: `Concert ${n}`, venue: 'Hall', startsAt: '2030-06-01T18:00:00Z', totalSeats: 10, availableSeats: 5, minPrice: 50,
})

const pageOf = (page: number, totalPages: number): PagedResult<EventSummary> =>
  ({ items: [event(page)], page, pageSize: 20, totalCount: totalPages * 20, totalPages })

describe('EventsPage paging', () => {
  beforeEach(() => {
    vi.mocked(api.getEvents).mockImplementation(async (_search = '', page = 1) => pageOf(page, 3))
  })

  it('moves between pages and goes back to page 1 on a new search', async () => {
    const { user } = renderWithProviders(<EventsPage />)
    expect(await screen.findByText('Concert 1')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: '← Previous' })).toBeDisabled()

    await user.click(screen.getByRole('button', { name: 'Next →' }))
    expect(await screen.findByText('Concert 2')).toBeInTheDocument()
    expect(screen.getByText('Page 2 of 3')).toBeInTheDocument()

    await user.type(screen.getByLabelText('Search events'), 'rock')
    expect(await screen.findByText('Concert 1')).toBeInTheDocument()
    expect(api.getEvents).toHaveBeenLastCalledWith('rock', 1)
  })

  it('ignores a slow answer for an older search', async () => {
    let answerOld: (page: PagedResult<EventSummary>) => void = () => {}
    vi.mocked(api.getEvents).mockImplementation(async (search = '') => search === 'jaz'
      ? new Promise<PagedResult<EventSummary>>(resolve => { answerOld = resolve })
      : { items: [{ ...event(1), title: `Result for ${search || 'all'}` }], page: 1, pageSize: 20, totalCount: 1, totalPages: 1 })
    const { user } = renderWithProviders(<EventsPage />)
    expect(await screen.findByText('Result for all')).toBeInTheDocument()

    await user.type(screen.getByLabelText('Search events'), 'jaz')
    await vi.waitFor(() => expect(api.getEvents).toHaveBeenLastCalledWith('jaz', 1))
    await user.type(screen.getByLabelText('Search events'), 'z')
    expect(await screen.findByText('Result for jazz')).toBeInTheDocument()

    answerOld({ items: [{ ...event(1), title: 'Result for jaz' }], page: 1, pageSize: 20, totalCount: 1, totalPages: 1 })
    await new Promise(resolve => setTimeout(resolve, 50))
    expect(screen.getByText('Result for jazz')).toBeInTheDocument()
    expect(screen.queryByText('Result for jaz')).not.toBeInTheDocument()
  })

  it('hides the pager when everything fits on one page', async () => {
    vi.mocked(api.getEvents).mockResolvedValue(pageOf(1, 1))
    renderWithProviders(<EventsPage />)

    expect(await screen.findByText('Concert 1')).toBeInTheDocument()
    expect(screen.queryByRole('navigation', { name: 'Event pages' })).not.toBeInTheDocument()
  })
})
