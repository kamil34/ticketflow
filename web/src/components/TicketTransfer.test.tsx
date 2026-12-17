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

    await user.click(screen.getByRole('button', { name: 'Pass on ticket A1' }))
    expect(screen.getByRole('form', { name: 'Passing on ticket A1' })).toBeInTheDocument()
    expect(screen.getByLabelText('Recipient’s e-mail')).toHaveFocus()
    expect(screen.getByLabelText('Recipient’s e-mail')).toBeRequired()

    await user.click(screen.getByRole('button', { name: 'Cancel' }))
    expect(screen.getByRole('button', { name: 'Pass on ticket A1' })).toHaveFocus()
  })

  it('links the hint and the error to the input', async () => {
    api.transferTicket.mockRejectedValue(new ApiError(404, { code: 'Ticket.RecipientNotFound' }))
    const user = userEvent.setup()
    render(<TicketTransfer ticketId="t1" seatLabel="A1" onTransferred={vi.fn()} />)
    await user.click(screen.getByRole('button', { name: 'Pass on ticket A1' }))
    const input = screen.getByLabelText('Recipient’s e-mail')
    expect(input).toHaveAccessibleDescription(/The ticket goes to the account with this address/)
    expect(input).not.toHaveAttribute('aria-invalid')

    await user.type(input, 'nikt@example.com{Enter}')

    expect(await screen.findByRole('alert')).toHaveTextContent('No account has confirmed this address')
    expect(input).toHaveAttribute('aria-invalid', 'true')
    expect(input).toHaveAccessibleDescription(/No account has confirmed this address/)
  })
})
