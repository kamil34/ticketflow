import type { FullConfig } from '@playwright/test'
import { baseURL, TicketFlowApi, uniqueSuffix } from './fixtures/api'

/**
 * Runs once before all workers:
 *  - fails fast with a helpful message when the stack is not running,
 *  - registers ONE extra customer for the multi-user tests (registration is rate limited per IP).
 * Values are handed to the workers through environment variables.
 */
export default async function globalSetup(_config: FullConfig) {
  try {
    const response = await fetch(new URL('/api/events', baseURL()))
    if (!response.ok) throw new Error(`GET /api/events returned ${response.status}`)
  } catch (e) {
    throw new Error(
      `TicketFlow is not reachable at ${baseURL()} (${(e as Error).message}). ` +
      'Start it with `docker compose up -d --build` in the repository root or set BASE_URL.',
    )
  }

  if (!process.env.E2E_SECOND_USER_EMAIL) {
    const email = `e2e-${uniqueSuffix()}@ticketflow.local`
    const password = 'E2eTest1234!'
    const api = await TicketFlowApi.create()
    try {
      await api.register({ email, password, displayName: 'E2E Rival' })
    } finally {
      await api.dispose()
    }
    process.env.E2E_SECOND_USER_EMAIL = email
    process.env.E2E_SECOND_USER_PASSWORD = password
    process.env.E2E_SECOND_USER_NAME = 'E2E Rival'
  }
}
