import { describe, expect, it } from 'vitest'
import { formatDay, formatShare, formatShortDay, pluralize } from './format'

describe('format', () => {
  it('rounds shares down, so only a full hall reads 100%', () => {
    expect(formatShare(120, 200)).toBe('60%')
    expect(formatShare(29, 100)).toBe('29%')
    expect(formatShare(199, 200)).toBe('99%')
    expect(formatShare(200, 200)).toBe('100%')
    expect(formatShare(0, 0)).toBeNull()
  })

  it('picks the Polish plural form', () => {
    const seats = (n: number) => `${n} ${pluralize(n, ['miejsce', 'miejsca', 'miejsc'])}`
    expect([0, 1, 2, 4, 5, 12, 22, 25].map(seats)).toEqual([
      '0 miejsc', '1 miejsce', '2 miejsca', '4 miejsca', '5 miejsc', '12 miejsc', '22 miejsca', '25 miejsc',
    ])
  })

  it('formats calendar days', () => {
    expect(formatDay('2026-11-01')).toBe('1 lis 2026')
    expect(formatShortDay('2026-11-01')).toBe('1 lis')
  })
})
