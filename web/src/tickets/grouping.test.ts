import { describe, expect, it } from 'vitest'
import type { MyTicket } from '../api/types'
import { groupByEvent } from './grouping'

const base: MyTicket = {
  ticketId: 't1', eventId: 'e1', eventTitle: 'Concert', venue: 'Hala Stulecia', startsAt: '2030-06-01T18:00:00Z',
  eventStatus: 'Scheduled', code: 'ABCDEFGH2345', seatLabel: 'A10', price: 100, checkedInAt: null,
  qrToken: 'token-1', receivedFrom: null,
}

describe('groupByEvent', () => {
  it('orders events by start and seats naturally', () => {
    const groups = groupByEvent([
      { ...base, ticketId: 't3', eventId: 'e2', eventTitle: 'Theatre', startsAt: '2030-07-01T18:00:00Z' },
      base,
      { ...base, ticketId: 't2', seatLabel: 'A2' },
    ])

    expect(groups.map(g => g.title)).toEqual(['Concert', 'Theatre'])
    expect(groups[0].tickets.map(t => t.seatLabel)).toEqual(['A2', 'A10'])
  })
})
