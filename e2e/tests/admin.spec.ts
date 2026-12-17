import { ADMIN_USER, uniqueSuffix } from '../fixtures/api'
import { expect, loginAs, seat, seatMap, test } from '../fixtures/test'

/** Value for <input type="datetime-local">: N days from now at 19:30. */
function datetimeLocalInDays(days: number): string {
  const d = new Date(Date.now() + days * 24 * 60 * 60 * 1000)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T19:30`
}

test.describe('Admin', () => {
  test('admin creates an event via the form and lands on its seat map', async ({ page }) => {
    const title = `E2E Admin Gala ${uniqueSuffix()}`
    const venue = 'Test Hall, Kraków'

    await loginAs(page, ADMIN_USER)
    await page.getByRole('link', { name: 'New event' }).click()
    await expect(page).toHaveURL(/\/admin\/events\/new$/)
    await expect(page.getByRole('heading', { level: 1, name: 'New event' })).toBeVisible()

    const submit = page.getByRole('button', { name: 'Create event' })

    await test.step('empty form is rejected client-side', async () => {
      await submit.click()
      await expect(page.getByText('Enter the event name.')).toBeVisible()
      await expect(page.getByLabel('Name', { exact: true })).toHaveAttribute('aria-invalid', 'true')
      await expect(page).toHaveURL(/\/admin\/events\/new$/)
    })

    await test.step('fill in details and layout - preview updates live', async () => {
      await page.getByLabel('Name', { exact: true }).fill(title)
      await page.getByLabel('Venue', { exact: true }).fill(venue)
      await page.getByLabel('Date and time').fill(datetimeLocalInDays(21))
      // Default layout: rows A and B with 10 seats each. Shrink A to 6 seats and change B's price.
      await page.getByLabel('Seats in row 1').fill('6')
      await page.getByLabel('Price in row 2').fill('80')
      await expect(page.getByTestId('total-seats')).toHaveText(/^16\b/)
      await expect(page.getByLabel('Name', { exact: true })).not.toHaveAttribute('aria-invalid', 'true')
    })

    await test.step('submit - redirected to the new seat map', async () => {
      await submit.click()
      await expect(page).toHaveURL(/\/events\/[0-9a-f-]{36}$/)
      await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible()
      await expect(page.getByText(venue)).toBeVisible()
      await expect(seatMap(page).locator('button.seat')).toHaveCount(16)
      await expect(seat(page, 'A6')).toBeVisible()
      await expect(seat(page, 'A7')).toHaveCount(0)
      await expect(seat(page, 'B1')).toHaveAttribute('title', /^B1 · PLN\s*80\.00$/)
    })

    await test.step('the audit log says who created it', async () => {
      await page.getByRole('link', { name: 'Audit log' }).click()
      await page.getByLabel('Entry type').selectOption({ label: 'Event created' })
      const entry = page.getByRole('listitem').filter({ hasText: title })
      await expect(entry).toContainText('16 seats')
      await expect(entry).toContainText(ADMIN_USER.email)
    })
  })

  test('customer has no admin link and cannot open the admin page', async ({ customerPage: page }) => {
    await expect(page.getByRole('link', { name: 'My reservations' })).toBeVisible()
    await expect(page.getByRole('link', { name: 'New event' })).toHaveCount(0)

    await page.goto('/admin/events/new')
    await expect(page).toHaveURL(/\/$/)
    await expect(page.getByRole('heading', { level: 1, name: 'Upcoming events' })).toBeVisible()
  })
})
