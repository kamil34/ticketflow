import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { tokenStore } from '../api/client'
import { AuthProvider } from './AuthContext'
import { useAuth } from './useAuth'

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

function Probe() {
  const { user, logout, logoutEverywhere, updateUser } = useAuth()
  return user
    ? (
      <>
        <button onClick={logout}>Wyloguj {user.displayName}</button>
        <button onClick={() => updateUser({ ...user, displayName: 'Nowa' })}>Zmień nazwę</button>
        <button onClick={() => void logoutEverywhere().catch(() => {})}>Wyloguj wszędzie</button>
      </>
    )
    : <p>Niezalogowany</p>
}

const renderProvider = () => render(<MemoryRouter><AuthProvider><Probe /></AuthProvider></MemoryRouter>)

describe('AuthProvider', () => {
  const fetchMock = vi.fn<typeof fetch>()

  beforeEach(() => {
    fetchMock.mockReset()
    vi.stubGlobal('fetch', fetchMock)
    tokenStore.set(null)
  })

  it('restores the session from the refresh cookie before rendering the app', async () => {
    fetchMock.mockResolvedValue(json({
      accessToken: 'jwt-restored',
      expiresAt: '2030-01-01T00:00:00Z',
      user: { id: 'u1', email: 'demo@ticketflow.local', displayName: 'Demo', role: 'Customer' },
    }))

    renderProvider()

    expect(screen.getByRole('status')).toHaveTextContent('Ładowanie')
    expect(await screen.findByRole('button', { name: 'Wyloguj Demo' })).toBeInTheDocument()
    expect(tokenStore.get()).toBe('jwt-restored')
    expect(localStorage.length).toBe(0) // nothing about the session is persisted in the browser
  })

  it('starts logged out when there is no session or the API is unreachable', async () => {
    fetchMock.mockResolvedValueOnce(new Response(null, { status: 401 }))
    const { unmount } = renderProvider()
    expect(await screen.findByText('Niezalogowany')).toBeInTheDocument()
    unmount()

    fetchMock.mockRejectedValueOnce(new TypeError('Failed to fetch'))
    renderProvider()
    expect(await screen.findByText('Niezalogowany')).toBeInTheDocument()
  })

  it('logout clears the in-memory token and revokes the session on the server', async () => {
    fetchMock.mockImplementation(async url => url === '/api/auth/logout'
      ? new Response(null, { status: 204 })
      : json({ accessToken: 'jwt', expiresAt: '2030-01-01T00:00:00Z', user: { id: 'u1', email: 'e', displayName: 'Demo', role: 'Customer' } }))
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name: 'Wyloguj Demo' }))

    expect(screen.getByText('Niezalogowany')).toBeInTheDocument()
    expect(tokenStore.get()).toBeNull()
    expect(fetchMock.mock.calls.map(([url]) => url)).toContain('/api/auth/logout')
  })

  const restored = () => json({
    accessToken: 'jwt', expiresAt: '2030-01-01T00:00:00Z',
    user: { id: 'u1', email: 'e', displayName: 'Demo', role: 'Customer' },
  })

  it('updateUser changes the shown user', async () => {
    fetchMock.mockImplementation(async () => restored())
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name: 'Zmień nazwę' }))

    expect(screen.getByRole('button', { name: 'Wyloguj Nowa' })).toBeInTheDocument()
  })

  it('logoutEverywhere ends all sessions on the server, then clears the local one', async () => {
    fetchMock.mockImplementation(async url => url === '/api/auth/logout-everywhere'
      ? new Response(null, { status: 204 })
      : restored())
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name: 'Wyloguj wszędzie' }))

    expect(await screen.findByText('Niezalogowany')).toBeInTheDocument()
    expect(tokenStore.get()).toBeNull()
    expect(fetchMock.mock.calls.map(([url]) => url)).toContain('/api/auth/logout-everywhere')
  })

  it('logoutEverywhere keeps the session when the server call fails', async () => {
    fetchMock.mockImplementation(async url => url === '/api/auth/logout-everywhere'
      ? json({ title: 'Too many requests' }, 429)
      : restored())
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name: 'Wyloguj wszędzie' }))

    await vi.waitFor(() =>
      expect(fetchMock.mock.calls.map(([url]) => url)).toContain('/api/auth/logout-everywhere'))
    expect(screen.getByRole('button', { name: 'Wyloguj Demo' })).toBeInTheDocument()
    expect(tokenStore.get()).toBe('jwt')
  })
})
