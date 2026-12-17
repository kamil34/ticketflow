import { expect, openEvent, reserveSeats, seat, test } from '../fixtures/test'

test.describe('Seat conflict', () => {
  test('when two users want the same seat, the slower one sees "Someone was faster"', async ({
    customerPage: winner,
    rivalPage: loser,
    event,
  }) => {
    // Cut the loser's live connection: their map stays stale (seat still looks free), exactly like a user
    // clicking at the same moment. The server is the referee - its 409 must reach the UI.
    await loser.routeWebSocket(/\/hubs\/events/, ws => ws.close())

    await openEvent(winner, event)
    await openEvent(loser, event)

    await seat(loser, 'A5').click()
    await expect(seat(loser, 'A5')).toHaveAttribute('aria-pressed', 'true')

    await test.step('winner reserves A5 first', async () => {
      await reserveSeats(winner, ['A5'])
      await expect(winner).toHaveURL(/\/reservations$/)
    })

    await test.step('loser submits the stale selection and gets a conflict', async () => {
      await loser.getByRole('button', { name: 'Reserve', exact: true }).click()
      await expect(loser.getByText(/Someone was faster/)).toBeVisible()
      await expect(loser).toHaveURL(new RegExp(`/events/${event.id}$`))
    })

    await test.step('loser map is refreshed - seat taken, selection cleared', async () => {
      await expect(seat(loser, 'A5')).toHaveClass(/\bheld\b/)
      await expect(seat(loser, 'A5')).toBeDisabled()
      await expect(loser.getByText('Choose seats')).toBeVisible()
      await expect(loser.getByRole('button', { name: 'Reserve', exact: true })).toBeDisabled()
    })
  })
})
