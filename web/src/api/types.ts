// Mirrors the DTOs exposed by TicketFlow.Api (enums are serialized as strings).
export type SeatStatus = 'Available' | 'Held' | 'Sold'
export type ReservationStatus = 'Pending' | 'Confirmed' | 'Expired' | 'Cancelled'
export type UserRole = 'Customer' | 'Admin'

export interface User {
  id: string
  email: string
  displayName: string
  role: UserRole
}

export interface AuthResponse {
  accessToken: string
  expiresAt: string
  user: User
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
}

export interface Ticket {
  id: string
  code: string
  seatLabel: string
  price: number
  issuedAt: string
}

/** RFC 9457 ProblemDetails returned by the API for every error. */
export interface ProblemDetails {
  title?: string
  detail?: string
  status?: number
  code?: string
  errors?: Record<string, string[]>
}
