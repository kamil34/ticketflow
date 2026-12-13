import { readFile } from 'node:fs/promises'
import { expect, openEvent, reservationCard, seat, test } from '../fixtures/test'

test.describe('Purchase', () => {
  test('customer reserves two seats, pays and receives tickets', async ({ customerPage: page, event }) => {
    await openEvent(page, event)

    await test.step('select two seats - summary shows seats and total', async () => {
      await seat(page, 'A1').click()
      await seat(page, 'A2').click()
      await expect(seat(page, 'A1')).toHaveClass(/\bselected\b/)
      await expect(seat(page, 'A2')).toHaveClass(/\bselected\b/)
      await expect(page.getByText('A1, A2', { exact: true })).toBeVisible()
      await expect(page.locator('.summary .total')).toHaveText(/^100,00\s*zł$/)
    })

    await test.step('reserve - pending reservation with a countdown', async () => {
      await page.getByRole('button', { name: 'Zarezerwuj' }).click()
      await expect(page).toHaveURL(/\/reservations$/)
    })

    const card = reservationCard(page, event.title)
    await expect(card).toHaveCount(1)
    await expect(card.getByText('Oczekuje na płatność')).toBeVisible()
    await expect(card).toContainText('miejsca A1, A2')
    await expect(card.getByText(/⏱ \d{2}:\d{2}/)).toBeVisible()
    await expect(card.getByText(/⏱ 00:00/)).toHaveCount(0)

    await test.step('pay - reservation confirmed', async () => {
      await card.getByRole('button', { name: 'Zapłać (symulacja)' }).click()
      await expect(card.getByText('Opłacona')).toBeVisible()
      await expect(card.getByRole('button', { name: 'Zapłać (symulacja)' })).toHaveCount(0)
      await expect(card.getByText(/⏱/)).toHaveCount(0)
    })

    await test.step('worker issues tickets asynchronously - codes appear without reload', async () => {
      const tickets = card.getByRole('listitem')
      await expect(tickets).toHaveCount(2, { timeout: 60_000 })
      for (const label of ['A1', 'A2']) {
        const ticket = tickets.filter({ hasText: label })
        // A ticket card has more than one <code> (ticket code and QR token) - any of them must be non-empty.
        await expect(ticket.locator('code').first()).toHaveText(/\S{6,}/)
      }
    })

    await test.step('a ticket can be added to the calendar (.ics download)', async () => {
      const downloading = page.waitForEvent('download')
      await card.getByRole('button', { name: 'Dodaj do kalendarza: bilet A1' }).click()
      const download = await downloading
      expect(download.suggestedFilename()).toMatch(/\.ics$/)
      expect(await readFile(await download.path(), 'utf8')).toContain('BEGIN:VCALENDAR')
    })

    await test.step('seats are sold on the seat map', async () => {
      await openEvent(page, event)
      for (const label of ['A1', 'A2']) {
        await expect(seat(page, label)).toHaveClass(/\bsold\b/)
        await expect(seat(page, label)).toBeDisabled()
      }
    })
  })
})
