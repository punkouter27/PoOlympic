'use strict';

const CHECKSUM_PLACEHOLDER = '@@checksum@@';
const SCHEMA_VERSION = 1;
const MAX_MATCHES = 250;

/**
 * FNV-1a 64-bit hash over UTF-8 bytes, matching C# StatsStore.Hash byte-for-byte.
 * Returns 16 lowercase hex characters.
 */
function fnv1a64(text) {
  const bytes = Buffer.from(text ?? '', 'utf8');
  let h = 14695981039346656037n;
  const prime = 1099511628211n;
  const mask = 0xffffffffffffffffn;
  for (let i = 0; i < bytes.length; i++) {
    h ^= BigInt(bytes[i]);
    h = (h * prime) & mask;
  }
  return h.toString(16).padStart(16, '0');
}

function padMatchKey(id) {
  const n = Math.max(0, Math.floor(Number(id) || 0));
  return String(n).padStart(12, '0');
}

function agentToEntity(a) {
  const id = String(a.agent || '').trim().toUpperCase();
  return {
    partitionKey: 'AGENT',
    rowKey: id,
    agent: id,
    elo: Number(a.elo ?? 1000),
    elo_peak: Number(a.elo_peak ?? a.elo ?? 1000),
    wins: Math.trunc(Number(a.wins ?? 0)),
    losses: Math.trunc(Number(a.losses ?? 0)),
    draws: Math.trunc(Number(a.draws ?? 0)),
    matches: Math.trunc(Number(a.matches ?? 0)),
    match_wins: Math.trunc(Number(a.match_wins ?? 0)),
    tournaments_won: Math.trunc(Number(a.tournaments_won ?? 0)),
    streak: Math.trunc(Number(a.streak ?? 0)),
    best_win_streak: Math.trunc(Number(a.best_win_streak ?? 0)),
    worst_loss_streak: Math.trunc(Number(a.worst_loss_streak ?? 0)),
    score_total: Math.trunc(Number(a.score_total ?? 0)),
    score_delta_total: Number(a.score_delta_total ?? 0),
    last_elo_delta: Number(a.last_elo_delta ?? 0),
  };
}

function entityToAgent(e) {
  return {
    agent: String(e.agent || e.rowKey || '').trim().toUpperCase(),
    elo: Number(e.elo ?? 1000),
    elo_peak: Number(e.elo_peak ?? 1000),
    wins: Math.trunc(Number(e.wins ?? 0)),
    losses: Math.trunc(Number(e.losses ?? 0)),
    draws: Math.trunc(Number(e.draws ?? 0)),
    matches: Math.trunc(Number(e.matches ?? 0)),
    match_wins: Math.trunc(Number(e.match_wins ?? 0)),
    tournaments_won: Math.trunc(Number(e.tournaments_won ?? 0)),
    streak: Math.trunc(Number(e.streak ?? 0)),
    best_win_streak: Math.trunc(Number(e.best_win_streak ?? 0)),
    worst_loss_streak: Math.trunc(Number(e.worst_loss_streak ?? 0)),
    score_total: Math.trunc(Number(e.score_total ?? 0)),
    score_delta_total: Number(e.score_delta_total ?? 0),
    last_elo_delta: Number(e.last_elo_delta ?? 0),
  };
}

function matchToEntity(m) {
  const id = Math.max(0, Math.trunc(Number(m.id ?? 0)));
  return {
    partitionKey: 'MATCH',
    rowKey: padMatchKey(id),
    match_id: id,
    utc: String(m.utc ?? ''),
    kind: String(m.kind ?? 'event'),
    event_number: Math.trunc(Number(m.event_number ?? 0)),
    event_name: String(m.event_name ?? ''),
    entries_json: JSON.stringify(Array.isArray(m.entries) ? m.entries : []),
  };
}

function entityToMatch(e) {
  let entries = [];
  if (typeof e.entries_json === 'string' && e.entries_json.length > 0) {
    try {
      const parsed = JSON.parse(e.entries_json);
      if (Array.isArray(parsed)) entries = parsed;
    } catch {
      entries = [];
    }
  }
  return {
    id: Math.trunc(Number(e.match_id ?? e.rowKey ?? 0)),
    utc: String(e.utc ?? ''),
    kind: String(e.kind ?? 'event'),
    event_number: Math.trunc(Number(e.event_number ?? 0)),
    event_name: String(e.event_name ?? ''),
    entries,
  };
}

function buildStatsSave(stateMeta, agents, matches) {
  const sortedMatches = [...matches].sort((a, b) => a.id - b.id);
  const capped = sortedMatches.length > MAX_MATCHES
    ? sortedMatches.slice(sortedMatches.length - MAX_MATCHES)
    : sortedMatches;

  const maxMatchId = sortedMatches.length > 0 ? sortedMatches[sortedMatches.length - 1].id : 0;
  const nextId = Math.max(
    1,
    Math.trunc(Number(stateMeta?.next_match_id ?? 1)),
    maxMatchId + 1
  );

  const saveObj = {
    schema_version: SCHEMA_VERSION,
    saved_utc: stateMeta?.saved_utc || new Date().toISOString().replace(/\.\d{3}Z$/, 'Z'),
    checksum: CHECKSUM_PLACEHOLDER,
    next_match_id: nextId,
    agents: [...agents].sort((a, b) => a.agent.localeCompare(b.agent)),
    matches: capped,
  };

  const withPlaceholder = JSON.stringify(saveObj, null, 4);
  const hash = fnv1a64(withPlaceholder);
  saveObj.checksum = hash;
  const json = withPlaceholder.replace(`"${CHECKSUM_PLACEHOLDER}"`, `"${hash}"`);
  return { save: saveObj, json };
}

function checksumValid(text) {
  if (typeof text !== 'string' || text.length === 0) return false;
  let parsed;
  try {
    parsed = JSON.parse(text);
  } catch {
    return false;
  }
  if (!parsed || !parsed.checksum || parsed.checksum === CHECKSUM_PLACEHOLDER) return false;
  const blank = text.replace(`"${parsed.checksum}"`, `"${CHECKSUM_PLACEHOLDER}"`);
  return fnv1a64(blank) === parsed.checksum;
}

function mergeIncomingSave(existingAgents, incomingSave) {
  const byId = new Map();
  for (const a of existingAgents || []) {
    if (a && a.agent) byId.set(String(a.agent).trim().toUpperCase(), a);
  }
  const upserts = [];
  for (const a of incomingSave.agents || []) {
    if (!a || !a.agent) continue;
    const id = String(a.agent).trim().toUpperCase();
    if (!id || id === 'BYE') continue;
    const entity = agentToEntity({ ...a, agent: id });
    byId.set(id, entityToAgent(entity));
    upserts.push(entity);
  }
  return { agents: upserts, mergedList: [...byId.values()] };
}

module.exports = {
  CHECKSUM_PLACEHOLDER,
  SCHEMA_VERSION,
  MAX_MATCHES,
  fnv1a64,
  padMatchKey,
  agentToEntity,
  entityToAgent,
  matchToEntity,
  entityToMatch,
  buildStatsSave,
  checksumValid,
  mergeIncomingSave,
};
