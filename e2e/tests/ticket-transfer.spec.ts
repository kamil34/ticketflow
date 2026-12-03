import { uniqueSuffix } from '../fixtures/api'
import { expect, loginAs, openEvent, reservationCard, reserveSeats, test } from '../fixtures/test'

test.describe('Ticket transfer', () => {
  test('a buyer passes a ticket on and the friend finds it under "Moje bilety"', async ({ customerPage: page, event, api, browser }, testInfo) => {
    const friend = { email: `friend-${uniqueSuffix()}@test.local`, password: 'Kolega1Haslo', displayName: 'E2E Kolega' }
    await api.register(friend)

    await test.step('buy a seat and wait for the ticket', async () => {
      await openEvent(page, event)
      await reserveSeats(page, ['A1'])
      await expect(page).toHaveURL(/\/reservations$/)
      const card = reservationCard(page, event.title)
      await card.getByRole('button', { name: 'Zapłać (symulacja)' }).click()
      await expect(card.getByRole('button', { name: 'Przekaż bilet A1' })).toBeVisible({ timeout: 60_000 })
    })

    await test.step('pass it on to the friend', async () => {
      const card = reservationCard(page, event.title)
      await card.getByRole('button', { name: 'Przekaż bilet A1' }).click()
      await card.getByLabel('E-mail odbiorcy').fill(friend.email)
      await card.getByRole('button', { name: 'Przekaż bilet', exact: true }).click()
      await expect(card.getByText(/Przekazany/)).toBeVisible()
    })

    await test.step('the friend sees the ticket with its QR code', async () => {
      const context = await browser.newContext({
        baseURL: testInfo.project.use.baseURL,
        locale: testInfo.project.use.locale,
        timezoneId: testInfo.project.use.timezoneId,
      })
      const friendPage = await context.newPage()
      await loginAs(friendPage, friend)
      await friendPage.getByRole('link', { name: 'Moje bilety' }).click()
      await expect(friendPage.getByRole('heading', { name: 'Moje bilety' })).toBeVisible()
      await expect(friendPage.getByText(event.title).first()).toBeVisible()
      await expect(friendPage.getByText(/Od: Demo/)).toBeVisible()
      await context.close()
    })
  })
})
