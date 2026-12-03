import { screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { renderWithProviders } from '../test/render'
import LoginPage from './LoginPage'

describe('LoginPage', () => {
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
})
