import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '../api/client'
import TicketTransfer from './TicketTransfer'

const api = vi.hoisted(() => ({ transferTicket: vi.fn() }))
vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api,
}))

describe('TicketTransfer accessibility', () => {
  beforeEach(() => vi.resetAllMocks())

  it('moves focus into the form and back to its button on cancel', async () => {
    const user = userEvent.setup()
    render(<TicketTransfer ticketId="t1" seatLabel="A1" onTransferred={vi.fn()} />)

    await user.click(screen.getByRole('button', { name: 'Przekaż bilet A1' }))
    expect(screen.getByRole('form', { name: 'Przekazanie biletu A1' })).toBeInTheDocument()
    expect(screen.getByLabelText('E-mail odbiorcy')).toHaveFocus()
    expect(screen.getByLabelText('E-mail odbiorcy')).toBeRequired()

    await user.click(screen.getByRole('button', { name: 'Anuluj' }))
    expect(screen.getByRole('button', { name: 'Przekaż bilet A1' })).toHaveFocus()
  })

  it('links the hint and the error to the input', async () => {
    api.transferTicket.mockRejectedValue(new ApiError(404, { code: 'Ticket.RecipientNotFound' }))
    const user = userEvent.setup()
    render(<TicketTransfer ticketId="t1" seatLabel="A1" onTransferred={vi.fn()} />)
    await user.click(screen.getByRole('button', { name: 'Przekaż bilet A1' }))
    const input = screen.getByLabelText('E-mail odbiorcy')
    expect(input).toHaveAccessibleDescription(/Bilet trafi na konto o tym adresie/)
    expect(input).not.toHaveAttribute('aria-invalid')

    await user.type(input, 'nikt@example.com{Enter}')

    expect(await screen.findByRole('alert')).toHaveTextContent('Nie ma konta z potwierdzonym tym adresem')
    expect(input).toHaveAttribute('aria-invalid', 'true')
    expect(input).toHaveAccessibleDescription(/Nie ma konta z potwierdzonym tym adresem/)
  })
})
