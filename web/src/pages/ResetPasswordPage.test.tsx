import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import { renderWithProviders } from '../test/render'
import ResetPasswordPage from './ResetPasswordPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { resetPassword: vi.fn() },
}))

const renderPage = (query = '?token=abc123') =>
  renderWithProviders(<ResetPasswordPage />, { route: `/reset-password${query}`, path: '/reset-password' })

const fill = async (user: ReturnType<typeof renderPage>['user'], password: string, repeat = password) => {
  await user.type(screen.getByLabelText('Nowe hasło'), password)
  await user.type(screen.getByLabelText('Powtórz nowe hasło'), repeat)
  await user.click(screen.getByRole('button', { name: 'Zmień hasło' }))
}

describe('ResetPasswordPage', () => {
  beforeEach(() => { vi.mocked(api.resetPassword).mockReset() })

  it('shows an error and a link to request a new one when the token is missing', () => {
    renderPage('')
    expect(screen.getByRole('alert')).toHaveTextContent('Brak tokenu w linku')
    expect(screen.getByRole('link', { name: 'Wyślij nowy link' })).toHaveAttribute('href', '/forgot-password')
    expect(screen.queryByLabelText('Nowe hasło')).not.toBeInTheDocument()
  })

  it('blocks submit when the passwords do not match', async () => {
    const { user } = renderPage()
    await fill(user, 'Nowe1234', 'Nowe12345')

    expect(screen.getByRole('alert')).toHaveTextContent('Hasła nie są takie same.')
    expect(api.resetPassword).not.toHaveBeenCalled()
  })

  it('changes the password and links to the login page', async () => {
    vi.mocked(api.resetPassword).mockResolvedValue(undefined)
    const { user } = renderPage()
    await fill(user, 'Nowe1234')

    expect(await screen.findByText('Hasło zostało zmienione.')).toHaveAttribute('role', 'status')
    expect(api.resetPassword).toHaveBeenCalledExactlyOnceWith('abc123', 'Nowe1234')
    expect(screen.getByRole('link', { name: 'Zaloguj się' })).toHaveAttribute('href', '/login')
    expect(screen.queryByLabelText('Nowe hasło')).not.toBeInTheDocument()
  })

  it('explains an invalid or expired link', async () => {
    vi.mocked(api.resetPassword).mockRejectedValue(
      new ApiError(400, { status: 400, title: 'Invalid token', code: 'PasswordReset.InvalidToken' }))
    const { user } = renderPage()
    await fill(user, 'Nowe1234')

    expect(await screen.findByRole('alert')).toHaveTextContent('Link jest nieprawidłowy lub wygasł.')
    expect(screen.getByRole('link', { name: 'Wyślij nowy link' })).toHaveAttribute('href', '/forgot-password')
    expect(screen.queryByLabelText('Nowe hasło')).not.toBeInTheDocument()
  })

  it('shows other errors (e.g. password rules) next to the form', async () => {
    vi.mocked(api.resetPassword).mockRejectedValue(
      new ApiError(400, { errors: { NewPassword: ['Hasło musi zawierać cyfrę.'] } }))
    const { user } = renderPage()
    await fill(user, 'Nowehaslo')

    expect(await screen.findByRole('alert')).toHaveTextContent('Hasło musi zawierać cyfrę.')
    expect(screen.getByRole('button', { name: 'Zmień hasło' })).toBeEnabled()
  })
})
