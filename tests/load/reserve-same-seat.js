// Contention test: N users try to reserve the SAME seat at (nearly) the same moment.
// Correct behaviour: exactly one 201 Created, every other request 409 Conflict - never 500, never two winners.
//
//   k6 run -e BASE_URL=http://localhost:8080 -e USERS=200 tests/load/reserve-same-seat.js
//
// Needs the auth rate limit raised (setup registers USERS accounts from one IP), see tests/load/README.md.
import http from 'k6/http';
import { check, fail } from 'k6';
import { Counter } from 'k6/metrics';
import exec from 'k6/execution';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:8080';
const USERS = parseInt(__ENV.USERS || '200', 10);
const ADMIN_EMAIL = __ENV.ADMIN_EMAIL || 'admin@ticketflow.local';
const ADMIN_PASSWORD = __ENV.ADMIN_PASSWORD || 'Admin123!';
const PASSWORD = 'LoadTest123!';
const JSON_HEADERS = { 'Content-Type': 'application/json' };

const created = new Counter('reservations_created');
const conflicts = new Counter('reservations_conflict');
const unexpected = new Counter('reservations_unexpected_status');

export const options = {
  setupTimeout: '180s',
  scenarios: {
    same_seat: {
      executor: 'per-vu-iterations',
      vus: USERS,
      iterations: 1, // every user tries exactly once
      maxDuration: '60s',
    },
  },
  thresholds: {
    reservations_created: ['count==1'], // exactly one winner
    reservations_conflict: [`count==${USERS - 1}`], // everybody else gets a clean 409
    reservations_unexpected_status: ['count==0'], // no 5xx, no 429, no 400
    checks: ['rate==1'],
  },
};

function postJson(path, body, token) {
  const headers = token ? { ...JSON_HEADERS, Authorization: `Bearer ${token}` } : JSON_HEADERS;
  return http.post(`${BASE_URL}${path}`, JSON.stringify(body), { headers });
}

export function setup() {
  // A fresh event per run, so the contested seat is always available (no cleanup needed between runs).
  const admin = postJson('/api/auth/login', { email: ADMIN_EMAIL, password: ADMIN_PASSWORD });
  if (admin.status !== 200) fail(`admin login failed: ${admin.status} ${admin.body}`);
  const adminToken = admin.json('accessToken');

  const startsAt = new Date(Date.now() + 7 * 24 * 3600 * 1000).toISOString();
  const event = postJson(
    '/api/events',
    { title: `Load test ${Date.now()}`, venue: 'k6 Arena', startsAt, rows: [{ row: 'A', seatCount: 10, price: 50 }] },
    adminToken,
  );
  if (event.status !== 201) fail(`event creation failed: ${event.status} ${event.body}`);
  const eventId = event.json('id');

  const seatMap = http.get(`${BASE_URL}/api/events/${eventId}/seats`);
  const seat = seatMap.json('seats').find((s) => s.status === 'Available');
  if (!seat) fail('no available seat in the fresh event');

  // Register users in parallel batches (password hashing is deliberately slow).
  const runId = Date.now();
  const tokens = [];
  for (let offset = 0; offset < USERS; offset += 20) {
    const batch = [];
    for (let i = offset; i < Math.min(offset + 20, USERS); i++) {
      batch.push({
        method: 'POST',
        url: `${BASE_URL}/api/auth/register`,
        body: JSON.stringify({ email: `k6-${runId}-${i}@load.test`, password: PASSWORD, displayName: `k6 user ${i}` }),
        params: { headers: JSON_HEADERS },
      });
    }
    for (const res of http.batch(batch)) {
      if (res.status !== 200) {
        fail(`registration failed: ${res.status} (raise RateLimiting__AuthPerMinute, see README) ${res.body}`);
      }
      tokens.push(res.json('accessToken'));
    }
  }

  return { eventId, seatId: seat.id, tokens };
}

export default function (data) {
  const token = data.tokens[exec.vu.idInTest - 1]; // one account per VU: the per-user rate limit never kicks in
  const res = postJson('/api/reservations', { eventId: data.eventId, seatIds: [data.seatId] }, token);

  // add(0) on every counter: a threshold on a metric with no samples would not be evaluated.
  created.add(0);
  conflicts.add(0);
  unexpected.add(0);
  if (res.status === 201) created.add(1);
  else if (res.status === 409) conflicts.add(1);
  else unexpected.add(1);

  check(res, { 'status is 201 or 409': (r) => r.status === 201 || r.status === 409 });
}

