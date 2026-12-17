import { ADMIN_USER } from '../fixtures/api'
import { expect, loginAs, openEvent, reservationCard, reserveSeats, test } from '../fixtures/test'

test.describe('Event cancellation', () => {
  test('admin cancels an event - the paid reservation is refunded by the worker and the buyer sees it live',
    async ({ customerPage: page, event, browser }, testInfo) => {
      await test.step('customer buys a seat', async () => {
        await openEvent(page, event)
        await reserveSeats(page, ['A1'])
        await expect(page).toHaveURL(/\/reservations$/)
        const card = reservationCard(page, event.title)
        await card.getByRole('button', { name: 'Pay (simulated)' }).click()
        await expect(card.getByText('Paid')).toBeVisible()
      })

      await test.step('admin cancels the event with a reason', async () => {
        const context = await browser.newContext({
          baseURL: testInfo.project.use.baseURL,
          locale: testInfo.project.use.locale,
          timezoneId: testInfo.project.use.timezoneId,
        })
        const admin = await context.newPage()
        await loginAs(admin, ADMIN_USER)
        await openEvent(admin, event)
        await admin.getByRole('button', { name: 'Cancel event' }).click()
        await admin.getByLabel(/Reason for cancelling/).fill('The artist is ill')
        await admin.getByRole('button', { name: 'Confirm cancellation' }).click()
        await expect(admin.getByRole('alert')).toContainText('Event cancelled')
        await expect(admin.getByRole('alert')).toContainText('The artist is ill')
        await context.close()
      })

      await test.step('worker refunds the reservation - the card updates without reload', async () => {
        const card = reservationCard(page, event.title)
        await expect(card.getByText('Refunded')).toBeVisible({ timeout: 60_000 })
        await expect(card.getByRole('listitem')).toHaveCount(0) // no tickets for a refunded reservation
      })

      await test.step('the event page is closed for reservations', async () => {
        await page.goto(`/events/${event.id}`)
        await expect(page.getByRole('alert')).toContainText('Event cancelled')
        await expect(page.getByRole('button', { name: 'Reserve', exact: true })).toHaveCount(0)
      })
    })
})
