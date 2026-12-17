import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import { renderWithProviders } from '../test/render'
import ResetPasswordPage from './ResetPasswordPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { resetPassword: vi.fn() },
}))

const renderPage = (query = '#token=abc123') =>
  renderWithProviders(<ResetPasswordPage />, { route: `/reset-password${query}`, path: '/reset-password' })

const fill = async (user: ReturnType<typeof renderPage>['user'], password: string, repeat = password) => {
  await user.type(screen.getByLabelText('New password'), password)
  await user.type(screen.getByLabelText('Repeat the new password'), repeat)
  await user.click(screen.getByRole('button', { name: 'Change password' }))
}

describe('ResetPasswordPage', () => {
  beforeEach(() => { vi.mocked(api.resetPassword).mockReset() })

  it('shows an error and a link to request a new one when the token is missing', () => {
    renderPage('')
    expect(screen.getByRole('alert')).toHaveTextContent('The link has no token')
    expect(screen.getByRole('link', { name: 'Send a new link' })).toHaveAttribute('href', '/forgot-password')
    expect(screen.queryByLabelText('New password')).not.toBeInTheDocument()
  })

  it('still reads the token from links sent before it moved after #', async () => {
    vi.mocked(api.resetPassword).mockResolvedValue(undefined)
    const { user } = renderPage('?token=old456')
    await fill(user, 'New12345')
    expect(api.resetPassword).toHaveBeenCalledExactlyOnceWith('old456', 'New12345')
  })

  it('blocks submit when the passwords do not match', async () => {
    const { user } = renderPage()
    await fill(user, 'New12345', 'New123456')

    expect(screen.getByRole('alert')).toHaveTextContent('The passwords don’t match.')
    expect(api.resetPassword).not.toHaveBeenCalled()
  })

  it('changes the password and links to the login page', async () => {
    vi.mocked(api.resetPassword).mockResolvedValue(undefined)
    const { user } = renderPage()
    await fill(user, 'New12345')

    expect(await screen.findByText('Your password was changed.')).toHaveAttribute('role', 'status')
    expect(api.resetPassword).toHaveBeenCalledExactlyOnceWith('abc123', 'New12345')
    expect(screen.getByRole('link', { name: 'Sign in' })).toHaveAttribute('href', '/login')
    expect(screen.queryByLabelText('New password')).not.toBeInTheDocument()
  })

  it('explains an invalid or expired link', async () => {
    vi.mocked(api.resetPassword).mockRejectedValue(
      new ApiError(400, { status: 400, title: 'Invalid token', code: 'PasswordReset.InvalidToken' }))
    const { user } = renderPage()
    await fill(user, 'New12345')

    expect(await screen.findByRole('alert')).toHaveTextContent('The link is invalid or has expired.')
    expect(screen.getByRole('link', { name: 'Send a new link' })).toHaveAttribute('href', '/forgot-password')
    expect(screen.queryByLabelText('New password')).not.toBeInTheDocument()
  })

  it('shows other errors (e.g. password rules) next to the form', async () => {
    vi.mocked(api.resetPassword).mockRejectedValue(
      new ApiError(400, { errors: { NewPassword: ['Password must contain a digit.'] } }))
    const { user } = renderPage()
    await fill(user, 'newpassword')

    expect(await screen.findByRole('alert')).toHaveTextContent('Password must contain a digit.')
    expect(screen.getByRole('button', { name: 'Change password' })).toBeEnabled()
  })
})
