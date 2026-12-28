import { createHash } from 'node:crypto';

export const protocol = 'ferry/1';
export const pluginContractMajor = 1;
const pluginName = /^FerryPlugin_[A-Za-z0-9]+$/;
const digest = /^[a-f0-9]{64}$/;
const operationName = /^[a-z][A-Za-z0-9]*(?:\.[a-z][A-Za-z0-9]*)*$/;

function requireThat(ok, message, code = 'INVALID_REQUEST') {
  if (!ok) throw Object.assign(new Error(message), { code, retryable: false, uncertain: false });
}
function safeSize(value, name) { requireThat(Number.isSafeInteger(value) && value >= 0, `Invalid ${name}`); return value; }
function hash(bytes) { return createHash('sha256').update(bytes).digest('hex'); }
function canonical(value) {
  if (Array.isArray(value)) return `[${value.map(canonical).join(',')}]`;
  if (value && typeof value === 'object') return `{${Object.keys(value).sort().map(k => `${JSON.stringify(k)}:${canonical(value[k])}`).join(',')}}`;
  return JSON.stringify(value);
}
function same(a, b) { return canonical(a) === canonical(b); }
// Permanent aliases for renamed providers, as in server/Dispatch.cs: earlier address -> current address.
// Earlier addresses keep resolving, and discovery lists only current addresses. Never remove an entry.
export const pluginAliases = Object.freeze({
  'FerryEpicorBOExport/FerryPlugin_EpicorBOExport': 'FerryBOExport/FerryPlugin_BOExport',
  'FerryEpicorDbExport/FerryPlugin_EpicorDbExport': 'FerryDbExport/FerryPlugin_DbExport'
});
export function currentPluginAddress(id) { return Object.hasOwn(pluginAliases, id) ? pluginAliases[id] : id; }
function address(candidate) {
  requireThat(typeof candidate?.libraryId === 'string' && candidate.libraryId.length > 0 &&
    pluginName.test(candidate.functionId ?? ''), 'Invalid plugin address');
  return `${candidate.libraryId}/${candidate.functionId}`;
}
function descriptor(value, id) {
  requireThat(value && typeof value === 'object' && !Array.isArray(value), `Invalid descriptor: ${id}`);
  requireThat(value.contractVersion === pluginContractMajor && typeof value.name === 'string' &&
    value.name.length > 0, `Incompatible descriptor: ${id}`);
  requireThat(Array.isArray(value.operations) && value.operations.every(op => typeof op === 'string' &&operationName.test(op)) &&
    new Set(value.operations).size === value.operations.length, `Invalid operations: ${id}`);
  requireThat(Array.isArray(value.locationFields) &&
    value.locationFields.every(field => typeof field?.name === 'string' && field.name.length > 0),
    `Invalid location fields: ${id}`);
  requireThat(value.enums && typeof value.enums === 'object' && !Array.isArray(value.enums), `Invalid enums: ${id}`);
  requireThat(value.capabilities && typeof value.capabilities === 'object', `Invalid capabilities: ${id}`);
  return structuredClone(value);
}

// catalog enumerates callable native Functions for the actual session context.
// invoke always rechecks native execution permission; discovery is never authority.
export function createFerryHost({ catalog, invoke, staging, context, maxChunkBytes }) {
  requireThat(typeof catalog?.listFunctions === 'function' && typeof invoke === 'function' &&
    staging && typeof context === 'function', 'Missing host dependency');
  if (maxChunkBytes !== undefined) {
    safeSize(maxChunkBytes, 'maximum chunk size');
    requireThat(maxChunkBytes > 0, 'Maximum chunk size must be positive');
  }
  const cache = new Map();
  // The installed library behind each current address, per context scope.
  const installedByScope = new Map();
  const key = () => JSON.stringify(context());

  async function discover(refresh = false) {
    const scope = key();
    if (refresh) cache.delete(scope);
    if (!refresh && cache.has(scope)) return structuredClone(cache.get(scope));
    const plugins = {}, errors = [];
    const seen = new Set(), seenCursors = new Set(), installed = new Map();
    let cursor;
    do {
      const page = await catalog.listFunctions({ context: context(), cursor, prefix: 'FerryPlugin_' });
      requireThat(Array.isArray(page?.functions), 'Invalid discovery page');
      for (const candidate of page.functions) {
        let id;
        try {
          const physical = address(candidate);
          id = currentPluginAddress(physical);
          if (seen.has(id)) {
            // A library under an earlier name never displaces one under the current name.
            if (physical !== id) continue;
            if (installed.get(id) === id) throw new Error('Duplicate canonical plugin address');
          }
          seen.add(id);
          if (candidate.enabled !== true || candidate.callable !== true) continue;
          const result = await invoke({ ...candidate, operation: 'describe', arguments: {}, bytes: new Uint8Array(0), context: context() });
          plugins[id] = descriptor(result, id);
          installed.set(id, physical);
        } catch (error) { errors.push({ plugin: id ?? `${candidate?.libraryId ?? '?'}/${candidate?.functionId ?? '?'}`, message: error.message }); }
      }
      requireThat(page.nextCursor === undefined || page.nextCursor === null ||
        (typeof page.nextCursor === 'string' && page.nextCursor.length > 0 && !seenCursors.has(page.nextCursor)), 'Invalid discovery cursor');
      if (page.nextCursor != null) seenCursors.add(page.nextCursor);
      cursor = page.nextCursor;
    } while (cursor);
    const result = { plugins, errors };
    cache.set(scope, result);
    installedByScope.set(scope, installed);
    return structuredClone(result);
  }
  async function plugin(id, operation, args = {}, bytes = new Uint8Array(0)) {
    id = currentPluginAddress(id);
    const registry = await discover();
    const definition = registry.plugins[id];
    requireThat(definition, `Plugin unavailable: ${id}`, 'PLUGIN_UNAVAILABLE');
    requireThat(definition.operations.includes(operation), `Unsupported plugin operation: ${operation}`);
    const target = installedByScope.get(key())?.get(id) ?? id;
    const slash = target.lastIndexOf('/');
    return invoke({ libraryId: target.slice(0, slash), functionId: target.slice(slash + 1),
      operation, arguments: args, bytes, context: context() });
  }
  function own(record) {
    requireThat(record && same(record.context, context()), 'Transfer owner/context mismatch', 'ACCESS_DENIED');
    return record;
  }
  async function begin({ requestId, source, destination, onExists = 'fail', requestedChunkBytes }) {
    requireThat(typeof requestId === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(requestId), 'Invalid request ID');
    requireThat(source && typeof source.fileName === 'string' && source.fileName.length > 0 &&
      !/[\\/\x00-\x1f]/.test(source.fileName), 'Invalid filename');
    safeSize(source.byteLength, 'source length');
    requireThat(digest.test(source.sha256), 'Invalid source SHA-256');
    requireThat(onExists === 'fail' || onExists === 'replace', 'Invalid onExists policy');
    safeSize(requestedChunkBytes, 'requested chunk size');
    requireThat(requestedChunkBytes > 0, 'Requested chunk size must be positive');
    requireThat(destination && typeof destination.plugin === 'string' && destination.location &&
      typeof destination.location === 'object', 'Invalid destination');
    // Read the kept state of this request first. A publication that happened, or may have
    // happened, has already written the file. The destination precheck below would then
    // refuse it and hide the real outcome.
    const retained = await staging.find(requestId);
    if (retained && same(retained.context, context()) && same(retained.source, source) &&
      same(retained.destination, destination) && retained.onExists === onExists) {
      if (retained.phase === 'publishing' || retained.phase === 'uncertain')
        throw Object.assign(new Error('Reconcile the same transfer before uploading again.'),
          { code: 'PUBLICATION_UNCERTAIN', uncertain: true, retryable: false });
      // A completed transfer, closed or not, answers with its saved receipt.
      if (retained.phase === 'complete' || (retained.phase === 'closed' && retained.receipt)) return retained;
    }
    const registry = await discover();
    const definition = registry.plugins[currentPluginAddress(destination.plugin)];
    requireThat(definition?.operations.includes('publish'), 'Destination plugin unavailable');
    const limit = definition.capabilities?.maxObjectBytes;
    if (limit != null) requireThat(source.byteLength <= safeSize(limit, 'plugin object limit'), 'Plugin object limit exceeded');
    requireThat(definition.capabilities?.replacement?.includes(onExists), 'Replacement policy unavailable');
    // The plugin validates opaque location details before any bytes are accepted.
    await plugin(destination.plugin, 'stat', { location: destination.location, validateOnly: true, onExists });
    const facts = { protocol, requestId, context: context(), source, destination, onExists,
      pluginContractMajor, chunkBytes: Math.min(requestedChunkBytes, maxChunkBytes ?? requestedChunkBytes,
        definition.capabilities?.maxChunkBytes ?? requestedChunkBytes) };
    requireThat(facts.chunkBytes > 0, 'No supported chunk size');
    return staging.begin(facts);
  }
  async function status(requestId) { return own(await staging.status(requestId)); }
  async function write({ requestId, offset, bytes, sha256 }) {
    const record = await status(requestId);
    requireThat(record.phase === 'transfer', 'Transfer is not accepting bytes');
    safeSize(offset, 'offset');
    requireThat(bytes instanceof Uint8Array && bytes.length <= record.chunkBytes && bytes.length > 0, 'Invalid chunk');
    requireThat(digest.test(sha256) && hash(bytes) === sha256, 'Chunk SHA-256 mismatch', 'INTEGRITY');
    requireThat(offset + bytes.length <= record.source.byteLength, 'Chunk exceeds source length');
    return staging.write(record, offset, bytes, sha256);
  }
  async function publish(requestId) {
    const record = await status(requestId);
    requireThat(record.acceptedBytes === record.source.byteLength, 'Transfer incomplete');
    if (record.phase === 'complete') return record.receipt;
    if (record.phase === 'publishing' || record.phase === 'uncertain')
      throw Object.assign(new Error('Reconcile the same transfer before publishing again.'),
        { code: 'PUBLICATION_UNCERTAIN', uncertain: true, retryable: false });
    const stagedHash = await staging.hash(record);
    requireThat(stagedHash === record.source.sha256, 'Persisted source SHA-256 mismatch', 'INTEGRITY');
    const admitted = await staging.markPublishing(record);
    if (admitted.phase === 'complete') return admitted.receipt;
    let result;
    try {
      try {
        result = await plugin(record.destination.plugin, 'publish', {
          location: record.destination.location, onExists: record.onExists, operationId: requestId,
          stagingRef: staging.reference(record), fileName: record.source.fileName,
          byteLength: record.source.byteLength, sha256: stagedHash });
      } catch (refusal) {
        // A typed refusal from the provider that reports no possible effect leaves the transfer publishable.
        if (typeof refusal?.code === 'string' && refusal.uncertain === false && refusal.code !== 'PUBLICATION_UNCERTAIN') {
          await staging.resetUncommitted(record);
          throw Object.assign(refusal, { definiteRefusal: true });
        }
        throw refusal;
      }
      requireThat(result?.status === 'complete' && result?.destination?.location && result.destinationVerified === true &&
        result.byteLength === record.source.byteLength && result.sha256 === stagedHash, 'Plugin did not confirm matching publication facts');
      return await staging.complete(record, { ...result,
        destination: { plugin: record.destination.plugin, location: result.destination.location },
        transferId: requestId, stagedSha256: stagedHash,
        destinationVerified: result.destinationVerified === true });
    } catch (error) {
      if (error?.definiteRefusal) { delete error.definiteRefusal; throw error; }
      let cleanupError;
      try { await staging.markUncertain(record, error.message); } catch (secondary) { cleanupError = secondary.message; }
      throw Object.assign(error, { code: 'PUBLICATION_UNCERTAIN', uncertain: true, retryable: false,
        ...(cleanupError ? { context: { ...error.context, checkpointError: cleanupError } } : {}) });
    }
  }
  async function reconcile(requestId) {
    const record = await status(requestId);
    // Only a completed transfer is closed with a receipt. One closed without a receipt
    // was canceled, and cancel is refused once a publication may have happened.
    if (record.phase === 'complete' || record.phase === 'closed')
      return record.receipt ? { status: 'complete', receipt: record.receipt } : { status: 'notCommitted', cancellable: false };
    // The same holds before close. The canceled transfer stays as it is, still closable.
    if (record.phase === 'cancelled') return { status: 'notCommitted', cancellable: false };
    requireThat(record.phase === 'uncertain' || record.phase === 'publishing',
      'Only an uncertain publication can be reconciled');
    const result = await plugin(record.destination.plugin, 'reconcile', {
      location: record.destination.location, onExists: record.onExists, operationId: requestId,
      byteLength: record.source.byteLength, sha256: record.source.sha256 });
    if (result?.status === 'notCommitted') {
      await staging.resetUncommitted(record);
      return { status: 'notCommitted', cancellable: true };
    }
    if (result?.status === 'complete' && result.destinationVerified === true &&
      result.byteLength === record.source.byteLength && result.sha256 === record.source.sha256 &&
      result.destination?.location) {
      const receipt = await staging.complete(record, { ...result,
        destination: { plugin: record.destination.plugin, location: result.destination.location },
        transferId: requestId, stagedSha256: record.source.sha256 });
      return { status: 'complete', receipt };
    }
    return { status: 'unknown', cancellable: false };
  }
  async function stat(source) { return plugin(source.plugin, 'stat', { location: source.location }); }
  async function list({ plugin: pluginId, ...arguments_ }) {
    requireThat(typeof pluginId === 'string', 'Plugin is required');
    return plugin(pluginId, 'list', arguments_);
  }
  async function updateMetadata(source, patch, expectedRevision) {
    requireThat(source?.location && typeof source.location === 'object', 'Location is required');
    requireThat(patch && typeof patch === 'object' && !Array.isArray(patch), 'Invalid metadata patch');
    requireThat(typeof expectedRevision === 'string' && expectedRevision.length > 0,
      'Expected revision is required');
    return plugin(source.plugin, 'updateMetadata', { location: source.location, patch, expectedRevision });
  }
  async function deleteFile(source, expectedRevision) {
    requireThat(source?.location && typeof source.location === 'object', 'Location is required');
    return plugin(source.plugin, 'delete', { location: source.location, expectedRevision });
  }
  async function read(source, offset, length) {
    safeSize(offset, 'offset'); safeSize(length, 'length');
    requireThat(length > 0 && (maxChunkBytes === undefined || length <= maxChunkBytes), 'Invalid read length');
    return plugin(source.plugin, 'read', { location: source.location, offset, length });
  }
  async function cancel(requestId) {
    const record = await status(requestId);
    requireThat(record.phase === 'transfer', 'Transfer is finalizing or finished; reconcile publication before canceling');
    return staging.cancel(record);
  }
  async function close(requestId) { return staging.close(await status(requestId)); }
  async function cleanup(options) { return staging.cleanup({ ...options, context: context() }); }
  return { plugins: { list: () => discover(), refresh: () => discover(true) }, begin, write, status,
    publish, reconcile, stat, list, updateMetadata, deleteFile, read, cancel, close, cleanup, pluginCall: plugin };
}
