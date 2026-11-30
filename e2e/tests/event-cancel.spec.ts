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
        await card.getByRole('button', { name: 'Zapłać (symulacja)' }).click()
        await expect(card.getByText('Opłacona')).toBeVisible()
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
        await admin.getByRole('button', { name: 'Odwołaj wydarzenie' }).click()
        await admin.getByLabel(/Powód odwołania/).fill('Artysta zachorował')
        await admin.getByRole('button', { name: 'Potwierdź odwołanie' }).click()
        await expect(admin.getByRole('alert')).toContainText('Wydarzenie odwołane')
        await expect(admin.getByRole('alert')).toContainText('Artysta zachorował')
        await context.close()
      })

      await test.step('worker refunds the reservation - the card updates without reload', async () => {
        const card = reservationCard(page, event.title)
        await expect(card.getByText('Zwrócona')).toBeVisible({ timeout: 60_000 })
        await expect(card.getByRole('listitem')).toHaveCount(0) // no tickets for a refunded reservation
      })

      await test.step('the event page is closed for reservations', async () => {
        await page.goto(`/events/${event.id}`)
        await expect(page.getByRole('alert')).toContainText('Wydarzenie odwołane')
        await expect(page.getByRole('button', { name: 'Zarezerwuj' })).toHaveCount(0)
      })
    })
})
