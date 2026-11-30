import { describe, expect, it } from 'vitest'
import { ApiError } from '../api/client'
import type { DailySales } from '../api/types'
import { axisTicks, chartDays, dailySalesSummary, eventBadge, salesErrorMessage } from './sales'

const day = (date: string, seats: number): DailySales => ({ date, seats, revenue: seats * 100 })

describe('sales', () => {
  it('picks round axis steps that cover the highest bar', () => {
    expect(axisTicks(0)).toEqual([0, 1])
    expect(axisTicks(1)).toEqual([0, 1])
    expect(axisTicks(4)).toEqual([0, 2, 4])
    expect(axisTicks(7)).toEqual([0, 5, 10])
    expect(axisTicks(120)).toEqual([0, 50, 100, 150])
    expect(axisTicks(2000)).toEqual([0, 1000, 2000])
  })

  it('spaces the sales days on a calendar, leaving the days without sales empty', () => {
    // Across the end of daylight saving time (25 Oct) and a month boundary.
    const days = [day('2026-10-24', 2), day('2026-10-27', 1), day('2026-11-01', 3)]

    const columns = chartDays(days)

    expect(columns).toHaveLength(9)
    expect(columns[1]).toEqual({ date: '2026-10-25', sales: null })
    expect(columns.filter(c => c.sales).map(c => c.sales)).toEqual(days)
    expect(columns.at(-1)?.date).toBe('2026-11-01')
  })

  it('draws only the sales days when the period is too long for a calendar axis', () => {
    const days = [day('2026-01-02', 1), day('2026-12-30', 4)]

    expect(chartDays(days)).toEqual([{ date: '2026-01-02', sales: days[0] }, { date: '2026-12-30', sales: days[1] }])
    expect(chartDays([])).toEqual([])
  })

  it('summarises the chart for screen readers', () => {
    expect(dailySalesSummary([day('2026-11-01', 1)])).toBe('Sprzedaż dzienna: 1 miejsce, 1 lis 2026.')
    expect(dailySalesSummary([day('2026-11-01', 3), day('2026-11-03', 22)])).toBe(
      'Sprzedaż dzienna: 25 miejsc w 2 dniach, od 1 lis 2026 do 3 lis 2026. Najlepszy dzień: 3 lis 2026 (22 miejsca).',
    )
  })

  it('labels cancelled, past and upcoming events', () => {
    const now = Date.parse('2026-11-24T12:00:00Z')

    expect(eventBadge('Cancelled', '2026-12-01T18:00:00Z', now)).toEqual({ label: 'Odwołane', className: 'badge danger' })
    expect(eventBadge('Scheduled', '2026-11-20T18:00:00Z', now).label).toBe('Odbyło się')
    expect(eventBadge('Scheduled', '2026-12-01T18:00:00Z', now).label).toBe('Zaplanowane')
  })

  it('explains the expected API errors in Polish', () => {
    expect(salesErrorMessage(new ApiError(404, { title: 'Not Found' }))).toBe('Nie znaleziono wydarzenia.')
    expect(salesErrorMessage(new ApiError(403, {}))).toBe('Raporty sprzedaży są dostępne tylko dla administratorów.')
    expect(salesErrorMessage(new ApiError(500, { detail: 'Boom.' }))).toBe('Boom.')
    expect(salesErrorMessage(new TypeError('Failed to fetch'))).toBe('Failed to fetch')
  })
})
