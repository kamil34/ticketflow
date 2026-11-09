// Read throughput: anonymous visitors browsing the event list and opening seat maps.
//
//   k6 run -e BASE_URL=http://localhost:8080 tests/load/browse.js
//
// Read endpoints are not rate limited, so no special API configuration is needed.
import http from 'k6/http';
import { check, sleep } from 'k6';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:8080';
const VUS = parseInt(__ENV.VUS || '50', 10);

export const options = {
  scenarios: {
    browse: {
      executor: 'ramping-vus',
      startVUs: 0,
      stages: [
        { duration: '15s', target: VUS }, // ramp up
        { duration: __ENV.DURATION || '45s', target: VUS }, // steady state
        { duration: '10s', target: 0 }, // ramp down
      ],
      gracefulRampDown: '5s',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    'http_req_duration{endpoint:events}': ['p(95)<300'],
    'http_req_duration{endpoint:seats}': ['p(95)<300'],
    checks: ['rate>0.99'],
  },
};

export default function () {
  const list = http.get(`${BASE_URL}/api/events?page=1&pageSize=20`, { tags: { endpoint: 'events' } });
  check(list, { 'events 200': (r) => r.status === 200 });

  const items = list.status === 200 ? list.json('items') : [];
  if (items.length > 0) {
    const event = items[Math.floor(Math.random() * items.length)];
    const seats = http.get(`${BASE_URL}/api/events/${event.id}/seats`, { tags: { endpoint: 'seats' } });
    check(seats, { 'seats 200': (r) => r.status === 200 && r.json('seats').length > 0 });
  }

  sleep(Math.random() * 0.5 + 0.25); // think time between page views
}
