import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import { admin, customer, renderWithProviders } from '../test/render'
import AccountPage from './AccountPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { updateProfile: vi.fn(), changePassword: vi.fn() },
}))

const renderPage = (authUser = customer) => renderWithProviders(<AccountPage />, { route: '/account', authUser })

type Session = ReturnType<typeof renderPage>

const fillPassword = async ({ user }: Session, current: string, password: string, repeat = password) => {
  await user.type(screen.getByLabelText('Obecne hasło'), current)
  await user.type(screen.getByLabelText('Nowe hasło'), password)
  await user.type(screen.getByLabelText('Powtórz nowe hasło'), repeat)
  await user.click(screen.getByRole('button', { name: 'Zmień hasło' }))
}

describe('AccountPage', () => {
  beforeEach(() => {
    vi.mocked(api.updateProfile).mockReset()
    vi.mocked(api.changePassword).mockReset()
  })

  it('shows the e-mail and role read-only', () => {
    renderPage(admin)
    expect(screen.getByRole('heading', { level: 1, name: 'Moje konto' })).toBeInTheDocument()
    expect(screen.getByText('admin@ticketflow.local')).toBeInTheDocument()
    expect(screen.getByText('Administrator')).toBeInTheDocument()
    expect(screen.queryByDisplayValue('admin@ticketflow.local')).not.toBeInTheDocument()
  })

  it('enables saving only for a changed, non-empty name', async () => {
    const { user } = renderPage()
    const input = screen.getByLabelText('Nazwa wyświetlana')
    const save = screen.getByRole('button', { name: 'Zapisz' })
    expect(input).toHaveValue('Demo')
    expect(save).toBeDisabled()

    await user.clear(input)
    expect(save).toBeDisabled()
    await user.type(input, '  Demo ')
    expect(save).toBeDisabled()
    await user.type(input, 'x')
    expect(save).toBeEnabled()
  })

  it('saves the name and updates the signed-in user', async () => {
    const updated = { ...customer, displayName: 'Nowa nazwa' }
    vi.mocked(api.updateProfile).mockResolvedValue(updated)
    const session = renderPage()
    const input = screen.getByLabelText('Nazwa wyświetlana')

    await session.user.clear(input)
    await session.user.type(input, ' Nowa nazwa ')
    await session.user.click(screen.getByRole('button', { name: 'Zapisz' }))

    expect(await screen.findByText('Zapisano.')).toHaveAttribute('role', 'status')
    expect(api.updateProfile).toHaveBeenCalledExactlyOnceWith('Nowa nazwa')
    expect(session.auth.updateUser).toHaveBeenCalledExactlyOnceWith(updated)
    expect(input).toHaveValue('Nowa nazwa')
  })

  it('shows profile validation errors', async () => {
    vi.mocked(api.updateProfile).mockRejectedValue(
      new ApiError(400, { errors: { DisplayName: ['Nazwa jest za długa.'] } }))
    const { user, auth } = renderPage()
    await user.type(screen.getByLabelText('Nazwa wyświetlana'), '2')
    await user.click(screen.getByRole('button', { name: 'Zapisz' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Nazwa jest za długa.')
    expect(auth.updateUser).not.toHaveBeenCalled()
  })

  it('changes the password and reports how many other devices were logged out', async () => {
    vi.mocked(api.changePassword).mockResolvedValue({ endedSessions: 2 })
    const session = renderPage()
    await fillPassword(session, 'Stare1234', 'Nowe1234')

    expect(await screen.findByText('Hasło zostało zmienione. Wylogowano z innych urządzeń: 2.'))
      .toHaveAttribute('role', 'status')
    expect(api.changePassword).toHaveBeenCalledExactlyOnceWith('Stare1234', 'Nowe1234')
    expect(screen.getByLabelText('Obecne hasło')).toHaveValue('')
    expect(session.auth.logout).not.toHaveBeenCalled() // this session stays
  })

  it('blocks submit when the new passwords do not match', async () => {
    const session = renderPage()
    await fillPassword(session, 'Stare1234', 'Nowe1234', 'Nowe12345')

    expect(screen.getByRole('alert')).toHaveTextContent('Hasła nie są takie same.')
    expect(screen.getByLabelText('Powtórz nowe hasło')).toHaveAttribute('aria-invalid', 'true')
    expect(api.changePassword).not.toHaveBeenCalled()
  })

  it('links the password rules and the live mismatch message to their inputs', async () => {
    const { user } = renderPage()
    expect(screen.getByLabelText('Nowe hasło')).toHaveAccessibleDescription('Co najmniej 8 znaków, w tym wielka litera i cyfra.')

    await user.type(screen.getByLabelText('Nowe hasło'), 'Nowe1234')
    await user.type(screen.getByLabelText('Powtórz nowe hasło'), 'Nowe')

    expect(screen.getByLabelText('Powtórz nowe hasło')).toHaveAttribute('aria-invalid', 'true')
    expect(screen.getByLabelText('Powtórz nowe hasło')).toHaveAccessibleDescription('Hasła nie są takie same.')
  })

  it('explains a wrong current password', async () => {
    vi.mocked(api.changePassword).mockRejectedValue(
      new ApiError(400, { status: 400, title: 'Wrong password', code: 'Account.WrongPassword' }))
    const session = renderPage()
    await fillPassword(session, 'Zle12345', 'Nowe1234')

    expect(await screen.findByRole('alert')).toHaveTextContent('Obecne hasło jest nieprawidłowe.')
    expect(screen.getByRole('button', { name: 'Zmień hasło' })).toBeEnabled()
  })

  it('shows password rule errors from the API', async () => {
    vi.mocked(api.changePassword).mockRejectedValue(
      new ApiError(400, { errors: { NewPassword: ['Hasło musi zawierać cyfrę.'] } }))
    const session = renderPage()
    await fillPassword(session, 'Stare1234', 'Nowehaslo')

    expect(await screen.findByRole('alert')).toHaveTextContent('Hasło musi zawierać cyfrę.')
  })

  it('logs out everywhere only after confirmation, then goes to the login page', async () => {
    const { user, auth } = renderPage()
    vi.mocked(auth.logoutEverywhere).mockResolvedValue(undefined)

    await user.click(screen.getByRole('button', { name: 'Wyloguj ze wszystkich urządzeń' }))
    expect(auth.logoutEverywhere).not.toHaveBeenCalled()
    await user.click(screen.getByRole('button', { name: 'Anuluj' }))
    expect(screen.queryByRole('button', { name: 'Tak, wyloguj wszędzie' })).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Wyloguj ze wszystkich urządzeń' }))
    await user.click(screen.getByRole('button', { name: 'Tak, wyloguj wszędzie' }))

    expect(auth.logoutEverywhere).toHaveBeenCalledOnce()
    expect(await screen.findByTestId('location')).toHaveTextContent('/login')
  })

  it('stays signed in and shows the error when logging out everywhere fails', async () => {
    const { user, auth } = renderPage()
    vi.mocked(auth.logoutEverywhere).mockRejectedValue(new Error('Za dużo żądań - zwolnij trochę.'))

    await user.click(screen.getByRole('button', { name: 'Wyloguj ze wszystkich urządzeń' }))
    await user.click(screen.getByRole('button', { name: 'Tak, wyloguj wszędzie' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Za dużo żądań')
    expect(screen.getByTestId('location')).toHaveTextContent('/account')
  })
})
