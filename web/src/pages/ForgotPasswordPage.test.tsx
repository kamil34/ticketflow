import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import { renderWithProviders } from '../test/render'
import ForgotPasswordPage from './ForgotPasswordPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { requestPasswordReset: vi.fn() },
}))

const NEUTRAL = 'Jeśli konto z tym adresem istnieje, wysłaliśmy link do zmiany hasła. Sprawdź skrzynkę.'

const renderPage = () => renderWithProviders(<ForgotPasswordPage />, { route: '/forgot-password' })

describe('ForgotPasswordPage', () => {
  beforeEach(() => { vi.mocked(api.requestPasswordReset).mockReset() })

  it('submits the e-mail and shows the neutral message instead of the form', async () => {
    let resolve!: () => void
    vi.mocked(api.requestPasswordReset).mockReturnValue(new Promise<void>(r => { resolve = r }))
    const { user } = renderPage()

    await user.type(screen.getByLabelText('E-mail'), ' jan@example.com ')
    await user.click(screen.getByRole('button', { name: 'Wyślij link' }))

    expect(screen.getByRole('button', { name: 'Wysyłanie…' })).toBeDisabled()
    resolve()

    expect(await screen.findByText(NEUTRAL)).toHaveAttribute('role', 'status')
    expect(api.requestPasswordReset).toHaveBeenCalledExactlyOnceWith('jan@example.com')
    expect(screen.getByText(NEUTRAL)).toHaveFocus() // the form is gone - focus does not fall to <body>
    expect(screen.queryByLabelText('E-mail')).not.toBeInTheDocument()
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
  })

  it('shows API errors such as rate limiting and keeps the form', async () => {
    vi.mocked(api.requestPasswordReset).mockRejectedValue(new ApiError(429, { detail: 'Za dużo żądań - zwolnij trochę.' }))
    const { user } = renderPage()

    await user.type(screen.getByLabelText('E-mail'), 'jan@example.com')
    await user.click(screen.getByRole('button', { name: 'Wyślij link' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Za dużo żądań - zwolnij trochę.')
    expect(screen.queryByText(NEUTRAL)).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Wyślij link' })).toBeEnabled()
  })
})
