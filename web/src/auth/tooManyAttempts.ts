import { ApiError } from '../api/client'
import { pluralize } from '../format'

/** Message for a blocked account (too many wrong passwords), null for any other error. */
export function tooManyAttemptsMessage(error: unknown): string | null {
  if (!(error instanceof ApiError) || error.problem.code !== 'User.TooManyAttempts') return null
  const minutes = Math.max(1, Math.ceil((error.problem.retryAfterSeconds ?? 0) / 60))
  return `Za dużo nieudanych prób dla tego konta. Spróbuj ponownie za ${minutes} `
    + `${pluralize(minutes, ['minutę', 'minuty', 'minut'])} albo ustaw nowe hasło przez e-mail.`
}
