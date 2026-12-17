import { fireEvent, screen, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import { formatMoney } from '../format'
import { admin, renderWithProviders } from '../test/render'
import CreateEventPage from './CreateEventPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { createEvent: vi.fn() },
}))

// toHaveTextContent collapses whitespace in the element (incl. the NBSP Intl puts before the amount), so do the same here.
const money = (value: number) => formatMoney(value).replace(/\s/g, ' ')

const renderPage = () => renderWithProviders(<CreateEventPage />, { route: '/admin/events/new', authUser: admin })

const submitButton = () => screen.getByRole('button', { name: 'Create event' })
const previewSeats = () => screen.getByLabelText('Seat layout preview').querySelectorAll('.seat')

describe('CreateEventPage', () => {
  beforeEach(() => { vi.mocked(api.createEvent).mockReset() })

  it('shows validation messages and does not call the API', async () => {
    const { user } = renderPage()
    await user.clear(screen.getByLabelText('Label of row 2'))
    await user.type(screen.getByLabelText('Label of row 2'), 'a')
    await user.clear(screen.getByLabelText('Seats in row 1'))
    await user.type(screen.getByLabelText('Seats in row 1'), '101')
    await user.clear(screen.getByLabelText('Price in row 1'))
    await user.type(screen.getByLabelText('Price in row 1'), '-5')

    // Errors stay hidden until the first submit attempt.
    expect(screen.queryByText('Enter the event name.')).not.toBeInTheDocument()

    await user.click(submitButton())

    expect(screen.getByLabelText('Name')).toHaveAccessibleDescription('Enter the event name.')
    expect(screen.getByText('Enter the venue.')).toBeInTheDocument()
    expect(screen.getByText('Enter the start date and time.')).toBeInTheDocument()
    expect(screen.getByText('Row A already exists.')).toBeInTheDocument()
    expect(screen.getByText('Seats: 1–100.')).toBeInTheDocument()
    expect(screen.getByLabelText('Price in row 1')).toHaveAttribute('aria-invalid', 'true')
    expect(api.createEvent).not.toHaveBeenCalled()

    // Errors update live once shown.
    await user.type(screen.getByLabelText('Name'), 'Concert')
    expect(screen.queryByText('Enter the event name.')).not.toBeInTheDocument()
  })

  it('rejects a start date in the past', async () => {
    const { user } = renderPage()
    fireEvent.change(screen.getByLabelText('Date and time'), { target: { value: '2020-01-01T10:00' } })
    await user.click(submitButton())
    expect(screen.getByText('The event must start in the future.')).toBeInTheDocument()
  })

  it('previews the seat layout and totals live', async () => {
    const { user } = renderPage()
    // Defaults: A = 10 × PLN 150, B = 10 × PLN 120.
    expect(previewSeats()).toHaveLength(20)
    expect(screen.getByTestId('total-seats')).toHaveTextContent('20 / 2000')
    expect(screen.getByTestId('capacity-value')).toHaveTextContent(money(2700))

    await user.click(screen.getByRole('button', { name: '+ Add row' }))
    expect(screen.getByLabelText('Label of row 3')).toHaveValue('C')
    await user.clear(screen.getByLabelText('Seats in row 3'))
    await user.type(screen.getByLabelText('Seats in row 3'), '25')

    expect(previewSeats()).toHaveLength(45)
    expect(screen.getByTestId('total-seats')).toHaveTextContent('45 / 2000')
    expect(screen.getByTestId('capacity-value')).toHaveTextContent(money(2700 + 25 * 120))

    await user.click(screen.getByRole('button', { name: 'Remove row 1' }))
    expect(previewSeats()).toHaveLength(35)
    expect(within(screen.getByLabelText('Seat layout preview')).queryByTitle('A1')).not.toBeInTheDocument()
  })

  it('submits the normalized payload and opens the new seat map', async () => {
    vi.mocked(api.createEvent).mockResolvedValue({ id: 'new-event' })
    const { user } = renderPage()

    await user.type(screen.getByLabelText('Name'), '  Jazz by the Oder ')
    await user.type(screen.getByLabelText('Venue'), 'Wrocław, Narodowe Forum Muzyki')
    fireEvent.change(screen.getByLabelText('Date and time'), { target: { value: '2030-05-01T19:30' } })
    await user.clear(screen.getByLabelText('Label of row 2'))
    await user.type(screen.getByLabelText('Label of row 2'), ' vip ')
    await user.clear(screen.getByLabelText('Price in row 2'))
    await user.type(screen.getByLabelText('Price in row 2'), '299,99')

    await user.click(submitButton())

    expect(api.createEvent).toHaveBeenCalledExactlyOnceWith({
      title: 'Jazz by the Oder',
      venue: 'Wrocław, Narodowe Forum Muzyki',
      startsAt: new Date('2030-05-01T19:30').toISOString(),
      rows: [
        { row: 'A', seatCount: 10, price: 150 },
        { row: 'VIP', seatCount: 10, price: 299.99 },
      ],
    })
    expect(screen.getByTestId('location')).toHaveTextContent('/events/new-event')
  })

  it('shows server validation errors', async () => {
    vi.mocked(api.createEvent).mockImplementation(async () => {
      throw new ApiError(400, {
        title: 'One or more validation errors occurred.',
        errors: { 'Rows[0].Price': ["'Price' must not be more than 10 digits in total."] },
      })
    })
    const { user } = renderPage()
    await user.type(screen.getByLabelText('Name'), 'Concert')
    await user.type(screen.getByLabelText('Venue'), 'Hall')
    fireEvent.change(screen.getByLabelText('Date and time'), { target: { value: '2030-05-01T19:30' } })

    await user.click(submitButton())

    expect(await screen.findByRole('alert')).toHaveTextContent("Rows[0].Price: 'Price' must not be more than 10 digits in total.")
    expect(submitButton()).toBeEnabled()
    expect(screen.getByTestId('location')).toHaveTextContent('/admin/events/new')
  })
})
