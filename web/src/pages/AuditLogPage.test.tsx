import { act, screen, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import type { AuditEntry, PagedResult } from '../api/types'
import { admin, renderWithProviders } from '../test/render'
import AuditLogPage from './AuditLogPage'

vi.mock('../api/client', async importOriginal => ({
  ...(await importOriginal<typeof import('../api/client')>()),
  api: { adminAudit: vi.fn() },
}))

const entry = (overrides: Partial<AuditEntry> = {}): AuditEntry => ({
  id: 'a1', occurredAt: '2030-06-01T18:00:00Z', action: 'event.cancelled', actorId: 'u1', actorName: 'Ala Admin',
  actorEmail: 'ala@example.com', subjectId: 'e1', details: 'Koncert: zalana hala', ipAddress: '10.0.0.1', ...overrides,
})

const pageOf = (items: AuditEntry[], page = 1, totalPages = 1): PagedResult<AuditEntry> =>
  ({ items, page, pageSize: 50, totalCount: items.length, totalPages })

const renderPage = () => renderWithProviders(<AuditLogPage />, { route: '/admin/audit', authUser: admin })

describe('AuditLogPage', () => {
  beforeEach(() => { vi.mocked(api.adminAudit).mockReset() })

  it('shows what happened, who did it and where from', async () => {
    vi.mocked(api.adminAudit).mockResolvedValue(pageOf([entry()]))
    renderPage()

    const row = await screen.findByRole('listitem')
    expect(within(row).getByRole('heading', { name: 'Odwołanie wydarzenia' })).toBeInTheDocument()
    expect(row).toHaveTextContent('Koncert: zalana hala')
    expect(row).toHaveTextContent('Ala Admin (ala@example.com) · 10.0.0.1')
    expect(within(row).getByRole('link', { name: 'Zobacz wydarzenie' })).toHaveAttribute('href', '/events/e1')
    expect(api.adminAudit).toHaveBeenCalledWith('', 1)
  })

  it('handles sign-ins, deleted accounts and unknown actions', async () => {
    vi.mocked(api.adminAudit).mockResolvedValue(pageOf([
      entry({ action: 'session.signed_in', subjectId: null, details: 'Staff' }),
      entry({ id: 'a2', action: 'something.new', actorName: null, actorEmail: null, ipAddress: null }),
    ]))
    renderPage()

    const [signIn, unknown] = await screen.findAllByRole('listitem')
    expect(within(signIn).queryByRole('link')).not.toBeInTheDocument()
    expect(within(unknown).getByRole('heading', { name: 'something.new' })).toBeInTheDocument()
    expect(unknown).toHaveTextContent('Usunięte konto u1')
  })

  it('pages, and starts from the first page when the filter changes', async () => {
    vi.mocked(api.adminAudit).mockResolvedValue(pageOf([entry()], 1, 3))
    const { user } = renderPage()

    await user.click(await screen.findByRole('button', { name: 'Starsze →' }))
    expect(api.adminAudit).toHaveBeenLastCalledWith('', 2)

    await user.selectOptions(screen.getByRole('combobox', { name: 'Rodzaj wpisu' }), 'Logowanie')
    expect(api.adminAudit).toHaveBeenLastCalledWith('session.signed_in', 1)
  })

  it('ignores a slow answer for the previous filter', async () => {
    let answerFirst!: (r: PagedResult<AuditEntry>) => void
    vi.mocked(api.adminAudit)
      .mockReturnValueOnce(new Promise(resolve => { answerFirst = resolve }))
      .mockResolvedValueOnce(pageOf([entry({ details: 'nowy filtr' })]))
    const { user } = renderPage()

    await user.selectOptions(screen.getByRole('combobox'), 'Zmiana wydarzenia')
    expect(await screen.findByText('nowy filtr')).toBeInTheDocument()
    await act(async () => { answerFirst(pageOf([entry({ details: 'stary filtr' })])) })

    expect(screen.queryByText('stary filtr')).not.toBeInTheDocument()
  })

  it('says when there is nothing and shows errors', async () => {
    vi.mocked(api.adminAudit).mockResolvedValueOnce(pageOf([])).mockRejectedValueOnce(new ApiError(403, { title: 'Forbidden' }))
    const { user } = renderPage()

    expect(await screen.findByText('Brak wpisów.')).toBeInTheDocument()
    await user.selectOptions(screen.getByRole('combobox'), 'Logowanie')
    expect(await screen.findByRole('alert')).toHaveTextContent('Dziennik jest dostępny tylko dla administratorów.')
  })
})
