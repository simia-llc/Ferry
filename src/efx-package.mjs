import { sha256 } from './sha256.mjs';
import { encodeIdentitySegment } from './identity.mjs';
const hex = /^[a-f0-9]{64}$/;
const assert = (value, message) => { if (!value) throw new TypeError(message); };
const canonical = value => Array.isArray(value) ? value.map(canonical) : value && typeof value === 'object' ? Object.fromEntries(Object.keys(value).sort().map(key => [key, canonical(value[key])])) : value;
export function validatePackageManifest(manifest, entries) {
  assert(manifest?.schema === 'efx-package/1' && typeof manifest.profile === 'string' && manifest.profile &&
    hex.test(manifest.selectionDigest) && typeof manifest.complete === 'boolean', 'Unsupported or invalid Efx package profile');
  assert(Array.isArray(manifest.items) && Array.isArray(manifest.payloads) && Array.isArray(manifest.dependencies), 'Package record collections are required');
  assert(manifest.requiredFeatures === undefined || Array.isArray(manifest.requiredFeatures) &&
    manifest.requiredFeatures.every(feature => ['native-payloads', 'derived-views', 'explicit-dependencies'].includes(feature)), 'Unsupported required package feature');
  const identities = new Map();
  for (const item of manifest.items) {
    assert(typeof item.libraryId === 'string' && item.libraryId && typeof item.captureId === 'string' && item.captureId &&
      ['captured', 'failed', 'notInvoked'].includes(item.status) && typeof item.nativeSourceView === 'string' && item.options &&
      typeof item.options === 'object' && !Array.isArray(item.options) && !identities.has(item.libraryId), 'Invalid or duplicate package item');
    identities.set(item.libraryId, item);
  }
  assert(!manifest.complete || manifest.items.every(item => item.status === 'captured'), 'A complete package contains failed items');
  const declared = new Map();
  for (const item of manifest.payloads) {
    assert(typeof item.path === 'string' && item.path && !item.path.startsWith('/') && !/[\\\u0000-\u001f]/.test(item.path) &&
      item.path.split('/').every(segment => segment && !['.', '..'].includes(segment)), 'Unsafe package path');
    assert(!declared.has(item.path) && item.path !== 'manifest.json', 'Duplicate or reserved package path');
    // Native identifiers in package paths have exactly one reversible spelling.
    assert(item.path.startsWith(`libraries/${encodeIdentitySegment(item.libraryId)}/`), 'Ambiguous package identity path');
    assert(identities.get(item.libraryId)?.captureId === item.captureId && identities.get(item.libraryId)?.status === 'captured', 'Payload has no successful source capture');
    assert(['native', 'derived'].includes(item.role) && /^(0|[1-9][0-9]*)$/.test(item.byteLength) && hex.test(item.sha256) &&
      ['efxj', 'efxb'].includes(item.nativeFormat) && [0, 1].includes(item.nativeMode) && typeof item.provenance === 'string' && item.provenance, 'Invalid package payload facts');
    assert(identities.get(item.libraryId).options.Mode === item.nativeMode && identities.get(item.libraryId).options.Format ===
      (item.nativeFormat === 'efxj' ? 1 : 0), 'Payload options disagree with capture identity');
    declared.set(item.path, item);
  }
  for (const item of manifest.items) assert(item.status !== 'captured' || manifest.payloads.some(payload => payload.libraryId === item.libraryId && payload.role === 'native'), 'Captured item lacks its faithful native payload');
  const observed = new Set();
  for (const edge of manifest.dependencies) assert(typeof edge.from === 'string' && typeof edge.to === 'string' && identities.has(edge.from), 'Invalid dependency edge');
  if (entries === undefined) return manifest;
  for (const [path, bytes] of entries) {
    assert(!observed.has(path), 'Duplicate archive entry'); observed.add(path);
    if (path === 'manifest.json') {
      assert(bytes instanceof Uint8Array, 'Manifest entry must contain bytes');
      const embedded = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));
      assert(JSON.stringify(canonical(embedded)) === JSON.stringify(canonical(manifest)), 'Embedded manifest differs from the expected manifest');
      continue;
    }
    if (path.endsWith('/')) {
      assert(bytes instanceof Uint8Array && bytes.length === 0 && [...declared.keys()].some(name => name.startsWith(path)) &&
        path.slice(0, -1).split('/').every(segment => segment && !['.', '..'].includes(segment)) && !/[\\\u0000-\u001f]/.test(path),
        'Undeclared or unsafe structural directory');
      continue;
    }
    const item = declared.get(path);
    assert(item && bytes instanceof Uint8Array && BigInt(item.byteLength) === BigInt(bytes.length) && item.sha256 === sha256(bytes), 'Undeclared, missing or corrupt package payload');
  }
  assert(observed.has('manifest.json'), 'Wrapper manifest entry is missing');
  assert(declared.size === [...observed].filter(path => path !== 'manifest.json' && !path.endsWith('/')).length && [...declared.keys()].every(path => observed.has(path)), 'Package payload inventory is incomplete');
  return manifest;
}
export const validateManifestStructure = manifest => validatePackageManifest(manifest);
// ZIP creation and delivery belong to the existing Ferry archive provider.
export function packageArchiveSources(manifest, sources) {
  assert(Array.isArray(sources) && sources.length === manifest.payloads.length, 'Every payload needs one exact Ferry source');
  return manifest.payloads.map((payload, i) => {
    const source = sources[i];
    assert(typeof source?.plugin === 'string' && source.plugin && source.location && typeof source.location === 'object' && !Array.isArray(source.location) &&
      (typeof source.byteLength === 'string' || Number.isSafeInteger(source.byteLength)) && String(source.byteLength) === payload.byteLength && source.sha256 === payload.sha256, 'Source facts differ from the manifest');
    return { source, entryName: payload.path, kind: 'file' };
  });
}
export async function createEfxWrapper({ ferry, manifest, payloadSources, archivePlugin, requestId, inputId, fileName, chunkBytes, signal, onIntent }) {
  validateManifestStructure(manifest);
  // Freeze caller arguments and validate sources before acquiring staging or ZIP state.
  manifest = structuredClone(manifest);
  const payloadEntries = structuredClone(packageArchiveSources(manifest, payloadSources));
  assert(typeof archivePlugin === 'string' && archivePlugin && typeof inputId === 'string' && inputId &&
    typeof requestId === 'string' && requestId && Number.isSafeInteger(chunkBytes) && chunkBytes > 0,
    'Archive plugin, input/request identities and explicit positive chunkBytes are required');
  assert(fileName === undefined || typeof fileName === 'string' && fileName, 'Archive filename must be a nonempty string when supplied');
  assert(typeof ferry?.efx?.stageInput === 'function' && typeof ferry?.efx?.raw === 'function' &&
    typeof ferry?.archives?.create === 'function' && typeof ferry?.files?.list === 'function' &&
    typeof ferry?.pluginCall === 'function', 'A complete Ferry SDK is required');
  signal?.throwIfAborted();
  const bytes = new TextEncoder().encode(JSON.stringify(manifest));
  let archive, snapshot;
  const failure = error => ({ ok: false, error: { ...error, inputId, requestId,
    ...(archive ? { archive } : {}), ...(snapshot ? { snapshotId: snapshot.snapshotId, snapshotLocation: snapshot.location, snapshotPlugin: archivePlugin } : {}) } });
  const exception = error => ({ code: error?.name === 'AbortError' || signal?.aborted ? 'ABORTED' : 'LOCAL_FAILURE',
    message: error?.message ?? String(error), retryable: false, uncertain: true });
  try {
    await onIntent?.({ operation: 'bundle.manifest', inputId, requestId });
    const staged = await ferry.efx.stageInput({ inputId, chunkBytes, signal,
      source: { byteLength: bytes.length, sha256: sha256(bytes), read: async (offset, length) => bytes.slice(offset, offset + length) } });
    if (!staged.ok) return failure(staged.error);
    const entries = [{ entryName: 'manifest.json', kind: 'file', source: { plugin: ferry.efx.address,
      location: { inputId }, expectedRevision: sha256(bytes) } }, ...payloadEntries];
    const created = await ferry.archives.create({ plugin: archivePlugin, requestId, fileName, entries, namePolicy: 'exact', signal });
    if (!created.ok) return failure(created.error);
    archive = created.value;
    const expected = new Map(manifest.payloads.map(row => [row.path, row]));
    expected.set('manifest.json', { byteLength: String(bytes.length), sha256: sha256(bytes) });
    const observed = new Set();
    let cursor;
    const cursors = new Set();
    do {
      const listing = await ferry.files.list({ plugin: archivePlugin, location: archive.rootLocation,
        recursive: true, kind: 'file', pageSize: expected.size, cursor }, signal);
      if (!listing.ok) return failure(listing.error);
      for (const file of listing.value.files) {
        const path = file.location.path, payload = expected.get(path);
        if (!payload || observed.has(path)) return failure({ code: 'INTEGRITY', message: 'Wrapper contains an undeclared or duplicate payload', uncertain: false });
        observed.add(path);
        const snapshotId = globalThis.crypto.randomUUID();
        snapshot = { snapshotId, location: structuredClone(file.location) };
        await onIntent?.({ operation: 'bundle.verify', plugin: archivePlugin, ...snapshot });
        const read = await ferry.pluginCall(archivePlugin, 'read.begin', { location: file.location, snapshotId }, signal);
        if (!read.ok) return failure(read.error);
        const facts = read.value.result ?? read.value;
        const matches = String(facts.byteLength) === payload.byteLength && facts.contentSha256 === payload.sha256 &&
          typeof facts.snapshotId === 'string' && facts.snapshotId.replaceAll('-', '').toLowerCase() === snapshotId.replaceAll('-', '').toLowerCase() &&
          JSON.stringify(canonical(facts.location)) === JSON.stringify(canonical(snapshot.location));
        let closed;
        try { closed = await ferry.pluginCall(archivePlugin, 'read.close', { location: file.location, snapshotId }); }
        catch (error) { closed = { ok: false, error: exception(error) }; }
        if (closed.ok && (closed.value?.result ?? closed.value)?.closed !== true)
          closed = { ok: false, error: { code: 'CLEANUP_PENDING', message: 'Archive provider did not confirm capture closure', uncertain: false } };
        const cleanup = closed.ok ? {} : { cleanupPending: true,
          cleanupErrors: [{ plugin: archivePlugin, operation: 'read.close', ...snapshot, error: closed.error }] };
        if (closed.ok) snapshot = undefined;
        if (!matches) return failure({ code: 'INTEGRITY', message: 'Wrapper payload differs from its declared capture', uncertain: false, ...cleanup });
        if (!closed.ok) return failure({ ...closed.error, ...cleanup });
      }
      cursor = listing.value.nextCursor;
      if (cursor && cursors.has(cursor)) return failure({ code: 'INTEGRITY', message: 'Wrapper listing cursor did not advance', uncertain: false });
      if (cursor) cursors.add(cursor);
    } while (cursor);
    if (observed.size !== expected.size) return failure({ code: 'INTEGRITY', message: 'Wrapper payload inventory is incomplete', uncertain: false });
    let closedInput;
    try { closedInput = await ferry.efx.raw('input.close', { inputId }); }
    catch (error) { closedInput = { ok: false, error: exception(error) }; }
    if (closedInput.ok && closedInput.value?.closed !== true)
      closedInput = { ok: false, error: { code: 'CLEANUP_PENDING', message: 'Efx did not confirm input closure', uncertain: false } };
    return { ok: true, value: { archive, wrapperSha256: archive.sha256, complete: manifest.complete,
      payloadsVerified: true, ...(closedInput.ok ? {} : { cleanupPending: true, cleanupError: closedInput.error, inputId }) } };
  } catch (error) { return failure(exception(error)); }
}
