import { createHash } from 'node:crypto';
import { open, mkdir, readFile, rename, readdir, rm, rmdir, stat, lstat, realpath } from 'node:fs/promises';
import { join, resolve, relative, isAbsolute } from 'node:path';

const hash = value => createHash('sha256').update(value).digest('hex');

// Windows refuses to replace a file while another process holds it open. A virus scanner or search indexer
// often reads a file just after it is written, and the replace then fails with EPERM, EACCES or EBUSY.
// That lock clears in moments, so those errors are retried on Windows with a short backoff.
// The retry window is 60 seconds, as in graceful-fs for the same case. Other errors are reported at once.
const REPLACE_RETRY_WINDOW_MS = 60000;
export async function replaceFile(from, to, { renameFile = rename, platform = process.platform } = {}) {
  const started = Date.now();
  for (let delay = 10; ; delay = Math.min(delay * 2, 100)) {
    try { return await renameFile(from, to); }
    catch (error) {
      const transient = platform === 'win32' && ['EPERM', 'EACCES', 'EBUSY'].includes(error.code);
      if (!transient || Date.now() - started >= REPLACE_RETRY_WINDOW_MS) throw error;
      await new Promise(done => setTimeout(done, delay));
    }
  }
}
const encode = value => JSON.stringify(value);
const fail = message => { throw new Error(message); };

// Local integration adapter. Native Ferry must bind these operations to the
// authenticated user's Sandbox UserData/Ferry folder with the same semantics.
export function createNodeStaging(root) {
  if (typeof root !== 'string' || root.length === 0) fail('Staging root required');
  const directory = requestId => join(root, hash(requestId));
  const statePath = requestId => join(directory(requestId), 'state.json');
  const dataPath = requestId => join(directory(requestId), 'data.partial');
  async function readState(requestId) {
    try { return JSON.parse(await readFile(statePath(requestId), 'utf8')); }
    catch (error) { if (error.code === 'ENOENT') return null; throw error; }
  }
  async function putState(state) {
    const target = statePath(state.requestId);
    const temp = join(directory(state.requestId), 'state.next');
    const file = await open(temp, 'w');
    try { await file.writeFile(encode(state)); await file.sync(); } finally { await file.close(); }
    await replaceFile(temp, target);
  }
  async function locked(requestId, action) {
    const lockPath = join(directory(requestId), 'write.lock');
    let lock;
    try { lock = await open(lockPath, 'wx'); }
    catch (error) { if (error.code === 'EEXIST') fail('Transfer writer already active or stale lock needs review'); throw error; }
    try { return await action(); }
    finally { await lock.close(); await rm(lockPath, { force: true }); }
  }
  async function begin(facts) {
    await mkdir(directory(facts.requestId), { recursive: true });
    return locked(facts.requestId, async () => {
      const existing = await readState(facts.requestId);
      if (existing) {
        if (encode(existing.facts) !== encode(facts)) fail('Request ID belongs to different transfer facts');
        return existing;
      }
      const data = await open(dataPath(facts.requestId), 'wx');
      await data.close();
      const state = { ...facts, facts, acceptedBytes: 0, phase: 'transfer', updatedUtc: new Date().toISOString() };
      await putState(state);
      return state;
    });
  }
  // The retained state, or null when this request has none.
  async function find(requestId) { return readState(requestId); }
  async function status(requestId) {
    const state = await readState(requestId);
    if (!state) fail('Transfer not found');
    if (state.phase === 'transfer') {
      const info = await stat(dataPath(requestId));
      if (info.size < state.acceptedBytes) fail('Staging bytes missing after checkpoint');
      // A reader may observe bytes written before their checkpoint is saved.
      // Only a writer holding the transfer lock may discard that suffix.
    }
    return state;
  }
  async function write(record, offset, bytes, sha256) {
    return locked(record.requestId, async () => {
      const current = await status(record.requestId);
      if (current.phase !== 'transfer') fail('Transfer is not accepting bytes');
      const file = await open(dataPath(record.requestId), 'r+');
      try {
        if ((await file.stat()).size > current.acceptedBytes) await file.truncate(current.acceptedBytes);
        if (offset < current.acceptedBytes) {
          if (offset + bytes.length > current.acceptedBytes) fail('Overlapping chunk conflicts with checkpoint');
          const persisted = Buffer.alloc(bytes.length);
          const { bytesRead } = await file.read(persisted, 0, bytes.length, offset);
          if (bytesRead !== bytes.length || hash(persisted) !== sha256) fail('Conflicting retried chunk');
          return current;
        }
        if (offset !== current.acceptedBytes) fail('Non-sequential chunk');
        let written = 0;
        while (written < bytes.length) {
          const result = await file.write(bytes, written, bytes.length - written, offset + written);
          if (result.bytesWritten <= 0) fail('Short staging write');
          written += result.bytesWritten;
        }
        await file.sync();
      } finally { await file.close(); }
      current.acceptedBytes += bytes.length;
      current.updatedUtc = new Date().toISOString();
      await putState(current);
      return current;
    });
  }
  async function fileHash(record) {
    const current = await status(record.requestId);
    if (current.acceptedBytes !== current.source.byteLength) fail('Staging incomplete');
    const file = await open(dataPath(record.requestId), 'r');
    const digest = createHash('sha256');
    const buffer = Buffer.alloc(1024 * 1024);
    try {
      let offset = 0;
      while (offset < current.acceptedBytes) {
        const size = Math.min(buffer.length, current.acceptedBytes - offset);
        const { bytesRead } = await file.read(buffer, 0, size, offset);
        if (bytesRead <= 0) fail('Short staging read');
        digest.update(buffer.subarray(0, bytesRead)); offset += bytesRead;
      }
    } finally { await file.close(); }
    return digest.digest('hex');
  }
  async function transition(record, phase, extra = {}) {
    return locked(record.requestId, async () => {
      const current = await status(record.requestId);
      if (phase === 'publishing') {
        if (current.phase === 'complete') return current;
        if (current.phase === 'publishing' || current.phase === 'uncertain')
          throw Object.assign(new Error('Reconcile the same transfer before publishing again.'),
            { code: 'PUBLICATION_UNCERTAIN', uncertain: true, retryable: false });
        if (current.phase !== 'transfer')
          throw Object.assign(new Error('Transfer cannot be published.'),
            { code: 'INVALID_REQUEST', uncertain: false, retryable: false });
      }
      const allowed = { uncertain: ['publishing', 'uncertain'], transfer: ['publishing', 'uncertain'],
        complete: ['publishing', 'uncertain'], cancelled: ['transfer'] };
      if (phase !== 'publishing') {
        if (current.phase === phase && (phase !== 'complete' || encode(current.receipt) === encode(extra.receipt))) return current;
        if (!allowed[phase]?.includes(current.phase))
          throw Object.assign(Error(`Cannot change ${current.phase} transfer to ${phase}`), { code: 'CONFLICT', uncertain: false, retryable: false });
      }
      const next = { ...current, ...extra, phase, updatedUtc: new Date().toISOString() };
      await putState(next);
      return next;
    });
  }
  async function readWhole(reference, maximum) {
    const current = await status(reference.requestId);
    if (current.phase !== 'publishing' && current.phase !== 'uncertain') fail('Staging reference not ready');
    if (maximum !== undefined && current.source.byteLength > maximum) fail('Staging exceeds plugin limit');
    const bytes = await readFile(dataPath(reference.requestId));
    if (bytes.length !== current.source.byteLength) fail('Staging length mismatch');
    return bytes;
  }
  async function cleanup({ context, dryRun = true, limit, cursor = '', inactiveBeforeUtc } = {}) {
    if (!Number.isInteger(limit) || limit < 1) fail('Invalid cleanup limit');
    if (typeof cursor !== 'string' || typeof inactiveBeforeUtc !== 'string' ||
      !Number.isFinite(Date.parse(inactiveBeforeUtc))) fail('Cleanup cursor and inactiveBeforeUtc are required');
    await mkdir(root, { recursive: true });
    const rootPath = await realpath(root);
    const all = (await readdir(root)).sort().filter(entry => entry > cursor);
    const entries = all.slice(0, limit);
    const eligible = [], cleanupErrors = [];
    for (const entry of entries) {
      const target = resolve(rootPath, entry);
      const inside = relative(rootPath, target);
      if (!inside || inside.startsWith('..') || isAbsolute(inside)) continue;
      const info = await lstat(target);
      if (!info.isDirectory() || info.isSymbolicLink() || await realpath(target) !== target) continue;
      const path = join(target, 'state.json');
      let state;
      try { state = JSON.parse(await readFile(path, 'utf8')); } catch { continue; }
      if (encode(state.context) !== encode(context) || state.phase !== 'closed' ||
        resolve(rootPath, hash(state.requestId)) !== target || Date.parse(state.updatedUtc) >= Date.parse(inactiveBeforeUtc)) continue;
      if (!Number.isFinite(Date.parse(state.updatedUtc))) continue;
      eligible.push(state.requestId);
      if (!dryRun) {
        try {
          const removed = await locked(state.requestId, async () => {
            const current = await readState(state.requestId);
            if (!current || current.phase !== 'closed' || encode(current.context) !== encode(context) ||
              !Number.isFinite(Date.parse(current.updatedUtc)) || Date.parse(current.updatedUtc) >= Date.parse(inactiveBeforeUtc)) return false;
            const known = new Set(['data.partial', 'state.next', 'state.json', 'write.lock']);
            if ((await readdir(target)).some(name => !known.has(name)))
              throw Object.assign(Error('Unrecognized files retain this transfer and its ownership evidence'), { code: 'CONFLICT' });
            for (const name of ['data.partial', 'state.next', 'state.json']) await rm(join(target, name), { force: true });
            return true;
          });
          if (removed) await rmdir(target);
        } catch (error) { cleanupErrors.push({ requestId: state.requestId, code: error.code ?? 'IO_ERROR', message: error.message }); }
      }
    }
    return { dryRun, eligible, scanned: entries.length, ...(cleanupErrors.length ? { cleanupPending: true, cleanupErrors } : {}),
      nextCursor: all.length > entries.length ? entries[entries.length - 1] : null };
  }
  return { begin, find, status, write, hash: fileHash, reference: record => ({ requestId: record.requestId }),
    readWhole, markPublishing: record => transition(record, 'publishing'),
    markUncertain: (record, reason) => transition(record, 'uncertain', { reason }),
    resetUncommitted: record => transition(record, 'transfer', { reason: null }),
    complete: (record, receipt) => transition(record, 'complete', { receipt }).then(() => receipt),
    cancel: record => transition(record, 'cancelled'),
    async close(record) {
      return locked(record.requestId, async () => {
        const current = await status(record.requestId);
        if (current.phase === 'closed') return current;
        if (current.phase !== 'complete' && current.phase !== 'cancelled') fail('Active transfer cannot be closed');
        await rm(dataPath(record.requestId), { force: true });
        current.phase = 'closed'; current.updatedUtc = new Date().toISOString();
        await putState(current); return current;
      });
    }, cleanup };
}
