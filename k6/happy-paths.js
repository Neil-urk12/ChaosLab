// k6 happy-path test for the ChaosLab API.
//
// setup():  one user walks the core flow once: sign in -> create project -> import the demo spec -> save the target
//           and its bearer token -> generate scenarios -> run them -> wait for the run -> findings -> PDF report.
// default:  BROWSE_VUS users then read the pages that flow filled (overview, project, spec, scenarios, runs,
//           findings, reports) for BROWSE_DURATION, to check they hold up under light load.
//
// Needs a running backend and the demo API (examples/demo-api, port 8090) on the same machine:
//   k6 run -e USERNAME=admin -e PASSWORD='...' k6/happy-paths.js
// Env:  BASE_URL    ChaosLab backend (default http://127.0.0.1:5274, `make start`; use http://127.0.0.1:8080 for `make up`)
//       DEMO_URL    the demo API as k6 sees it (default http://127.0.0.1:8090)
//       TARGET_URL  the demo API as the backend sees it (default DEMO_URL). A containerized backend can't use
//                   host.containers.internal (link-local under rootless Podman, blocked on purpose); run the demo on the
//                   backend's network, as examples/demo-api/README.md shows, and pass http://demo-api:8090.
//
// Each run adds a "k6 happy path" project and there is no project delete, so point it at a scratch database.
import http from 'k6/http';
import { check, fail, sleep } from 'k6';

const API = (__ENV.BASE_URL || 'http://127.0.0.1:5274').replace(/\/+$/, '') + '/api';
const DEMO = (__ENV.DEMO_URL || 'http://127.0.0.1:8090').replace(/\/+$/, '');
const TARGET = __ENV.TARGET_URL || DEMO;
const RUN_TIMEOUT_S = 240;

export const options = {
  setupTimeout: '6m',
  scenarios: {
    browse: {
      executor: 'constant-vus',
      vus: Number(__ENV.BROWSE_VUS || 10),
      duration: __ENV.BROWSE_DURATION || '30s',
    },
  },
  thresholds: {
    checks: ['rate==1'],
    http_req_failed: ['rate<0.01'],
    'http_req_duration{page:browse}': ['p(95)<800'],
  },
};

function json(body) {
  return JSON.stringify(body);
}

function client(token) {
  const params = (extra = {}) => ({
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
    ...extra,
  });
  return {
    get: (path, tags) => http.get(API + path, params({ tags })),
    post: (path, body) => http.post(API + path, json(body ?? {}), params()),
    put: (path, body) => http.put(API + path, json(body), params()),
  };
}

// Checks the status and fails the whole test when a setup step breaks, since later steps depend on it.
function must(res, status, step) {
  if (!check(res, { [`${step} -> ${status}`]: (r) => r.status === status })) {
    fail(`${step}: expected ${status}, got ${res.status} ${String(res.body).slice(0, 300)}`);
  }
  return res;
}

export function setup() {
  if (!__ENV.USERNAME || !__ENV.PASSWORD) fail('Set USERNAME and PASSWORD (-e USERNAME=... -e PASSWORD=...).');
  const credentials = json({ identifier: __ENV.USERNAME, password: __ENV.PASSWORD });
  const jsonHeaders = { headers: { 'Content-Type': 'application/json' } };

  // The web client's cookie sign-in, then the bearer token the rest of the test uses.
  must(http.post(`${API}/auth/login`, credentials, jsonHeaders), 200, 'cookie login');
  const token = must(http.post(`${API}/auth/token`, credentials, jsonHeaders), 200, 'token login').json('accessToken');
  const api = client(token);
  must(api.get('/auth/me'), 200, 'me');

  const project = must(
    api.post('/projects', { name: `k6 happy path ${Date.now()}`, description: 'Created by k6/happy-paths.js' }),
    201, 'create project').json('id');
  const p = `/projects/${project}`;

  const spec = must(http.get(`${DEMO}/openapi.json`), 200, 'fetch demo spec').body;
  must(api.post(`${p}/spec`, { source: 'Paste', content: spec, filename: 'openapi.json' }), 201, 'import spec');
  must(api.get(`${p}/spec`), 200, 'get spec');

  must(api.put(`${p}/environment`, {
    baseUrl: TARGET, kind: 'Development', requestTimeoutSeconds: 10, verifyTls: true, authorized: true,
  }), 204, 'save target');
  must(api.put(`${p}/environment/credentials/HTTPBearer`, { authType: 'Bearer', secret: 'demo-token' }), 204,
    'save bearer credential');

  must(api.post(`${p}/scenarios/generate`), 200, 'generate scenarios');
  const scenarioIds = must(api.get(`${p}/scenarios`), 200, 'list scenarios').json('scenarios')
    .filter((s) => s.enabled).map((s) => s.id);
  if (scenarioIds.length === 0) fail('Scenario generation produced no enabled scenarios.');

  const preflight = must(api.get(`${p}/runs/preflight`), 200, 'preflight');
  check(preflight, { 'preflight has no blockers': (r) => r.json('blockers').length === 0 });

  const run = must(api.post(`${p}/runs`, {
    scenarioIds, concurrency: 2, baselineRequests: true, confirmStateChanging: true,
  }), 201, 'start run').json('id');

  let status = 'Queued';
  for (let waited = 0; ['Queued', 'Running'].includes(status); waited += 2) {
    if (waited >= RUN_TIMEOUT_S) fail(`Run ${run} still ${status} after ${RUN_TIMEOUT_S}s.`);
    sleep(2);
    status = must(api.get(`${p}/runs/${run}`), 200, 'poll run').json('status');
  }
  if (!check(status, { 'run completed': (s) => s === 'Completed' })) {
    fail(`Run ${run} ended with status ${status}.`);
  }

  must(api.get(`${p}/findings`), 200, 'list findings');
  const reportUrl = must(api.post(`${p}/runs/${run}/reports`), 201, 'generate report').headers.Location;
  const pdf = must(http.get(API.replace(/\/api$/, '') + reportUrl, { headers: { Authorization: `Bearer ${token}` } }),
    200, 'download report');
  check(pdf, { 'report is a PDF': (r) => String(r.headers['Content-Type']).includes('pdf') });

  console.log(`Happy-path flow done: project ${project}, run ${run} (${scenarioIds.length} scenarios, ${status}).`);
  return { token, project, run };
}

export default function (data) {
  const api = client(data.token);
  const p = `/projects/${data.project}`;
  const tags = { page: 'browse' };
  const reads = [
    '/auth/me', '/projects', '/projects/overview', p, `${p}/spec`, `${p}/environment`, `${p}/members`,
    `${p}/scenarios`, `${p}/runs`, `${p}/runs/${data.run}`, `${p}/findings`, `${p}/runs/${data.run}/reports`,
  ];
  for (const path of reads) {
    check(api.get(path, tags), { [`GET ${path.replace(/[0-9a-f-]{36}/g, ':id')} -> 200`]: (r) => r.status === 200 });
  }
  sleep(1);
}
