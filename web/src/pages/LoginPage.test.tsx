import { screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { ApiError } from '../api/client'
import { renderWithProviders } from '../test/render'
import LoginPage from './LoginPage'

describe('LoginPage', () => {
  it('shows no demo accounts unless the build asks for them', () => {
    renderWithProviders(<LoginPage />, { route: '/login' })

    expect(screen.getByLabelText('E-mail')).toHaveValue('')
    expect(screen.getByLabelText('Hasło')).toHaveValue('')
    expect(screen.queryByText(/Admin123/)).not.toBeInTheDocument()
  })

  it('links to the password reset page', async () => {
    const { user } = renderWithProviders(<LoginPage />, { route: '/login' })
    const link = screen.getByRole('link', { name: 'Nie pamiętasz hasła?' })
    expect(link).toHaveAttribute('href', '/forgot-password')

    await user.click(link)
    expect(screen.getByTestId('location')).toHaveTextContent('/forgot-password')
  })

  it('hides the link while registering', async () => {
    const { user } = renderWithProviders(<LoginPage />, { route: '/login' })
    await user.click(screen.getByRole('button', { name: 'Nie masz konta? Zarejestruj się' }))
    expect(screen.queryByRole('link', { name: 'Nie pamiętasz hasła?' })).not.toBeInTheDocument()
  })

  it.each([
    [900, 'za 15 minut albo'],
    [61, 'za 2 minuty albo'],
    [5, 'za 1 minutę albo'],
  ])('explains a blocked account (%i s)', async (retryAfterSeconds, text) => {
    const { user, auth } = renderWithProviders(<LoginPage />, { route: '/login' })
    vi.mocked(auth.login).mockRejectedValue(
      new ApiError(429, { code: 'User.TooManyAttempts', detail: 'Too many failed attempts.', retryAfterSeconds }))
    await user.type(screen.getByLabelText('E-mail'), 'a@example.com')
    await user.type(screen.getByLabelText('Hasło'), 'Haslo123')
    await user.click(screen.getByRole('button', { name: 'Zaloguj' }))

    expect(await screen.findByRole('alert')).toHaveTextContent(text)
    expect(screen.queryByText(/Too many failed attempts/)).not.toBeInTheDocument()
  })
})
