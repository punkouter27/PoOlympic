'use strict';

const { TableClient } = require('@azure/data-tables');
const {
  SCHEMA_VERSION,
  agentToEntity,
  entityToAgent,
  matchToEntity,
  entityToMatch,
  buildStatsSave,
  mergeIncomingSave,
} = require('./eloCodec');

const TABLE_AGENTS = 'EloAgents';
const TABLE_MATCHES = 'EloMatches';
const TABLE_STATE = 'EloState';

function isNotFound(err) {
  return err && (err.statusCode === 404 || err.code === 'ResourceNotFound');
}

function isConflict(err) {
  return err && (err.statusCode === 409 || err.code === 'TableAlreadyExists');
}

class AzureTableEloStore {
  constructor(connectionString) {
    if (!connectionString || !String(connectionString).trim()) {
      throw new Error('ELO_STORAGE_CONNECTION_STRING is not configured.');
    }
    this.agents = TableClient.fromConnectionString(connectionString, TABLE_AGENTS);
    this.matches = TableClient.fromConnectionString(connectionString, TABLE_MATCHES);
    this.state = TableClient.fromConnectionString(connectionString, TABLE_STATE);
    this._ready = false;
  }

  async ensureTables() {
    if (this._ready) return;
    for (const client of [this.agents, this.matches, this.state]) {
      try {
        await client.createTable();
      } catch (err) {
        if (!isConflict(err)) throw err;
      }
    }
    this._ready = true;
  }

  async _readState() {
    try {
      return await this.state.getEntity('STATE', 'main');
    } catch (err) {
      if (isNotFound(err)) return null;
      throw err;
    }
  }

  async _listAgents() {
    const out = [];
    for await (const entity of this.agents.listEntities({
      queryOptions: { filter: "PartitionKey eq 'AGENT'" },
    })) {
      out.push(entityToAgent(entity));
    }
    return out;
  }

  async _listMatches() {
    const out = [];
    for await (const entity of this.matches.listEntities({
      queryOptions: { filter: "PartitionKey eq 'MATCH'" },
    })) {
      out.push(entityToMatch(entity));
    }
    return out;
  }

  async getHealth() {
    await this.ensureTables();
    const [state, agents, matches] = await Promise.all([
      this._readState(),
      this._listAgents(),
      this._listMatches(),
    ]);
    return {
      ok: true,
      storage: 'AzureTableStorage',
      agents: agents.length,
      matches: matches.length,
      next_match_id: Math.max(1, Math.trunc(Number(state?.next_match_id ?? 1))),
      utc: new Date().toISOString().replace(/\.\d{3}Z$/, 'Z'),
    };
  }

  async getSnapshot() {
    await this.ensureTables();
    const [state, agents, matches] = await Promise.all([
      this._readState(),
      this._listAgents(),
      this._listMatches(),
    ]);
    return buildStatsSave(state, agents, matches);
  }

  async upsertSave(incomingSave) {
    await this.ensureTables();
    const existingState = await this._readState();
    const existingAgents = await this._listAgents();
    const { agents: agentEntities } = mergeIncomingSave(existingAgents, incomingSave);

    for (const entity of agentEntities) {
      await this.agents.upsertEntity(entity, 'Replace');
    }

    const matchList = Array.isArray(incomingSave.matches) ? incomingSave.matches : [];
    let maxMatchId = 0;
    for (const m of matchList) {
      if (!m || m.id == null) continue;
      const entity = matchToEntity(m);
      if (entity.match_id > maxMatchId) maxMatchId = entity.match_id;
      await this.matches.upsertEntity(entity, 'Replace');
    }

    const savedUtc = new Date().toISOString().replace(/\.\d{3}Z$/, 'Z');
    const nextMatchId = Math.max(
      1,
      Math.trunc(Number(existingState?.next_match_id ?? 1)),
      Math.trunc(Number(incomingSave.next_match_id ?? 1)),
      maxMatchId + 1
    );

    await this.state.upsertEntity(
      {
        partitionKey: 'STATE',
        rowKey: 'main',
        schema_version: SCHEMA_VERSION,
        saved_utc: savedUtc,
        next_match_id: nextMatchId,
      },
      'Replace'
    );

    return {
      ok: true,
      saved_utc: savedUtc,
      next_match_id: nextMatchId,
      agents: agentEntities.length,
      matches: matchList.length,
    };
  }

  async resetAll() {
    await this.ensureTables();
    for await (const e of this.agents.listEntities()) {
      await this.agents.deleteEntity(e.partitionKey, e.rowKey);
    }
    for await (const e of this.matches.listEntities()) {
      await this.matches.deleteEntity(e.partitionKey, e.rowKey);
    }
    try {
      await this.state.deleteEntity('STATE', 'main');
    } catch (err) {
      if (!isNotFound(err)) throw err;
    }
    return { ok: true, reset: true };
  }
}

class MemoryTableEloStore {
  constructor() {
    this.agents = new Map();
    this.matches = new Map();
    this.state = null;
  }

  async getHealth() {
    return {
      ok: true,
      storage: 'AzureTableStorage',
      agents: this.agents.size,
      matches: this.matches.size,
      next_match_id: Math.max(1, Math.trunc(Number(this.state?.next_match_id ?? 1))),
      utc: new Date().toISOString().replace(/\.\d{3}Z$/, 'Z'),
    };
  }

  async getSnapshot() {
    const agents = [...this.agents.values()].map(entityToAgent);
    const matches = [...this.matches.values()].map(entityToMatch);
    return buildStatsSave(this.state, agents, matches);
  }

  async upsertSave(incomingSave) {
    const existingAgents = [...this.agents.values()].map(entityToAgent);
    const { agents: agentEntities } = mergeIncomingSave(existingAgents, incomingSave);
    for (const entity of agentEntities) {
      this.agents.set(entity.rowKey, entity);
    }

    const matchList = Array.isArray(incomingSave.matches) ? incomingSave.matches : [];
    let maxMatchId = 0;
    for (const m of matchList) {
      if (!m || m.id == null) continue;
      const entity = matchToEntity(m);
      if (entity.match_id > maxMatchId) maxMatchId = entity.match_id;
      this.matches.set(entity.rowKey, entity);
    }

    const savedUtc = new Date().toISOString().replace(/\.\d{3}Z$/, 'Z');
    const nextMatchId = Math.max(
      1,
      Math.trunc(Number(this.state?.next_match_id ?? 1)),
      Math.trunc(Number(incomingSave.next_match_id ?? 1)),
      maxMatchId + 1
    );
    this.state = {
      partitionKey: 'STATE',
      rowKey: 'main',
      schema_version: SCHEMA_VERSION,
      saved_utc: savedUtc,
      next_match_id: nextMatchId,
    };

    return {
      ok: true,
      saved_utc: savedUtc,
      next_match_id: nextMatchId,
      agents: agentEntities.length,
      matches: matchList.length,
    };
  }

  async resetAll() {
    this.agents.clear();
    this.matches.clear();
    this.state = null;
    return { ok: true, reset: true };
  }
}

module.exports = {
  TABLE_AGENTS,
  TABLE_MATCHES,
  TABLE_STATE,
  AzureTableEloStore,
  MemoryTableEloStore,
};
