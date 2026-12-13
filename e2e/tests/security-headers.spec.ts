import { expect, openEvent, test } from '../fixtures/test'

test.describe('Security headers', () => {
  test('the web app is served with a strict CSP and the usual hardening headers', async ({ page }) => {
    const response = await page.request.get('/')
    const headers = response.headers()

    expect(headers['content-security-policy']).toContain("default-src 'self'")
    expect(headers['content-security-policy']).toContain("frame-ancestors 'none'")
    expect(headers['content-security-policy']).not.toContain('unsafe-inline')
    expect(headers['x-content-type-options']).toBe('nosniff')
    expect(headers['referrer-policy']).toBe('strict-origin-when-cross-origin')
    expect(headers['permissions-policy']).toContain('camera=(self)')
    expect(headers.server ?? '').not.toMatch(/\d/) // no version number
  })

  test('nothing in the app is blocked by the CSP', async ({ customerPage: page, event }) => {
    const violations: string[] = []
    page.on('console', message => {
      if (/Content Security Policy|Refused to/i.test(message.text())) violations.push(message.text())
    })

    await page.goto('/')
    await openEvent(page, event, { waitForLive: true }) // seat map + SignalR WebSocket
    await page.goto('/reservations')
    await page.goto('/tickets')
    await page.goto('/account')
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible()

    expect(violations).toEqual([])
  })
})
