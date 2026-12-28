// Runnable Node recipes. Import these functions and supply an authenticated Ferry
// instance; importing this module performs no network or filesystem operations.
import { openFerryFileSource, createFerryFileSink } from '../src/node-files.mjs';

export function requireSuccess(result) {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
}

// Consume each page as it arrives instead of accumulating an unbounded listing.
// A repeated cursor means the provider is not advancing; stop rather than loop forever.
export async function* listPages(ferry, options, signal) {
  let cursor = options.cursor;
  const seen = new Set();
  do {
    const page = requireSuccess(await ferry.files.list({ ...options, cursor }, signal));
    yield page;
    cursor = page.nextCursor;
    if (cursor && seen.has(cursor)) throw Object.assign(new Error('Listing cursor did not advance'), { code: 'INTEGRITY' });
    if (cursor) seen.add(cursor);
  } while (cursor);
}

export async function uploadLocalFile(ferry, {
  path, destination, requestId, requestedChunkBytes = 65536, signal, onProgress
}) {
  if (!requestId) throw new TypeError('Keep an explicit requestId for transfer recovery');
  const source = await openFerryFileSource(path, { signal });
  try {
    return await ferry.upload({ requestId, source, destination, onExists: 'fail',
      requestedChunkBytes, signal, onProgress });
  } finally { await source.close(); }
}

export async function downloadLocalFile(ferry, {
  source, path, requestId, requestedChunkBytes = 65536, signal, onProgress
}) {
  if (!requestId) throw new TypeError('Reuse this requestId with the retained partial download');
  return ferry.download({ requestId, source, sink: createFerryFileSink(path),
    requestedChunkBytes, signal, onProgress });
}

// Keep operationId: after an uncertain reply, pass it to files.metadataStatus or
// files.reconcileMetadata instead of writing again.
export function setSandboxNote(ferry, location, note, source, operationId, signal) {
  if (!operationId) throw new TypeError('Keep an explicit operationId for metadata recovery');
  return ferry.files.updateMetadata({ plugin: 'FerrySandbox/FerryPlugin_SandboxFolder', location },
    { provider: { note, source } }, undefined, signal, { operationId });
}

// Do not hide this result behind an automatic upload retry. Inspect status:
// complete => use receipt/close; notCommitted => decide; unknown => retain state.
export function reconcileUpload(ferry, requestId, signal) {
  return ferry.transfers.reconcile({ requestId }, signal);
}
