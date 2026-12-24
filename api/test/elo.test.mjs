import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const { fnv1a64, checksumValid, padMatchKey, MAX_MATCHES } = require('../src/eloCodec');
const { MemoryTableEloStore } = require('../src/tableStore');
const { createHandlers } = require('../src/functions/elo');

function makeReq(method, body = null, headers = {}) {
  const hdrMap = new Map(Object.entries(headers).map(([k, v]) => [k.toLowerCase(), v]));
  return {
    method,
    headers: { get: (k) => hdrMap.get(String(k).toLowerCase()) || '' },
    async json() {
      if (body === null) throw new Error('no body');
      return body;
    },
  };
}

test('FNV-1a 64 matches standard test vector and C# StatsStore.Hash', () => {
  assert.equal(fnv1a64(''), 'cbf29ce484222325');
  assert.equal(fnv1a64('foobar'), '85944171f73967e8');
  assert.equal(padMatchKey(42), '000000000042');
});

test('GET /api/elo/health, POST upsert, GET snapshot, and DELETE reset work end-to-end with CORS', async () => {
  const store = new MemoryTableEloStore();
  const { health, elo } = createHandlers(() => store);

  // OPTIONS preflight
  const opt = await elo(makeReq('OPTIONS'));
  assert.equal(opt.status, 204);
  assert.equal(opt.headers['Access-Control-Allow-Origin'], '*');

  // Initial health
  const h0 = await health(makeReq('GET'));
  assert.equal(h0.status, 200);
  const h0Body = JSON.parse(h0.body);
  assert.equal(h0Body.ok, true);
  assert.equal(h0Body.storage, 'AzureTableStorage');
  assert.equal(h0Body.agents, 0);

  // POST valid StatsSave
  const payload = {
    schema_version: 1,
    next_match_id: 2,
    agents: [
      { agent: 'MATT', elo: 1415.686, elo_peak: 1506.0, wins: 10, losses: 2, draws: 0, matches: 5, match_wins: 4, tournaments_won: 1, streak: 3, best_win_streak: 4, worst_loss_streak: 1, score_total: 46, score_delta_total: 12.5, last_elo_delta: 4.6 },
      { agent: 'GRANDPA', elo: 1114.6082, elo_peak: 1114.6082, wins: 5, losses: 3, draws: 0, matches: 3, match_wins: 1, tournaments_won: 0, streak: 1, best_win_streak: 1, worst_loss_streak: 2, score_total: 24, score_delta_total: 2.0, last_elo_delta: 8.2 },
    ],
    matches: [
      { id: 1, utc: '2026-12-23T16:00:00Z', kind: 'event', event_number: 16, event_name: 'Event_TugOfWar', entries: [{ agent: 'MATT', lane: 1, place: 1, score: 10, score_delta: 2, elo_before: 1411, elo_after: 1415.686 }] },
    ],
  };
  const post = await elo(makeReq('POST', payload));
  assert.equal(post.status, 200);
  assert.equal(post.headers['Access-Control-Allow-Origin'], '*');

  // GET snapshot returns checksum-valid StatsSave
  const get = await elo(makeReq('GET'));
  assert.equal(get.status, 200);
  assert.equal(checksumValid(get.body), true);
  const snap = JSON.parse(get.body);
  assert.equal(snap.schema_version, 1);
  assert.equal(snap.agents.length, 2);
  assert.equal(snap.matches.length, 1);
  assert.equal(snap.agents.find((a) => a.agent === 'GRANDPA').elo, 1114.6082);

  // DELETE requires confirmation header
  const delBad = await elo(makeReq('DELETE'));
  assert.equal(delBad.status, 400);

  const delOk = await elo(makeReq('DELETE', null, { 'X-Confirm-Reset': 'true' }));
  assert.equal(delOk.status, 200);
  const h1 = JSON.parse((await health(makeReq('GET'))).body);
  assert.equal(h1.agents, 0);
  assert.equal(h1.matches, 0);
});

test('Snapshot caps returned matches at 250 while Azure Table retains all matches', async () => {
  const store = new MemoryTableEloStore();
  const matches = [];
  for (let i = 1; i <= MAX_MATCHES + 35; i++) {
    matches.push({ id: i, utc: '2026-12-23T16:00:00Z', kind: 'event', event_number: 1, event_name: 'E01', entries: [] });
  }
  await store.upsertSave({ schema_version: 1, next_match_id: MAX_MATCHES + 36, agents: [{ agent: 'MATT', elo: 1200 }], matches });

  assert.equal(store.matches.size, MAX_MATCHES + 35);
  const { save, json } = await store.getSnapshot();
  assert.equal(checksumValid(json), true);
  assert.equal(save.matches.length, MAX_MATCHES);
  assert.equal(save.matches[0].id, 36);
  assert.equal(save.matches[save.matches.length - 1].id, MAX_MATCHES + 35);
});
