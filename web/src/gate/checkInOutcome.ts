import { ApiError } from '../api/client'
import type { CheckInResult } from '../api/types'
import { formatDate, formatTime } from '../format'

export type CheckInOutcome =
  | { kind: 'admitted'; result: CheckInResult }
  | { kind: 'rejected'; title: string; detail?: string }

/** Turns an API error into the short, unambiguous message a gate operator needs at a glance. */
export function rejectionFrom(error: unknown): CheckInOutcome {
  if (!(error instanceof ApiError)) {
    return { kind: 'rejected', title: 'No connection', detail: 'Couldn’t check the ticket - try again.' }
  }

  const { problem } = error
  switch (problem.code) {
    case 'Ticket.AlreadyCheckedIn':
      return {
        kind: 'rejected',
        title: 'Ticket already used',
        detail: problem.checkedInAt ? `Admitted at ${formatTime(problem.checkedInAt)}.` : undefined,
      }
    case 'Ticket.InvalidToken':
      return { kind: 'rejected', title: 'Invalid code', detail: 'The code is damaged or forged.' }
    case 'Ticket.NotFound':
      return { kind: 'rejected', title: 'Ticket doesn’t exist' }
    case 'Ticket.WrongEvent':
      return { kind: 'rejected', title: 'Ticket for another event', detail: 'Check the gate’s selected event.' }
    case 'Ticket.CheckInNotOpen':
      return {
        kind: 'rejected',
        title: 'Entry not open yet',
        detail: problem.opensAt ? `Gates open ${formatDate(problem.opensAt)}.` : undefined,
      }
    case 'Ticket.CheckInClosed':
      return { kind: 'rejected', title: 'Entry closed', detail: 'The entry window for this event is over.' }
    default:
      return { kind: 'rejected', title: 'Rejected', detail: error.message }
  }
}
