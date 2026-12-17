import { uniqueSuffix } from '../fixtures/api'
import { expect, loginAs, test } from '../fixtures/test'

test('signing out in one tab signs out the others', async ({ page, context, api }) => {
  const account = { email: `e2e-tabs-${uniqueSuffix()}@ticketflow.local`, password: 'TwoTabs123!' }
  await api.register(account)
  await loginAs(page, account)
  const second = await context.newPage()
  await second.goto('/account')
  await expect(second.getByRole('heading', { level: 1, name: 'My account' })).toBeVisible()

  await page.getByRole('button', { name: /^Sign out \(/ }).click()

  await expect(second).toHaveURL(/\/login$/) // without a reload or a click
  await expect(second.getByRole('button', { name: /^Sign out \(/ })).toHaveCount(0)
})
