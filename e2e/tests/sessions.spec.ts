import { uniqueSuffix } from '../fixtures/api'
import { expect, loginAs, test } from '../fixtures/test'

test('a device logged out from the account page loses its session', async ({ page, browser, api }) => {
  // An own account: logging out sessions of a shared one would break parallel tests.
  const account = { email: `e2e-sessions-${uniqueSuffix()}@ticketflow.local`, password: 'Sessions123!' }
  await api.register(account) // the API client's own sign-in is a third session
  const phone = await browser.newContext({ userAgent: 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) Version/18.0 Safari/604.1' })
  try {
    const phonePage = await phone.newPage()
    await loginAs(phonePage, account)
    await loginAs(page, account)

    await page.goto('/account')
    const list = page.getByRole('region', { name: 'Signed-in devices' })
    await expect(list.getByRole('listitem')).toHaveCount(3)
    await expect(list.getByRole('listitem').first()).toContainText('This device')
    await list.getByRole('button', { name: /^Sign out: Safari, iPhone/ }).click()

    await expect(list.getByRole('status')).toHaveText('Signed out: Safari, iPhone.')
    await expect(list.getByRole('listitem')).toHaveCount(2)
    await phonePage.goto('/account') // a reload needs the refresh cookie
    await expect(phonePage).toHaveURL(/\/login$/)
    await page.reload()
    await expect(list).toBeVisible() // this device stays signed in
  } finally {
    await phone.close()
  }
})
