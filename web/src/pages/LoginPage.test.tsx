import { screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { ApiError } from '../api/client'
import { renderWithProviders } from '../test/render'
import LoginPage from './LoginPage'

describe('LoginPage', () => {
  it('shows no demo accounts unless the build asks for them', () => {
    renderWithProviders(<LoginPage />, { route: '/login' })

    expect(screen.getByLabelText('E-mail')).toHaveValue('')
    expect(screen.getByLabelText('Password')).toHaveValue('')
    expect(screen.queryByText(/Admin123/)).not.toBeInTheDocument()
  })

  it('links to the password reset page', async () => {
    const { user } = renderWithProviders(<LoginPage />, { route: '/login' })
    const link = screen.getByRole('link', { name: 'Forgot your password?' })
    expect(link).toHaveAttribute('href', '/forgot-password')

    await user.click(link)
    expect(screen.getByTestId('location')).toHaveTextContent('/forgot-password')
  })

  it('hides the link while registering', async () => {
    const { user } = renderWithProviders(<LoginPage />, { route: '/login' })
    await user.click(screen.getByRole('button', { name: 'Don’t have an account? Sign up' }))
    expect(screen.queryByRole('link', { name: 'Forgot your password?' })).not.toBeInTheDocument()
  })

  it.each([
    [900, 'in 15 minutes or'],
    [61, 'in 2 minutes or'],
    [5, 'in 1 minute or'],
  ])('explains a blocked account (%i s)', async (retryAfterSeconds, text) => {
    const { user, auth } = renderWithProviders(<LoginPage />, { route: '/login' })
    vi.mocked(auth.login).mockRejectedValue(
      new ApiError(429, { code: 'User.TooManyAttempts', detail: 'Too many failed attempts.', retryAfterSeconds }))
    await user.type(screen.getByLabelText('E-mail'), 'a@example.com')
    await user.type(screen.getByLabelText('Password'), 'Password123')
    await user.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByRole('alert')).toHaveTextContent(text)
    expect(screen.queryByText(/Too many failed attempts/)).not.toBeInTheDocument()
  })
})
