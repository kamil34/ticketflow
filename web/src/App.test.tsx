import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'
import { api } from './api/client'
import { admin, customer, renderWithProviders } from './test/render'

vi.mock('./api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('./api/client')>()),
  api: { getEvents: vi.fn(), adminSales: vi.fn(), myTickets: vi.fn() },
}))

describe('admin route guard', () => {
  beforeEach(() => {
    vi.mocked(api.getEvents).mockResolvedValue({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 })
    vi.mocked(api.adminSales).mockReset().mockResolvedValue([])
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

  it('shows the sales link and report to admins only', async () => {
    const { unmount } = renderWithProviders(<App />, { route: '/admin/sales', path: '*', authUser: admin })
    expect(screen.getByRole('link', { name: 'Sprzedaż' })).toHaveAttribute('href', '/admin/sales')
    expect(screen.getByRole('heading', { level: 1, name: 'Sprzedaż' })).toBeInTheDocument()
    expect(await screen.findByText(/^Brak nadchodzących wydarzeń/)).toBeInTheDocument()
    unmount()

    for (const route of ['/admin/sales', '/admin/sales/e1']) {
      const view = renderWithProviders(<App />, { route, path: '*', authUser: customer })
      expect(screen.queryByRole('link', { name: 'Sprzedaż' })).not.toBeInTheDocument()
      expect(screen.getByTestId('location')).toHaveTextContent(/^\/$/)
      view.unmount()
    }
    expect(api.adminSales).toHaveBeenCalledOnce()
  })
})

describe('password reset routes', () => {
  it('are public', () => {
    const { unmount } = renderWithProviders(<App />, { route: '/forgot-password', path: '*' })
    expect(screen.getByRole('heading', { name: 'Nie pamiętasz hasła?' })).toBeInTheDocument()
    unmount()

    renderWithProviders(<App />, { route: '/reset-password?token=t', path: '*' })
    expect(screen.getByRole('heading', { name: 'Zmiana hasła' })).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('/reset-password')
  })
})

describe('account page', () => {
  beforeEach(() => {
    vi.mocked(api.getEvents).mockResolvedValue({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 })
  })

  it('is linked from the nav and shown to signed-in users', () => {
    renderWithProviders(<App />, { route: '/account', path: '*', authUser: customer })
    expect(screen.getByRole('link', { name: 'Moje konto' })).toHaveAttribute('href', '/account')
    expect(screen.getByRole('heading', { level: 1, name: 'Moje konto' })).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('/account')
  })

  it('hides the link from anonymous users and sends them to the login page', () => {
    const { unmount } = renderWithProviders(<App />, { route: '/', path: '*' })
    expect(screen.queryByRole('link', { name: 'Moje konto' })).not.toBeInTheDocument()
    unmount()

    renderWithProviders(<App />, { route: '/account', path: '*' })
    expect(screen.getByTestId('location')).toHaveTextContent('/login')
  })
})

describe('my tickets page', () => {
  beforeEach(() => {
    vi.mocked(api.getEvents).mockResolvedValue({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 })
    vi.mocked(api.myTickets).mockResolvedValue([])
  })

  it('is linked from the nav and shown to signed-in users', async () => {
    renderWithProviders(<App />, { route: '/tickets', path: '*', authUser: customer })
    expect(screen.getByRole('link', { name: 'Moje bilety' })).toHaveAttribute('href', '/tickets')
    expect(await screen.findByRole('heading', { level: 1, name: 'Moje bilety' })).toBeInTheDocument()
  })

  it('hides the link from anonymous users and sends them to the login page', () => {
    const { unmount } = renderWithProviders(<App />, { route: '/', path: '*' })
    expect(screen.queryByRole('link', { name: 'Moje bilety' })).not.toBeInTheDocument()
    unmount()

    renderWithProviders(<App />, { route: '/tickets', path: '*' })
    expect(screen.getByTestId('location')).toHaveTextContent('/login')
  })
})
