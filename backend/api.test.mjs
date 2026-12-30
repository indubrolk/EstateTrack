import test from 'node:test';
import assert from 'node:assert/strict';
import { openWorkspace, createApiServer } from './api.mjs';

async function withServer(fn) {
  const db = openWorkspace(':memory:', { pin: '2026' });
  const server = createApiServer({ database: db });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  const base = `http://127.0.0.1:${server.address().port}/api`;
  const call = async (path, { token, method = 'GET', body } = {}) => {
    const res = await fetch(base + path, {
      method,
      headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    return { status: res.status, body: await res.json() };
  };
  const signIn = async (role) => (await call('/auth/login', { method: 'POST', body: { role, pin: '2026' } })).body.token;
  try {
    await fn({ call, signIn });
  } finally {
    await new Promise((resolve) => server.close(resolve));
    db.close();
  }
}

test('login, sessions and workspace read', () =>
  withServer(async ({ call, signIn }) => {
    assert.equal((await call('/health')).status, 200);
    assert.equal((await call('/workspace')).status, 401);
    assert.equal((await call('/auth/login', { method: 'POST', body: { role: 'Estate Manager', pin: '0000' } })).status, 401);
    const token = await signIn('Estate Manager');
    const ws = await call('/workspace', { token });
    assert.equal(ws.status, 200);
    assert.equal(ws.body.workers.length, 128);
    assert.equal(ws.body.sheets.length, 2);
    assert.equal(ws.body.role, 'Estate Manager');
    assert.equal((await call('/auth/logout', { token, method: 'POST' })).status, 200);
    assert.equal((await call('/workspace', { token })).status, 401);
  }));

test('workers, entries, sheets and role permissions', () =>
  withServer(async ({ call, signIn }) => {
    const manager = await signIn('Estate Manager');
    const supervisor = await signIn('Field Supervisor');
    const worker = { id: 'ET-TEST1', name: 'Test Worker', division: 'Lower Division', rate: 1600, active: true };
    assert.equal((await call('/workers', { token: supervisor, method: 'POST', body: worker })).status, 403);
    assert.equal((await call('/workers', { token: manager, method: 'POST', body: worker })).status, 201);
    assert.equal((await call('/workers', { token: manager, method: 'POST', body: worker })).status, 409);
    const edited = await call('/workers/ET-TEST1', { token: manager, method: 'PUT', body: { ...worker, active: false } });
    assert.equal(edited.body.active, false);
    assert.equal((await call('/workers/ET-1001', { token: manager, method: 'DELETE' })).status, 409);

    const entries = [{ date: '2026-12-01', workerId: 'ET-TEST1', status: 'Present', kg: 24, block: 'Block 2' }];
    assert.equal((await call('/entries', { token: supervisor, method: 'PUT', body: { entries } })).status, 200);
    assert.equal((await call('/entries', { token: supervisor, method: 'PUT', body: { entries: [{ ...entries[0], status: 'Late' }] } })).status, 400);
    assert.equal((await call('/workers/ET-TEST1', { token: manager, method: 'DELETE' })).status, 409);

    const period = { division: 'Lower Division', start: '2026-12-01', end: '2026-12-01' };
    assert.equal((await call('/sheets', { token: supervisor, method: 'POST', body: period })).status, 403);
    const sheet = await call('/sheets', { token: manager, method: 'POST', body: period });
    assert.equal(sheet.status, 201);
    assert.equal(sheet.body.rows[0].id, 'ET-TEST1');
    assert.equal((await call('/sheets', { token: manager, method: 'POST', body: period })).status, 409);
    assert.equal((await call(`/sheets/${sheet.body.id}`, { token: manager, method: 'PATCH', body: { status: 'Rejected' } })).status, 400);
    const approved = await call(`/sheets/${sheet.body.id}`, { token: manager, method: 'PATCH', body: { status: 'Approved' } });
    assert.equal(approved.body.status, 'Approved');
    assert.equal((await call(`/sheets/${sheet.body.id}`, { token: manager, method: 'DELETE' })).status, 409);

    assert.equal((await call('/settings', { token: supervisor, method: 'PUT', body: { rates: { norm: 20, bonus: 70, employee: 8, employer: 12, etf: 3 } } })).status, 403);
    assert.equal((await call('/settings', { token: manager, method: 'PUT', body: { rates: { norm: 20, bonus: 70, employee: 8, employer: 12, etf: 3 } } })).body.rates.norm, 20);
    const ws = await call('/workspace', { token: manager });
    assert.equal(ws.body.changes['2026-12-01/ET-TEST1'].kg, 24);
    assert.equal(ws.body.rates.norm, 20);
    assert.equal(ws.body.workers[0].id, 'ET-TEST1');
  }));
