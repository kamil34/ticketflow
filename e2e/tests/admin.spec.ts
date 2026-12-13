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
    const venue = 'Hala Testowa, Kraków'

    await loginAs(page, ADMIN_USER)
    await page.getByRole('link', { name: 'Nowe wydarzenie' }).click()
    await expect(page).toHaveURL(/\/admin\/events\/new$/)
    await expect(page.getByRole('heading', { level: 1, name: 'Nowe wydarzenie' })).toBeVisible()

    const submit = page.getByRole('button', { name: 'Utwórz wydarzenie' })

    await test.step('empty form is rejected client-side', async () => {
      await submit.click()
      await expect(page.getByText('Podaj nazwę wydarzenia.')).toBeVisible()
      await expect(page.getByLabel('Nazwa', { exact: true })).toHaveAttribute('aria-invalid', 'true')
      await expect(page).toHaveURL(/\/admin\/events\/new$/)
    })

    await test.step('fill in details and layout - preview updates live', async () => {
      await page.getByLabel('Nazwa', { exact: true }).fill(title)
      await page.getByLabel('Miejsce', { exact: true }).fill(venue)
      await page.getByLabel('Data i godzina').fill(datetimeLocalInDays(21))
      // Default layout: rows A and B with 10 seats each. Shrink A to 6 seats and change B's price.
      await page.getByLabel('Liczba miejsc w rzędzie 1').fill('6')
      await page.getByLabel('Cena w rzędzie 2').fill('80')
      await expect(page.getByTestId('total-seats')).toHaveText(/^16\b/)
      await expect(page.getByLabel('Nazwa', { exact: true })).not.toHaveAttribute('aria-invalid', 'true')
    })

    await test.step('submit - redirected to the new seat map', async () => {
      await submit.click()
      await expect(page).toHaveURL(/\/events\/[0-9a-f-]{36}$/)
      await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible()
      await expect(page.getByText(venue)).toBeVisible()
      await expect(seatMap(page).locator('button.seat')).toHaveCount(16)
      await expect(seat(page, 'A6')).toBeVisible()
      await expect(seat(page, 'A7')).toHaveCount(0)
      await expect(seat(page, 'B1')).toHaveAttribute('title', /^B1 · 80,00\s*zł$/)
    })

    await test.step('the audit log says who created it', async () => {
      await page.getByRole('link', { name: 'Dziennik' }).click()
      await page.getByLabel('Rodzaj wpisu').selectOption({ label: 'Utworzenie wydarzenia' })
      const entry = page.getByRole('listitem').filter({ hasText: title })
      await expect(entry).toContainText('16 seats')
      await expect(entry).toContainText(ADMIN_USER.email)
    })
  })

  test('customer has no admin link and cannot open the admin page', async ({ customerPage: page }) => {
    await expect(page.getByRole('link', { name: 'Moje rezerwacje' })).toBeVisible()
    await expect(page.getByRole('link', { name: 'Nowe wydarzenie' })).toHaveCount(0)

    await page.goto('/admin/events/new')
    await expect(page).toHaveURL(/\/$/)
    await expect(page.getByRole('heading', { level: 1, name: 'Nadchodzące wydarzenia' })).toBeVisible()
  })
})
