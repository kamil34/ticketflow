import type { MyTicket } from '../api/types'

export interface EventGroup {
  eventId: string
  title: string
  venue: string
  startsAt: string
  cancelled: boolean
  tickets: MyTicket[]
}

/** Groups tickets by event, soonest event first; seats in natural order (A2 before A10). */
export function groupByEvent(tickets: MyTicket[]): EventGroup[] {
  const sorted = [...tickets].sort((a, b) =>
    a.startsAt.localeCompare(b.startsAt)
    || a.eventId.localeCompare(b.eventId)
    || a.seatLabel.localeCompare(b.seatLabel, 'pl', { numeric: true }))
  const groups: EventGroup[] = []
  for (const t of sorted) {
    const last = groups.at(-1)
    if (last?.eventId === t.eventId) {
      last.tickets.push(t)
    } else {
      groups.push({
        eventId: t.eventId, title: t.eventTitle, venue: t.venue, startsAt: t.startsAt,
        cancelled: t.eventStatus === 'Cancelled', tickets: [t],
      })
    }
  }
  return groups
}
