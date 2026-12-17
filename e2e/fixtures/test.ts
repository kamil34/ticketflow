import { test as base, expect, type Locator, type Page } from '@playwright/test'
import { ADMIN_USER, DEMO_USER, TicketFlowApi, type CreatedEvent, type Credentials } from './api'

// ---------- UI helpers ----------

/**
 * Logs in through the login form. Deliberately does not touch storage: the access token lives in memory
 * and the refresh token in an httpOnly cookie, so there is nothing to inject anyway.
 */
export async function loginAs(page: Page, user: Credentials) {
  if (!page.url().includes('/login')) await page.goto('/login')
  await page.getByLabel('E-mail').fill(user.email)
  await page.getByLabel('Password').fill(user.password)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(page.getByRole('button', { name: /^Sign out \(/ })).toBeVisible()
}

/** A seat on the seat map, e.g. seat(page, 'A1'). Seat buttons carry title "A1 · PLN 50.00". */
export const seat = (page: Page, label: string): Locator => page.locator(`button.seat[title^="${label} ·"]`)

export const seatMap = (page: Page): Locator => page.getByRole('grid', { name: 'Seat map' })

/**
 * Resolves once the SignalR hub (/hubs/events, JSON protocol over WebSockets) has completed an invocation
 * (the seat map subscription), so live-update assertions don't race the connection set-up.
 * Best effort: never rejects - if the protocol details change, tests just lose this extra synchronisation.
 */
export function waitForHubSubscription(page: Page, timeout = 15_000): Promise<void> {
  return page
    .waitForEvent('websocket', { predicate: ws => ws.url().includes('/hubs/events'), timeout })
    .then(ws => ws.waitForEvent('framereceived', {
      predicate: frame => typeof frame.payload === 'string' && frame.payload.includes('"type":3'),
      timeout,
    }))
    .then(() => undefined, () => undefined)
}

export async function openEvent(
  page: Page,
  event: Pick<CreatedEvent, 'id' | 'title'>,
  { waitForLive = false }: { waitForLive?: boolean } = {},
) {
  const subscribed = waitForLive ? waitForHubSubscription(page) : Promise.resolve()
  await page.goto(`/events/${event.id}`)
  await expect(page.getByRole('heading', { level: 1, name: event.title })).toBeVisible()
  await expect(seatMap(page).locator('button.seat').first()).toBeVisible()
  await subscribed
}

/** Selects seats on the open seat map and submits the reservation. */
export async function reserveSeats(page: Page, labels: string[]) {
  for (const label of labels) {
    await seat(page, label).click()
    await expect(seat(page, label)).toHaveAttribute('aria-pressed', 'true')
  }
  await page.getByRole('button', { name: 'Reserve' }).click()
}

/** Reservation card on /reservations for the given event (the demo account collects many over time). */
export const reservationCard = (page: Page, eventTitle: string): Locator =>
  page.getByRole('article').filter({ has: page.getByRole('heading', { name: eventTitle }) })

// ---------- Fixtures ----------

interface WorkerFixtures {
  api: TicketFlowApi
  /** Admin access token, obtained once per worker (auth endpoints are rate limited). */
  adminToken: string
  /** Customer registered once per run in global-setup - the "other user" in multi-user tests. */
  secondUser: Credentials
}

interface TestFixtures {
  /** Fresh event (row A: 8 seats x PLN 50) created through the API for this test only. */
  event: CreatedEvent
  /** `page` logged in as the seeded demo customer. */
  customerPage: Page
  /** A second, isolated browser context logged in as `secondUser`. */
  rivalPage: Page
}

export const test = base.extend<TestFixtures, WorkerFixtures>({
  api: [async ({}, use) => {
    const api = await TicketFlowApi.create()
    await use(api)
    await api.dispose()
  }, { scope: 'worker' }],

  adminToken: [async ({ api }, use) => {
    await use(await api.login(ADMIN_USER))
  }, { scope: 'worker' }],

  secondUser: [async ({}, use) => {
    const email = process.env.E2E_SECOND_USER_EMAIL
    const password = process.env.E2E_SECOND_USER_PASSWORD
    if (!email || !password) throw new Error('Second user missing - global-setup did not run?')
    await use({ email, password, displayName: process.env.E2E_SECOND_USER_NAME ?? 'E2E Rival' })
  }, { scope: 'worker' }],

  event: async ({ api, adminToken }, use) => {
    await use(await api.createEvent(adminToken))
  },

  customerPage: async ({ page }, use) => {
    await loginAs(page, DEMO_USER)
    await use(page)
  },

  rivalPage: async ({ browser, secondUser }, use, testInfo) => {
    const context = await browser.newContext({
      baseURL: testInfo.project.use.baseURL,
      locale: testInfo.project.use.locale,
      timezoneId: testInfo.project.use.timezoneId,
    })
    if (testInfo.retry > 0) await context.tracing.start({ screenshots: true, snapshots: true })
    const page = await context.newPage()
    await loginAs(page, secondUser)
    await use(page)
    if (testInfo.retry > 0) await context.tracing.stop({ path: testInfo.outputPath('rival-trace.zip') })
    await context.close()
  },
})

export { expect }
