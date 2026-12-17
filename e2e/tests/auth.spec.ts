import { DEMO_USER } from '../fixtures/api'
import { expect, loginAs, openEvent, seat, test } from '../fixtures/test'

test.describe('Authentication', () => {
  test('wrong password shows an error and keeps the user logged out', async ({ page }) => {
    await page.goto('/login')
    await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()

    await page.getByLabel('E-mail').fill(DEMO_USER.email)
    await page.getByLabel('Password').fill('WrongPassword1!')
    await page.getByRole('button', { name: 'Sign in', exact: true }).click()

    await expect(page.getByText(/invalid email or password/i)).toBeVisible()
    await expect(page).toHaveURL(/\/login$/)
    await expect(page.getByRole('button', { name: /^Sign out \(/ })).toHaveCount(0)
    await expect(page.getByRole('link', { name: 'My reservations' })).toHaveCount(0)
  })

  test('anonymous user is sent to login when reserving and returns to the event afterwards', async ({ page, event }) => {
    await openEvent(page, event)
    await seat(page, 'A2').click()
    await page.getByRole('button', { name: 'Reserve', exact: true }).click()

    await expect(page).toHaveURL(/\/login$/)
    await loginAs(page, DEMO_USER)

    await expect(page).toHaveURL(new RegExp(`/events/${event.id}$`))
    await expect(page.getByRole('heading', { level: 1, name: event.title })).toBeVisible()
    // Nothing was reserved on the way.
    await expect(seat(page, 'A2')).toHaveClass(/\bavailable\b/)
  })

  test('reservations page requires login', async ({ page }) => {
    await page.goto('/reservations')
    await expect(page).toHaveURL(/\/login$/)
    await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
  })
})
