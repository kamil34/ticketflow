import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { AuthResponse } from './types'
import {
  api, ApiError, getFreshAccessToken, refreshSession, setRetrySleep, setSessionRefreshedHandler, setUnauthorizedHandler, tokenStore,
} from './client'

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

/** Unsigned JWT with an "exp" claim - enough for the client, which never verifies signatures. */
const jwt = (expiresInSeconds: number, id = 'x') =>
  `h.${btoa(JSON.stringify({ exp: Math.floor(Date.now() / 1000) + expiresInSeconds, id }))}.s`

const session = (accessToken: string): AuthResponse => ({
  accessToken,
  expiresAt: new Date(Date.now() + 900_000).toISOString(),
  user: { id: 'u1', email: 'demo@ticketflow.local', displayName: 'Demo', role: 'Customer', emailVerified: true },
})

const headerOf = (init: RequestInit | undefined, name: string) => new Headers(init?.headers).get(name)

describe('api client', () => {
  const fetchMock = vi.fn<typeof fetch>()

  beforeEach(() => {
    fetchMock.mockReset()
    vi.stubGlobal('fetch', fetchMock)
    tokenStore.set(null)
  })
  afterEach(() => {
    setUnauthorizedHandler(null)
    setSessionRefreshedHandler(null)
    setRetrySleep(null)
  })

  const lastRequest = () => {
    const [url, init] = fetchMock.mock.calls.at(-1)!
    return { url, init: init!, headers: new Headers(init!.headers) }
  }

  it('attaches the bearer token and JSON headers', async () => {
    tokenStore.set('jwt-123')
    fetchMock.mockResolvedValue(json({ id: 'e1' }, 201))

    const created = await api.createEvent({
      title: 'Koncert', venue: 'Hala', startsAt: '2030-01-01T18:00:00.000Z', rows: [{ row: 'A', seatCount: 5, price: 50 }],
    })

    const { url, init, headers } = lastRequest()
    expect(created).toEqual({ id: 'e1' })
    expect(url).toBe('/api/events')
    expect(init.method).toBe('POST')
    expect(headers.get('Authorization')).toBe('Bearer jwt-123')
    expect(headers.get('Content-Type')).toBe('application/json')
    expect(JSON.parse(init.body as string)).toMatchObject({ title: 'Koncert', rows: [{ row: 'A', seatCount: 5, price: 50 }] })
  })

  it('sends no Authorization header when logged out', async () => {
    fetchMock.mockResolvedValue(json({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 }))

    await api.getEvents('rock')

    const { url, headers } = lastRequest()
    expect(url).toBe('/api/events?search=rock&page=1')
    expect(headers.has('Authorization')).toBe(false)
  })

  it('maps validation ProblemDetails into an ApiError with all messages', async () => {
    fetchMock.mockResolvedValue(json({
      title: 'One or more validation errors occurred.',
      status: 400,
      errors: { Title: ['Title is required.'], 'Rows[0].SeatCount': ['Must be between 1 and 100.'] },
    }, 400))

    const error = await api.createEvent({ title: '', venue: 'x', startsAt: '', rows: [] }).catch((e: unknown) => e)

    expect(error).toBeInstanceOf(ApiError)
    expect(error).toMatchObject({ status: 400, message: 'Title is required. Must be between 1 and 100.' })
    expect((error as ApiError).problem.errors).toHaveProperty('Rows[0].SeatCount')
  })

  it('uses ProblemDetails detail, then title, then a generic message', async () => {
    fetchMock.mockResolvedValueOnce(json({ title: 'Conflict', detail: 'Seat A1 is no longer available.' }, 409))
    await expect(api.reserve('e1', ['s1'])).rejects.toThrow('Seat A1 is no longer available.')

    fetchMock.mockResolvedValueOnce(json({ title: 'Not Found' }, 404))
    await expect(api.getSeatMap('missing')).rejects.toThrow('Not Found')

    fetchMock.mockResolvedValueOnce(new Response('<html>Bad gateway</html>', { status: 502 }))
    await expect(api.getSeatMap('e1')).rejects.toThrow('Request failed (502)')
  })

  it('calls the admin sales endpoints with the bearer token', async () => {
    tokenStore.set('jwt-admin')
    fetchMock.mockImplementation(async () => json([]))

    await api.adminSales()
    expect(lastRequest().url).toBe('/api/admin/sales')
    expect(lastRequest().headers.get('Authorization')).toBe('Bearer jwt-admin')

    await api.adminEventSales('e1')
    expect(lastRequest().url).toBe('/api/admin/events/e1/sales')

    // The id comes from the URL bar - it must not be able to point the request at another endpoint.
    await api.adminEventSales('../../auth')
    expect(lastRequest().url).toBe('/api/admin/events/..%2F..%2Fauth/sales')
  })

  it('keeps the access token in memory only', async () => {
    tokenStore.set('jwt-123')

    expect(tokenStore.get()).toBe('jwt-123')
    expect(Object.values({ ...localStorage })).not.toContain('jwt-123')
  })

  it('logs in with credentials and the CSRF header so the refresh cookie can be set', async () => {
    fetchMock.mockResolvedValue(json(session('jwt-1')))

    await api.login('a@b.pl', 'Secret123')

    const { url, init, headers } = lastRequest()
    expect(url).toBe('/api/auth/login')
    expect(init.credentials).toBe('include')
    expect(headers.get('X-Requested-With')).toBe('XMLHttpRequest')
  })

  it('sends account changes with the bearer token, and the cookie + CSRF header where the session is involved', async () => {
    tokenStore.set('jwt-123')
    fetchMock.mockResolvedValueOnce(json({ endedSessions: 2 }))
    await expect(api.changePassword('Stare1234', 'Nowe1234')).resolves.toEqual({ endedSessions: 2 })
    let { url, init, headers } = lastRequest()
    expect(url).toBe('/api/auth/change-password')
    expect(init.method).toBe('POST')
    expect(init.credentials).toBe('include')
    expect(headers.get('X-Requested-With')).toBe('XMLHttpRequest')
    expect(headers.get('Authorization')).toBe('Bearer jwt-123')
    expect(JSON.parse(init.body as string)).toEqual({ currentPassword: 'Stare1234', newPassword: 'Nowe1234' })

    fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 }))
    await expect(api.logoutEverywhere()).resolves.toBeUndefined()
    ;({ url, init, headers } = lastRequest())
    expect(url).toBe('/api/auth/logout-everywhere')
    expect(init.credentials).toBe('include')
    expect(headers.get('X-Requested-With')).toBe('XMLHttpRequest')
    expect(headers.get('Authorization')).toBe('Bearer jwt-123')
    expect(init.body).toBeUndefined()

    fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 }))
    await expect(api.endSession('s2')).resolves.toBeUndefined()
    ;({ url, init, headers } = lastRequest())
    expect(url).toBe('/api/auth/sessions/s2')
    expect(init.method).toBe('DELETE')
    expect(headers.get('X-Requested-With')).toBe('XMLHttpRequest')
    expect(headers.get('Authorization')).toBe('Bearer jwt-123')

    const updated = { id: 'u1', email: 'demo@ticketflow.local', displayName: 'Nowa', role: 'Customer', emailVerified: true }
    fetchMock.mockResolvedValueOnce(json(updated))
    await expect(api.updateProfile('Nowa')).resolves.toEqual(updated)
    ;({ url, init, headers } = lastRequest())
    expect(url).toBe('/api/account/profile')
    expect(init.method).toBe('PUT')
    expect(headers.get('Authorization')).toBe('Bearer jwt-123')
    expect(JSON.parse(init.body as string)).toEqual({ displayName: 'Nowa' })
  })

  it('requests a password reset and accepts the empty 202 response', async () => {
    fetchMock.mockResolvedValue(new Response(null, { status: 202 }))

    await expect(api.requestPasswordReset('demo@ticketflow.local')).resolves.toBeUndefined()

    const { url, init } = lastRequest()
    expect(url).toBe('/api/auth/password-reset')
    expect(init.method).toBe('POST')
    expect(JSON.parse(init.body as string)).toEqual({ email: 'demo@ticketflow.local' })
  })

  it('confirms a password reset and exposes the InvalidToken code', async () => {
    fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 }))
    await expect(api.resetPassword('tok', 'Nowe1234')).resolves.toBeUndefined()
    expect(lastRequest().url).toBe('/api/auth/password-reset/confirm')
    expect(JSON.parse(lastRequest().init.body as string)).toEqual({ token: 'tok', newPassword: 'Nowe1234' })

    fetchMock.mockResolvedValueOnce(json({ status: 400, code: 'PasswordReset.InvalidToken', title: 'Invalid token' }, 400))
    const error = await api.resetPassword('used', 'Nowe1234').catch((e: unknown) => e)
    expect(error).toBeInstanceOf(ApiError)
    expect((error as ApiError).problem.code).toBe('PasswordReset.InvalidToken')
  })

  it('restores the session from the refresh cookie', async () => {
    const onRefreshed = vi.fn()
    setSessionRefreshedHandler(onRefreshed)
    fetchMock.mockResolvedValue(json(session('jwt-restored')))

    const restored = await refreshSession()

    const { url, init, headers } = lastRequest()
    expect(url).toBe('/api/auth/refresh')
    expect(init.method).toBe('POST')
    expect(init.credentials).toBe('include')
    expect(headers.get('X-Requested-With')).toBe('XMLHttpRequest')
    expect(restored?.user.displayName).toBe('Demo')
    expect(tokenStore.get()).toBe('jwt-restored')
    expect(onRefreshed).toHaveBeenCalledWith(restored)
  })

  it('resolves to null and clears the token when there is no session', async () => {
    tokenStore.set('stale')
    fetchMock.mockResolvedValue(json({ title: 'Auth.InvalidRefreshToken' }, 401))

    expect(await refreshSession()).toBeNull()
    expect(tokenStore.get()).toBeNull()
  })

  it('refreshes once on 401 and retries the request with the new token', async () => {
    tokenStore.set('expired')
    fetchMock.mockImplementation(async (url, init) => {
      if (url === '/api/auth/refresh') return json(session('fresh'))
      return headerOf(init, 'Authorization') === 'Bearer fresh' ? json([]) : new Response(null, { status: 401 })
    })

    const reservations = await api.myReservations()

    expect(reservations).toEqual([])
    expect(fetchMock.mock.calls.map(([url]) => url)).toEqual(['/api/reservations/mine', '/api/auth/refresh', '/api/reservations/mine'])
  })

  it('shares one refresh between concurrent 401s (single-flight)', async () => {
    tokenStore.set('expired')
    let releaseRefresh!: () => void
    const refreshGate = new Promise<void>(resolve => { releaseRefresh = resolve })
    fetchMock.mockImplementation(async (url, init) => {
      if (url === '/api/auth/refresh') {
        await refreshGate
        return json(session('fresh'))
      }
      return headerOf(init, 'Authorization') === 'Bearer fresh' ? json([]) : new Response(null, { status: 401 })
    })

    const all = Promise.all([api.myReservations(), api.tickets('r1'), api.getSeatMap('e1')])
    await vi.waitFor(() => expect(fetchMock.mock.calls.filter(([url]) => url === '/api/auth/refresh')).toHaveLength(1))
    releaseRefresh()
    await all

    expect(fetchMock.mock.calls.filter(([url]) => url === '/api/auth/refresh')).toHaveLength(1)
    expect(fetchMock).toHaveBeenCalledTimes(7) // 3 failed + 1 refresh + 3 retries
  })

  it('retries only once: a second 401 after a successful refresh logs out', async () => {
    const onUnauthorized = vi.fn()
    setUnauthorizedHandler(onUnauthorized)
    tokenStore.set('expired')
    fetchMock.mockImplementation(async url =>
      url === '/api/auth/refresh' ? json(session('fresh')) : new Response(null, { status: 401 }))

    await expect(api.myReservations()).rejects.toMatchObject({ status: 401 })

    expect(fetchMock.mock.calls.filter(([url]) => url === '/api/auth/refresh')).toHaveLength(1)
    expect(fetchMock).toHaveBeenCalledTimes(3)
    expect(onUnauthorized).toHaveBeenCalledOnce()
  })

  it('logs out when the refresh fails, but not for a wrong password while logged out', async () => {
    const onUnauthorized = vi.fn()
    setUnauthorizedHandler(onUnauthorized)
    fetchMock.mockImplementation(async () => new Response(null, { status: 401 }))

    // Wrong password while logged out: just an error, no refresh, no "session expired" redirect.
    await expect(api.login('a@b.pl', 'bad')).rejects.toBeInstanceOf(ApiError)
    expect(fetchMock).toHaveBeenCalledOnce()
    expect(onUnauthorized).not.toHaveBeenCalled()

    tokenStore.set('expired-token')
    await expect(api.myReservations()).rejects.toThrow('Sesja wygasła - zaloguj się ponownie.')
    expect(fetchMock.mock.calls.at(-1)?.[0]).toBe('/api/auth/refresh')
    expect(onUnauthorized).toHaveBeenCalledOnce()
    expect(tokenStore.get()).toBeNull()
  })

  it('gives SignalR a fresh token, refreshing one that is about to expire', async () => {
    const valid = jwt(600)
    tokenStore.set(valid)
    expect(await getFreshAccessToken()).toBe(valid)
    expect(fetchMock).not.toHaveBeenCalled()

    tokenStore.set(jwt(10)) // expires within the 30 s safety margin
    fetchMock.mockResolvedValue(json(session('fresh')))
    expect(await getFreshAccessToken()).toBe('fresh')
  })

  it('sends an Idempotency-Key with a reservation and retries a dropped connection with the same key', async () => {
    tokenStore.set('jwt-123')
    fetchMock
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(json({ id: 'r1' }, 201))

    await api.reserve('e1', ['s1'])

    expect(fetchMock).toHaveBeenCalledTimes(2)
    const [first, second] = fetchMock.mock.calls.map(([, init]) => headerOf(init, 'Idempotency-Key'))
    expect(first).toMatch(/^[0-9a-f-]{36}$/)
    expect(second).toBe(first)
  })

  const inProgress = () => json({ status: 409, code: 'Idempotency.InProgress', detail: 'Request still in progress.' }, 409)

  it('re-polls with the same Idempotency-Key while the first request is still in progress', async () => {
    tokenStore.set('jwt-123')
    const delays: number[] = []
    setRetrySleep(async ms => { delays.push(ms) })
    fetchMock
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(inProgress())
      .mockResolvedValueOnce(json({ id: 'r1' }, 201))

    expect(await api.reserve('e1', ['s1'])).toEqual({ id: 'r1' })

    expect(fetchMock).toHaveBeenCalledTimes(3)
    const keys = new Set(fetchMock.mock.calls.map(([, init]) => headerOf(init, 'Idempotency-Key')))
    expect(keys.size).toBe(1)
    expect(delays).toEqual([500])
  })

  it('gives up after three in-progress retries', async () => {
    tokenStore.set('jwt-123')
    const delays: number[] = []
    setRetrySleep(async ms => { delays.push(ms) })
    fetchMock.mockImplementation(async () => inProgress())

    const error = await api.confirm('r1').catch((e: unknown) => e)

    expect(error).toBeInstanceOf(ApiError)
    expect((error as ApiError).problem.code).toBe('Idempotency.InProgress')
    expect(fetchMock).toHaveBeenCalledTimes(4)
    expect(delays).toEqual([500, 1000, 2000])
    expect(new Set(fetchMock.mock.calls.map(([, init]) => headerOf(init, 'Idempotency-Key'))).size).toBe(1)
  })

  it('waits with real timers between in-progress retries', async () => {
    vi.useFakeTimers()
    try {
      tokenStore.set('jwt-123')
      fetchMock.mockResolvedValueOnce(inProgress()).mockResolvedValueOnce(json({ id: 'r1' }))

      const result = api.confirm('r1')
      await vi.advanceTimersByTimeAsync(499)
      expect(fetchMock).toHaveBeenCalledTimes(1)
      await vi.advanceTimersByTimeAsync(1)

      expect(await result).toEqual({ id: 'r1' })
      expect(fetchMock).toHaveBeenCalledTimes(2)
    } finally {
      vi.useRealTimers()
    }
  })

  it('does not retry other conflicts', async () => {
    tokenStore.set('jwt-123')
    fetchMock.mockResolvedValue(json({ status: 409, code: 'Seat.Taken' }, 409))

    await expect(api.reserve('e1', ['s1'])).rejects.toBeInstanceOf(ApiError)
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('uses a new Idempotency-Key for every new payment attempt', async () => {
    tokenStore.set('jwt-123')
    fetchMock.mockImplementation(async () => json({ id: 'r1' }))

    await api.confirm('r1')
    await api.confirm('r1')

    const keys = fetchMock.mock.calls.map(([, init]) => headerOf(init, 'Idempotency-Key'))
    expect(keys[0]).not.toBe(keys[1])
  })

  it('downloads the ticket calendar with the bearer token and the file name from the server', async () => {
    tokenStore.set(jwt(600))
    fetchMock.mockResolvedValue(new Response('BEGIN:VCALENDAR', {
      status: 200,
      headers: { 'Content-Type': 'text/calendar', 'Content-Disposition': 'attachment; filename="ticketflow-A1-20301231.ics"' },
    }))
    const createUrl = vi.fn(() => 'blob:ics')
    const revokeUrl = vi.fn()
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: createUrl, revokeObjectURL: revokeUrl }))
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      expect(this.download).toBe('ticketflow-A1-20301231.ics')
      expect(this.href).toBe('blob:ics')
    })

    await api.downloadTicketCalendar('t1')

    expect(lastRequest().url).toBe('/api/tickets/t1/calendar.ics')
    expect(lastRequest().headers.get('Authorization')).toMatch(/^Bearer /)
    expect(click).toHaveBeenCalledOnce()
    expect(revokeUrl).toHaveBeenCalledWith('blob:ics')
    click.mockRestore()
  })
})

describe('ApiError messages', () => {
  it('shows the Polish text for a known code instead of the API message', () => {
    expect(new ApiError(401, { code: 'User.InvalidCredentials', detail: 'Invalid email or password.' }).message)
      .toBe('Nieprawidłowy e-mail lub hasło.')
  })

  it('falls back to the API message for a code without a Polish text', () => {
    expect(new ApiError(409, { code: 'Some.NewCode', detail: 'Something new.' }).message).toBe('Something new.')
  })
})
