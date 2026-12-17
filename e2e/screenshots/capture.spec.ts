import { expect, test, type Page } from '@playwright/test'
import { ADMIN_USER, DEMO_USER } from '../fixtures/api'
import { loginAs, reservationCard, reserveSeats, seat } from '../fixtures/test'

/**
 * Regenerates the README screenshots against a fresh `docker compose` stack (seeded demo data).
 * Not part of the E2E suite: run with `npx playwright test -c playwright.screenshots.config.ts`.
 */
const OUT = '../docs/screenshots'

async function openSeeded(page: Page, title: string) {
  await page.goto('/')
  await page.getByRole('link', { name: title }).click()
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible()
  await expect(seat(page, 'A1')).toBeVisible()
}

test('README screenshots', async ({ page, browser }) => {
  await page.setViewportSize({ width: 1280, height: 300 })
  await page.goto('/')
  await expect(page.getByRole('heading', { name: 'Upcoming events' })).toBeVisible()
  await expect(page.locator('.event-card').first()).toBeVisible()
  await page.screenshot({ path: `${OUT}/events.png` })

  await page.setViewportSize({ width: 1280, height: 760 })
  await loginAs(page, DEMO_USER)

  // A paid reservation with tickets...
  await openSeeded(page, 'New World Symphony')
  await reserveSeats(page, ['A1', 'A2'])
  await page.waitForURL('**/reservations')
  const paid = reservationCard(page, 'New World Symphony')
  await paid.getByRole('button', { name: 'Pay (simulated)' }).click()
  await expect(paid.getByText('Paid')).toBeVisible()
  await expect(paid.getByText(/^A1/).first()).toBeVisible()

  // ...and one waiting for payment, which holds B4-B6 on the seat map.
  await openSeeded(page, 'Stand-up: End of the Sprint')
  await reserveSeats(page, ['B4', 'B5', 'B6'])
  await page.waitForURL('**/reservations')
  await expect(reservationCard(page, 'Stand-up: End of the Sprint').getByText('Awaiting payment')).toBeVisible()

  await page.setViewportSize({ width: 1280, height: 720 })
  await page.screenshot({ path: `${OUT}/reservations.png` })

  await page.setViewportSize({ width: 1280, height: 760 })
  await openSeeded(page, 'Stand-up: End of the Sprint')
  for (const label of ['B10', 'C1']) await seat(page, label).click()
  await expect(seat(page, 'C1')).toHaveAttribute('aria-pressed', 'true')
  await page.mouse.move(0, 0)
  await page.screenshot({ path: `${OUT}/seat-map.png` })

  const adminContext = await browser.newContext({ viewport: { width: 1280, height: 1000 } })
  const admin = await adminContext.newPage()
  await loginAs(admin, ADMIN_USER)
  await admin.goto('/admin/events/new')
  await admin.getByLabel('Name', { exact: true }).fill('Concert: Jazz at the Old Cinema')
  await admin.getByLabel('Venue', { exact: true }).fill('Stare Kino, Kraków')
  await admin.getByLabel('Date and time').fill(`${new Date().getFullYear() + 1}-03-14T19:30`)
  // The form starts with some rows already; add until there are five, then set the prices.
  while (await admin.getByLabel('Price in row 5').count() === 0) {
    await admin.getByRole('button', { name: '+ Add row' }).click()
  }
  for (let i = 1; i <= 5; i++) await admin.getByLabel(`Price in row ${i}`).fill(i === 1 ? '150' : '120')
  await admin.getByLabel('Name', { exact: true }).focus()
  await admin.screenshot({ path: `${OUT}/admin-create-event.png` })
  await adminContext.close()
})
