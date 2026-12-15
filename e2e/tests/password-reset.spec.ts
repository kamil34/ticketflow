import { uniqueSuffix } from '../fixtures/api'
import { expectMail, readLink } from '../fixtures/mail'
import { expect, loginAs, test } from '../fixtures/test'

test.describe('Password reset', () => {
  test('a user who forgot the password gets an e-mail link, sets a new password and logs in with it',
    async ({ page, api }) => {
      const user = { email: `reset-${uniqueSuffix()}@test.local`, password: 'Stare1Haslo', displayName: 'E2E Reset' }
      await api.register(user)

      await test.step('ask for a reset link', async () => {
        await page.goto('/login')
        await page.getByRole('link', { name: 'Nie pamiętasz hasła?' }).click()
        // Wait for the new page: filling right after the click could still hit the login form's e-mail field.
        await expect(page.getByRole('heading', { name: 'Nie pamiętasz hasła?' })).toBeVisible()
        await page.getByLabel('E-mail').fill(user.email)
        await page.getByRole('button', { name: 'Wyślij link' }).click()
        await expect(page.getByText(/Jeśli konto z tym adresem istnieje/)).toBeVisible()
      })

      await test.step('open the link from the e-mail and choose a new password', async () => {
        await page.goto(await readLink(user.email, '/reset-password'))
        await expect(page.getByRole('heading', { name: 'Zmiana hasła' })).toBeVisible()
        await page.getByLabel('Nowe hasło', { exact: true }).fill('Nowe1Haslo')
        await page.getByLabel('Powtórz nowe hasło').fill('Nowe1Haslo')
        await page.getByRole('button', { name: 'Zmień hasło' }).click()
        await expect(page.getByText('Hasło zostało zmienione.')).toBeVisible()
      })

      await test.step('log in with the new password', async () => {
        await loginAs(page, { ...user, password: 'Nowe1Haslo' })
      })

      await test.step('the owner is told about the change', async () => {
        await expectMail(user.email, 'Your TicketFlow password was changed')
      })
    })
})
