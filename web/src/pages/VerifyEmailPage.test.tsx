import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import { customer, renderWithProviders } from '../test/render'
import VerifyEmailPage from './VerifyEmailPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { verifyEmail: vi.fn() },
}))

const unconfirmed = { ...customer, emailVerified: false }
const renderPage = (authUser = unconfirmed, search = '?token=abc') =>
  renderWithProviders(<VerifyEmailPage />, { route: `/verify-email${search}`, path: '/verify-email', authUser })

describe('VerifyEmailPage', () => {
  beforeEach(() => { vi.mocked(api.verifyEmail).mockReset() })

  it('confirms only after the click, then updates the signed-in user', async () => {
    vi.mocked(api.verifyEmail).mockResolvedValue(undefined)
    const { user, auth } = renderPage()
    expect(api.verifyEmail).not.toHaveBeenCalled()

    await user.click(screen.getByRole('button', { name: 'Potwierdź adres' }))

    const outcome = await screen.findByText('Adres demo@ticketflow.local jest potwierdzony.')
    expect(outcome).toHaveFocus()
    expect(api.verifyEmail).toHaveBeenCalledExactlyOnceWith('abc')
    expect(auth.updateUser).toHaveBeenCalledExactlyOnceWith({ ...unconfirmed, emailVerified: true })
  })

  it('explains an invalid link and names the signed-in account', async () => {
    vi.mocked(api.verifyEmail).mockRejectedValue(new ApiError(400, { code: 'EmailVerification.InvalidToken', detail: 'x' }))
    const { user, auth } = renderPage()
    await user.click(screen.getByRole('button', { name: 'Potwierdź adres' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Jesteś zalogowany jako demo@ticketflow.local.')
    expect(auth.updateUser).not.toHaveBeenCalled()
  })

  it('keeps the button after other errors', async () => {
    vi.mocked(api.verifyEmail).mockRejectedValue(new Error('Za dużo żądań - zwolnij trochę.'))
    const { user } = renderPage()
    await user.click(screen.getByRole('button', { name: 'Potwierdź adres' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Za dużo żądań')
    expect(screen.getByRole('button', { name: 'Potwierdź adres' })).toBeEnabled()
  })

  it('needs a token, and nothing at all when the address is confirmed already', () => {
    const { unmount } = renderPage(unconfirmed, '')
    expect(screen.getByRole('alert')).toBeInTheDocument()
    unmount()

    renderPage(customer)
    expect(screen.getByText('Adres demo@ticketflow.local jest potwierdzony.')).toBeInTheDocument()
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
  })
})
