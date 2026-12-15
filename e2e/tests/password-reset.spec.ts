import { request } from '@playwright/test'
import { uniqueSuffix } from '../fixtures/api'
import { expect, loginAs, test } from '../fixtures/test'

/** Mailpit catches every e-mail of the compose stack; its API lets the test read the reset link. */
const mailpitURL = () => process.env.MAILPIT_URL ?? 'http://localhost:8025'

async function readResetLink(email: string): Promise<string> {
  const mailpit = await request.newContext({ baseURL: mailpitURL() })
  try {
    let link: string | undefined
    // The e-mail is sent by the worker after the API answered - poll until it arrives.
    await expect.poll(async () => {
      const search = await mailpit.get('/api/v1/search', { params: { query: `to:"${email}"` } })
      const { messages } = (await search.json()) as { messages: { ID: string }[] }
      if (!messages.length) return false
      const message = (await (await mailpit.get(`/api/v1/message/${messages[0].ID}`)).json()) as { HTML: string }
      link = /href="([^"]*\/reset-password\?token=[^"]+)"/.exec(message.HTML)?.[1]?.replaceAll('&amp;', '&')
      return !!link
    }, { message: `reset e-mail for ${email}`, timeout: 60_000 }).toBe(true)
    return link!
  } finally {
    await mailpit.dispose()
  }
}

async function expectMail(email: string, subject: string) {
  const mailpit = await request.newContext({ baseURL: mailpitURL() })
  try {
    await expect.poll(async () => {
      const search = await mailpit.get('/api/v1/search', { params: { query: `to:"${email}"` } })
      const { messages } = (await search.json()) as { messages: { Subject: string }[] }
      return messages.map(m => m.Subject)
    }, { message: `"${subject}" for ${email}`, timeout: 60_000 }).toContain(subject)
  } finally {
    await mailpit.dispose()
  }
}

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
        const link = new URL(await readResetLink(user.email))
        await page.goto(link.pathname + link.search) // same app, whatever host the link was built for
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
