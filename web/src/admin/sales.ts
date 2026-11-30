import { ApiError } from '../api/client'
import type { DailySales, EventStatus } from '../api/types'
import { formatDay, pluralize } from '../format'

export const seatsLabel = (count: number) => `${count} ${pluralize(count, ['miejsce', 'miejsca', 'miejsc'])}`

/** Status badge of an event in the sales views; a scheduled event that already started counts as past. */
export function eventBadge(status: EventStatus, startsAt: string, now = Date.now()): { label: string; className: string } {
  if (status === 'Cancelled') return { label: 'Odwołane', className: 'badge danger' }
  return Date.parse(startsAt) <= now
    ? { label: 'Odbyło się', className: 'badge sold' }
    : { label: 'Zaplanowane', className: 'badge' }
}

/** The API answers in English - the two errors an admin can expect here get a Polish message. */
export function salesErrorMessage(error: unknown): string {
  if (error instanceof ApiError && error.status === 403) return 'Raporty sprzedaży są dostępne tylko dla administratorów.'
  if (error instanceof ApiError && error.status === 404) return 'Nie znaleziono wydarzenia.'
  return (error as Error).message
}

/** Gridline values for a column chart: 0 and evenly spaced round steps (1, 2 or 5 × 10^n) up to at least `max`. */
export function axisTicks(max: number): number[] {
  const top = Math.max(max, 1)
  const rough = top / 3
  const magnitude = 10 ** Math.floor(Math.log10(rough))
  // Counts are whole numbers, so the step never goes below 1.
  const step = Math.max(1, [1, 2, 5, 10].map(m => m * magnitude).find(s => s >= rough)!)
  return Array.from({ length: Math.ceil(top / step) + 1 }, (_, i) => i * step)
}

/** One column of the daily chart: a day with sales, or a day without any between two of them (`sales` is null). */
export interface ChartDay {
  date: string
  sales: DailySales | null
}

const DAY_MS = 86_400_000
/** Longer periods would squeeze a calendar axis into hairlines - then only the days with sales are drawn. */
export const MAX_CALENDAR_DAYS = 92

/**
 * Lays the sales days (ascending "YYYY-MM-DD") out on a continuous calendar, so the gaps between the bars show
 * the days nothing was sold, instead of making a slow week look like a busy one.
 */
export function chartDays(days: DailySales[]): ChartDay[] {
  if (days.length === 0) return []
  const first = Date.parse(days[0].date)
  const span = Math.round((Date.parse(days[days.length - 1].date) - first) / DAY_MS) + 1
  if (!(span >= days.length && span <= MAX_CALENDAR_DAYS)) return days.map(d => ({ date: d.date, sales: d }))

  const byDate = new Map(days.map(d => [d.date, d]))
  return Array.from({ length: span }, (_, i) => {
    const date = new Date(first + i * DAY_MS).toISOString().slice(0, 10)
    return { date, sales: byDate.get(date) ?? null }
  })
}

/** Text alternative of the daily chart (`days` must not be empty): total, period and the best day. */
export function dailySalesSummary(days: DailySales[]): string {
  const total = days.reduce((sum, d) => sum + d.seats, 0)
  if (days.length === 1) return `Sprzedaż dzienna: ${seatsLabel(total)}, ${formatDay(days[0].date)}.`

  const best = days.reduce((top, d) => (d.seats > top.seats ? d : top))
  return `Sprzedaż dzienna: ${seatsLabel(total)} w ${days.length} dniach, `
    + `od ${formatDay(days[0].date)} do ${formatDay(days[days.length - 1].date)}. `
    + `Najlepszy dzień: ${formatDay(best.date)} (${seatsLabel(best.seats)}).`
}
