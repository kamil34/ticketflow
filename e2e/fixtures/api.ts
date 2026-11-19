import { expect, request, type APIRequestContext } from '@playwright/test'

export interface Credentials {
  email: string
  password: string
  displayName?: string
}

/** Seeded by the API in Development (DbSeeder). */
export const DEMO_USER: Credentials = { email: 'demo@ticketflow.local', password: 'Demo1234!', displayName: 'Demo User' }
export const ADMIN_USER: Credentials = { email: 'admin@ticketflow.local', password: 'Admin123!', displayName: 'Admin' }

export const baseURL = () => process.env.BASE_URL ?? 'http://localhost:8080'

export interface SeatRow {
  row: string
  seatCount: number
  price: number
}

export interface CreatedEvent {
  id: string
  title: string
  venue: string
  startsAt: string
  rows: SeatRow[]
}

export interface CreateEventOptions {
  title?: string
  venue?: string
  startsAt?: Date
  rows?: SeatRow[]
}

/** Unique, human readable suffix - lets parallel tests and repeated runs find "their" data. */
export const uniqueSuffix = () => `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 7)}`

/**
 * Thin client for the TicketFlow REST API, used to arrange test data quickly
 * (the UI flows under test are still driven through the browser).
 */
export class TicketFlowApi {
  private constructor(private readonly ctx: APIRequestContext) {}

  static async create(): Promise<TicketFlowApi> {
    return new TicketFlowApi(await request.newContext({ baseURL: baseURL() }))
  }

  async dispose() {
    await this.ctx.dispose()
  }

  /** POST /api/auth/login -> access token. */
  async login({ email, password }: Credentials): Promise<string> {
    const response = await this.ctx.post('/api/auth/login', { data: { email, password } })
    expect(response.status(), `login ${email}: ${await response.text()}`).toBe(200)
    const body = (await response.json()) as { accessToken: string }
    expect(body.accessToken, 'login response must contain accessToken').toBeTruthy()
    return body.accessToken
  }

  /** POST /api/auth/register - creates a customer account (password: min 8 chars, uppercase + digit). */
  async register({ email, password, displayName }: Credentials): Promise<void> {
    const response = await this.ctx.post('/api/auth/register', {
      data: { email, password, displayName: displayName ?? email.split('@')[0] },
    })
    expect(response.ok(), `register ${email}: ${response.status()} ${await response.text()}`).toBeTruthy()
  }

  /** POST /api/events (admin only) - a fresh event per test so tests never compete for the same seats. */
  async createEvent(adminToken: string, options: CreateEventOptions = {}): Promise<CreatedEvent> {
    const suffix = uniqueSuffix()
    const event = {
      title: options.title ?? `E2E Koncert ${suffix}`,
      venue: options.venue ?? `Sala testowa ${suffix}`,
      startsAt: (options.startsAt ?? new Date(Date.now() + 7 * 24 * 60 * 60 * 1000)).toISOString(),
      rows: options.rows ?? [{ row: 'A', seatCount: 8, price: 50 }],
    }
    const response = await this.ctx.post('/api/events', {
      data: event,
      headers: { Authorization: `Bearer ${adminToken}` },
    })
    expect(response.status(), `create event: ${await response.text()}`).toBe(201)
    const { id } = (await response.json()) as { id: string }
    return { id, ...event }
  }
}
