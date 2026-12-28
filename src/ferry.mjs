import { createEfx } from './efx.mjs';
import { checkClientTypes } from './client-types.mjs';
import { createBpm } from './bpm.mjs';
import { createBaq } from './baq.mjs';
import { createReports } from './reports.mjs';
import { createReportStore } from './report-store.mjs';
import { createTable } from './table.mjs';
import { createAttachments } from './attachments.mjs';
import { createSystemMonitor } from './system-monitor.mjs';
import { createEvidence } from './evidence.mjs';
import { createReaders, validateRange } from './readers.mjs';
import { createVerification } from './verification.mjs';
import { createIteration } from './iteration.mjs';
import { createIo } from './io.mjs';
import { createBatches } from './batches.mjs';
import { createWalk } from './walk.mjs';
import { operationEffect, mayCreateResource, uncertaintyCode } from './effects.mjs';
import { createArchives } from './archives.mjs';
import { createSha256, sha256 } from './sha256.mjs';

const randomUUID = () => globalThis.crypto.randomUUID();
const hex = /^[a-f0-9]{64}$/;
const goodSize = value => Number.isSafeInteger(value) && value >= 0;
const sameLocation = (left, right) => left && right &&
  Object.keys(left).length === Object.keys(right).length &&
  Object.keys(left).every(key => Object.hasOwn(right, key) && left[key] === right[key]);
const fail = (code, message, details = {}) => { throw Object.assign(new Error(message), { code, ...details }); };

function classify(error, phase) {
  const message = typeof error?.message === 'string' ? error.message : String(error);
  const status = error?.status ?? error?.statusCode ?? error?.response?.status ?? null;
  const code = error?.code;
  const withContext = detail => ({ ...detail, context: error?.context ?? null });
  if (['PUBLICATION_UNCERTAIN', 'OPERATION_UNCERTAIN'].includes(code) || error?.uncertain === true)
    return withContext({ code: code === 'OPERATION_UNCERTAIN' ? code : 'PUBLICATION_UNCERTAIN', message, retryable: false, uncertain: true, status });
  if (error?.typedFailure === true && /^[A-Z][A-Z0-9_]*$/.test(code ?? ''))
    return withContext({ code, message: code === 'ACCESS_DENIED' ? 'You do not have access to this Ferry operation or file.' : message,
      retryable: error.retryable === true, uncertain: false, status });
  if (code === 'ABORT_ERR' || error?.name === 'AbortError')
    return withContext({ code: 'ABORTED', message: 'The local operation was stopped. Check transfer status before canceling or retrying.', retryable: false, uncertain: phase === 'publishing', status });
  if (code === 'ACCESS_DENIED' || code === 'EACCES' || code === 'EPERM' || status === 401 || status === 403)
    return withContext({ code: 'ACCESS_DENIED', message: 'You do not have access to this Ferry operation or file.', retryable: false, uncertain: false, status });
  if (code === 'NOT_FOUND' || code === 'ENOENT' || status === 404)
    return withContext({ code: 'NOT_FOUND', message, retryable: false, uncertain: false, status });
  if (code === 'CONFLICT' || code === 'EEXIST' || code === 'EBUSY' || status === 409)
    return withContext({ code: 'CONFLICT', message, retryable: false, uncertain: false, status });
  if (code === 'INVALID_REQUEST' || code === 'ERR_INVALID_ARG_TYPE' || code === 'ERR_OUT_OF_RANGE' || status === 400)
    return withContext({ code: 'INVALID_REQUEST', message, retryable: false, uncertain: false, status });
  if (code === 'INTEGRITY')
    return phase === 'publishing'
      ? withContext({ code: 'PUBLICATION_UNCERTAIN', message: 'Publication receipt failed verification. Check the same transfer ID before retrying.', retryable: false, uncertain: true, status })
      : withContext({ code: 'INTEGRITY', message, retryable: false, uncertain: false, status });
  if (code === 'OPERATION_FAILED' || code === 'PLUGIN_UNAVAILABLE')
    return withContext({ code, message, retryable: false, uncertain: false, status });
  return withContext({ code: phase === 'publishing' ? 'PUBLICATION_UNCERTAIN' : 'TRANSPORT_ERROR',
    message: phase === 'publishing' ? 'Publication result is uncertain. Check the transfer using the same request ID.' : message,
    retryable: phase !== 'publishing', uncertain: phase === 'publishing', status });
}

function checkAbort(signal) {
  if (signal?.aborted) fail('ABORT_ERR', 'Operation aborted');
}

function progress(onProgress, facts) {
  if (typeof onProgress === 'function') {
    try { onProgress(Object.freeze({ ...facts })); }
    catch { /* An observer cannot change the transfer outcome. */ }
  }
}

export function validateFerryClientTypes(pair) { return checkClientTypes(pair); }

// `call` takes (operation, arguments, bytes, signal) and returns
// { result: typed metadata, bytes?: Uint8Array }. The native adapter
// owns DataSet/scalar and Base64 conversion; callers see objects and bytes.
export function createFerry({ call }) {
  if (typeof call !== 'function') throw new TypeError('Ferry call function is required');
  async function invoke(operation, args = {}, bytes, signal) {
    checkAbort(signal);
    const effect = call.operationEffect?.(operation, args) ?? operationEffect(operation, args);
    const publishing = mayCreateResource(effect);
    let response;
    try { response = await call(operation, args, bytes, signal); }
    catch (error) {
      if (publishing) fail(uncertaintyCode(effect), error.message ?? 'Response lost after dispatch', { uncertain: true, context: error.context });
      throw error;
    }
    if (!response || typeof response !== 'object' || !('result' in response))
      fail(publishing ? uncertaintyCode(effect) : 'INVALID_REQUEST', 'Ferry transport returned an invalid response', { uncertain: publishing });
    if (response.result?.ok === false) {
      const detail = response.result.error ?? {};
      fail(detail.code ?? 'OPERATION_FAILED', detail.message ?? 'Ferry operation failed',
        { context: detail.context, retryable: detail.retryable === true, typedFailure: true,
          uncertain: detail.uncertain === true, status: detail.status ?? null });
    }
    if (response.result?.ok !== true || !('value' in response.result))
      fail(publishing ? 'PUBLICATION_UNCERTAIN' : 'INTEGRITY', 'Ferry returned an invalid result envelope', { uncertain: publishing });
    // A received receipt is authoritative even if cancellation arrived in flight.
    if (!publishing) checkAbort(signal);
    return { result: response.result.value, bytes: response.bytes };
  }
  async function resultOf(action, phase) {
    try { return { ok: true, value: await action() }; }
    catch (error) { return { ok: false, error: classify(error, typeof phase === 'function' ? phase() : phase) }; }
  }
  const simple = (operation, map = value => value) => (value = {}, signal) =>
    resultOf(async () => (await invoke(operation, map(value), undefined, signal)).result);

  async function upload({ requestId = randomUUID(), source, destination, onExists = 'fail',
    requestedChunkBytes, signal, onProgress, progressPollMs = 1000 }, retainedParent) {
    let phase = 'preparing';
    const outcome = await resultOf(async () => {
      if (!source || typeof source.read !== 'function' || !source.fileName || !goodSize(source.byteLength))
        fail('INVALID_REQUEST', 'Source needs fileName, byteLength, and bounded read(offset, length)');
      source = { fileName: source.fileName, byteLength: source.byteLength, sha256: source.sha256, read: source.read.bind(source) };
      destination = structuredClone(destination);
      if (!goodSize(requestedChunkBytes) || requestedChunkBytes < 1)
        fail('INVALID_REQUEST', 'A positive requestedChunkBytes is required');
      let sourceHash = source.sha256;
      if (sourceHash === undefined) {
        const digest = createSha256();
        for (let offset = 0; offset < source.byteLength;) {
          checkAbort(signal);
          const size = Math.min(requestedChunkBytes, source.byteLength - offset);
          const bytes = await source.read(offset, size, signal);
          if (!(bytes instanceof Uint8Array) || bytes.length !== size) fail('INTEGRITY', 'Source returned a short or invalid read');
          digest.update(bytes); offset += size;
          progress(onProgress, { requestId, direction: 'upload', phase: 'preparing', totalBytes: source.byteLength, verifiedBytes: offset });
        }
        sourceHash = digest.digest();
      }
      if (!hex.test(sourceHash)) fail('INVALID_REQUEST', 'Invalid source SHA-256');
      const facts = { requestId, source: { fileName: source.fileName, byteLength: source.byteLength, sha256: sourceHash },
        destination, onExists, requestedChunkBytes };
      if (retainedParent) facts.ioParentId = retainedParent;
      const begun = (await invoke('upload.begin', facts, undefined, signal)).result;
      if (!goodSize(begun?.acceptedBytes) || !goodSize(begun?.chunkBytes) || begun.chunkBytes < 1 ||
        begun.chunkBytes > requestedChunkBytes || begun.acceptedBytes > source.byteLength)
        fail('INTEGRITY', 'Ferry returned invalid upload state');
      async function finishReceipt(receipt, alreadyClosed = false) {
        // A retained receipt is subject to the same content checks as a fresh
        // reply. Do not close its evidence when any publication fact disagrees.
        phase = 'publishing';
        if (receipt?.destinationVerified !== true || receipt?.stagedSha256 !== sourceHash ||
          receipt?.sha256 !== sourceHash || receipt?.byteLength !== source.byteLength)
          fail('INTEGRITY', 'Ferry publication receipt failed verification');
        const normalizedId = value => typeof value === 'string' && /^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(value)
          ? value.replaceAll('-', '').toLowerCase() : null;
        if (!normalizedId(receipt?.transferId) || normalizedId(receipt.transferId) !== normalizedId(requestId) ||
            receipt?.destination?.plugin !== destination?.plugin ||
            !receipt.destination.location || typeof receipt.destination.location !== 'object' || Array.isArray(receipt.destination.location))
          fail('INTEGRITY', 'Ferry publication receipt belongs to another transfer or destination');
        const selected = { ...destination.location };
        delete selected.expectedRevision; // A write precondition is not part of the resulting identity.
        // CustomizationStore creation metadata is a publication instruction.
        // Its receipt identifies the resulting payload without those options.
        if (destination.plugin.endsWith('/FerryPlugin_CustomizationStore')) delete selected.create;
        if (!sameLocation(selected, receipt.destination.location)) {
          // FileStore may allocate an ID for a name selection (names need not be
          // unique). Validate that canonical row, not another same-name row.
          const allocatedFileStore = destination.plugin.endsWith('/FerryPlugin_FileStore') && !selected.id && typeof selected.fileName === 'string';
          let observed;
          try { observed = (await invoke('stat', { plugin: destination.plugin,
            arguments: { location: allocatedFileStore ? receipt.destination.location : selected } }, undefined, signal)).result; }
          catch (error) { fail('PUBLICATION_UNCERTAIN', 'Canonical destination verification is unavailable; retain the original transfer', { uncertain: true, context: error.context }); }
          if (!observed?.exists || !sameLocation(observed.file?.location, receipt.destination.location) ||
              allocatedFileStore && observed.file?.fileName !== selected.fileName)
            fail('INTEGRITY', 'Ferry publication receipt does not match the selected canonical destination');
          if (allocatedFileStore) {
            for (const field of ['fileType', 'relatedToSchemaName', 'relatedToTable', 'foreignSysRowID']) {
              const expected = selected[field] ?? '', actual = observed.file.provider?.[field] ?? '';
              const normalize = value => field === 'foreignSysRowID' && value
                ? normalizedId(value) === '0'.repeat(32) ? '' : normalizedId(value) : value;
              if (normalize(expected) !== normalize(actual))
                fail('INTEGRITY', 'Ferry FileStore receipt changed the selected file type or association');
            }
          }
        }
        if (alreadyClosed || retainedParent) return receipt;
        try {
          const closed = (await invoke('upload.close', { requestId }, undefined, signal)).result;
          if (closed?.phase !== 'closed') fail('CLEANUP_PENDING', 'Ferry did not confirm transfer closure', { typedFailure: true });
          return receipt;
        }
        catch (error) { return { ...receipt, cleanupPending: true, cleanupError: classify(error) }; }
      }
      if (begun.phase === 'complete' || begun.phase === 'closed')
        return finishReceipt(begun.receipt, begun.phase === 'closed');
      phase = 'transferring';
      let offset = begun.acceptedBytes;
      progress(onProgress, { requestId, direction: 'upload', phase, totalBytes: source.byteLength,
        acceptedBytes: offset, reusedBytes: offset, transferredBytes: 0 });
      while (offset < source.byteLength) {
        checkAbort(signal);
        const size = Math.min(begun.chunkBytes, source.byteLength - offset);
        const bytes = await source.read(offset, size, signal);
        if (!(bytes instanceof Uint8Array) || bytes.length !== size) fail('INTEGRITY', 'Source returned a short or invalid read');
        const state = (await invoke('upload.write', { requestId, offset, sha256: sha256(bytes) }, bytes, signal)).result;
        if (!goodSize(state?.acceptedBytes) || state.acceptedBytes < offset + size || state.acceptedBytes > source.byteLength)
          fail('INTEGRITY', 'Ferry did not acknowledge the written bytes');
        offset = state.acceptedBytes;
        progress(onProgress, { requestId, direction: 'upload', phase, totalBytes: source.byteLength,
          acceptedBytes: offset, reusedBytes: begun.acceptedBytes, transferredBytes: offset - begun.acceptedBytes });
      }
      phase = 'publishing';
      progress(onProgress, { requestId, direction: 'upload', phase, totalBytes: source.byteLength,
        acceptedBytes: offset, verifiedBytes: null, publishedBytes: null });
      if (typeof onProgress === 'function' && (!Number.isSafeInteger(progressPollMs) || progressPollMs < 1))
        fail('INVALID_REQUEST', 'progressPollMs must be a positive interval');
      async function publishOnce() {
        let settled = false;
        const publishing = invoke('upload.publish', { requestId }, undefined, signal).finally(() => { settled = true; });
        if (typeof onProgress === 'function') {
          while (!settled) {
            await Promise.race([
              publishing.then(() => {}, () => {}),
              new Promise(resolve => setTimeout(resolve, progressPollMs))
            ]);
            if (settled) break;
            try {
              const state = (await invoke('upload.status', { requestId }, undefined, signal)).result;
              if (state?.phase === 'verifying' || state?.phase === 'publishing')
                progress(onProgress, { requestId, direction: 'upload', phase: state.phase,
                  totalBytes: source.byteLength, acceptedBytes: offset,
                  verifiedBytes: goodSize(state.verifiedBytes) ? state.verifiedBytes : null,
                  publishedBytes: null });
            } catch { /* A progress read cannot change the publication outcome. */ }
          }
        }
        return (await publishing).result;
      }
      let receipt = await publishOnce();
      while (receipt?.status === 'pending') {
        phase = 'verifying';
        const state = (await invoke('upload.advance', { requestId }, undefined, signal)).result;
        if (!goodSize(state?.verifiedBytes) || state.verifiedBytes > source.byteLength ||
          (state.phase !== 'verifying' && state.phase !== 'ready'))
          fail('INTEGRITY', 'Ferry returned invalid verification progress');
        progress(onProgress, { requestId, direction: 'upload', phase: state.phase,
          totalBytes: source.byteLength, acceptedBytes: offset,
          verifiedBytes: state.verifiedBytes, publishedBytes: null });
        if (state.phase === 'ready') {
          phase = 'publishing';
          receipt = await publishOnce();
          if (receipt?.status === 'pending')
            fail('INTEGRITY', 'Ferry returned pending publication after verification completed');
        }
      }
      const verifiedReceipt = await finishReceipt(receipt);
      progress(onProgress, { requestId, direction: 'upload', phase: 'complete', totalBytes: source.byteLength,
        acceptedBytes: offset, verifiedBytes: source.byteLength, publishedBytes: source.byteLength });
      return verifiedReceipt;
    }, () => phase);
    if (!outcome.ok) outcome.error.requestId = requestId;
    return outcome;
  }

  async function download({ requestId = randomUUID(), source, sink, requestedChunkBytes, signal, onProgress }) {
    let snapshot = null;
    let snapshotAttempted = false;
    let activeSource = source;
    const outcome = await resultOf(async () => {
      source = structuredClone(source);
      activeSource = source;
      if (!source?.plugin || !source.location || !sink || typeof sink.prepare !== 'function' ||
        typeof sink.write !== 'function' || typeof sink.finish !== 'function')
        fail('INVALID_REQUEST', 'Download needs a plugin location and a prepared byte sink');
      if (!goodSize(requestedChunkBytes) || requestedChunkBytes < 1)
        fail('INVALID_REQUEST', 'A positive requestedChunkBytes is required');
      const stat = (await invoke('stat', { plugin: source.plugin, arguments: { location: source.location } }, undefined, signal)).result;
      if (!stat?.exists) fail('NOT_FOUND', 'Source file was not found');
      let file = stat.file;
      if (file?.byteLength != null && !goodSize(file.byteLength)) fail('INTEGRITY', 'Source size is invalid');
      if (!file?.location || typeof file.location !== 'object') fail('INTEGRITY', 'Source location is unavailable');
      activeSource = { plugin: source.plugin, location: file.location };
      try {
        snapshotAttempted = true;
        snapshot = (await invoke('plugin.call', { plugin: source.plugin, pluginOperation: 'read.begin',
          arguments: { location: activeSource.location, snapshotId: requestId } }, undefined, signal)).result;
        // A provider that reports location binds the whole location; one that reports only sourceId binds location.id.
        const locationMatches = snapshot?.location != null ? sameLocation(snapshot.location, file.location) :
          snapshot?.sourceId === file.location.id;
        const identityMatches = typeof snapshot?.snapshotId === 'string' &&
          snapshot.snapshotId.replaceAll('-', '').toLowerCase() === String(requestId).replaceAll('-', '').toLowerCase();
        if (!identityMatches || !locationMatches || (snapshot?.revision ?? null) !== (file.revision ?? null) ||
          !goodSize(snapshot?.byteLength) || (file.byteLength != null && snapshot.byteLength !== file.byteLength) ||
          !hex.test(snapshot?.contentSha256) || (file.byteLength == null && snapshot.location == null))
          fail('INTEGRITY', 'Read snapshot does not match the selected file');
        file = { ...file, byteLength: snapshot.byteLength };
      } catch (error) {
        // Only a provider without read snapshots downloads without one.
        // The native host (server/Dispatch.cs) answers 'Plugin operation is unavailable.' for an unlisted operation.
        // The Node host (server/host.mjs) and some providers answer 'Unsupported plugin operation: read.begin' instead.
        // Every other refusal stops.
        if (error?.code !== 'INVALID_REQUEST') throw error;
        const detail = error?.context?.epicorMessage ?? error?.message ?? '';
        if (detail !== 'Plugin operation is unavailable.' && detail !== 'Unsupported plugin operation: read.begin') throw error;
        snapshot = null;
        snapshotAttempted = false;
      }
      if (!goodSize(file.byteLength)) fail('INTEGRITY', 'Source size is unavailable and no snapshot established it');
      const prepared = await sink.prepare({ requestId, source: activeSource, file }, signal);
      let offset = prepared?.acceptedBytes ?? 0;
      if (!goodSize(offset) || offset > file.byteLength) fail('INTEGRITY', 'Sink returned an invalid checkpoint');
      if (offset > 0 && typeof sink.read !== 'function') fail('INVALID_REQUEST', 'Resuming a download requires sink.read');
      const digest = createSha256();
      let expectedContentHash = snapshot?.contentSha256;
      // Revalidate retained bytes against the current source before reusing them.
      for (let verified = 0; verified < offset;) {
        checkAbort(signal);
        const size = Math.min(requestedChunkBytes, offset - verified);
        const answer = await invoke('read', { plugin: source.plugin, arguments: { location: activeSource.location,
          snapshotId: snapshot ? requestId : undefined, offset: verified, length: size } }, undefined, signal);
        validateRange(answer, verified, size, { revision: file.revision, contentSha256: expectedContentHash }, { requireBytesRead: false, strictRevision: true });
        const retained = await sink.read(verified, size, signal);
        if (!(retained instanceof Uint8Array) || retained.length !== size || sha256(retained) !== answer.result.sha256)
          fail('INTEGRITY', 'Retained download bytes do not match the source');
        if (expectedContentHash && answer.result.contentSha256 !== expectedContentHash)
          fail('INTEGRITY', 'Source content changed during download');
        expectedContentHash = answer.result.contentSha256 ?? expectedContentHash;
        digest.update(retained); verified += size;
      }
      const reusedBytes = offset;
      while (offset < file.byteLength) {
        checkAbort(signal);
        const size = Math.min(requestedChunkBytes, file.byteLength - offset);
        const answer = await invoke('read', { plugin: source.plugin, arguments: { location: activeSource.location,
          snapshotId: snapshot ? requestId : undefined, offset, length: size } }, undefined, signal);
        const bytes = answer.bytes;
        validateRange(answer, offset, size, { revision: file.revision, contentSha256: expectedContentHash }, { requireBytesRead: false, strictRevision: true });
        if (expectedContentHash && answer.result.contentSha256 !== expectedContentHash)
          fail('INTEGRITY', 'Source content changed during download');
        expectedContentHash = answer.result.contentSha256 ?? expectedContentHash;
        await sink.write(offset, bytes, signal);
        digest.update(bytes); offset += size;
        progress(onProgress, { requestId, direction: 'download', phase: 'transferring', totalBytes: file.byteLength,
          transferredBytes: offset - reusedBytes, reusedBytes, acceptedBytes: offset });
      }
      const actualHash = digest.digest();
      if (expectedContentHash && actualHash !== expectedContentHash)
        fail('INTEGRITY', 'Downloaded whole-file SHA-256 mismatch');
      // Check the source again before the sink exposes its final file.
      if (!snapshot) {
        const after = (await invoke('stat', { plugin: source.plugin, arguments: { location: activeSource.location } }, undefined, signal)).result;
        if (!after?.exists || after.file.revision !== file.revision || after.file.byteLength !== file.byteLength)
          fail('INTEGRITY', 'Source changed before download completion');
      }
      const saved = await sink.finish({ requestId, source: activeSource, file, byteLength: file.byteLength, sha256: actualHash }, signal);
      if (saved?.byteLength !== file.byteLength || saved?.sha256 !== actualHash)
        fail('INTEGRITY', 'Sink did not verify its published bytes');
      progress(onProgress, { requestId, direction: 'download', phase: 'complete', totalBytes: file.byteLength,
        transferredBytes: offset - reusedBytes, reusedBytes, acceptedBytes: offset, verifiedBytes: file.byteLength });
      return { requestId, source: activeSource, file, byteLength: file.byteLength, sha256: actualHash, sink: saved,
        ...(saved.cleanupPending ? { cleanupPending: true, cleanupErrors: saved.cleanupErrors ?? [] } : {}) };
    });
    if (!outcome.ok) {
      try { await sink?.close?.(); }
      catch (error) { outcome.error.context = { ...outcome.error.context, cleanupErrors: [
        ...(outcome.error.context?.cleanupErrors ?? []), { action: 'sink.close', resource: requestId,
          code: classify(error).code, message: error.message }] }; }
    }
    if (snapshotAttempted) {
      try {
        const closed = (await invoke('plugin.call', { plugin: source.plugin, pluginOperation: 'read.close',
          arguments: { location: activeSource.location, snapshotId: requestId } })).result;
        if (closed?.closed !== true) fail('CLEANUP_PENDING', 'Provider did not confirm snapshot closure', { typedFailure: true });
      }
      catch (error) {
        if (outcome.ok) outcome.value = { ...outcome.value, cleanupPending: true, cleanupError: classify(error) };
        else outcome.error.context = { ...outcome.error.context, cleanupPending: true,
          cleanupErrors: [...(outcome.error.context?.cleanupErrors ?? []), {
            action: 'read.close', resource: requestId, code: classify(error).code, message: error.message }] };
      }
    }
    if (!outcome.ok) outcome.error.requestId = requestId;
    return outcome;
  }

  const sdk = {
    settings: { effective: simple('settings.effective') },
    plugins: { list: simple('plugins.list'), refresh: simple('plugins.refresh') },
    files: {
      stat: (source, signal) => simple('stat', x => ({ plugin: x.plugin, arguments: { location: x.location } }))(source, signal),
      list: (options, signal) => simple('list', ({ plugin, ...arguments_ }) => ({ plugin, arguments: arguments_ }))(options, signal),
      aggregate: async ({ plugin, ...args }, signal) => {
        const result = await sdk.pluginCall(plugin, 'list.aggregate', args, signal);
        return result.ok ? { ok: true, value: result.value.result } : result;
      },
      read: (source, offset, length, signal, options = {}) => resultOf(async () => {
        if (!goodSize(offset) || !goodSize(length) || length < 1)
          fail('INVALID_REQUEST', 'A positive read length and nonnegative offset are required');
        const answer = await invoke('read',
          { plugin: source.plugin, arguments: { ...options, location: source.location, offset, length } }, undefined, signal);
        if (!(answer.bytes instanceof Uint8Array) || answer.result?.offset !== offset ||
          answer.result?.bytesRead !== answer.bytes.length || answer.bytes.length > length ||
          sha256(answer.bytes) !== answer.result?.sha256)
          fail('INTEGRITY', 'Ferry returned an invalid read range');
        return answer;
      }),
      updateMetadata: (source, patch, expectedRevision, signal, options = {}) => simple('updateMetadata',
        () => ({ plugin: source.plugin, arguments: { location: source.location, patch, expectedRevision,
          ...(options.operationId === undefined ? {} : { operationId: options.operationId }) } }))({}, signal),
      metadataStatus: (source, operationId, signal) => simple('plugin.call',
        () => ({ plugin: source.plugin, pluginOperation: 'metadata.status', arguments: { location: source.location, operationId } }))({}, signal),
      reconcileMetadata: (source, operationId, signal) => simple('plugin.call',
        () => ({ plugin: source.plugin, pluginOperation: 'metadata.reconcile', arguments: { location: source.location, operationId } }))({}, signal),
      closeMetadata: (source, operationId, signal) => simple('plugin.call',
        () => ({ plugin: source.plugin, pluginOperation: 'metadata.close', arguments: { location: source.location, operationId } }))({}, signal),
      delete: (source, expectedRevision, signal) => simple('delete',
        () => ({ plugin: source.plugin, arguments: { location: source.location, expectedRevision } }))({}, signal)
    },
    transfers: {
      status: simple('upload.status'), advance: simple('upload.advance'),
      reconcile: simple('upload.reconcile'),
      cancel: simple('upload.cancel'), close: simple('upload.close'),
      cleanup: simple('upload.cleanup'), maintenance: simple('upload.cleanup.scan')
    },
    // Efx bundles built by the Ferry host (server/Bundles.cs). run() begins, then advances one step per call until a
    // settled phase. A lost advance reply is reported as uncertain; status() then shows what the host recorded.
    bundles: {
      begin: simple('bundle.begin'), advance: simple('bundle.advance'),
      status: simple('bundle.status'), close: simple('bundle.close'),
      run: ({ onStep, ...options } = {}, signal) => resultOf(async () => {
        let state = (await invoke('bundle.begin', options, undefined, signal)).result;
        let calls = 1;
        while (!['ready', 'failed', 'unknown', 'closed'].includes(state?.phase)) {
          if (typeof state?.phase !== 'string') fail('INVALID_REQUEST', 'The host returned a bundle without a phase');
          onStep?.(state);
          state = (await invoke('bundle.advance', { requestId: options.requestId }, undefined, signal)).result;
          calls += 1;
        }
        return { ...state, calls };
      })
    },
    archives: createArchives({ invoke, resultOf, download }),
    pluginCall: (plugin, pluginOperation, arguments_ = {}, signal, bytes) => resultOf(async () =>
      await invoke('plugin.call', { plugin, pluginOperation, arguments: arguments_ }, bytes, signal)),
    upload, download
  };
  sdk.efx = createEfx({ ferry: sdk });
  sdk.bpm = createBpm({ ferry: sdk });
  sdk.baq = createBaq({ ferry: sdk });
  sdk.reports = createReports({ ferry: sdk });
  sdk.reportStore = createReportStore({ ferry: sdk });
  sdk.table = createTable({ ferry: sdk });
  sdk.attachments = createAttachments({ ferry: sdk });
  sdk.systemMonitor = createSystemMonitor({ ferry: sdk });
  sdk.readers = createReaders({ invoke, resultOf });
  Object.assign(sdk.files, createVerification({ readers: sdk.readers, resultOf }));
  Object.assign(sdk.files, createIteration({ list: sdk.files.list }));
  const io = createIo({ invoke, resultOf, readers: sdk.readers, upload, transfers: sdk.transfers });
  sdk.io = io.operations;
  sdk.files.copy = io.copy;
  sdk.files.move = io.move;
  sdk.files.remove = io.remove;
  sdk.files.rename = io.rename;
  sdk.files.setMetadata = io.setMetadata;
  sdk.directories = io.directories;
  sdk.directories.walk = createWalk({ files: sdk.files, plugins: sdk.plugins });
  sdk.batches = createBatches({ invoke, resultOf, files: sdk.files, directories: sdk.directories });
  sdk.evidence = createEvidence({ ferry: sdk });
  return sdk;
}
