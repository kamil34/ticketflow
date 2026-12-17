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

  it('picks the English plural form', () => {
    const seats = (n: number) => `${n} ${pluralize(n, ['seat', 'seats'])}`
    expect([0, 1, 2, 21].map(seats)).toEqual(['0 seats', '1 seat', '2 seats', '21 seats'])
  })

  it('formats calendar days', () => {
    expect(formatDay('2026-11-01')).toBe('1 Nov 2026')
    expect(formatShortDay('2026-11-01')).toBe('1 Nov')
  })
})
