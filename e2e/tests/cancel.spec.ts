import { expect, openEvent, reservationCard, reserveSeats, seat, test } from '../fixtures/test'

test.describe('Cancellation', () => {
  test('cancelling a pending reservation releases the seat', async ({ customerPage: page, event }) => {
    await openEvent(page, event)
    await reserveSeats(page, ['A8'])
    await expect(page).toHaveURL(/\/reservations$/)

    const card = reservationCard(page, event.title)
    await expect(card.getByText('Oczekuje na płatność')).toBeVisible()

    await card.getByRole('button', { name: 'Anuluj' }).click()
    await expect(card.getByText('Anulowana')).toBeVisible()
    await expect(card.getByRole('button', { name: 'Zapłać (symulacja)' })).toHaveCount(0)
    await expect(card.getByText(/⏱/)).toHaveCount(0)

    await openEvent(page, event)
    await expect(seat(page, 'A8')).toHaveClass(/\bavailable\b/)
    await expect(seat(page, 'A8')).toBeEnabled()

    // ...and it can be picked again.
    await seat(page, 'A8').click()
    await expect(seat(page, 'A8')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByRole('button', { name: 'Zarezerwuj' })).toBeEnabled()
  })
})
