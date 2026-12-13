import { act, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import type { EventSeatMap, Seat } from '../api/types'
import { formatMoney } from '../format'
import { useEventsHub } from '../realtime/useEventsHub'
import { toDateTimeLocal } from '../admin/eventDraft'
import { admin, customer, renderWithProviders } from '../test/render'
import EventPage from './EventPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { getSeatMap: vi.fn(), reserve: vi.fn(), myWaitlistEntry: vi.fn(), cancelEvent: vi.fn(), updateEvent: vi.fn() },
}))
vi.mock('../realtime/useEventsHub', () => ({ useEventsHub: vi.fn() }))

// toHaveTextContent collapses whitespace in the element (incl. the NBSP Intl puts before "zł"), so do the same here.
const money = (value: number) => formatMoney(value).replace(/\s/g, ' ')

const seat = (number: number, status: Seat['status'] = 'Available'): Seat =>
  ({ id: `a${number}`, row: 'A', number, price: 100 + number, status })

const seatMap: EventSeatMap = {
  id: 'e1',
  title: 'Koncert testowy',
  venue: 'Hala Stulecia',
  startsAt: '2030-06-01T18:00:00Z',
  seats: [...Array.from({ length: 8 }, (_, i) => seat(i + 1)), seat(9, 'Held')],
  status: 'Scheduled',
  cancellationReason: null,
  version: 7,
}

/** The latest handlers EventPage passed to the (mocked) SignalR hook. */
const hub = () => vi.mocked(useEventsHub).mock.calls.at(-1)![0]

async function renderEventPage(authUser = customer) {
  const view = renderWithProviders(<EventPage />, { route: '/events/e1', path: '/events/:eventId', authUser })
  await screen.findByRole('heading', { name: 'Koncert testowy' })
  return view
}

/** Seat buttons are named "Rząd A, miejsce 1, 101,00 zł, wolne" - row, number, price, status. */
const seatButton = (number: number) =>
  screen.getByRole('button', { name: new RegExp(`^Rząd A, miejsce ${number},`) })
/** Unavailable seats stay focusable for the arrow-key navigation, so they are aria-disabled instead of disabled. */
const expectUnavailable = (el: HTMLElement) => expect(el).toHaveAttribute('aria-disabled', 'true')
const summary = () => screen.getByText(/Maks\. 6 miejsc/).closest('.summary') as HTMLElement

describe('EventPage seat selection', () => {
  beforeEach(() => {
    vi.mocked(api.getSeatMap).mockResolvedValue(structuredClone(seatMap))
    vi.mocked(api.reserve).mockReset()
    vi.mocked(api.myWaitlistEntry).mockResolvedValue(null)
  })

  it('updates the selected seats and the total price', async () => {
    const { user } = await renderEventPage()
    expect(api.getSeatMap).toHaveBeenCalledWith('e1')
    expect(summary()).toHaveTextContent('Wybierz miejsca')
    expect(screen.getByRole('button', { name: 'Zarezerwuj' })).toBeDisabled()

    await user.click(seatButton(1))
    await user.click(seatButton(3))

    expect(seatButton(1)).toHaveAttribute('aria-pressed', 'true')
    expect(summary()).toHaveTextContent('A1, A3')
    expect(summary()).toHaveTextContent(money(101 + 103))

    await user.click(seatButton(1)) // toggle off
    expect(summary()).toHaveTextContent('A3')
    expect(summary()).toHaveTextContent(money(103))
  })

  it('does not allow selecting more than 6 seats or a held seat', async () => {
    const { user } = await renderEventPage()

    for (const n of [1, 2, 3, 4, 5, 6, 7]) await user.click(seatButton(n))

    expect(seatButton(7)).toHaveAttribute('aria-pressed', 'false')
    expect(summary()).toHaveTextContent('A1, A2, A3, A4, A5, A6')
    expectUnavailable(seatButton(9))
  })

  it('marks seats held by someone else and drops them from the selection', async () => {
    const { user } = await renderEventPage()
    await user.click(seatButton(1))
    await user.click(seatButton(2))

    act(() => hub().onSeatsChanged?.({ eventId: 'e1', seatIds: ['a1'], status: 'Held' }))

    expectUnavailable(seatButton(1))
    expect(seatButton(1)).toHaveClass('held')
    expect(summary()).toHaveTextContent('A2')
    expect(summary()).not.toHaveTextContent('A1')
    expect(summary()).toHaveTextContent(money(102))
  })

  it('reserves the selected seats and goes to the reservations page', async () => {
    vi.mocked(api.reserve).mockResolvedValue({} as Awaited<ReturnType<typeof api.reserve>>)
    const { user } = await renderEventPage()
    await user.click(seatButton(4))
    await user.click(seatButton(5))

    await user.click(screen.getByRole('button', { name: 'Zarezerwuj' }))

    expect(api.reserve).toHaveBeenCalledWith('e1', ['a4', 'a5'])
    expect(screen.getByTestId('location')).toHaveTextContent('/reservations')
  })

  it('offers the waitlist only when the event is sold out', async () => {
    await renderEventPage()
    expect(screen.queryByRole('region', { name: 'Lista oczekujących' })).not.toBeInTheDocument()

    act(() => hub().onSeatsChanged?.({ eventId: 'e1', seatIds: seatMap.seats.map(s => s.id), status: 'Sold' }))

    expect(await screen.findByRole('button', { name: 'Dołącz do listy oczekujących' })).toBeInTheDocument()
  })

  it('shows a banner when a waitlist offer arrives live', async () => {
    await renderEventPage()

    act(() => hub().onWaitlistOffer?.({ eventId: 'e1', reservationId: 'r1', seatCount: 2, expiresAt: '2030-06-01T17:00:00Z' }))

    expect(screen.getByText(/Zwolniły się miejsca z listy oczekujących \(2\)/)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Zapłać teraz' })).toHaveAttribute('href', '/reservations')
  })
})

describe('EventPage cancelled event', () => {
  beforeEach(() => {
    vi.mocked(api.getSeatMap).mockResolvedValue(structuredClone(seatMap))
    vi.mocked(api.myWaitlistEntry).mockResolvedValue(null)
    vi.mocked(api.cancelEvent).mockReset()
  })

  const expectCancelledState = (reason: string) => {
    expect(screen.getByRole('alert')).toHaveTextContent('Wydarzenie odwołane')
    expect(screen.getByRole('alert')).toHaveTextContent(`Powód: ${reason}`)
    expectUnavailable(seatButton(1))
    expect(screen.queryByRole('button', { name: 'Zarezerwuj' })).not.toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Lista oczekujących' })).not.toBeInTheDocument()
  }

  it('shows the banner and no selectable seats for a cancelled event', async () => {
    vi.mocked(api.getSeatMap).mockResolvedValue({ ...structuredClone(seatMap), status: 'Cancelled', cancellationReason: 'Choroba artysty' })
    await renderEventPage()

    expectCancelledState('Choroba artysty')
    expect(screen.queryByRole('button', { name: 'Odwołaj wydarzenie' })).not.toBeInTheDocument()
  })

  it('switches to the cancelled state when the hub reports the cancellation', async () => {
    const { user } = await renderEventPage()
    await user.click(seatButton(1))

    act(() => hub().onEventCancelled?.({ eventId: 'e1', reason: 'Awaria sceny' }))

    expectCancelledState('Awaria sceny')
    expect(seatButton(1)).toHaveAttribute('aria-pressed', 'false')
  })

  it('lets an admin cancel the event with a reason', async () => {
    vi.mocked(api.cancelEvent).mockResolvedValue(undefined)
    const { user } = await renderEventPage(admin)

    await user.click(screen.getByRole('button', { name: 'Odwołaj wydarzenie' }))
    expect(screen.getByRole('button', { name: 'Potwierdź odwołanie' })).toBeDisabled() // a reason is required
    await user.type(screen.getByLabelText(/Powód odwołania/), 'Choroba artysty')
    await user.click(screen.getByRole('button', { name: 'Potwierdź odwołanie' }))

    expect(api.cancelEvent).toHaveBeenCalledWith('e1', 'Choroba artysty')
    expectCancelledState('Choroba artysty')
  })

  it('shows the current state when another admin cancelled first', async () => {
    vi.mocked(api.cancelEvent).mockRejectedValue(new ApiError(409, { code: 'Event.AlreadyCancelled', detail: 'The event is already cancelled.' }))
    const { user } = await renderEventPage(admin)
    vi.mocked(api.getSeatMap).mockResolvedValue({ ...structuredClone(seatMap), status: 'Cancelled', cancellationReason: 'Inny admin' })

    await user.click(screen.getByRole('button', { name: 'Odwołaj wydarzenie' }))
    await user.type(screen.getByLabelText(/Powód odwołania/), 'Też odwołuję')
    await user.click(screen.getByRole('button', { name: 'Potwierdź odwołanie' }))

    expect(await screen.findByText('Powód: Inny admin')).toBeInTheDocument()
    expect(screen.getByText('The event is already cancelled.')).toBeInTheDocument()
  })

  it('does not offer cancelling to customers', async () => {
    await renderEventPage(customer)

    expect(screen.queryByRole('button', { name: 'Odwołaj wydarzenie' })).not.toBeInTheDocument()
  })
})

describe('EventPage editing', () => {
  beforeEach(() => {
    vi.mocked(api.getSeatMap).mockReset().mockResolvedValue(structuredClone(seatMap))
    vi.mocked(api.myWaitlistEntry).mockResolvedValue(null)
    vi.mocked(api.updateEvent).mockReset()
  })

  const editButton = () => screen.queryByRole('button', { name: 'Edytuj wydarzenie' })
  const saveButton = () => screen.getByRole('button', { name: 'Zapisz zmiany' })

  it('offers editing to admins only', async () => {
    const { unmount } = await renderEventPage(customer)
    expect(editButton()).not.toBeInTheDocument()
    unmount()

    await renderEventPage(admin)
    expect(editButton()).toBeInTheDocument()
  })

  it('does not offer editing on a cancelled event', async () => {
    vi.mocked(api.getSeatMap).mockResolvedValue({ ...structuredClone(seatMap), status: 'Cancelled', cancellationReason: 'Choroba artysty' })
    await renderEventPage(admin)

    expect(editButton()).not.toBeInTheDocument()
  })

  it('prefills the form and keeps saving disabled until something changes', async () => {
    const { user } = await renderEventPage(admin)
    await user.click(editButton()!)

    expect(screen.getByLabelText('Nazwa')).toHaveValue('Koncert testowy')
    expect(screen.getByLabelText('Miejsce')).toHaveValue('Hala Stulecia')
    expect(screen.getByLabelText('Data i godzina')).toHaveValue(toDateTimeLocal(seatMap.startsAt))
    expect(screen.getByText('Zmiana daty lub miejsca wyśle e-mail do osób z opłaconymi biletami.')).toBeInTheDocument()
    expect(saveButton()).toBeDisabled()

    await user.type(screen.getByLabelText('Nazwa'), ' ')
    expect(saveButton()).toBeDisabled() // whitespace only - trimmed, so nothing changed

    await user.click(screen.getByRole('button', { name: 'Anuluj' }))
    expect(screen.queryByLabelText('Nazwa')).not.toBeInTheDocument()
    expect(editButton()).toBeInTheDocument()
  })

  it('saves the changes, closes the form and reloads the event', async () => {
    vi.mocked(api.updateEvent).mockResolvedValue(undefined)
    const { user } = await renderEventPage(admin)
    await user.click(editButton()!)

    await user.clear(screen.getByLabelText('Nazwa'))
    await user.type(screen.getByLabelText('Nazwa'), 'Nowy koncert')
    await user.clear(screen.getByLabelText('Miejsce'))
    await user.type(screen.getByLabelText('Miejsce'), 'Spodek')
    await user.clear(screen.getByLabelText('Data i godzina'))
    await user.type(screen.getByLabelText('Data i godzina'), '2030-07-02T20:30')
    vi.mocked(api.getSeatMap).mockResolvedValue({ ...structuredClone(seatMap), title: 'Nowy koncert', venue: 'Spodek' })
    await user.click(saveButton())

    expect(api.updateEvent).toHaveBeenCalledWith('e1', {
      title: 'Nowy koncert', venue: 'Spodek', startsAt: new Date('2030-07-02T20:30').toISOString(), version: 7,
    })
    expect(await screen.findByRole('heading', { name: 'Nowy koncert' })).toBeInTheDocument()
    expect(screen.queryByLabelText('Nazwa')).not.toBeInTheDocument()
    expect(api.getSeatMap).toHaveBeenCalledTimes(2)
  })

  it('sends the original start time when only the title changes', async () => {
    vi.mocked(api.updateEvent).mockResolvedValue(undefined)
    const { user } = await renderEventPage(admin)
    await user.click(editButton()!)

    await user.type(screen.getByLabelText('Nazwa'), ' 2')
    await user.click(saveButton())

    expect(api.updateEvent).toHaveBeenCalledWith('e1', {
      title: 'Koncert testowy 2', venue: 'Hala Stulecia', startsAt: seatMap.startsAt, version: 7,
    })
  })

  it('shows the error and reloads the event on a conflict', async () => {
    vi.mocked(api.updateEvent).mockRejectedValue(
      new ApiError(409, { code: 'Event.ConcurrentUpdate', detail: 'The event was changed by someone else.' }))
    const { user } = await renderEventPage(admin)
    await user.click(editButton()!)
    vi.mocked(api.getSeatMap).mockResolvedValue({ ...structuredClone(seatMap), title: 'Zmienione przez innego admina' })

    await user.type(screen.getByLabelText('Miejsce'), ' B')
    await user.click(saveButton())

    expect(await screen.findByText(
      'Wydarzenie zmienił w międzyczasie ktoś inny - sprawdź aktualne dane i spróbuj ponownie.')).toBeInTheDocument()
    expect(await screen.findByRole('heading', { name: 'Zmienione przez innego admina' })).toBeInTheDocument()
    expect(api.getSeatMap).toHaveBeenCalledTimes(2)
  })
})

describe('EventPage accessibility', () => {
  beforeEach(() => {
    vi.mocked(api.getSeatMap).mockReset().mockResolvedValue(structuredClone(seatMap))
    vi.mocked(api.myWaitlistEntry).mockResolvedValue(null)
  })
  afterEach(() => { vi.useRealTimers() })

  // The test harness's location probe is an <output> (role status) too; the seat announcements are the hidden one.
  const liveRegion = () => screen.getAllByRole('status').find(el => el.classList.contains('sr-only'))!

  it('names every seat with row, number, price and status and keeps the title format', async () => {
    const { user } = await renderEventPage()

    expect(seatButton(1)).toHaveAccessibleName(`Rząd A, miejsce 1, ${formatMoney(101)}, wolne`)
    expect(seatButton(9)).toHaveAccessibleName(`Rząd A, miejsce 9, ${formatMoney(109)}, zarezerwowane`)
    expect(seatButton(1)).toHaveAttribute('title', `A1 · ${formatMoney(101)}`)
    expect(seatButton(1)).toHaveClass('seat')
    expect(screen.getByRole('grid', { name: 'Mapa miejsc' })).toHaveAccessibleDescription(/Strzałki przenoszą/)

    await user.click(seatButton(1))
    expect(seatButton(1)).toHaveAccessibleName(`Rząd A, miejsce 1, ${formatMoney(101)}, wybrane`)
    expect(seatButton(1)).toHaveAttribute('aria-pressed', 'true')
  })

  it('makes the seat map a single Tab stop navigated with the arrow keys', async () => {
    const { user } = await renderEventPage()
    const seats = screen.getAllByRole('button', { name: /^Rząd A/ })
    expect(seats.filter(s => s.tabIndex === 0)).toEqual([seatButton(1)])

    await user.tab()
    expect(seatButton(1)).toHaveFocus()
    await user.keyboard('{ArrowRight}{ArrowRight}')
    expect(seatButton(3)).toHaveFocus()
    await user.keyboard('{End}')
    expect(seatButton(9)).toHaveFocus() // a held seat is reachable and announced, just not selectable
    await user.keyboard(' ')
    expect(seatButton(9)).toHaveAttribute('aria-pressed', 'false')
    await user.keyboard('{Home}{ArrowLeft}')
    expect(seatButton(1)).toHaveFocus()

    await user.keyboard('{ArrowRight} ')
    expect(seatButton(2)).toHaveAttribute('aria-pressed', 'true')
    expect(seats.filter(s => s.tabIndex === 0)).toEqual([seatButton(2)]) // Tab comes back to the last seat
  })

  it('announces seats taken by others politely, batched into one message', async () => {
    const { user } = await renderEventPage()
    await user.click(seatButton(1))
    expect(liveRegion()).toBeEmptyDOMElement()

    vi.useFakeTimers()
    act(() => hub().onSeatsChanged?.({ eventId: 'e1', seatIds: ['a1', 'a3'], status: 'Held' }))
    act(() => hub().onSeatsChanged?.({ eventId: 'e1', seatIds: ['a4'], status: 'Sold' }))
    act(() => hub().onSeatsChanged?.({ eventId: 'e1', seatIds: ['a9'], status: 'Sold' })) // held -> sold: not news
    expect(liveRegion()).toBeEmptyDOMElement()

    act(() => { vi.advanceTimersByTime(1500) })
    expect(liveRegion()).toHaveTextContent(
      'Ktoś inny zajął wybrane przez Ciebie miejsca: A1 - usunięto je z wyboru. Zajęte przez innych: A3, A4.')

    act(() => hub().onSeatsChanged?.({ eventId: 'e1', seatIds: ['a3'], status: 'Available' }))
    act(() => { vi.advanceTimersByTime(1500) })
    expect(liveRegion()).toHaveTextContent('Zwolnione: A3.')
  })

  it('announces the seat limit instead of silently ignoring the click', async () => {
    const { user } = await renderEventPage()
    for (const n of [1, 2, 3, 4, 5, 6, 7]) await user.click(seatButton(n))

    expect(liveRegion()).toHaveTextContent('Możesz wybrać maksymalnie 6 miejsc.')
  })

  it('moves focus into the inline forms and back to the button that opened them', async () => {
    const { user } = await renderEventPage(admin)

    await user.click(screen.getByRole('button', { name: 'Edytuj wydarzenie' }))
    expect(screen.getByRole('form', { name: 'Edycja wydarzenia' })).toBeInTheDocument()
    expect(screen.getByLabelText('Nazwa')).toHaveFocus()
    expect(screen.getByLabelText('Nazwa')).toBeRequired()
    await user.click(screen.getByRole('button', { name: 'Anuluj' }))
    expect(screen.getByRole('button', { name: 'Edytuj wydarzenie' })).toHaveFocus()

    await user.click(screen.getByRole('button', { name: 'Odwołaj wydarzenie' }))
    expect(screen.getByLabelText(/Powód odwołania/)).toHaveFocus()
    await user.click(screen.getByRole('button', { name: 'Anuluj' }))
    expect(screen.getByRole('button', { name: 'Odwołaj wydarzenie' })).toHaveFocus()
  })

  it('moves focus to the cancellation notice after the admin cancels the event', async () => {
    vi.mocked(api.cancelEvent).mockResolvedValue(undefined)
    const { user } = await renderEventPage(admin)

    await user.click(screen.getByRole('button', { name: 'Odwołaj wydarzenie' }))
    await user.type(screen.getByLabelText(/Powód odwołania/), 'Awaria')
    await user.click(screen.getByRole('button', { name: 'Potwierdź odwołanie' }))

    expect(screen.getByRole('alert')).toHaveFocus()
  })

  it('sets the page title to the event name', async () => {
    await renderEventPage()

    expect(document.title).toBe('Koncert testowy · TicketFlow')
  })
})
