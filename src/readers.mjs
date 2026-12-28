import { sha256 } from './sha256.mjs';
import { intentDigest } from './io-contract.mjs';

export const safeLength = n => Number.isSafeInteger(n) && n >= 0;
const hex = /^[a-f0-9]{64}$/;
const normalizedGuid = value => typeof value === 'string' && /^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(value) ? value.replaceAll('-', '').toLowerCase() : null;
const fault = (code, message, context) => { throw Object.assign(Error(message), { code, typedFailure: true, context }); };
const freeze = value => {
  if (value && typeof value === 'object') { for (const child of Object.values(value)) freeze(child); Object.freeze(value); }
  return value;
};
export function validateRange(answer, offset, length, facts, { requireBytesRead = true, strictRevision = false } = {}) {
  const bytes = answer?.bytes, result = answer?.result;
  if (!(bytes instanceof Uint8Array) || bytes.length !== length || result?.offset !== offset ||
    requireBytesRead && result?.bytesRead !== bytes.length || sha256(bytes) !== result?.sha256 ||
    (strictRevision ? result?.revision !== facts.revision : (result?.revision ?? null) !== (facts.revision ?? null)) ||
    facts.contentSha256 && result?.contentSha256 !== facts.contentSha256)
    fault('INTEGRITY', 'Captured source returned an invalid range');
  return bytes;
}

export function createReaders({ invoke, resultOf }) {
  const pluginCall = async (op, source, snapshotId, signal) => (await invoke('plugin.call', {
    plugin: source.plugin, pluginOperation: op, arguments: { location: source.location, snapshotId }
  }, undefined, signal)).result;
  const acquire = reopen => async (options = {}) => {
    const { snapshotId, signal, requestedChunkBytes, fileName } = options;
    let source, expected;
    let acquiredSource;
    const outcome = await resultOf(async () => {
      source = structuredClone(options.source); expected = structuredClone(options.expected);
      if (!source?.plugin || !source.location || !/^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(snapshotId ?? ''))
        fault('INVALID_REQUEST', 'Reader requires an exact source and retained snapshot GUID');
      if (requestedChunkBytes !== undefined && (!safeLength(requestedChunkBytes) || requestedChunkBytes < 1))
        fault('INVALID_REQUEST', 'Reader chunk preference must be a positive safe integer');
      if (reopen && (!safeLength(expected?.byteLength) || !hex.test(expected?.contentSha256) || !Object.hasOwn(expected, 'revision')))
        fault('INVALID_REQUEST', 'Reopen requires retained length, hash and revision');
      // Refresh before acquisition. Reopen needs read.status; a provider that offers only
      // read.begin cannot reopen a retained snapshot.
      const discovery = (await invoke('plugins.refresh', {}, undefined, signal)).result;
      const descriptor = discovery?.plugins?.[source.plugin];
      if (!descriptor?.operations?.includes('read.status') || !reopen && !descriptor.operations.includes('read.begin'))
        fault('UNSUPPORTED_OPERATION', 'Provider does not support this capture operation');
      const selected = structuredClone(source);
      let file;
      if (!reopen) {
        const stat = (await invoke('stat', { plugin: source.plugin, arguments: { location: source.location } }, undefined, signal)).result;
        if (!stat?.exists) fault('NOT_FOUND', 'Source not found');
        file = stat.file;
        if (!file?.location || file.kind === 'directory') fault('INVALID_REQUEST', 'Select a file');
        selected.location = structuredClone(file.location);
      }
      const capture = await pluginCall(reopen ? 'read.status' : 'read.begin', selected, snapshotId, signal);
      if (!reopen) acquiredSource = selected;
      const location = capture?.location ?? (capture?.sourceId ? { id: capture.sourceId } :
        capture?.folder !== undefined && capture?.path !== undefined ? { folder: capture.folder, path: capture.path } : null);
      if (normalizedGuid(capture?.snapshotId) !== normalizedGuid(snapshotId) || !location ||
        intentDigest(location) !== intentDigest(selected.location) || !safeLength(capture?.byteLength) || !hex.test(capture?.contentSha256))
        fault('INTEGRITY', 'Capture does not match the selected source', { source: selected, snapshotId });
      const facts = freeze({ source: selected, snapshotId, byteLength: capture.byteLength,
        contentSha256: capture.contentSha256, revision: capture.revision ?? null,
        fileName: fileName ?? file?.fileName ?? 'capture.bin',
        captureConsistency: 'stableAfterCapture', wholeObjectBuffering: descriptor.capabilities?.wholeObjectBuffering ?? null });
      if (reopen && ['byteLength', 'contentSha256', 'revision'].some(key => facts[key] !== expected[key]))
        fault('INTEGRITY', 'Retained capture facts changed', { facts, expected });
      if (options.expectedRevision !== undefined && facts.revision !== options.expectedRevision)
        fault('CONFLICT', 'Captured revision differs from the expected source', { facts });
      let closed = false, closing;
      const activeReads = new Set();
      const reader = {
        facts,
        read: (offset, length, readSignal) => {
          const reading = resultOf(async () => {
          if (closed || closing) fault('CONFLICT', 'Reader is closing or closed');
          if (!safeLength(offset) || !safeLength(length) || length < 1) fault('INVALID_REQUEST', 'Invalid reader range');
          const count = Math.min(length, Math.max(0, facts.byteLength - offset));
          if (count === 0) return new Uint8Array();
          const answer = await invoke('read', { plugin: selected.plugin, arguments: {
            location: selected.location, snapshotId, offset, length: count } }, undefined, readSignal);
          return validateRange(answer, offset, count, facts);
          });
          activeReads.add(reading);
          reading.finally(() => activeReads.delete(reading));
          return reading;
        },
        asSource: () => ({ fileName: facts.fileName, byteLength: facts.byteLength, sha256: facts.contentSha256,
          read: async (offset, length, readSignal) => {
            const answer = await reader.read(offset, length, readSignal);
            if (!answer.ok) throw Object.assign(Error(answer.error.message), answer.error, { typedFailure: true });
            return answer.value;
          } }),
        close: async () => {
          if (closed) return { ok: true, value: { closed: true, snapshotId } };
          if (closing) return closing;
          closing = resultOf(async () => {
            await Promise.all(activeReads);
            const result = await pluginCall('read.close', selected, snapshotId);
            if (result?.closed !== true) fault('INTEGRITY', 'Capture closure was not confirmed', { snapshotId });
            closed = true;
            return { ...result, snapshotId };
          });
          const result = await closing;
          closing = null;
          return result;
        }
      };
      return Object.freeze(reader);
    });
    if (!outcome.ok) {
      outcome.error.context = { ...outcome.error.context, source, snapshotId };
      if (acquiredSource) {
        const cleanup = await resultOf(async () => {
          const closed = await pluginCall('read.close', acquiredSource, snapshotId);
          if (closed?.closed !== true) fault('INTEGRITY', 'Capture closure was not confirmed');
        });
        if (!cleanup.ok) Object.assign(outcome.error.context, { cleanupPending: true, cleanupErrors: [cleanup.error] });
      }
    }
    return outcome;
  };
  return { open: acquire(false), reopen: acquire(true) };
}
