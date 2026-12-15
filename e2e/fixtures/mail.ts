import { expect, request } from '@playwright/test'

/** Mailpit catches every e-mail of the compose stack; its API lets the tests read them. */
const mailpitURL = () => process.env.MAILPIT_URL ?? 'http://localhost:8025'

/** E-mails are sent by the worker after the API answered - polls until one to this address matches. */
async function waitForMail<T>(email: string, what: string, pick: (mail: { Subject: string; HTML: string }) => T | undefined): Promise<T> {
  const mailpit = await request.newContext({ baseURL: mailpitURL() })
  try {
    let found: T | undefined
    await expect.poll(async () => {
      const search = await mailpit.get('/api/v1/search', { params: { query: `to:"${email}"` } })
      const { messages } = (await search.json()) as { messages: { ID: string }[] }
      for (const { ID } of messages) {
        const mail = (await (await mailpit.get(`/api/v1/message/${ID}`)).json()) as { Subject: string; HTML: string }
        found = pick(mail)
        if (found !== undefined) return true
      }
      return false
    }, { message: `${what} for ${email}`, timeout: 60_000 }).toBe(true)
    return found!
  } finally {
    await mailpit.dispose()
  }
}

/** Path and query of a link in an e-mail: the same app, whatever host the link was built for. */
export async function readLink(email: string, path: string): Promise<string> {
  const href = await waitForMail(email, `link to ${path}`, mail =>
    new RegExp(`href="([^"]*${path}\\?token=[^"]+)"`).exec(mail.HTML)?.[1]?.replaceAll('&amp;', '&'))
  const link = new URL(href)
  return link.pathname + link.search
}

export const expectMail = (email: string, subject: string) =>
  waitForMail(email, `"${subject}"`, mail => (mail.Subject === subject ? true : undefined))
