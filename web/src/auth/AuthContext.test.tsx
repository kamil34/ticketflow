import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { refreshSession, tokenStore } from '../api/client'
import { AuthProvider } from './AuthContext'
import { page } from './sessionChannel'
import { useAuth } from './useAuth'

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

function Probe() {
  const { user, login, logout, logoutEverywhere, updateUser } = useAuth()
  return user
    ? (
      <>
        <button onClick={logout}>Sign out {user.displayName}</button>
        <button onClick={() => updateUser({ ...user, displayName: 'New' })}>Rename</button>
        <button onClick={() => void logoutEverywhere().catch(() => {})}>Sign out everywhere</button>
      </>
    )
    : (
      <>
        <p>Niezalogowany</p>
        <button onClick={() => void login('demo', 'pass')}>Sign in</button>
      </>
    )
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
      user: { id: 'u1', email: 'demo@ticketflow.local', displayName: 'Demo', role: 'Customer', emailVerified: true },
    }))

    renderProvider()

    expect(screen.getByRole('status')).toHaveTextContent('Loading')
    expect(await screen.findByRole('button', { name: 'Sign out Demo' })).toBeInTheDocument()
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
      : json({ accessToken: 'jwt', expiresAt: '2030-01-01T00:00:00Z', user: { id: 'u1', email: 'e', displayName: 'Demo', role: 'Customer', emailVerified: true } }))
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name: 'Sign out Demo' }))

    expect(screen.getByText('Niezalogowany')).toBeInTheDocument()
    expect(tokenStore.get()).toBeNull()
    expect(fetchMock.mock.calls.map(([url]) => url)).toContain('/api/auth/logout')
  })

  const restored = () => json({
    accessToken: 'jwt', expiresAt: '2030-01-01T00:00:00Z',
    user: { id: 'u1', email: 'e', displayName: 'Demo', role: 'Customer', emailVerified: true },
  })

  it('updateUser changes the shown user', async () => {
    fetchMock.mockImplementation(async () => restored())
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name: 'Rename' }))

    expect(screen.getByRole('button', { name: 'Sign out New' })).toBeInTheDocument()
  })

  it('logoutEverywhere ends all sessions on the server, then clears the local one', async () => {
    fetchMock.mockImplementation(async url => url === '/api/auth/logout-everywhere'
      ? new Response(null, { status: 204 })
      : restored())
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name: 'Sign out everywhere' }))

    expect(await screen.findByText('Niezalogowany')).toBeInTheDocument()
    expect(tokenStore.get()).toBeNull()
    expect(fetchMock.mock.calls.map(([url]) => url)).toContain('/api/auth/logout-everywhere')
  })

  /** BroadcastChannel delivers asynchronously; on a busy machine that can take more than the default second. */
  const CHANNEL = { timeout: 5000 }

  /** Another tab of the same browser. */
  const otherTab = () => {
    const channel = new BroadcastChannel('ticketflow-session')
    const received: unknown[] = []
    channel.onmessage = e => received.push(e.data)
    return { received, post: (m: unknown) => channel.postMessage(m), close: () => channel.close() }
  }

  it.each(['Sign out Demo', 'Sign out everywhere'])('"%s" signs the other tabs out', async name => {
    fetchMock.mockImplementation(async url => String(url).includes('/logout') ? new Response(null, { status: 204 }) : restored())
    const tab = otherTab()
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name }))

    await vi.waitFor(() => expect(tab.received).toEqual([{ type: 'signed-out' }]), CHANNEL)
    tab.close()
  })

  it('a sign-out in another tab clears this one, without calling the server or telling others again', async () => {
    fetchMock.mockImplementation(async () => restored())
    const tab = otherTab()
    renderProvider()
    await screen.findByRole('button', { name: 'Sign out Demo' })

    tab.post({ type: 'signed-out' })

    expect(await screen.findByText('Niezalogowany')).toBeInTheDocument()
    expect(tokenStore.get()).toBeNull()
    expect(fetchMock).toHaveBeenCalledOnce() // the refresh on start
    await new Promise(resolve => setTimeout(resolve, 50)) // an echo would arrive now
    expect(tab.received).toEqual([])
    tab.close()
  })

  it('a sign-in in another tab reloads this one only for another account', async () => {
    const reload = vi.spyOn(page, 'reload').mockImplementation(() => {})
    fetchMock.mockImplementation(async () => restored())
    const tab = otherTab()
    renderProvider()
    await screen.findByRole('button', { name: 'Sign out Demo' })

    tab.post({ type: 'signed-in', userId: 'u1' })
    tab.post({ type: 'signed-in', userId: 'u2' })

    await vi.waitFor(() => expect(reload).toHaveBeenCalledOnce(), CHANNEL)
    tab.close()
  })

  it('tells the other tabs who signed in', async () => {
    fetchMock.mockImplementation(async url => url === '/api/auth/login' ? restored() : new Response(null, { status: 401 }))
    const tab = otherTab()
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name: 'Sign in' }))

    await vi.waitFor(() => expect(tab.received).toEqual([{ type: 'signed-in', userId: 'u1' }]), CHANNEL)
    tab.close()
  })

  it('a refresh in flight during the sign-out does not bring the session back', async () => {
    fetchMock.mockImplementation(async url => url === '/api/auth/logout' ? new Response(null, { status: 204 }) : restored())
    renderProvider()
    const logout = await screen.findByRole('button', { name: 'Sign out Demo' })
    let answer: (response: Response) => void = () => {}
    fetchMock.mockImplementation(url => url === '/api/auth/refresh'
      ? new Promise<Response>(resolve => { answer = resolve })
      : Promise.resolve(new Response(null, { status: 204 })))
    const refresh = refreshSession()

    await userEvent.click(logout)
    answer(restored())

    await expect(refresh).resolves.toBeNull()
    expect(tokenStore.get()).toBeNull()
    expect(screen.getByText('Niezalogowany')).toBeInTheDocument()
  })

  it('logoutEverywhere keeps the session when the server call fails', async () => {
    fetchMock.mockImplementation(async url => url === '/api/auth/logout-everywhere'
      ? json({ title: 'Too many requests' }, 429)
      : restored())
    renderProvider()

    await userEvent.click(await screen.findByRole('button', { name: 'Sign out everywhere' }))

    await vi.waitFor(() =>
      expect(fetchMock.mock.calls.map(([url]) => url)).toContain('/api/auth/logout-everywhere'))
    expect(screen.getByRole('button', { name: 'Sign out Demo' })).toBeInTheDocument()
    expect(tokenStore.get()).toBe('jwt')
  })
})
