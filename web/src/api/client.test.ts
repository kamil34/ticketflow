import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError, setUnauthorizedHandler, tokenStore } from './client'

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

describe('api client', () => {
  const fetchMock = vi.fn<typeof fetch>()

  beforeEach(() => {
    fetchMock.mockReset()
    vi.stubGlobal('fetch', fetchMock)
  })
  afterEach(() => { setUnauthorizedHandler(null) })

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

  it('calls the unauthorized handler on 401 only when a token was sent', async () => {
    const onUnauthorized = vi.fn()
    setUnauthorizedHandler(onUnauthorized)
    fetchMock.mockImplementation(async () => new Response(null, { status: 401 }))

    // Wrong password while logged out: just an error, no "session expired" redirect.
    await expect(api.login('a@b.pl', 'bad')).rejects.toBeInstanceOf(ApiError)
    expect(onUnauthorized).not.toHaveBeenCalled()

    tokenStore.set('expired-token')
    await expect(api.myReservations()).rejects.toThrow('Sesja wygasła - zaloguj się ponownie.')
    expect(onUnauthorized).toHaveBeenCalledOnce()
  })
})
