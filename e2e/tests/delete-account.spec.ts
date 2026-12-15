import { uniqueSuffix } from '../fixtures/api'
import { expect, loginAs, test } from '../fixtures/test'

test('a user deletes the account and can no longer sign in', async ({ page, api }) => {
  const account = { email: `e2e-delete-${uniqueSuffix()}@ticketflow.local`, password: 'DeleteMe123!' }
  await api.register(account)
  await loginAs(page, account)
  await page.getByRole('link', { name: 'Moje konto' }).click()
  await page.getByRole('button', { name: 'Usuń konto' }).click()
  await page.getByLabel('Hasło, żeby potwierdzić').fill(account.password)
  await page.getByRole('button', { name: 'Usuń konto na zawsze' }).click()

  await expect(page.getByRole('button', { name: /^Wyloguj/ })).toHaveCount(0)
  await page.goto('/login')
  await page.getByLabel('E-mail').fill(account.email)
  await page.getByLabel('Hasło').fill(account.password)
  await page.getByRole('button', { name: 'Zaloguj', exact: true }).click()
  await expect(page.getByText(/invalid email or password|nieprawidłow/i)).toBeVisible()
})
