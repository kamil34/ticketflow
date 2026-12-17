import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import { renderWithProviders } from '../test/render'
import ForgotPasswordPage from './ForgotPasswordPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { requestPasswordReset: vi.fn() },
}))

const NEUTRAL = 'If an account with this address exists, we sent it a link for changing the password. Check your inbox.'

const renderPage = () => renderWithProviders(<ForgotPasswordPage />, { route: '/forgot-password' })

describe('ForgotPasswordPage', () => {
  beforeEach(() => { vi.mocked(api.requestPasswordReset).mockReset() })

  it('submits the e-mail and shows the neutral message instead of the form', async () => {
    let resolve!: () => void
    vi.mocked(api.requestPasswordReset).mockReturnValue(new Promise<void>(r => { resolve = r }))
    const { user } = renderPage()

    await user.type(screen.getByLabelText('E-mail'), ' jan@example.com ')
    await user.click(screen.getByRole('button', { name: 'Send link' }))

    expect(screen.getByRole('button', { name: 'Sending…' })).toBeDisabled()
    resolve()

    expect(await screen.findByText(NEUTRAL)).toHaveAttribute('role', 'status')
    expect(api.requestPasswordReset).toHaveBeenCalledExactlyOnceWith('jan@example.com')
    expect(screen.getByText(NEUTRAL)).toHaveFocus() // the form is gone - focus does not fall to <body>
    expect(screen.queryByLabelText('E-mail')).not.toBeInTheDocument()
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
  })

  it('shows API errors such as rate limiting and keeps the form', async () => {
    vi.mocked(api.requestPasswordReset).mockRejectedValue(new ApiError(429, { detail: 'Too many requests - slow down a little.' }))
    const { user } = renderPage()

    await user.type(screen.getByLabelText('E-mail'), 'jan@example.com')
    await user.click(screen.getByRole('button', { name: 'Send link' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Too many requests - slow down a little.')
    expect(screen.queryByText(NEUTRAL)).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Send link' })).toBeEnabled()
  })
})
