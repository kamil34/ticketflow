import { screen, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import type { Session as DeviceSession } from '../api/types'
import { admin, customer, renderWithProviders } from '../test/render'
import AccountPage from './AccountPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { updateProfile: vi.fn(), changePassword: vi.fn(), sessions: vi.fn(), endSession: vi.fn(), requestEmailVerification: vi.fn(), downloadAccountData: vi.fn() },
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
    vi.mocked(api.sessions).mockReset().mockResolvedValue([])
  })

  it('shows the e-mail and role read-only', () => {
    renderPage(admin)
    expect(screen.getByRole('heading', { level: 1, name: 'Moje konto' })).toBeInTheDocument()
    expect(screen.getByText('admin@ticketflow.local')).toBeInTheDocument()
    expect(screen.getByText('Administrator')).toBeInTheDocument()
    expect(screen.queryByDisplayValue('admin@ticketflow.local')).not.toBeInTheDocument()
  })

  it('offers to send the confirmation link again only while the address is unconfirmed', async () => {
    vi.mocked(api.requestEmailVerification).mockResolvedValue(undefined)
    const { user, unmount } = renderPage({ ...customer, emailVerified: false })
    expect(screen.queryByText('Potwierdzony')).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Wyślij link ponownie' }))
    expect(await screen.findByText(/Wysłaliśmy link na demo@ticketflow\.local/)).toHaveAttribute('role', 'status')
    unmount()

    renderPage()
    expect(screen.getByText('Potwierdzony')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Wyślij link ponownie' })).not.toBeInTheDocument()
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

  it('explains that too many wrong passwords block the account for a while', async () => {
    vi.mocked(api.changePassword).mockRejectedValue(
      new ApiError(429, { code: 'User.TooManyAttempts', detail: 'Too many.', retryAfterSeconds: 300 }))
    const session = renderPage()
    await fillPassword(session, 'Zle12345', 'Nowe1234')

    expect(await screen.findByRole('alert')).toHaveTextContent('Za dużo nieudanych prób dla tego konta. Spróbuj ponownie za 5 minut')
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

describe('AccountPage devices', () => {
  const current: DeviceSession = {
    id: 's1', signedInAt: '2030-01-01T10:00:00Z', lastUsedAt: '2030-01-01T11:00:00Z', ipAddress: '10.0.0.1',
    userAgent: 'Mozilla/5.0 (Macintosh) Chrome/130.0 Safari/537.36', isCurrent: true,
  }
  const phone: DeviceSession = {
    ...current, id: 's2', ipAddress: null, isCurrent: false,
    userAgent: 'Mozilla/5.0 (iPhone) Version/18.0 Safari/604.1',
  }

  beforeEach(() => {
    vi.mocked(api.sessions).mockReset().mockResolvedValue([current, phone])
    vi.mocked(api.endSession).mockReset()
    vi.mocked(api.changePassword).mockReset()
  })

  const row = async (device: string) => (await screen.findByText(device)).closest('li')!

  it('marks this device and offers to log out only the others', async () => {
    renderPage()

    const mine = await row('Chrome, macOS')
    expect(within(mine).getByText('To urządzenie')).toBeInTheDocument()
    expect(within(mine).getByText(/10\.0\.0\.1/)).toBeInTheDocument()
    expect(within(mine).queryByRole('button')).not.toBeInTheDocument()
    const other = await row('Safari, iPhone')
    expect(within(other).queryByText('To urządzenie')).not.toBeInTheDocument()
    expect(within(other).getByRole('button', { name: /^Wyloguj: Safari, iPhone, zalogowano / })).toBeEnabled()
  })

  it('logs out a device, says so and keeps the keyboard focus on the list', async () => {
    vi.mocked(api.endSession).mockResolvedValue(undefined)
    const { user, auth } = renderPage()
    const button = within(await row('Safari, iPhone')).getByRole('button')
    vi.mocked(api.sessions).mockResolvedValue([current])
    await user.click(button)

    expect(await screen.findByText('Wylogowano: Safari, iPhone.')).toHaveAttribute('role', 'status')
    expect(api.endSession).toHaveBeenCalledExactlyOnceWith('s2')
    expect(screen.queryByText('Safari, iPhone')).not.toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Zalogowane urządzenia' })).toHaveFocus()
    expect(auth.logout).not.toHaveBeenCalled()
  })

  it('treats an already ended session as done', async () => {
    vi.mocked(api.endSession).mockRejectedValue(new ApiError(404, { code: 'Auth.SessionNotFound', detail: 'gone' }))
    const { user } = renderPage()
    const button = within(await row('Safari, iPhone')).getByRole('button')
    vi.mocked(api.sessions).mockResolvedValue([current])
    await user.click(button)

    expect(await screen.findByText('Ta sesja była już zakończona.')).toBeInTheDocument()
    expect(screen.queryByText('Safari, iPhone')).not.toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('keeps the device on the list when logging it out fails', async () => {
    vi.mocked(api.endSession).mockRejectedValue(new Error('Za dużo żądań - zwolnij trochę.'))
    const { user } = renderPage()
    await user.click(within(await row('Safari, iPhone')).getByRole('button'))

    expect(await screen.findByRole('alert')).toHaveTextContent('Za dużo żądań')
    expect(within(await row('Safari, iPhone')).getByRole('button')).toBeEnabled()
  })

  it('reports a list that could not be loaded', async () => {
    vi.mocked(api.sessions).mockRejectedValue(new Error('boom'))
    renderPage()

    expect(await screen.findByRole('alert')).toHaveTextContent('Nie udało się wczytać listy sesji.')
  })

  it('loads the list again after a password change', async () => {
    vi.mocked(api.changePassword).mockResolvedValue({ endedSessions: 1 })
    const session = renderPage()
    await row('Safari, iPhone')
    vi.mocked(api.sessions).mockResolvedValue([current])
    await fillPassword(session, 'Stare1234', 'Nowe1234')

    await vi.waitFor(() => expect(screen.queryByText('Safari, iPhone')).not.toBeInTheDocument())
    expect(api.sessions).toHaveBeenCalledTimes(2)
  })
})

describe('AccountPage account deletion', () => {
  beforeEach(() => { vi.mocked(api.sessions).mockReset().mockResolvedValue([]) })

  const submit = async ({ user }: Session) => {
    await user.click(screen.getByRole('button', { name: 'Usuń konto' }))
    await user.type(screen.getByLabelText('Hasło, żeby potwierdzić'), 'Haslo123')
    await user.click(screen.getByRole('button', { name: 'Usuń konto na zawsze' }))
  }

  it('deletes only after the password was given, then leaves the page', async () => {
    const session = renderPage()
    vi.mocked(session.auth.deleteAccount).mockResolvedValue(undefined)
    expect(screen.queryByLabelText('Hasło, żeby potwierdzić')).not.toBeInTheDocument()

    await submit(session)

    expect(session.auth.deleteAccount).toHaveBeenCalledExactlyOnceWith('Haslo123')
    expect(await screen.findByTestId('location')).toHaveTextContent(/^\/$/)
  })

  it.each([
    ['Account.WrongPassword', 'Obecne hasło jest nieprawidłowe.'],
    ['Account.HasUpcomingTickets', 'Masz bilety na nadchodzące wydarzenia.'],
    ['Account.HasPendingReservations', 'Masz rezerwację czekającą na płatność.'],
  ])('explains %s and stays', async (code, message) => {
    const session = renderPage()
    vi.mocked(session.auth.deleteAccount).mockRejectedValue(new ApiError(409, { code, detail: 'x' }))

    await submit(session)

    expect(await screen.findByRole('alert')).toHaveTextContent(message)
    expect(screen.getByTestId('location')).toHaveTextContent('/account')
    expect(screen.getByRole('button', { name: 'Usuń konto na zawsze' })).toBeEnabled()
  })

  it('can be called off', async () => {
    const { user, auth } = renderPage()
    await user.click(screen.getByRole('button', { name: 'Usuń konto' }))
    await user.click(screen.getByRole('button', { name: 'Anuluj' }))

    expect(screen.queryByLabelText('Hasło, żeby potwierdzić')).not.toBeInTheDocument()
    expect(auth.deleteAccount).not.toHaveBeenCalled()
  })

  it('is not offered to staff and admins', () => {
    renderPage(admin)
    expect(screen.queryByRole('button', { name: 'Usuń konto' })).not.toBeInTheDocument()
  })
})

describe('AccountPage data export', () => {
  beforeEach(() => { vi.mocked(api.sessions).mockReset().mockResolvedValue([]) })

  it('downloads the file and says when it failed', async () => {
    vi.mocked(api.downloadAccountData).mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error('Za dużo żądań - zwolnij trochę.'))
    const { user } = renderPage()
    const button = screen.getByRole('button', { name: 'Pobierz moje dane' })

    await user.click(button)
    expect(api.downloadAccountData).toHaveBeenCalledOnce()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()

    await user.click(button)
    expect(await screen.findByRole('alert')).toHaveTextContent('Za dużo żądań')
    expect(button).toBeEnabled()
  })
})
