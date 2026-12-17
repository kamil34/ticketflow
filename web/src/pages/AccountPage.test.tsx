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
  await user.type(screen.getByLabelText('Current password'), current)
  await user.type(screen.getByLabelText('New password'), password)
  await user.type(screen.getByLabelText('Repeat the new password'), repeat)
  await user.click(screen.getByRole('button', { name: 'Change password' }))
}

describe('AccountPage', () => {
  beforeEach(() => {
    vi.mocked(api.updateProfile).mockReset()
    vi.mocked(api.changePassword).mockReset()
    vi.mocked(api.sessions).mockReset().mockResolvedValue([])
  })

  it('shows the e-mail and role read-only', () => {
    renderPage(admin)
    expect(screen.getByRole('heading', { level: 1, name: 'My account' })).toBeInTheDocument()
    expect(screen.getByText('admin@ticketflow.local')).toBeInTheDocument()
    expect(screen.getByText('Administrator')).toBeInTheDocument()
    expect(screen.queryByDisplayValue('admin@ticketflow.local')).not.toBeInTheDocument()
  })

  it('offers to send the confirmation link again only while the address is unconfirmed', async () => {
    vi.mocked(api.requestEmailVerification).mockResolvedValue(undefined)
    const { user, unmount } = renderPage({ ...customer, emailVerified: false })
    expect(screen.queryByText('Confirmed')).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Send the link again' }))
    expect(await screen.findByText(/We sent a link to demo@ticketflow\.local/)).toHaveAttribute('role', 'status')
    unmount()

    renderPage()
    expect(screen.getByText('Confirmed')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Send the link again' })).not.toBeInTheDocument()
  })

  it('enables saving only for a changed, non-empty name', async () => {
    const { user } = renderPage()
    const input = screen.getByLabelText('Display name')
    const save = screen.getByRole('button', { name: 'Save' })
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
    const input = screen.getByLabelText('Display name')

    await session.user.clear(input)
    await session.user.type(input, ' Nowa nazwa ')
    await session.user.click(screen.getByRole('button', { name: 'Save' }))

    expect(await screen.findByText('Saved.')).toHaveAttribute('role', 'status')
    expect(api.updateProfile).toHaveBeenCalledExactlyOnceWith('Nowa nazwa')
    expect(session.auth.updateUser).toHaveBeenCalledExactlyOnceWith(updated)
    expect(input).toHaveValue('Nowa nazwa')
  })

  it('shows profile validation errors', async () => {
    vi.mocked(api.updateProfile).mockRejectedValue(
      new ApiError(400, { errors: { DisplayName: ['Display name is too long.'] } }))
    const { user, auth } = renderPage()
    await user.type(screen.getByLabelText('Display name'), '2')
    await user.click(screen.getByRole('button', { name: 'Save' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Display name is too long.')
    expect(auth.updateUser).not.toHaveBeenCalled()
  })

  it('changes the password and reports how many other devices were logged out', async () => {
    vi.mocked(api.changePassword).mockResolvedValue({ endedSessions: 2 })
    const session = renderPage()
    await fillPassword(session, 'Old12345', 'New12345')

    expect(await screen.findByText('Password changed. Signed out of other devices: 2.'))
      .toHaveAttribute('role', 'status')
    expect(api.changePassword).toHaveBeenCalledExactlyOnceWith('Old12345', 'New12345')
    expect(screen.getByLabelText('Current password')).toHaveValue('')
    expect(session.auth.logout).not.toHaveBeenCalled() // this session stays
  })

  it('blocks submit when the new passwords do not match', async () => {
    const session = renderPage()
    await fillPassword(session, 'Old12345', 'New12345', 'New123456')

    expect(screen.getByRole('alert')).toHaveTextContent('The passwords don’t match.')
    expect(screen.getByLabelText('Repeat the new password')).toHaveAttribute('aria-invalid', 'true')
    expect(api.changePassword).not.toHaveBeenCalled()
  })

  it('links the password rules and the live mismatch message to their inputs', async () => {
    const { user } = renderPage()
    expect(screen.getByLabelText('New password')).toHaveAccessibleDescription('At least 8 characters, including a capital letter and a digit.')

    await user.type(screen.getByLabelText('New password'), 'New12345')
    await user.type(screen.getByLabelText('Repeat the new password'), 'Nowe')

    expect(screen.getByLabelText('Repeat the new password')).toHaveAttribute('aria-invalid', 'true')
    expect(screen.getByLabelText('Repeat the new password')).toHaveAccessibleDescription('The passwords don’t match.')
  })

  it('explains a wrong current password', async () => {
    vi.mocked(api.changePassword).mockRejectedValue(
      new ApiError(400, { status: 400, title: 'Wrong password', code: 'Account.WrongPassword' }))
    const session = renderPage()
    await fillPassword(session, 'Wrong123', 'New12345')

    expect(await screen.findByRole('alert')).toHaveTextContent('The current password is not correct.')
    expect(screen.getByRole('button', { name: 'Change password' })).toBeEnabled()
  })

  it('explains that too many wrong passwords block the account for a while', async () => {
    vi.mocked(api.changePassword).mockRejectedValue(
      new ApiError(429, { code: 'User.TooManyAttempts', detail: 'Too many.', retryAfterSeconds: 300 }))
    const session = renderPage()
    await fillPassword(session, 'Wrong123', 'New12345')

    expect(await screen.findByRole('alert')).toHaveTextContent('Too many wrong passwords for this account. Try again in 5 minutes')
  })

  it('shows password rule errors from the API', async () => {
    vi.mocked(api.changePassword).mockRejectedValue(
      new ApiError(400, { errors: { NewPassword: ['Password must contain a digit.'] } }))
    const session = renderPage()
    await fillPassword(session, 'Old12345', 'newpassword')

    expect(await screen.findByRole('alert')).toHaveTextContent('Password must contain a digit.')
  })

  it('logs out everywhere only after confirmation, then goes to the login page', async () => {
    const { user, auth } = renderPage()
    vi.mocked(auth.logoutEverywhere).mockResolvedValue(undefined)

    await user.click(screen.getByRole('button', { name: 'Sign out of every device' }))
    expect(auth.logoutEverywhere).not.toHaveBeenCalled()
    await user.click(screen.getByRole('button', { name: 'Cancel' }))
    expect(screen.queryByRole('button', { name: 'Yes, sign out everywhere' })).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Sign out of every device' }))
    await user.click(screen.getByRole('button', { name: 'Yes, sign out everywhere' }))

    expect(auth.logoutEverywhere).toHaveBeenCalledOnce()
    expect(await screen.findByTestId('location')).toHaveTextContent('/login')
  })

  it('stays signed in and shows the error when logging out everywhere fails', async () => {
    const { user, auth } = renderPage()
    vi.mocked(auth.logoutEverywhere).mockRejectedValue(new Error('Too many requests - slow down a little.'))

    await user.click(screen.getByRole('button', { name: 'Sign out of every device' }))
    await user.click(screen.getByRole('button', { name: 'Yes, sign out everywhere' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Too many requests')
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
    expect(within(mine).getByText('This device')).toBeInTheDocument()
    expect(within(mine).getByText(/10\.0\.0\.1/)).toBeInTheDocument()
    expect(within(mine).queryByRole('button')).not.toBeInTheDocument()
    const other = await row('Safari, iPhone')
    expect(within(other).queryByText('This device')).not.toBeInTheDocument()
    expect(within(other).getByRole('button', { name: /^Sign out: Safari, iPhone, signed in / })).toBeEnabled()
  })

  it('logs out a device, says so and keeps the keyboard focus on the list', async () => {
    vi.mocked(api.endSession).mockResolvedValue(undefined)
    const { user, auth } = renderPage()
    const button = within(await row('Safari, iPhone')).getByRole('button')
    vi.mocked(api.sessions).mockResolvedValue([current])
    await user.click(button)

    expect(await screen.findByText('Signed out: Safari, iPhone.')).toHaveAttribute('role', 'status')
    expect(api.endSession).toHaveBeenCalledExactlyOnceWith('s2')
    expect(screen.queryByText('Safari, iPhone')).not.toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Signed-in devices' })).toHaveFocus()
    expect(auth.logout).not.toHaveBeenCalled()
  })

  it('treats an already ended session as done', async () => {
    vi.mocked(api.endSession).mockRejectedValue(new ApiError(404, { code: 'Auth.SessionNotFound', detail: 'gone' }))
    const { user } = renderPage()
    const button = within(await row('Safari, iPhone')).getByRole('button')
    vi.mocked(api.sessions).mockResolvedValue([current])
    await user.click(button)

    expect(await screen.findByText('That session had already ended.')).toBeInTheDocument()
    expect(screen.queryByText('Safari, iPhone')).not.toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('keeps the device on the list when logging it out fails', async () => {
    vi.mocked(api.endSession).mockRejectedValue(new Error('Too many requests - slow down a little.'))
    const { user } = renderPage()
    await user.click(within(await row('Safari, iPhone')).getByRole('button'))

    expect(await screen.findByRole('alert')).toHaveTextContent('Too many requests')
    expect(within(await row('Safari, iPhone')).getByRole('button')).toBeEnabled()
  })

  it('reports a list that could not be loaded', async () => {
    vi.mocked(api.sessions).mockRejectedValue(new Error('boom'))
    renderPage()

    expect(await screen.findByRole('alert')).toHaveTextContent('Couldn’t load the session list.')
  })

  it('loads the list again after a password change', async () => {
    vi.mocked(api.changePassword).mockResolvedValue({ endedSessions: 1 })
    const session = renderPage()
    await row('Safari, iPhone')
    vi.mocked(api.sessions).mockResolvedValue([current])
    await fillPassword(session, 'Old12345', 'New12345')

    await vi.waitFor(() => expect(screen.queryByText('Safari, iPhone')).not.toBeInTheDocument())
    expect(api.sessions).toHaveBeenCalledTimes(2)
  })
})

describe('AccountPage account deletion', () => {
  beforeEach(() => { vi.mocked(api.sessions).mockReset().mockResolvedValue([]) })

  const submit = async ({ user }: Session) => {
    await user.click(screen.getByRole('button', { name: 'Delete account' }))
    await user.type(screen.getByLabelText('Password, to confirm'), 'Password123')
    await user.click(screen.getByRole('button', { name: 'Delete the account for good' }))
  }

  it('deletes only after the password was given, then leaves the page', async () => {
    const session = renderPage()
    vi.mocked(session.auth.deleteAccount).mockResolvedValue(undefined)
    expect(screen.queryByLabelText('Password, to confirm')).not.toBeInTheDocument()

    await submit(session)

    expect(session.auth.deleteAccount).toHaveBeenCalledExactlyOnceWith('Password123')
    expect(await screen.findByTestId('location')).toHaveTextContent(/^\/$/)
  })

  it.each([
    ['Account.WrongPassword', 'The current password is not correct.'],
    ['Account.HasUpcomingTickets', 'You have tickets for upcoming events.'],
    ['Account.HasPendingReservations', 'You have a reservation waiting for payment.'],
  ])('explains %s and stays', async (code, message) => {
    const session = renderPage()
    vi.mocked(session.auth.deleteAccount).mockRejectedValue(new ApiError(409, { code, detail: 'x' }))

    await submit(session)

    expect(await screen.findByRole('alert')).toHaveTextContent(message)
    expect(screen.getByTestId('location')).toHaveTextContent('/account')
    expect(screen.getByRole('button', { name: 'Delete the account for good' })).toBeEnabled()
  })

  it('can be called off', async () => {
    const { user, auth } = renderPage()
    await user.click(screen.getByRole('button', { name: 'Delete account' }))
    await user.click(screen.getByRole('button', { name: 'Cancel' }))

    expect(screen.queryByLabelText('Password, to confirm')).not.toBeInTheDocument()
    expect(auth.deleteAccount).not.toHaveBeenCalled()
  })

  it('is not offered to staff and admins', () => {
    renderPage(admin)
    expect(screen.queryByRole('button', { name: 'Delete account' })).not.toBeInTheDocument()
  })
})

describe('AccountPage data export', () => {
  beforeEach(() => { vi.mocked(api.sessions).mockReset().mockResolvedValue([]) })

  it('downloads the file and says when it failed', async () => {
    vi.mocked(api.downloadAccountData).mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error('Too many requests - slow down a little.'))
    const { user } = renderPage()
    const button = screen.getByRole('button', { name: 'Download my data' })

    await user.click(button)
    expect(api.downloadAccountData).toHaveBeenCalledOnce()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()

    await user.click(button)
    expect(await screen.findByRole('alert')).toHaveTextContent('Too many requests')
    expect(button).toBeEnabled()
  })
})
