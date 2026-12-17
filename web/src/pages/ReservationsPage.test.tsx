import { screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import type { Reservation, Ticket } from '../api/types'
import { customer, renderWithProviders } from '../test/render'
import ReservationsPage from './ReservationsPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { myReservations: vi.fn(), paymentConfig: vi.fn(), confirm: vi.fn(), checkout: vi.fn(), cancel: vi.fn(), tickets: vi.fn(), transferTicket: vi.fn() },
}))
vi.mock('../realtime/useEventsHub', () => ({ useEventsHub: vi.fn() }))

const pending: Reservation = {
  id: 'r1', eventId: 'e1', eventTitle: 'Koncert', eventStartsAt: '2030-06-01T18:00:00Z', status: 'Pending',
  createdAt: '2030-01-01T10:00:00Z', expiresAt: '2999-01-01T00:00:00Z', confirmedAt: null, ticketsIssued: false,
  totalPrice: 100, items: [{ seatId: 's1', seatLabel: 'A1', price: 100 }], fromWaitlist: false,
}

describe('ReservationsPage payment', () => {
  const assign = vi.fn()

  beforeEach(() => {
    vi.mocked(api.myReservations).mockResolvedValue([pending])
    vi.stubGlobal('location', { ...window.location, assign })
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('confirms directly with the simulated provider', async () => {
    vi.mocked(api.paymentConfig).mockResolvedValue({ provider: 'Simulated' })
    vi.mocked(api.confirm).mockResolvedValue({ ...pending, status: 'Confirmed' })
    const { user } = renderWithProviders(<ReservationsPage />, { authUser: customer })

    await user.click(await screen.findByRole('button', { name: 'Zapłać (symulacja)' }))

    expect(api.confirm).toHaveBeenCalledWith('r1')
    expect(api.checkout).not.toHaveBeenCalled()
  })

  it('moves focus to the reservation heading and announces the payment', async () => {
    vi.mocked(api.paymentConfig).mockResolvedValue({ provider: 'Simulated' })
    vi.mocked(api.confirm).mockResolvedValue({ ...pending, status: 'Confirmed' })
    const { user } = renderWithProviders(<ReservationsPage />, { authUser: customer })

    await user.click(await screen.findByRole('button', { name: 'Zapłać (symulacja)' }))

    expect(screen.getByRole('heading', { level: 2, name: 'Koncert' })).toHaveFocus()
    const live = screen.getAllByRole('status').find(el => el.classList.contains('sr-only') && el.textContent)
    expect(live).toHaveTextContent('Rezerwacja opłacona.')
    expect(document.title).toBe('Moje rezerwacje · TicketFlow')
  })

  it('sends the user to the Stripe checkout page', async () => {
    vi.mocked(api.paymentConfig).mockResolvedValue({ provider: 'Stripe' })
    vi.mocked(api.checkout).mockResolvedValue({ checkoutUrl: 'https://checkout.stripe.test/cs_1' })
    const { user } = renderWithProviders(<ReservationsPage />, { authUser: customer })

    await user.click(await screen.findByRole('button', { name: 'Zapłać kartą' }))

    expect(api.checkout).toHaveBeenCalledWith('r1')
    expect(api.confirm).not.toHaveBeenCalled()
    expect(assign).toHaveBeenCalledWith('https://checkout.stripe.test/cs_1')
    expect(screen.getByRole('button', { name: 'Zapłać kartą' })).toBeDisabled() // until the browser leaves
  })

  it('keeps the pay button disabled until the payment flow is known', async () => {
    vi.mocked(api.paymentConfig).mockReturnValue(new Promise(() => {})) // never answers
    renderWithProviders(<ReservationsPage />, { authUser: customer })

    expect(await screen.findByRole('button', { name: 'Zapłać' })).toBeDisabled()
  })

  it('falls back to the Stripe checkout when the server asks for it', async () => {
    vi.mocked(api.paymentConfig).mockRejectedValue(new Error('network'))
    vi.mocked(api.confirm).mockRejectedValue(new ApiError(409, { code: 'Payment.CheckoutRequired', detail: 'Use the checkout.' }))
    vi.mocked(api.checkout).mockResolvedValue({ checkoutUrl: 'https://checkout.stripe.test/cs_2' })
    const { user } = renderWithProviders(<ReservationsPage />, { authUser: customer })

    await user.click(await screen.findByRole('button', { name: 'Zapłać (symulacja)' }))

    expect(api.checkout).toHaveBeenCalledWith('r1')
    expect(assign).toHaveBeenCalledWith('https://checkout.stripe.test/cs_2')
    expect(screen.queryByText('Use the checkout.')).not.toBeInTheDocument()
  })

  it('tells the user the payment is being confirmed after returning from Stripe', async () => {
    vi.mocked(api.paymentConfig).mockResolvedValue({ provider: 'Stripe' })
    renderWithProviders(<ReservationsPage />, { route: '/reservations?paid=r1', path: '/reservations', authUser: customer })

    expect(await screen.findByText(/Płatność przyjęta/)).toHaveAttribute('role', 'status')
  })
})

describe('ReservationsPage refunded reservation', () => {
  it('shows the refunded status and no tickets', async () => {
    vi.mocked(api.paymentConfig).mockResolvedValue({ provider: 'Simulated' })
    vi.mocked(api.myReservations).mockResolvedValue([{ ...pending, status: 'Refunded', ticketsIssued: true, confirmedAt: '2030-01-01T10:01:00Z' }])
    vi.mocked(api.tickets).mockClear()
    renderWithProviders(<ReservationsPage />, { authUser: customer })

    expect(await screen.findByText('Zwrócona')).toBeInTheDocument()
    expect(screen.getByText(/bilety są nieważne/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Zapłać/ })).not.toBeInTheDocument()
    expect(api.tickets).not.toHaveBeenCalled()
  })
})

describe('ReservationsPage ticket transfer', () => {
  const confirmed: Reservation = { ...pending, status: 'Confirmed', ticketsIssued: true, confirmedAt: '2030-01-01T10:01:00Z' }
  const ticket: Ticket = {
    id: 't1', code: 'ABCDEFGH2345', seatLabel: 'A1', price: 100, issuedAt: '2030-01-01T10:02:00Z',
    checkedInAt: null, qrToken: 'token-1', transferredAt: null,
  }

  beforeEach(() => {
    vi.mocked(api.paymentConfig).mockResolvedValue({ provider: 'Simulated' })
    vi.mocked(api.myReservations).mockResolvedValue([confirmed])
    vi.mocked(api.tickets).mockReset().mockResolvedValue([ticket])
    vi.mocked(api.transferTicket).mockReset()
  })

  const openForm = async (user: ReturnType<typeof renderWithProviders>['user']) => {
    await user.click(await screen.findByRole('button', { name: 'Przekaż bilet A1' }))
    await user.type(screen.getByLabelText('E-mail odbiorcy'), 'anna@example.com')
  }

  it('passes the ticket on and reloads the tickets of the reservation', async () => {
    vi.mocked(api.transferTicket).mockResolvedValue(undefined)
    const { user } = renderWithProviders(<ReservationsPage />, { authUser: customer })

    await openForm(user)
    expect(screen.getByText('Bilet trafi na konto o tym adresie. Twój kod QR przestanie działać.')).toBeInTheDocument()
    vi.mocked(api.tickets).mockResolvedValue([{ ...ticket, qrToken: '', transferredAt: '2030-01-02T10:00:00Z' }])
    await user.click(screen.getByRole('button', { name: 'Przekaż bilet' }))

    expect(api.transferTicket).toHaveBeenCalledWith('t1', 'anna@example.com')
    expect(await screen.findByText(/^Przekazany /)).toBeInTheDocument()
    expect(api.tickets).toHaveBeenCalledTimes(2)
    expect(screen.queryByRole('img', { name: /Kod QR/ })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Przekaż/ })).not.toBeInTheDocument()
  })

  it.each([
    ['Ticket.RecipientNotFound', 404, 'Nie ma konta z potwierdzonym tym adresem - poproś tę osobę o rejestrację i potwierdzenie e-maila.'],
    ['Ticket.TransferToSelf', 400, 'To Twój własny adres.'],
    ['Event.AlreadyStarted', 409, 'Wydarzenie już się zaczęło.'],
    ['Some.NewCode', 409, 'The event has already started.'], // not translated yet: the API's own text
  ])('shows a message for %s', async (code, status, message) => {
    vi.mocked(api.transferTicket).mockRejectedValue(new ApiError(status, { code, detail: 'The event has already started.' }))
    const { user } = renderWithProviders(<ReservationsPage />, { authUser: customer })

    await openForm(user)
    await user.click(screen.getByRole('button', { name: 'Przekaż bilet' }))

    expect(await screen.findByRole('alert')).toHaveTextContent(message)
    expect(api.tickets).toHaveBeenCalledOnce()
  })

  it('closes the form on cancel without sending anything', async () => {
    const { user } = renderWithProviders(<ReservationsPage />, { authUser: customer })

    await openForm(user)
    const form = screen.getByLabelText('E-mail odbiorcy').closest('form')!
    await user.click(within(form).getByRole('button', { name: 'Anuluj' }))

    expect(screen.queryByLabelText('E-mail odbiorcy')).not.toBeInTheDocument()
    expect(api.transferTicket).not.toHaveBeenCalled()
  })

  it('offers no transfer for used or passed-on tickets', async () => {
    vi.mocked(api.tickets).mockResolvedValue([
      { ...ticket, checkedInAt: '2030-06-01T17:30:00Z' },
      { ...ticket, id: 't2', seatLabel: 'A2', qrToken: '', transferredAt: '2030-01-02T10:00:00Z' },
    ])
    renderWithProviders(<ReservationsPage />, { authUser: customer })

    expect(await screen.findByText(/^Wykorzystany /)).toBeInTheDocument()
    expect(screen.getByText(/^Przekazany /)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Przekaż/ })).not.toBeInTheDocument()
  })
})
