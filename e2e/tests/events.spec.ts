import { expect, seat, seatMap, test } from '../fixtures/test'

test.describe('Browsing events', () => {
  test('lists events, filters by name and venue, opens the seat map', async ({ page, event }) => {
    await page.goto('/')
    await expect(page.getByRole('heading', { level: 1, name: 'Upcoming events' })).toBeVisible()

    const cards = page.getByRole('link').filter({ has: page.getByRole('heading', { level: 2 }) })
    await expect(cards.first()).toBeVisible()

    const search = page.getByPlaceholder('Search by name or venue…')

    await test.step('search by title', async () => {
      await search.fill(event.title)
      await expect(cards).toHaveCount(1)
      const card = cards.first()
      await expect(card.getByRole('heading', { name: event.title })).toBeVisible()
      await expect(card).toContainText(event.venue)
      await expect(card).toContainText('8/8 free')
      await expect(card).toContainText(/from PLN\s*50\.00/)
    })

    await test.step('search by venue', async () => {
      await search.fill(event.venue)
      await expect(cards).toHaveCount(1)
      await expect(cards.first()).toContainText(event.title)
    })

    await test.step('no results', async () => {
      await search.fill(`no-such-event-${Date.now()}`)
      await expect(page.getByText('No events.')).toBeVisible()
      await expect(cards).toHaveCount(0)
    })

    await test.step('open seat map', async () => {
      await search.fill(event.title)
      await cards.filter({ hasText: event.title }).click()
      await expect(page).toHaveURL(new RegExp(`/events/${event.id}$`))
      await expect(page.getByRole('heading', { level: 1, name: event.title })).toBeVisible()

      const seats = seatMap(page).locator('button.seat')
      await expect(seats).toHaveCount(8)
      await expect(seatMap(page).locator('button.seat.available')).toHaveCount(8)
      await expect(seat(page, 'A1')).toHaveAttribute('title', /^A1 · PLN\s*50\.00$/)
      await expect(page.getByText('Choose seats')).toBeVisible()
      await expect(page.getByRole('button', { name: 'Reserve', exact: true })).toBeDisabled()
    })
  })
})
