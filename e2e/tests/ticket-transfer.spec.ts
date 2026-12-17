import { uniqueSuffix } from '../fixtures/api'
import { readLink } from '../fixtures/mail'
import { expect, loginAs, openEvent, reservationCard, reserveSeats, test } from '../fixtures/test'

test.describe('Ticket transfer', () => {
  test('a buyer passes a ticket on and the friend finds it under "My tickets"', async ({ customerPage: page, event, api, browser }, testInfo) => {
    const friend = { email: `friend-${uniqueSuffix()}@test.local`, password: 'Friend1Password', displayName: 'E2E Friend' }
    await api.register(friend)

    const context = await browser.newContext({
      baseURL: testInfo.project.use.baseURL,
      locale: testInfo.project.use.locale,
      timezoneId: testInfo.project.use.timezoneId,
    })
    const friendPage = await context.newPage()
    await test.step('the friend confirms the e-mail address', async () => {
      await friendPage.goto(await readLink(friend.email, '/verify-email'))
      await expect(friendPage).toHaveURL(/\/login$/) // the link alone is not enough
      await loginAs(friendPage, friend) // and returns to the link
      await friendPage.getByRole('button', { name: 'Confirm address' }).click()
      await expect(friendPage.getByText(`Address ${friend.email} is confirmed.`)).toBeVisible()
    })

    await test.step('buy a seat and wait for the ticket', async () => {
      await openEvent(page, event)
      await reserveSeats(page, ['A1'])
      await expect(page).toHaveURL(/\/reservations$/)
      const card = reservationCard(page, event.title)
      await card.getByRole('button', { name: 'Pay (simulated)' }).click()
      await expect(card.getByRole('button', { name: 'Pass on ticket A1' })).toBeVisible({ timeout: 60_000 })
    })

    await test.step('pass it on to the friend', async () => {
      const card = reservationCard(page, event.title)
      await card.getByRole('button', { name: 'Pass on ticket A1' }).click()
      await card.getByLabel('Recipient’s e-mail').fill(friend.email)
      await card.getByRole('button', { name: 'Pass on ticket', exact: true }).click()
      await expect(card.getByText(/Passed on/)).toBeVisible()
    })

    await test.step('the friend sees the ticket with its QR code', async () => {
      await friendPage.getByRole('link', { name: 'My tickets' }).click()
      await expect(friendPage.getByRole('heading', { name: 'My tickets' })).toBeVisible()
      await expect(friendPage.getByText(event.title).first()).toBeVisible()
      await expect(friendPage.getByText(/From: Demo/)).toBeVisible()
      await context.close()
    })
  })
})
