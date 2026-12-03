import { describe, expect, it } from 'vitest'
import {
  fromDateTimeLocal, hasErrors, nextRowLabel, parsePrice, summarizeLayout, toCreateEventRequest, toDateTimeLocal, validateDraft,
  type EventDraft, type RowDraft,
} from './eventDraft'

const now = new Date('2030-01-01T12:00:00')
const row = (key: number, label: string, seatCount = '10', price = '100'): RowDraft => ({ key, row: label, seatCount, price })
const draft = (rows: RowDraft[]): EventDraft => ({ title: 'Koncert', venue: 'Hala', startsAt: '2030-02-01T19:00', rows })

describe('eventDraft', () => {
  it('accepts a valid draft', () => {
    expect(hasErrors(validateDraft(draft([row(0, 'A'), row(1, 'B')]), now))).toBe(false)
  })

  it('treats row labels case- and whitespace-insensitively, like the server', () => {
    const errors = validateDraft(draft([row(0, 'a'), row(1, ' A ')]), now)
    expect(errors.rows[1]).toEqual({ row: 'Rząd A już istnieje.' })
    expect(errors.rows[0]).toBeUndefined()
  })

  it('enforces the 2000 seat limit and requires at least one row', () => {
    const rows = Array.from({ length: 21 }, (_, i) => row(i, `R${i}`, '100'))
    expect(validateDraft(draft(rows), now).layout).toBe('Wydarzenie może mieć maks. 2000 miejsc (obecnie 2100).')
    expect(validateDraft(draft(rows.slice(0, 20)), now).layout).toBeUndefined()
    expect(validateDraft(draft([]), now).layout).toBe('Dodaj co najmniej jeden rząd.')
  })

  it('parses prices with a comma and rejects negatives / extra decimals', () => {
    expect(parsePrice('49,90')).toBe(49.9)
    expect(parsePrice('0')).toBe(0)
    expect(parsePrice('-1')).toBeNull()
    expect(parsePrice('1.999')).toBeNull()
  })

  it('summarizes only valid rows and builds the request', () => {
    const rows = [row(0, ' b ', '5', '10,50'), row(1, 'C', 'abc', '20')]
    expect(summarizeLayout(rows)).toEqual({ totalSeats: 5, capacityValue: 52.5 })
    expect(toCreateEventRequest(draft(rows.slice(0, 1)))).toEqual({
      title: 'Koncert', venue: 'Hala', startsAt: new Date('2030-02-01T19:00').toISOString(),
      rows: [{ row: 'B', seatCount: 5, price: 10.5 }],
    })
  })

  it('converts between ISO instants and datetime-local values in local time', () => {
    const local = '2030-02-01T19:05'
    const iso = fromDateTimeLocal(local)
    expect(iso).toBe(new Date(2030, 1, 1, 19, 5).toISOString())
    expect(toDateTimeLocal(iso)).toBe(local)
  })

  it('suggests the next row label', () => {
    expect(nextRowLabel([])).toBe('A')
    expect(nextRowLabel([row(0, 'c')])).toBe('D')
    expect(nextRowLabel([row(0, 'VIP')])).toBe('')
  })
})
