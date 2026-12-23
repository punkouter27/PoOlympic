'use strict';

const { app } = require('@azure/functions');
const { AzureTableEloStore } = require('../tableStore');

const CORS_HEADERS = {
  'Access-Control-Allow-Origin': '*',
  'Access-Control-Allow-Methods': 'GET, POST, DELETE, OPTIONS',
  'Access-Control-Allow-Headers': 'Content-Type, X-Confirm-Reset',
  'Cache-Control': 'no-store',
};

let _store = null;

function getStore() {
  if (!_store) {
    const conn = process.env.ELO_STORAGE_CONNECTION_STRING;
    if (!conn || !conn.trim()) return null;
    _store = new AzureTableEloStore(conn);
  }
  return _store;
}

function jsonResponse(status, body) {
  return {
    status,
    headers: {
      ...CORS_HEADERS,
      'Content-Type': 'application/json; charset=utf-8',
    },
    body: typeof body === 'string' ? body : JSON.stringify(body),
  };
}

function createHandlers(storeProvider) {
  async function health(req, context) {
    if (req.method === 'OPTIONS') return { status: 204, headers: CORS_HEADERS };
    const store = storeProvider();
    if (!store) {
      return jsonResponse(503, { ok: false, error: 'ELO_STORAGE_CONNECTION_STRING is not configured.' });
    }
    try {
      const info = await store.getHealth();
      return jsonResponse(200, info);
    } catch (err) {
      context?.error?.('elo/health error:', err);
      return jsonResponse(503, { ok: false, error: String(err?.message || err) });
    }
  }

  async function elo(req, context) {
    if (req.method === 'OPTIONS') return { status: 204, headers: CORS_HEADERS };
    const store = storeProvider();
    if (!store) {
      return jsonResponse(503, { ok: false, error: 'ELO_STORAGE_CONNECTION_STRING is not configured.' });
    }
    try {
      if (req.method === 'GET') {
        const { json } = await store.getSnapshot();
        return jsonResponse(200, json);
      }

      if (req.method === 'POST') {
        let payload;
        try {
          payload = await req.json();
        } catch {
          return jsonResponse(400, { ok: false, error: 'Invalid JSON body.' });
        }
        if (!payload || typeof payload !== 'object' || !Array.isArray(payload.agents)) {
          return jsonResponse(400, { ok: false, error: 'Payload must be a StatsSave object with an agents array.' });
        }
        const result = await store.upsertSave(payload);
        return jsonResponse(200, result);
      }

      if (req.method === 'DELETE') {
        const confirm = req.headers?.get?.('x-confirm-reset') || '';
        if (String(confirm).toLowerCase() !== 'true') {
          return jsonResponse(400, { ok: false, error: 'Missing X-Confirm-Reset: true header.' });
        }
        const result = await store.resetAll();
        return jsonResponse(200, result);
      }

      return jsonResponse(405, { ok: false, error: `Unsupported method ${req.method}` });
    } catch (err) {
      context?.error?.('elo error:', err);
      return jsonResponse(500, { ok: false, error: String(err?.message || err) });
    }
  }

  return { health, elo };
}

const handlers = createHandlers(getStore);

app.http('elo-health', {
  methods: ['GET', 'OPTIONS'],
  authLevel: 'anonymous',
  route: 'elo/health',
  handler: handlers.health,
});

app.http('elo', {
  methods: ['GET', 'POST', 'DELETE', 'OPTIONS'],
  authLevel: 'anonymous',
  route: 'elo',
  handler: handlers.elo,
});

module.exports = { createHandlers, CORS_HEADERS };
