// Mirrors the DTOs exposed by TicketFlow.Api (enums are serialized as strings).
export type SeatStatus = 'Available' | 'Held' | 'Sold'
export type ReservationStatus = 'Pending' | 'Confirmed' | 'Expired' | 'Cancelled' | 'Refunded'
export type UserRole = 'Customer' | 'Admin' | 'Staff'
export type WaitlistStatus = 'Waiting' | 'Offered' | 'Fulfilled' | 'Expired' | 'Left' | 'EventCancelled'
export type EventStatus = 'Scheduled' | 'Cancelled'
export type PaymentProvider = 'Simulated' | 'Stripe'

export interface User {
  id: string
  email: string
  displayName: string
  role: UserRole
  /** Opened the link from the confirmation e-mail. */
  emailVerified: boolean
}

export interface AuthResponse {
  accessToken: string
  expiresAt: string
  user: User
}

/** One signed-in browser of the account. */
export interface Session {
  id: string
  signedInAt: string
  /** Last silent refresh - up to 15 minutes behind. */
  lastUsedAt: string
  ipAddress: string | null
  /** As sent by the browser: untrusted text. */
  userAgent: string | null
  isCurrent: boolean
}

export interface ChangePasswordResult {
  /** How many sessions on other devices were logged out. */
  endedSessions: number
}

export interface PagedResult<T> {
  items: T[]
  page: number
  pageSize: number
  totalCount: number
  totalPages: number
}

export interface EventSummary {
  id: string
  title: string
  venue: string
  startsAt: string
  totalSeats: number
  availableSeats: number
  minPrice: number
}

export interface Seat {
  id: string
  row: string
  number: number
  price: number
  status: SeatStatus
}

export interface EventSeatMap {
  id: string
  title: string
  venue: string
  startsAt: string
  seats: Seat[]
  status: EventStatus
  /** Set when the organiser cancelled the event. */
  cancellationReason: string | null
  /** Row version of the event; sent back with an update so a concurrent change is detected (409). */
  version: number
}

/** One row of the seat layout sent when creating an event (seats are numbered 1..seatCount). */
export interface SeatRowDefinition {
  row: string
  seatCount: number
  price: number
}

export interface CreateEventRequest {
  title: string
  venue: string
  /** ISO 8601, must be in the future. */
  startsAt: string
  rows: SeatRowDefinition[]
}

/** Admin edit of an event: only these fields can change (seats and prices are fixed once sales start). */
export interface UpdateEventRequest {
  title: string
  venue: string
  /** ISO 8601, must be in the future. */
  startsAt: string
  /** `version` of the seat map the edit started from; 409 Event.ConcurrentUpdate when the event changed since. */
  version: number
}

export interface CreatedResource {
  id: string
}

export interface ReservationItem {
  seatId: string
  seatLabel: string
  price: number
}

export interface Reservation {
  id: string
  eventId: string
  eventTitle: string
  eventStartsAt: string
  status: ReservationStatus
  createdAt: string
  expiresAt: string
  confirmedAt: string | null
  ticketsIssued: boolean
  totalPrice: number
  items: ReservationItem[]
  /** True when the reservation was created automatically from a waitlist offer. */
  fromWaitlist: boolean
}

export interface WaitlistEntry {
  id: string
  eventId: string
  status: WaitlistStatus
  requestedSeats: number
  joinedAt: string
  /** 1-based place in the queue; null once seats were offered. */
  position: number | null
  waitingCount: number
  offeredReservationId: string | null
  offerExpiresAt: string | null
}

export interface Ticket {
  id: string
  code: string
  seatLabel: string
  price: number
  issuedAt: string
  checkedInAt: string | null
  /** Signed payload rendered as the QR code - scanned at the venue gate. Empty once the ticket was passed on. */
  qrToken: string
  /** Set when the ticket was passed on to another account (its QR code no longer works). */
  transferredAt: string | null
}

/** Active ticket of the signed-in user (bought or received from someone else), from GET /api/tickets/mine. */
export interface MyTicket {
  ticketId: string
  eventId: string
  eventTitle: string
  venue: string
  startsAt: string
  eventStatus: EventStatus
  code: string
  seatLabel: string
  price: number
  checkedInAt: string | null
  qrToken: string
  /** Display name of the person who passed the ticket on; null for tickets bought by the user. */
  receivedFrom: string | null
}

export interface CheckInEvent {
  id: string
  title: string
  venue: string
  startsAt: string
  checkInOpensAt: string
  checkInClosesAt: string
  isOpen: boolean
}

export interface CheckInResult {
  ticketId: string
  code: string
  seatLabel: string
  holderName: string
  eventId: string
  eventTitle: string
  checkedInAt: string
}

export interface CheckInStats {
  eventId: string
  checkedIn: number
  total: number
}

/** One audit log entry (admin). */
export interface AuditEntry {
  id: string
  occurredAt: string
  action: string
  actorId: string
  /** Null when the account no longer exists. */
  actorName: string | null
  actorEmail: string | null
  subjectId: string | null
  details: string
  ipAddress: string | null
}

/** Admin sales overview: one row per upcoming event, then events that started in the last 30 days. */
export interface SalesOverviewItem {
  eventId: string
  title: string
  venue: string
  startsAt: string
  status: EventStatus
  totalSeats: number
  soldSeats: number
  /** Confirmed payments minus refunds. */
  revenue: number
  checkedIn: number
}

/** Number of the event's reservations in each status. */
export interface ReservationCounts {
  pending: number
  confirmed: number
  expired: number
  cancelled: number
  refunded: number
}

export interface DailySales {
  /** Day of confirmation, "YYYY-MM-DD". */
  date: string
  seats: number
  revenue: number
}

/** Admin sales report of a single event. */
export interface EventSales {
  eventId: string
  title: string
  venue: string
  startsAt: string
  status: EventStatus
  cancellationReason: string | null
  totalSeats: number
  soldSeats: number
  heldSeats: number
  availableSeats: number
  /** Confirmed payments minus refunds. */
  revenue: number
  refunded: number
  reservations: ReservationCounts
  checkedIn: number
  waitlistWaiting: number
  /** Confirmed seats per day of confirmation, ascending; empty until something is sold. */
  salesByDay: DailySales[]
}

/** RFC 9457 ProblemDetails returned by the API for every error. */
export interface ProblemDetails {
  title?: string
  detail?: string
  status?: number
  code?: string
  errors?: Record<string, string[]>
  /** Ticket.AlreadyCheckedIn: when the ticket was used. */
  checkedInAt?: string
  /** User.TooManyAttempts: how long sign-in stays blocked. */
  retryAfterSeconds?: number
  /** Ticket.CheckInNotOpen: when the gate opens. */
  opensAt?: string
}

export interface PaymentConfig {
  provider: PaymentProvider
}

export interface Checkout {
  checkoutUrl: string
}
