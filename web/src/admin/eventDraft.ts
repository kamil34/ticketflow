import type { CreateEventRequest } from '../api/types'

// Mirrors the server rules (CreateEventCommandValidator + Event.Create) so the admin gets instant feedback.
export const TITLE_MAX_LENGTH = 200
export const VENUE_MAX_LENGTH = 200
export const ROW_LABEL_MAX_LENGTH = 5
export const MAX_SEATS_PER_ROW = 100
export const MAX_TOTAL_SEATS = 2000

/** Form state - numeric inputs are kept as strings so the user can type freely. */
export interface RowDraft {
  key: number
  row: string
  seatCount: string
  price: string
}

export interface EventDraft {
  title: string
  venue: string
  /** Value of an `<input type="datetime-local">` (local time, no zone). */
  startsAt: string
  rows: RowDraft[]
}

export interface RowErrors {
  row?: string
  seatCount?: string
  price?: string
}

export interface DraftErrors {
  title?: string
  venue?: string
  startsAt?: string
  /** Errors about the layout as a whole (no rows, too many seats). */
  layout?: string
  /** Per-row errors keyed by `RowDraft.key`. */
  rows: Record<number, RowErrors>
}

/** The server trims and upper-cases row labels, so "a" and "A " are the same row. */
export const normalizeRowLabel = (label: string) => label.trim().toUpperCase()

/** Seat count of a row, or null when the input is not a whole number in range. */
export function parseSeatCount(value: string): number | null {
  if (!/^\d+$/.test(value.trim())) return null
  const count = Number(value)
  return count >= 1 && count <= MAX_SEATS_PER_ROW ? count : null
}

/** Price in PLN (comma or dot as decimal separator, max 2 decimals), or null when invalid. */
export function parsePrice(value: string): number | null {
  const normalized = value.trim().replace(',', '.')
  if (!/^\d+(\.\d{1,2})?$/.test(normalized)) return null
  return Number(normalized)
}

/** Suggests the label for a newly added row: the letter after the last one (A -> B), otherwise empty. */
export function nextRowLabel(rows: RowDraft[]): string {
  if (rows.length === 0) return 'A'
  const last = normalizeRowLabel(rows[rows.length - 1].row)
  return /^[A-Y]$/.test(last) ? String.fromCharCode(last.charCodeAt(0) + 1) : ''
}

export interface LayoutSummary {
  totalSeats: number
  /** Revenue when every seat is sold. */
  capacityValue: number
}

/** Totals for the rows that are already valid (used by the live preview). */
export function summarizeLayout(rows: RowDraft[]): LayoutSummary {
  return rows.reduce<LayoutSummary>((acc, r) => {
    const seats = parseSeatCount(r.seatCount) ?? 0
    return {
      totalSeats: acc.totalSeats + seats,
      capacityValue: acc.capacityValue + seats * (parsePrice(r.price) ?? 0),
    }
  }, { totalSeats: 0, capacityValue: 0 })
}

export function validateDraft(draft: EventDraft, now: Date = new Date()): DraftErrors {
  const errors: DraftErrors = { rows: {} }

  const title = draft.title.trim()
  if (!title) errors.title = 'Podaj nazwę wydarzenia.'
  else if (title.length > TITLE_MAX_LENGTH) errors.title = `Nazwa może mieć maks. ${TITLE_MAX_LENGTH} znaków.`

  const venue = draft.venue.trim()
  if (!venue) errors.venue = 'Podaj miejsce wydarzenia.'
  else if (venue.length > VENUE_MAX_LENGTH) errors.venue = `Miejsce może mieć maks. ${VENUE_MAX_LENGTH} znaków.`

  const startsAt = draft.startsAt ? new Date(draft.startsAt) : null
  if (!startsAt || Number.isNaN(startsAt.getTime())) errors.startsAt = 'Podaj datę i godzinę rozpoczęcia.'
  else if (startsAt <= now) errors.startsAt = 'Wydarzenie musi rozpoczynać się w przyszłości.'

  if (draft.rows.length === 0) errors.layout = 'Dodaj co najmniej jeden rząd.'

  const seen = new Set<string>()
  for (const r of draft.rows) {
    const rowErrors: RowErrors = {}
    const label = normalizeRowLabel(r.row)
    if (!label) rowErrors.row = 'Podaj oznaczenie rzędu.'
    else if (label.length > ROW_LABEL_MAX_LENGTH) rowErrors.row = `Maks. ${ROW_LABEL_MAX_LENGTH} znaków.`
    else if (seen.has(label)) rowErrors.row = `Rząd ${label} już istnieje.`
    seen.add(label)

    if (parseSeatCount(r.seatCount) === null) rowErrors.seatCount = `Liczba miejsc: 1–${MAX_SEATS_PER_ROW}.`
    if (parsePrice(r.price) === null) rowErrors.price = 'Cena musi być liczbą ≥ 0 (maks. 2 miejsca po przecinku).'

    if (Object.keys(rowErrors).length) errors.rows[r.key] = rowErrors
  }

  const { totalSeats } = summarizeLayout(draft.rows)
  if (totalSeats > MAX_TOTAL_SEATS) {
    errors.layout = `Wydarzenie może mieć maks. ${MAX_TOTAL_SEATS} miejsc (obecnie ${totalSeats}).`
  }

  return errors
}

export const hasErrors = (errors: DraftErrors) =>
  !!(errors.title || errors.venue || errors.startsAt || errors.layout || Object.keys(errors.rows).length)

/** `<input type="datetime-local">` value (browser local time, minute precision) -> ISO 8601 instant. */
export const fromDateTimeLocal = (value: string) => new Date(value).toISOString()

/** ISO 8601 instant -> `<input type="datetime-local">` value in the browser's local time ("YYYY-MM-DDTHH:mm"). */
export function toDateTimeLocal(iso: string): string {
  const d = new Date(iso)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`
}

/** Builds the API payload. Call only for a draft that passed `validateDraft`. */
export function toCreateEventRequest(draft: EventDraft): CreateEventRequest {
  return {
    title: draft.title.trim(),
    venue: draft.venue.trim(),
    startsAt: fromDateTimeLocal(draft.startsAt),
    rows: draft.rows.map(r => ({
      row: normalizeRowLabel(r.row),
      seatCount: parseSeatCount(r.seatCount) ?? 0,
      price: parsePrice(r.price) ?? 0,
    })),
  }
}
