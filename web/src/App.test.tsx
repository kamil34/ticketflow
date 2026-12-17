import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'
import { api } from './api/client'
import { admin, customer, renderWithProviders } from './test/render'

vi.mock('./api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('./api/client')>()),
  api: { getEvents: vi.fn(), adminSales: vi.fn(), myTickets: vi.fn(), sessions: vi.fn().mockResolvedValue([]) },
}))

describe('admin route guard', () => {
  beforeEach(() => {
    vi.mocked(api.getEvents).mockResolvedValue({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 })
    vi.mocked(api.adminSales).mockReset().mockResolvedValue([])
  })

  it('shows the admin link and page to admins', () => {
    renderWithProviders(<App />, { route: '/admin/events/new', path: '*', authUser: admin })
    expect(screen.getByRole('link', { name: 'New event' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'New event' })).toBeInTheDocument()
  })

  it('hides the admin page from customers and anonymous users', () => {
    const { unmount } = renderWithProviders(<App />, { route: '/admin/events/new', path: '*', authUser: customer })
    expect(screen.queryByRole('link', { name: 'New event' })).not.toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent(/^\/$/)
    unmount()

    renderWithProviders(<App />, { route: '/admin/events/new', path: '*' })
    expect(screen.getByTestId('location')).toHaveTextContent('/login')
  })

  it('shows the sales link and report to admins only', async () => {
    const { unmount } = renderWithProviders(<App />, { route: '/admin/sales', path: '*', authUser: admin })
    expect(screen.getByRole('link', { name: 'Sales' })).toHaveAttribute('href', '/admin/sales')
    expect(screen.getByRole('heading', { level: 1, name: 'Sales' })).toBeInTheDocument()
    expect(await screen.findByText(/^No upcoming events/)).toBeInTheDocument()
    unmount()

    for (const route of ['/admin/sales', '/admin/sales/e1']) {
      const view = renderWithProviders(<App />, { route, path: '*', authUser: customer })
      expect(screen.queryByRole('link', { name: 'Sales' })).not.toBeInTheDocument()
      expect(screen.getByTestId('location')).toHaveTextContent(/^\/$/)
      view.unmount()
    }
    expect(api.adminSales).toHaveBeenCalledOnce()
  })
})

describe('password reset routes', () => {
  it('are public', () => {
    const { unmount } = renderWithProviders(<App />, { route: '/forgot-password', path: '*' })
    expect(screen.getByRole('heading', { name: 'Forgot your password?' })).toBeInTheDocument()
    unmount()

    renderWithProviders(<App />, { route: '/reset-password?token=t', path: '*' })
    expect(screen.getByRole('heading', { name: 'Change password' })).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('/reset-password')
  })

  it('keep the e-mail token (after #) through the login redirect', () => {
    renderWithProviders(<App />, { route: '/verify-email#token=t1', path: '*' })
    expect(screen.getByTestId('location')).toHaveTextContent('/login')
    expect(screen.getByTestId('location')).toHaveAttribute('data-from', '/verify-email#token=t1')
  })
})

describe('account page', () => {
  beforeEach(() => {
    vi.mocked(api.getEvents).mockResolvedValue({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 })
  })

  it('is linked from the nav and shown to signed-in users', () => {
    renderWithProviders(<App />, { route: '/account', path: '*', authUser: customer })
    expect(screen.getByRole('link', { name: 'My account' })).toHaveAttribute('href', '/account')
    expect(screen.getByRole('heading', { level: 1, name: 'My account' })).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('/account')
  })

  it('hides the link from anonymous users and sends them to the login page', () => {
    const { unmount } = renderWithProviders(<App />, { route: '/', path: '*' })
    expect(screen.queryByRole('link', { name: 'My account' })).not.toBeInTheDocument()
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
    expect(screen.getByRole('link', { name: 'My tickets' })).toHaveAttribute('href', '/tickets')
    expect(await screen.findByRole('heading', { level: 1, name: 'My tickets' })).toBeInTheDocument()
  })

  it('hides the link from anonymous users and sends them to the login page', () => {
    const { unmount } = renderWithProviders(<App />, { route: '/', path: '*' })
    expect(screen.queryByRole('link', { name: 'My tickets' })).not.toBeInTheDocument()
    unmount()

    renderWithProviders(<App />, { route: '/tickets', path: '*' })
    expect(screen.getByTestId('location')).toHaveTextContent('/login')
  })
})

describe('page structure and focus', () => {
  beforeEach(() => {
    vi.mocked(api.getEvents).mockResolvedValue({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 })
    vi.mocked(api.myTickets).mockResolvedValue([])
  })

  it('starts with a skip link that moves focus to the main content', async () => {
    const { user } = renderWithProviders(<App />, { route: '/', path: '*', authUser: customer })

    await user.tab()
    const skip = screen.getByRole('link', { name: 'Skip to content' })
    expect(skip).toHaveFocus()
    await user.keyboard('{Enter}')

    expect(screen.getByRole('main')).toHaveFocus()
    expect(screen.getByTestId('location')).toHaveTextContent(/^\/$/) // no route change
  })

  it('has labelled landmarks and marks the current page in the nav', () => {
    renderWithProviders(<App />, { route: '/tickets', path: '*', authUser: customer })

    expect(screen.getByRole('banner')).toBeInTheDocument()
    expect(screen.getByRole('navigation', { name: 'Main navigation' })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'My tickets' })).toHaveAttribute('aria-current', 'page')
    expect(screen.getByRole('link', { name: 'TicketFlow' })).toHaveAttribute('href', '/') // emoji hidden from the name
  })

  it('moves focus to the main content and updates the title after navigating', async () => {
    const { user } = renderWithProviders(<App />, { route: '/', path: '*', authUser: customer })
    expect(screen.getByRole('main')).not.toHaveFocus() // not on the first load
    expect(document.title).toBe('Events · TicketFlow')

    await user.click(screen.getByRole('link', { name: 'My tickets' }))

    expect(await screen.findByRole('heading', { level: 1, name: 'My tickets' })).toBeInTheDocument()
    expect(screen.getByRole('main')).toHaveFocus()
    expect(document.title).toBe('My tickets · TicketFlow')
  })
})
