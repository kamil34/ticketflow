import type {
  AuditEntry, AuthResponse, ChangePasswordResult, CheckInEvent, CheckInResult, CheckInStats, CreatedResource, CreateEventRequest, EventSales, EventSeatMap,
  Checkout, EventSummary, MyTicket, PagedResult, PaymentConfig, ProblemDetails, Reservation, SalesOverviewItem, Session, Ticket, UpdateEventRequest,
  User, WaitlistEntry,
} from './types'
import { ERROR_MESSAGES } from './errorMessages'

/** Reads the JWT "exp" claim (no signature check - the server does that). */
function isExpired(token: string, skewMs = 0): boolean {
  try {
    const payload = JSON.parse(atob(token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/'))) as { exp?: number }
    return !payload.exp || payload.exp * 1000 <= Date.now() + skewMs
  } catch {
    return true
  }
}

/**
 * The access token lives only in this module (memory), never in localStorage: an XSS payload cannot read it from
 * storage, and a reload simply restores the session from the httpOnly refresh cookie (see refreshSession).
 */
let accessToken: string | null = null
/** Grows with every sign-in and sign-out, so a refresh that started before can tell its answer is out of date. */
let epoch = 0

export const tokenStore = {
  isValid: (): boolean => !!accessToken && !isExpired(accessToken),
  get: (): string | null => accessToken,
  set: (token: string | null) => { accessToken = token; epoch++ },
}

let onUnauthorized: (() => void) | null = null
/** Registered by AuthProvider: called when the session is gone (refresh failed after a 401). */
export const setUnauthorizedHandler = (handler: (() => void) | null) => { onUnauthorized = handler }

let onSessionRefreshed: ((session: AuthResponse) => void) | null = null
/** Registered by AuthProvider: keeps the displayed user in sync after a silent refresh. */
export const setSessionRefreshedHandler = (handler: ((session: AuthResponse) => void) | null) => { onSessionRefreshed = handler }

/** Required by the API on cookie-authenticated endpoints (CSRF defence: forces a CORS preflight cross-origin). */
const CSRF_HEADER = { 'X-Requested-With': 'XMLHttpRequest' }

let refreshInFlight: Promise<AuthResponse | null> | null = null

/**
 * Exchanges the httpOnly refresh cookie for a new access token. Single-flight: concurrent callers (e.g. several
 * requests failing with 401 at once) share one request, because each refresh rotates the cookie.
 * Resolves to null when there is no valid session; rejects only on network errors.
 */
export function refreshSession(): Promise<AuthResponse | null> {
  refreshInFlight ??= (async () => {
    const startedIn = epoch
    try {
      const response = await fetch('/api/auth/refresh', {
        method: 'POST',
        credentials: 'include',
        headers: { Accept: 'application/json', ...CSRF_HEADER },
      })
      if (!response.ok) {
        if (startedIn === epoch) accessToken = null
        return null
      }
      const session = (await response.json()) as AuthResponse
      if (startedIn !== epoch) return null // signed out meanwhile: don't bring the session back
      accessToken = session.accessToken
      onSessionRefreshed?.(session)
      return session
    } finally {
      refreshInFlight = null
    }
  })()
  return refreshInFlight
}

/** For long-lived connections (SignalR): returns a token that is valid for at least another 30 s, refreshing if needed. */
export async function getFreshAccessToken(): Promise<string | null> {
  const token = accessToken
  if (token && isExpired(token, 30_000)) {
    return (await refreshSession().catch(() => null))?.accessToken ?? null
  }
  return token
}

export class ApiError extends Error {
  readonly status: number
  readonly problem: ProblemDetails

  constructor(status: number, problem: ProblemDetails) {
    const validation = problem.errors ? Object.values(problem.errors).flat().join(' ') : ''
    const polish = problem.code ? ERROR_MESSAGES[problem.code] : undefined
    super(polish || validation || problem.detail || problem.title || `Request failed (${status})`)
    this.status = status
    this.problem = problem
  }
}

async function request<T>(path: string, init: RequestInit = {}, retryOnUnauthorized = true): Promise<T> {
  const headers = new Headers(init.headers)
  headers.set('Accept', 'application/json')
  if (init.body) headers.set('Content-Type', 'application/json')
  const token = accessToken
  if (token) headers.set('Authorization', `Bearer ${token}`)

  const response = await fetch(path, { ...init, headers })
  if (response.status === 401 && token) {
    if (retryOnUnauthorized) {
      // Another request may already have refreshed while this one was in flight - then just reuse its token.
      const renewed = accessToken && accessToken !== token ? accessToken : (await refreshSession())?.accessToken
      if (renewed) return request<T>(path, init, false)
    }
    onUnauthorized?.()
  }
  if (!response.ok) {
    const problem: ProblemDetails = await response.json().catch(() => ({ status: response.status }))
    if (response.status === 429) problem.detail ??= 'Za dużo żądań - zwolnij trochę.'
    if (response.status === 401) problem.detail ??= 'Sesja wygasła - zaloguj się ponownie.'
    throw new ApiError(response.status, problem)
  }
  // 202 Accepted / 204 No Content carry no body.
  return response.status === 202 || response.status === 204 ? (undefined as T) : ((await response.json()) as T)
}

const post = <T>(path: string, body?: unknown) =>
  request<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) })

/** Waits before each re-poll of a request the server is still processing under the same Idempotency-Key. */
const IN_PROGRESS_RETRY_DELAYS_MS = [500, 1000, 2000]

let sleep = (ms: number) => new Promise<void>(resolve => setTimeout(resolve, ms))
/** Tests only: replaces the wait between in-progress retries (pass null to restore the real timer). */
export const setRetrySleep = (fn: ((ms: number) => Promise<void>) | null) => {
  sleep = fn ?? (ms => new Promise<void>(resolve => setTimeout(resolve, ms)))
}

const isInProgress = (e: unknown) =>
  e instanceof ApiError && e.status === 409 && e.problem.code === 'Idempotency.InProgress'

/**
 * POST that may be repeated safely: one Idempotency-Key per call, so if the connection drops before the response
 * arrives, the single automatic retry (same key) gets the first response back instead of e.g. a second reservation.
 * While the first request is still being processed the server answers 409 Idempotency.InProgress - then the same
 * key is re-sent after 0.5 s, 1 s and 2 s until the stored response comes back.
 */
const idempotentPost = async <T>(path: string, body?: unknown): Promise<T> => {
  const init: RequestInit = {
    method: 'POST',
    headers: { 'Idempotency-Key': crypto.randomUUID() },
    body: body === undefined ? undefined : JSON.stringify(body),
  }
  const send = async (): Promise<T> => {
    for (let attempt = 0; ; attempt++) {
      try {
        return await request<T>(path, init)
      } catch (e) {
        if (!isInProgress(e) || attempt >= IN_PROGRESS_RETRY_DELAYS_MS.length) throw e
        await sleep(IN_PROGRESS_RETRY_DELAYS_MS[attempt])
      }
    }
  }
  try {
    return await send()
  } catch (e) {
    if (e instanceof TypeError) return send() // network failure, not an HTTP error
    throw e
  }
}

/** Auth endpoints set / read the refresh cookie, so they always travel with credentials. */
const authPost = <T>(path: string, body?: unknown) =>
  request<T>(path, {
    method: 'POST',
    credentials: 'include',
    headers: CSRF_HEADER,
    body: body === undefined ? undefined : JSON.stringify(body),
  }, false)

/**
 * Cookie + CSRF like authPost, but for a signed-in user: the bearer token identifies the account, and an expired
 * token is refreshed once and the call retried (the server also checks the refresh cookie of this session).
 */
const sessionPost = <T>(path: string, body?: unknown) =>
  request<T>(path, {
    method: 'POST',
    credentials: 'include',
    headers: CSRF_HEADER,
    body: body === undefined ? undefined : JSON.stringify(body),
  })

/**
 * Saves a file from an endpoint that needs the bearer token. A plain link can't send it (the access token only
 * lives in memory), so the file is fetched and handed to the browser as a blob download.
 */
async function downloadFile(path: string, fallbackName: string): Promise<void> {
  const token = await getFreshAccessToken()
  const response = await fetch(path, { headers: token ? { Authorization: `Bearer ${token}` } : {} })
  if (!response.ok) {
    const problem: ProblemDetails = await response.json().catch(() => ({ status: response.status }))
    throw new ApiError(response.status, problem)
  }

  const disposition = response.headers.get('Content-Disposition') ?? ''
  const name = /filename="?([^";]+)"?/.exec(disposition)?.[1] ?? fallbackName
  const url = URL.createObjectURL(await response.blob())
  const link = document.createElement('a')
  link.href = url
  link.download = name
  link.click()
  URL.revokeObjectURL(url)
}

export const api = {
  login: (email: string, password: string) => authPost<AuthResponse>('/api/auth/login', { email, password }),
  register: (email: string, password: string, displayName: string) =>
    authPost<AuthResponse>('/api/auth/register', { email, password, displayName }),
  /** Revokes the refresh token family on the server and clears the cookie. */
  logout: () => authPost<void>('/api/auth/logout'),
  /** Always 202, also for unknown e-mails - the API never reveals whether an account exists. */
  requestPasswordReset: (email: string) => authPost<void>('/api/auth/password-reset', { email }),
  /** 400 with code PasswordReset.InvalidToken when the link is unknown, already used or expired. */
  resetPassword: (token: string, newPassword: string) =>
    authPost<void>('/api/auth/password-reset/confirm', { token, newPassword }),
  /**
   * Ends every other session of the account (this one stays). 400 with code Account.WrongPassword when the current
   * password does not match, or validation errors for the new one.
   */
  changePassword: (currentPassword: string, newPassword: string) =>
    sessionPost<ChangePasswordResult>('/api/auth/change-password', { currentPassword, newPassword }),
  /**
   * Deletes the account and its personal data (204). 400 Account.WrongPassword, 403 Account.NotDeletable, 409
   * Account.HasPendingReservations / HasUpcomingTickets / HasOpenPayments.
   */
  deleteAccount: (currentPassword: string) => sessionPost<void>('/api/auth/delete-account', { currentPassword }),
  /** Ends every session of the account, this one included (204). */
  logoutEverywhere: () => sessionPost<void>('/api/auth/logout-everywhere'),
  /** Always 202, also when the address is confirmed already or an e-mail was sent less than 2 minutes ago. */
  requestEmailVerification: () => post<void>('/api/account/email-verification'),
  /** 400 with code EmailVerification.InvalidToken when the link is unknown, expired, used or of another account. */
  verifyEmail: (token: string) => post<void>('/api/account/email-verification/confirm', { token }),
  /** Everything stored about the account, saved as a JSON file. */
  downloadAccountData: () => downloadFile('/api/account/export', 'ticketflow-data.json'),
  /** Where the account is signed in, this browser first (its refresh cookie tells which one it is). */
  sessions: () => request<Session[]>('/api/auth/sessions', { credentials: 'include' }),
  /** Ends another session (204). 404 with code Auth.SessionNotFound when it has already ended. */
  endSession: (id: string) =>
    request<void>(`/api/auth/sessions/${id}`, { method: 'DELETE', credentials: 'include', headers: CSRF_HEADER }),
  /** Returns the updated user (same shape as in the auth response). */
  updateProfile: (displayName: string) =>
    request<User>('/api/account/profile', { method: 'PUT', body: JSON.stringify({ displayName }) }),

  getEvents: (search = '', page = 1) =>
    request<PagedResult<EventSummary>>(`/api/events?${new URLSearchParams({ search, page: String(page) })}`),
  getSeatMap: (eventId: string) => request<EventSeatMap>(`/api/events/${eventId}/seats`),
  createEvent: (event: CreateEventRequest) => post<CreatedResource>('/api/events', event),
  /**
   * Admin: changes title, venue and start time (204). 409 with code Event.Cancelled, Event.AlreadyStarted or
   * Event.ConcurrentUpdate. A new start time or venue makes the server e-mail holders of paid tickets.
   */
  updateEvent: (eventId: string, event: UpdateEventRequest) =>
    request<void>(`/api/events/${encodeURIComponent(eventId)}`, { method: 'PUT', body: JSON.stringify(event) }),

  reserve: (eventId: string, seatIds: string[]) => idempotentPost<Reservation>('/api/reservations', { eventId, seatIds }),
  myReservations: () => request<Reservation[]>('/api/reservations/mine'),
  confirm: (id: string) => idempotentPost<Reservation>(`/api/reservations/${id}/confirm`),
  cancel: (id: string) => post<Reservation>(`/api/reservations/${id}/cancel`),
  paymentConfig: () => request<PaymentConfig>('/api/payments/config'),
  /** "Add to calendar": the ticket's event as an .ics file. */
  downloadTicketCalendar: (ticketId: string) => downloadFile(`/api/tickets/${ticketId}/calendar.ics`, 'ticketflow.ics'),
  /** Stripe only: URL of the hosted checkout page to send the user to. */
  checkout: (id: string) => idempotentPost<Checkout>(`/api/reservations/${id}/checkout`),
  tickets: (id: string) => request<Ticket[]>(`/api/reservations/${id}/tickets`),
  /** Active tickets of the signed-in user, received ones included, passed-on ones excluded. */
  myTickets: () => request<MyTicket[]>('/api/tickets/mine'),
  /**
   * Passes the ticket on to the account with this e-mail (204): the recipient gets a new code and QR, the old one
   * stops working. 404 Ticket.RecipientNotFound, 400 Ticket.TransferToSelf, 409 Ticket.Transferred,
   * Ticket.AlreadyCheckedIn, Event.Cancelled or Event.AlreadyStarted.
   */
  transferTicket: (ticketId: string, email: string) =>
    post<void>(`/api/tickets/${encodeURIComponent(ticketId)}/transfer`, { email }),

  checkInEvents: () => request<CheckInEvent[]>('/api/check-in/events'),
  checkIn: (eventId: string, token: string) => post<CheckInResult>('/api/check-in', { eventId, token }),
  checkInStats: (eventId: string) => request<CheckInStats>(`/api/events/${eventId}/check-in-stats`),

  joinWaitlist: (eventId: string, requestedSeats: number) =>
    post<WaitlistEntry>(`/api/events/${eventId}/waitlist`, { requestedSeats }),
  /** Admin: calls the event off. Reservations are released / refunded by the worker afterwards. */
  cancelEvent: (eventId: string, reason: string) => post<void>(`/api/events/${eventId}/cancel`, { reason }),
  leaveWaitlist: (eventId: string) => request<void>(`/api/events/${eventId}/waitlist`, { method: 'DELETE' }),
  /** Resolves to null when the user is not on the waitlist of this event. */
  myWaitlistEntry: (eventId: string) =>
    request<WaitlistEntry>(`/api/events/${eventId}/waitlist/me`).catch((e: unknown) => {
      if (e instanceof ApiError && e.status === 404) return null
      throw e
    }),

  /** Admin: upcoming events first, then the ones that started in the last 30 days (cancelled included). */
  adminSales: () => request<SalesOverviewItem[]>('/api/admin/sales'),
  /** Admin: sales report of one event; 404 when it does not exist. */
  adminEventSales: (eventId: string) =>
    request<EventSales>(`/api/admin/events/${encodeURIComponent(eventId)}/sales`),
  /** Admin: who changed what, newest first. An empty action means all of them. */
  adminAudit: (action = '', page = 1) =>
    request<PagedResult<AuditEntry>>(`/api/admin/audit?${new URLSearchParams({ action, page: String(page) })}`),
}
