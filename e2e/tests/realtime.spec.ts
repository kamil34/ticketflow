import { expect, openEvent, reservationCard, reserveSeats, seat, test } from '../fixtures/test'

test.describe('Real-time seat map', () => {
  test('seat reserved by another user turns held on my map without reload, and frees up again on cancel', async ({
    customerPage: watcher,
    rivalPage: buyer,
    event,
  }) => {
    await openEvent(watcher, event, { waitForLive: true })
    await expect(seat(watcher, 'A3')).toHaveClass(/\bavailable\b/)

    // Any full page load in the watcher's tab would invalidate the "without reload" claim.
    const reloads: string[] = []
    watcher.on('framenavigated', frame => {
      if (frame === watcher.mainFrame()) reloads.push(frame.url())
    })

    await test.step('the other user reserves A3', async () => {
      await openEvent(buyer, event)
      await reserveSeats(buyer, ['A3'])
      await expect(buyer).toHaveURL(/\/reservations$/)
    })

    await test.step('watcher sees A3 held (pushed over SignalR)', async () => {
      await expect(seat(watcher, 'A3')).toHaveClass(/\bheld\b/)
      await expect(seat(watcher, 'A3')).toBeDisabled()
      await expect(seat(watcher, 'A4')).toHaveClass(/\bavailable\b/)
    })

    await test.step('the other user cancels - watcher sees A3 available again', async () => {
      const card = reservationCard(buyer, event.title)
      await card.getByRole('button', { name: 'Cancel' }).click()
      await expect(card.getByText('Cancelled')).toBeVisible()

      await expect(seat(watcher, 'A3')).toHaveClass(/\bavailable\b/)
      await expect(seat(watcher, 'A3')).toBeEnabled()
    })

    expect(reloads, 'watcher page must not reload').toEqual([])
  })
})
