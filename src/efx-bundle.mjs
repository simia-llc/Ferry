import { createEfxWrapper } from './efx-package.mjs';
import { encodeIdentitySegment } from './identity.mjs';
import { sha256 } from './sha256.mjs';

export async function exportEfxBundle({ ferry, efx, selection, selectionDigest, exportOptions, profile, views = [],
  captureId = globalThis.crypto.randomUUID(), captures, requestId = globalThis.crypto.randomUUID(), inputId = globalThis.crypto.randomUUID(),
  archivePlugin = 'FerryZip/FerryPlugin_Zip', fileName, chunkBytes, allowPartial = false, signal, onIntent, onProgress }) {
  if (!selection || !exportOptions || typeof profile !== 'string' || !profile || !Number.isSafeInteger(chunkBytes) || chunkBytes < 1 || !Array.isArray(views))
    throw new TypeError('Selection, native exportOptions, profile, views and positive chunkBytes are required');
  if (typeof allowPartial !== 'boolean' || fileName !== undefined && (typeof fileName !== 'string' || !fileName) || typeof archivePlugin !== 'string' || !archivePlugin)
    throw new TypeError('Explicit valid partial policy, archive provider and optional filename are required');
  selection = structuredClone(selection); exportOptions = structuredClone(exportOptions); views = structuredClone(views);
  captures = captures === undefined ? undefined : structuredClone(captures);
  const viewPaths = new Set();
  const pathForView = view => `libraries/${encodeIdentitySegment(view.libraryId)}/views/${view.functionId === undefined ? 'library' : 'functions/' + encodeIdentitySegment(view.functionId)}/${view.representation.split('/').map(encodeIdentitySegment).join('/')}`;
  for (const view of views) {
    if (typeof view.libraryId !== 'string' || !view.libraryId || typeof view.representation !== 'string' || !view.representation || view.functionId !== undefined && (typeof view.functionId !== 'string' || !view.functionId))
      throw new TypeError('Each derived view requires exact library/function/representation facts');
    const path = pathForView(view);
    if (viewPaths.has(path)) throw new TypeError('Derived view paths must be unique');
    viewPaths.add(path);
  }
  const selected = await efx.selectAll(selection, signal);
  if (!selected.ok) return selected;
  if (selectionDigest !== undefined && selectionDigest !== selected.value.selectionDigest)
    return { ok: false, error: { code: 'CONFLICT', message: 'The selected native catalog changed', uncertain: false, retryable: false } };
  selectionDigest = selected.value.selectionDigest;
  if (views.some(view => !selected.value.items.some(item => item.libraryID === view.libraryId)))
    return { ok: false, error: { code: 'SELECTION_INCOMPLETE', message: 'A requested view is outside the selected libraries', retryable: false, uncertain: false } };
  captures = structuredClone(captures ?? selected.value.items.map(row => ({ libraryId: row.libraryID, captureId: globalThis.crypto.randomUUID() })));
  const ids = [captureId, requestId, inputId, ...captures.map(row => row.captureId)];
  if (ids.some(id => typeof id !== 'string' || !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(id)) || new Set(ids.map(id => id.toLowerCase())).size !== ids.length)
    throw new TypeError('Bundle group, archive, manifest and child IDs must be distinct UUIDs');
  const intent = { captureId, captures, requestId, inputId, selection, selectionDigest, exportOptions, profile, views, fileName, chunkBytes, allowPartial, archivePlugin };
  await onIntent?.(structuredClone(intent));
  const remaining = { captureId, captures, inputId, requestId, readers: [], downloads: [] };
  const failure = error => ({ ok: false, error: { ...error, ...remaining, intent } });
  let group;
  try { group = await efx.exportSelection({ ...selection, captureId, captures, selectionDigest, exportOptions, allowPartial }, signal); }
  catch (error) { return failure({ code: typeof error.code === 'string' ? error.code : 'BUNDLE_FAILED', message: error.message ?? String(error), uncertain: error.uncertain === true, retryable: false }); }
  if (!group.ok) return failure(group.error);
  if (!group.value.complete && !allowPartial) return failure({ code: 'SELECTION_INCOMPLETE', message: 'A selected native export failed', uncertain: false, outcomes: group.value.outcomes });
  const manifest = { schema: 'efx-package/1', profile, selectionDigest, complete: group.value.complete,
    items: [], payloads: [], dependencies: [], requiredFeatures: ['native-payloads', 'explicit-dependencies', ...(views.length ? ['derived-views'] : [])] };
  const payloadSources = [];
  const readJson = async source => {
    let bytes;
    const requestId = globalThis.crypto.randomUUID();
    remaining.downloads.push({ requestId, source });
    await onIntent?.({ operation: 'bundle.download', requestId, source });
    const result = await ferry.download({ requestId, source, requestedChunkBytes: chunkBytes, signal,
      sink: { async prepare({ file }) { bytes = new Uint8Array(file.byteLength); return { acceptedBytes: 0 }; },
        async write(offset, part) { bytes.set(part, offset); }, async finish() { return { byteLength: bytes.length, sha256: sha256(bytes) }; } } });
    if (!result.ok) throw result.error;
    if (result.value.cleanupPending)
      throw Object.assign(Error('Reference download cleanup is pending'), { code: 'CLEANUP_PENDING', requestId, cleanupPending: true, cleanupError: result.value.cleanupError });
    remaining.downloads = remaining.downloads.filter(row => row.requestId !== requestId);
    return JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));
  };
  try {
    if (!Array.isArray(group.value.outcomes) || group.value.outcomes.length !== captures.length || new Set(group.value.outcomes.map(row => row.libraryId)).size !== captures.length ||
      group.value.outcomes.some(row => !captures.some(expected => expected.libraryId === row.libraryId && expected.captureId.toLowerCase() === row.captureId?.toLowerCase()) || !['captured', 'failed', 'notInvoked'].includes(row.status)))
      return failure({ code: 'INTEGRITY', message: 'The export group differs from its retained child identities', uncertain: false, retryable: false });
    for (const outcome of group.value.outcomes) {
      const options = Object.fromEntries(Object.entries(outcome.options ?? exportOptions).map(([key, value]) => [key[0].toUpperCase() + key.slice(1), value]));
      const nativeFormat = options.Format === 1 ? 'efxj' : 'efxb', nativeMode = options.Mode;
      manifest.items.push({ libraryId: outcome.libraryId, captureId: outcome.captureId, status: outcome.status,
        nativeSourceView: outcome.nativeSourceView ?? 'ExportLibrary', options });
      if (outcome.status !== 'captured') continue;
      const base = { libraryId: outcome.libraryId, captureId: outcome.captureId, nativeFormat, nativeMode, provenance: 'ExportLibrary; captured definition and exact native payload' };
      const path = `libraries/${encodeIdentitySegment(outcome.libraryId)}/package.${nativeFormat}`;
      manifest.payloads.push({ ...base, path, role: 'native', byteLength: String(outcome.byteLength), sha256: outcome.sha256 });
      payloadSources.push({ ...efx.location(outcome.libraryId, `package.${nativeFormat}`, undefined, outcome.captureId), byteLength: outcome.byteLength, sha256: outcome.sha256 });
      // A capture that reports referenceCount lists its declared dependencies in the group itself.
      // A capture without referenceCount, or a reference without a recognized target, falls back to the capture's reference view.
      // An empty dependency table can arrive absent; any count mismatch still falls back to the reference view.
      const listed = Number.isSafeInteger(outcome.referenceCount)
        ? (Array.isArray(group.value.dependencies) ? group.value.dependencies : []).filter(row => row.from === outcome.libraryId) : null;
      if (listed && listed.length === outcome.referenceCount) {
        for (const row of listed) {
          if (typeof row.to !== 'string' || !row.to) throw new TypeError('Captured dependency has no exact library identity');
          manifest.dependencies.push({ from: outcome.libraryId, to: row.to });
        }
      } else {
        const references = await readJson(efx.location(outcome.libraryId, 'references/libraries.json', undefined, outcome.captureId));
        for (const ref of references.content ?? []) {
          const target = ref.LibraryRef ?? ref.libraryRef ?? ref.ReferenceID ?? ref.referenceID;
          if (typeof target !== 'string' || !target) throw new TypeError('Captured dependency has no exact library identity');
          manifest.dependencies.push({ from: outcome.libraryId, to: target });
        }
      }
      for (const view of views.filter(view => view.libraryId === outcome.libraryId)) {
        const source = efx.location(view.libraryId, view.representation, view.functionId, outcome.captureId), snapshotId = globalThis.crypto.randomUUID();
        remaining.readers.push({ snapshotId, source }); await onIntent?.({ operation: 'bundle.view', snapshotId, source });
        const opened = await ferry.readers.open({ source, snapshotId, signal });
        if (!opened.ok) return failure(opened.error);
        const facts = opened.value.facts;
        const closed = await opened.value.close();
        if (!closed.ok) return failure({ ...closed.error, cleanupPending: true });
        remaining.readers = remaining.readers.filter(row => row.snapshotId !== snapshotId);
        const viewPath = pathForView(view);
        manifest.payloads.push({ ...base, path: viewPath, role: 'derived', byteLength: String(facts.byteLength), sha256: facts.contentSha256 });
        payloadSources.push({ ...source, byteLength: facts.byteLength, sha256: facts.contentSha256 });
      }
      await onProgress?.({ phase: 'captured', libraryId: outcome.libraryId });
    }
    if (views.some(view => !manifest.items.some(item => item.libraryId === view.libraryId && item.status === 'captured'))) {
      if (!allowPartial) return failure({ code: 'SELECTION_INCOMPLETE', message: 'A requested derived view has no selected successful capture', uncertain: false });
      manifest.complete = false;
    }
    const wrapped = await createEfxWrapper({ ferry, manifest, payloadSources, archivePlugin, requestId, inputId, fileName, chunkBytes, signal, onIntent });
    if (!wrapped.ok) return failure(wrapped.error);
    const cleanupErrors = [];
    // The native group closer checks each child's exact target/options before closing it.
    // A failed child ID may belong to an unrelated capture; never close those IDs blindly.
    const closedGroup = await efx.closeCapture(captureId);
    if (!closedGroup.ok || closedGroup.value.closed !== true) cleanupErrors.push({ captureId, result: closedGroup });
    return { ok: true, value: { ...wrapped.value, source: { plugin: archivePlugin, location: wrapped.value.archive.location }, sha256: wrapped.value.archive.sha256,
      manifest, complete: manifest.complete, outcomes: group.value.outcomes, intent,
      cleanupPending: wrapped.value.cleanupPending === true || cleanupErrors.length > 0, cleanupErrors,
      close: closeSignal => ferry.archives.close({ plugin: archivePlugin, requestId, signal: closeSignal }) } };
  } catch (error) {
    return failure({ ...error,
      code: typeof error.code === 'string' && /^[A-Z][A-Z0-9_]*$/.test(error.code) ? error.code : error.name === 'AbortError' || signal?.aborted ? 'ABORTED' : 'BUNDLE_FAILED',
      message: error.message ?? String(error), uncertain: error.uncertain === true, retryable: false });
  }
}
