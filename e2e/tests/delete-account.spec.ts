import { uniqueSuffix } from '../fixtures/api'
import { expect, loginAs, test } from '../fixtures/test'

test('a user deletes the account and can no longer sign in', async ({ page, api }) => {
  const account = { email: `e2e-delete-${uniqueSuffix()}@ticketflow.local`, password: 'DeleteMe123!' }
  await api.register(account)
  await loginAs(page, account)
  await page.getByRole('link', { name: 'My account' }).click()
  await page.getByRole('button', { name: 'Delete account' }).click()
  await page.getByLabel('Password, to confirm').fill(account.password)
  await page.getByRole('button', { name: 'Delete the account for good' }).click()

  await expect(page.getByRole('button', { name: /^Sign out \(/ })).toHaveCount(0)
  await page.goto('/login')
  await page.getByLabel('E-mail').fill(account.email)
  await page.getByLabel('Password').fill(account.password)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(page.getByText(/invalid email or password/i)).toBeVisible()
})
