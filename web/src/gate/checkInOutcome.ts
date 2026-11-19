import { ApiError } from '../api/client'
import type { CheckInResult } from '../api/types'
import { formatDate, formatTime } from '../format'

export type CheckInOutcome =
  | { kind: 'admitted'; result: CheckInResult }
  | { kind: 'rejected'; title: string; detail?: string }

/** Turns an API error into the short, unambiguous message a gate operator needs at a glance. */
export function rejectionFrom(error: unknown): CheckInOutcome {
  if (!(error instanceof ApiError)) {
    return { kind: 'rejected', title: 'Brak połączenia', detail: 'Nie udało się sprawdzić biletu - spróbuj ponownie.' }
  }

  const { problem } = error
  switch (problem.code) {
    case 'Ticket.AlreadyCheckedIn':
      return {
        kind: 'rejected',
        title: 'Bilet już wykorzystany',
        detail: problem.checkedInAt ? `Wejście zarejestrowano o ${formatTime(problem.checkedInAt)}.` : undefined,
      }
    case 'Ticket.InvalidToken':
      return { kind: 'rejected', title: 'Nieprawidłowy kod', detail: 'Kod jest uszkodzony lub podrobiony.' }
    case 'Ticket.NotFound':
      return { kind: 'rejected', title: 'Bilet nie istnieje' }
    case 'Ticket.WrongEvent':
      return { kind: 'rejected', title: 'Bilet na inne wydarzenie', detail: 'Sprawdź wybrane wydarzenie bramki.' }
    case 'Ticket.CheckInNotOpen':
      return {
        kind: 'rejected',
        title: 'Wejście jeszcze nieotwarte',
        detail: problem.opensAt ? `Bramki otwierają się ${formatDate(problem.opensAt)}.` : undefined,
      }
    case 'Ticket.CheckInClosed':
      return { kind: 'rejected', title: 'Wejście zamknięte', detail: 'Okno wpuszczania na to wydarzenie minęło.' }
    default:
      return { kind: 'rejected', title: 'Odrzucono', detail: error.message }
  }
}
