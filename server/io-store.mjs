import { open, mkdir, readFile, stat, readdir, unlink } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { intentDigest } from '../src/io-contract.mjs';

const fail = (code, message) => { throw Object.assign(Error(message), { code, retryable: false, uncertain: false }); };
const idOf = id => {
  if (typeof id !== 'string' || !/^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(id) || /^0+$/.test(id.replaceAll('-', '')))
    fail('INVALID_REQUEST', 'A nonzero retained operation GUID is required');
  return id.replaceAll('-', '').toLowerCase();
};
export { idOf as normalizeIoId };
async function exists(path) { try { await stat(path); return true; } catch (e) { if (e.code === 'ENOENT') return false; throw e; } }
async function durableCreate(path, value) {
  const file = await open(path, 'wx');
  try { await file.writeFile(JSON.stringify(value)); await file.sync(); } finally { await file.close(); }
}

// Reference implementation: one host, exclusive OS create lock, fsync'ed journal
// records. Stale locks fail closed; recovery after a crash, power loss or on
// shared storage is not covered. No timeout steals another writer.
export async function createIoStore({ directory, scope, initialize = false, fault = async () => {} }) {
  const root = resolve(directory), marker = root + '.identity.json';
  const scopeDigest = intentDigest(scope);
  const hasMarker = await exists(marker), hasRoot = await exists(root);
  if (!hasMarker) {
    if (!initialize || hasRoot) fail('RECOVERY_REQUIRED', 'I/O store identity is absent; explicit empty-store initialization required');
    await durableCreate(marker, { schema: 1, root, scopeDigest });
    await mkdir(root);
  } else {
    let identity;
    try { identity = JSON.parse(await readFile(marker, 'utf8')); } catch { fail('RECOVERY_REQUIRED', 'I/O store identity is corrupt'); }
    if (identity.schema !== 1 || identity.root !== root || identity.scopeDigest !== scopeDigest) fail('ACCESS_DENIED', 'I/O store scope mismatch');
    if (!hasRoot) fail('RECOVERY_REQUIRED', 'Initialized I/O store disappeared');
  }
  const path = (id, suffix) => join(root, idOf(id) + suffix);
  async function health() {
    if (!await exists(root) || !await exists(marker)) fail('RECOVERY_REQUIRED', 'Initialized I/O state is missing');
  }
  async function locked(id, action) {
    await health(); const lockPath = path(id, '.lock'); let lock;
    try { lock = await open(lockPath, 'wx'); }
    catch (e) { if (e.code === 'EEXIST') fail('CONFLICT', 'Operation is held by another or interrupted writer'); throw e; }
    try { return await action(); }
    finally { await lock.close(); await unlink(lockPath); }
  }
  async function load(id) {
    await health();
    let reservation, lines;
    try { reservation = JSON.parse(await readFile(path(id, '.reservation'), 'utf8')); }
    catch { fail('RECOVERY_REQUIRED', 'Operation reservation is missing or corrupt'); }
    if (reservation.scopeDigest !== scopeDigest || reservation.requestId !== idOf(id)) fail('ACCESS_DENIED', 'Operation ownership mismatch');
    try { lines = (await readFile(path(id, '.journal'), 'utf8')).split('\n'); }
    catch { fail('RECOVERY_REQUIRED', 'Reserved operation journal is missing'); }
    if (lines.pop() !== '') fail('RECOVERY_REQUIRED', 'Operation checkpoint is incomplete');
    let previous = '', state;
    for (let sequence = 0; sequence < lines.length; sequence++) {
      let record;
      try { record = JSON.parse(lines[sequence]); } catch { fail('RECOVERY_REQUIRED', 'Operation checkpoint is corrupt'); }
      const { checksum, ...payload } = record;
      if (payload.sequence !== sequence + 1 || payload.previous !== previous || checksum !== intentDigest(payload) ||
        payload.state.requestDigest !== reservation.requestDigest || payload.state.requestId !== reservation.requestId)
        fail('RECOVERY_REQUIRED', 'Operation checkpoint chain is invalid');
      previous = checksum; state = payload.state;
    }
    let headLines;
    try { headLines = (await readFile(path(id, '.heads'), 'utf8')).split('\n'); }
    catch { fail('RECOVERY_REQUIRED', 'Independent checkpoint heads are absent'); }
    if (headLines.pop() !== '' || headLines.length !== lines.length) fail('RECOVERY_REQUIRED', 'Checkpoint head and journal disagree');
    for (let index = 0; index < headLines.length; index++) {
      let head;
      try { head = JSON.parse(headLines[index]); } catch { fail('RECOVERY_REQUIRED', 'Checkpoint head is corrupt'); }
      if (head.sequence !== index + 1 || head.checksum !== JSON.parse(lines[index]).checksum)
        fail('RECOVERY_REQUIRED', 'Checkpoint head does not match journal');
    }
    if (!state) fail('RECOVERY_REQUIRED', 'Reserved operation has no checkpoint');
    return { state, sequence: lines.length, checksum: previous };
  }
  async function append(id, state, prior = { sequence: 0, checksum: '' }) {
    await fault('beforeCheckpoint', structuredClone(state));
    const payload = { sequence: prior.sequence + 1, previous: prior.checksum, state };
    const record = { ...payload, checksum: intentDigest(payload) };
    // Reserve the next checkpoint independently before writing its payload.
    // Missing/truncated newest payload must not fall back to an older phase.
    const head = await open(path(id, '.heads'), prior.sequence === 0 ? 'wx' : 'a');
    try { await head.writeFile(JSON.stringify({ sequence: record.sequence, checksum: record.checksum }) + '\n'); await head.sync(); }
    finally { await head.close(); }
    const file = await open(path(id, '.journal'), prior.sequence === 0 ? 'wx' : 'a');
    try { await file.writeFile(JSON.stringify(record) + '\n'); await file.sync(); } finally { await file.close(); }
    await fault('afterCheckpoint', structuredClone(state));
    return { state, sequence: record.sequence, checksum: record.checksum };
  }
  return {
    scope: structuredClone(scope), locked, load, append,
    async reserve(id, requestDigest) {
      await health();
      await durableCreate(path(id, '.reservation'), { schema: 1, requestId: idOf(id), scopeDigest, requestDigest });
      await fault('afterReservation', { requestId: idOf(id) });
    },
    async hasReservation(id) { await health(); return exists(path(id, '.reservation')); },
    async inventory({ cursor = null, pageSize }) {
      if (!Number.isSafeInteger(pageSize) || pageSize < 1) fail('INVALID_REQUEST', 'Positive inventory page size required');
      await health();
      const names = (await readdir(root)).filter(n => n.endsWith('.reservation')).sort();
      const selected = names.filter(n => cursor === null || n > cursor).slice(0, pageSize + 1);
      return { items: selected.slice(0, pageSize).map(n => ({ requestId: n.slice(0, -12) })),
        nextCursor: selected.length > pageSize ? selected[pageSize - 1] : null,
        enumeration: 'directory inventory buffered; page outputs bounded' };
    }
  };
}
