import { uniqueSuffix } from '../fixtures/api'
import { expectMail, readLink } from '../fixtures/mail'
import { expect, loginAs, test } from '../fixtures/test'

test.describe('Password reset', () => {
  test('a user who forgot the password gets an e-mail link, sets a new password and logs in with it',
    async ({ page, api }) => {
      const user = { email: `reset-${uniqueSuffix()}@test.local`, password: 'Old1Password', displayName: 'E2E Reset' }
      await api.register(user)

      await test.step('ask for a reset link', async () => {
        await page.goto('/login')
        await page.getByRole('link', { name: 'Forgot your password?' }).click()
        // Wait for the new page: filling right after the click could still hit the login form's e-mail field.
        await expect(page.getByRole('heading', { name: 'Forgot your password?' })).toBeVisible()
        await page.getByLabel('E-mail').fill(user.email)
        await page.getByRole('button', { name: 'Send link' }).click()
        await expect(page.getByText(/If an account with this address exists/)).toBeVisible()
      })

      await test.step('open the link from the e-mail and choose a new password', async () => {
        await page.goto(await readLink(user.email, '/reset-password'))
        await expect(page.getByRole('heading', { name: 'Change password' })).toBeVisible()
        await page.getByLabel('New password', { exact: true }).fill('New1Password')
        await page.getByLabel('Repeat the new password').fill('New1Password')
        await page.getByRole('button', { name: 'Change password' }).click()
        await expect(page.getByText('Your password was changed.')).toBeVisible()
      })

      await test.step('log in with the new password', async () => {
        await loginAs(page, { ...user, password: 'New1Password' })
      })

      await test.step('the owner is told about the change', async () => {
        await expectMail(user.email, 'Your TicketFlow password was changed')
      })
    })
})
