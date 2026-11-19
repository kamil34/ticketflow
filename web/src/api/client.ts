import type {
  AuthResponse, CheckInEvent, CheckInResult, CheckInStats, CreatedResource, CreateEventRequest, EventSeatMap,
  EventSummary, PagedResult, ProblemDetails, Reservation, Ticket,
} from './types'

const TOKEN_KEY = 'ticketflow.token'

/** Reads the JWT "exp" claim (no signature check - the server does that). */
function isExpired(token: string): boolean {
  try {
    const payload = JSON.parse(atob(token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/'))) as { exp?: number }
    return !payload.exp || payload.exp * 1000 <= Date.now()
  } catch {
    return true
  }
}

let onUnauthorized: (() => void) | null = null
/** Registered by AuthProvider: called when the API rejects our token (expired / revoked). */
export const setUnauthorizedHandler = (handler: (() => void) | null) => { onUnauthorized = handler }

export const tokenStore = {
  isValid: (): boolean => {
    const token = tokenStore.get()
    return !!token && !isExpired(token)
  },
  get: (): string | null => {
    try { return localStorage.getItem(TOKEN_KEY) } catch { return null }
  },
  set: (token: string | null) => {
    try {
      if (token) localStorage.setItem(TOKEN_KEY, token)
      else localStorage.removeItem(TOKEN_KEY)
    } catch { /* storage unavailable (private mode) - session-only login */ }
  },
}

export class ApiError extends Error {
  readonly status: number
  readonly problem: ProblemDetails

  constructor(status: number, problem: ProblemDetails) {
    const validation = problem.errors ? Object.values(problem.errors).flat().join(' ') : ''
    super(validation || problem.detail || problem.title || `Request failed (${status})`)
    this.status = status
    this.problem = problem
  }
}

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers)
  headers.set('Accept', 'application/json')
  if (init.body) headers.set('Content-Type', 'application/json')
  const token = tokenStore.get()
  if (token) headers.set('Authorization', `Bearer ${token}`)

  const response = await fetch(path, { ...init, headers })
  if (response.status === 401 && token) {
    onUnauthorized?.()
  }
  if (!response.ok) {
    const problem: ProblemDetails = await response.json().catch(() => ({ status: response.status }))
    if (response.status === 429) problem.detail ??= 'Za dużo żądań - zwolnij trochę.'
    if (response.status === 401) problem.detail ??= 'Sesja wygasła - zaloguj się ponownie.'
    throw new ApiError(response.status, problem)
  }
  return response.status === 204 ? (undefined as T) : ((await response.json()) as T)
}

const post = <T>(path: string, body?: unknown) =>
  request<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) })

export const api = {
  login: (email: string, password: string) => post<AuthResponse>('/api/auth/login', { email, password }),
  register: (email: string, password: string, displayName: string) =>
    post<AuthResponse>('/api/auth/register', { email, password, displayName }),

  getEvents: (search = '', page = 1) =>
    request<PagedResult<EventSummary>>(`/api/events?${new URLSearchParams({ search, page: String(page) })}`),
  getSeatMap: (eventId: string) => request<EventSeatMap>(`/api/events/${eventId}/seats`),
  createEvent: (event: CreateEventRequest) => post<CreatedResource>('/api/events', event),

  reserve: (eventId: string, seatIds: string[]) => post<Reservation>('/api/reservations', { eventId, seatIds }),
  myReservations: () => request<Reservation[]>('/api/reservations/mine'),
  confirm: (id: string) => post<Reservation>(`/api/reservations/${id}/confirm`),
  cancel: (id: string) => post<Reservation>(`/api/reservations/${id}/cancel`),
  tickets: (id: string) => request<Ticket[]>(`/api/reservations/${id}/tickets`),

  checkInEvents: () => request<CheckInEvent[]>('/api/check-in/events'),
  checkIn: (eventId: string, token: string) => post<CheckInResult>('/api/check-in', { eventId, token }),
  checkInStats: (eventId: string) => request<CheckInStats>(`/api/events/${eventId}/check-in-stats`),
}
