import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'
import { api } from './api/client'
import { admin, customer, renderWithProviders } from './test/render'

vi.mock('./api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('./api/client')>()),
  api: { getEvents: vi.fn() },
}))

describe('admin route guard', () => {
  beforeEach(() => {
    vi.mocked(api.getEvents).mockResolvedValue({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 })
  })

  it('shows the admin link and page to admins', () => {
    renderWithProviders(<App />, { route: '/admin/events/new', path: '*', authUser: admin })
    expect(screen.getByRole('link', { name: 'Nowe wydarzenie' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Nowe wydarzenie' })).toBeInTheDocument()
  })

  it('hides the admin page from customers and anonymous users', () => {
    const { unmount } = renderWithProviders(<App />, { route: '/admin/events/new', path: '*', authUser: customer })
    expect(screen.queryByRole('link', { name: 'Nowe wydarzenie' })).not.toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent(/^\/$/)
    unmount()

    renderWithProviders(<App />, { route: '/admin/events/new', path: '*' })
    expect(screen.getByTestId('location')).toHaveTextContent('/login')
  })
})
