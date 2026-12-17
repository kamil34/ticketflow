import { ApiError } from '../api/client'
import { pluralize } from '../format'

/** Message for a blocked account (too many wrong passwords), null for any other error. */
export function tooManyAttemptsMessage(error: unknown): string | null {
  if (!(error instanceof ApiError) || error.problem.code !== 'User.TooManyAttempts') return null
  const minutes = Math.max(1, Math.ceil((error.problem.retryAfterSeconds ?? 0) / 60))
  return `Too many wrong passwords for this account. Try again in ${minutes} `
    + `${pluralize(minutes, ['minute', 'minutes'])} or set a new password by e-mail.`
}
