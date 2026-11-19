import { fireEvent, render, screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import type { CheckInEvent } from '../api/types'
import GatePage from './GatePage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { checkInEvents: vi.fn(), checkIn: vi.fn(), checkInStats: vi.fn() },
}))

const event: CheckInEvent = {
  id: 'event-1',
  title: 'Koncert',
  venue: 'Hala',
  startsAt: '2026-11-09T19:00:00Z',
  checkInOpensAt: '2026-11-09T13:00:00Z',
  checkInClosesAt: '2026-11-10T01:00:00Z',
  isOpen: true,
}

async function renderGate() {
  render(<GatePage />)
  return screen.findByLabelText('Kod biletu')
}

function submitToken(input: HTMLElement, token: string) {
  fireEvent.change(input, { target: { value: token } })
  fireEvent.click(screen.getByRole('button', { name: 'Sprawdź' }))
}

describe('GatePage', () => {
  beforeEach(() => {
    vi.mocked(api.checkInEvents).mockResolvedValue([event])
    vi.mocked(api.checkInStats).mockResolvedValue({ eventId: event.id, checkedIn: 3, total: 10 })
  })

  it('offers manual entry when the browser cannot scan with the camera', async () => {
    await renderGate() // jsdom has no BarcodeDetector

    expect(screen.getByText(/nie obsługuje skanowania kamerą/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Skanuj kamerą' })).not.toBeInTheDocument()
    expect(await screen.findByText('3 / 10')).toBeInTheDocument()
  })

  it('shows a green verdict with seat and holder for an admitted ticket', async () => {
    vi.mocked(api.checkIn).mockResolvedValue({
      ticketId: 't1', code: 'ABCDEFGH2345', seatLabel: 'B7', holderName: 'Jan Kowalski',
      eventId: event.id, eventTitle: event.title, checkedInAt: '2026-11-09T18:01:00Z',
    })
    const input = await renderGate()

    submitToken(input, '  signed.token  ')

    const verdict = await screen.findByRole('status')
    expect(verdict).toHaveClass('ok')
    expect(verdict.textContent).toContain('Wejście OK')
    expect(verdict.textContent).toContain('Miejsce B7')
    expect(verdict.textContent).toContain('Jan Kowalski')
    expect(api.checkIn).toHaveBeenCalledWith(event.id, 'signed.token')
  })

  it('shows a red verdict with the time of first entry for a reused ticket', async () => {
    vi.mocked(api.checkIn).mockRejectedValue(new ApiError(409, {
      code: 'Ticket.AlreadyCheckedIn', checkedInAt: '2026-11-09T18:01:00Z', detail: 'Ticket was already used.',
    }))
    const input = await renderGate()

    submitToken(input, 'signed.token')

    const verdict = await screen.findByRole('alert')
    expect(verdict).toHaveClass('fail')
    expect(verdict.textContent).toContain('Bilet już wykorzystany')
    expect(verdict.textContent).toMatch(/Wejście zarejestrowano o \d{1,2}:\d{2}:\d{2}/)
  })

  it('tells forged codes apart from connection problems', async () => {
    vi.mocked(api.checkIn)
      .mockRejectedValueOnce(new ApiError(400, { code: 'Ticket.InvalidToken' }))
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
    const input = await renderGate()

    submitToken(input, 'forged')
    expect((await screen.findByRole('alert')).textContent).toContain('Nieprawidłowy kod')

    submitToken(input, 'another')
    expect(await screen.findByText('Brak połączenia')).toBeInTheDocument()
  })
})
