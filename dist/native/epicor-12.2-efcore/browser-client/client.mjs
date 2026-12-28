const factories = (() => {
const modules={"src/ferry.mjs":(load,exports)=>{
const {createEfx} = load("src/efx.mjs");
const {checkClientTypes} = load("src/client-types.mjs");
const {createBpm} = load("src/bpm.mjs");
const {createBaq} = load("src/baq.mjs");
const {createReports} = load("src/reports.mjs");
const {createReportStore} = load("src/report-store.mjs");
const {createTable} = load("src/table.mjs");
const {createAttachments} = load("src/attachments.mjs");
const {createSystemMonitor} = load("src/system-monitor.mjs");
const {createEvidence} = load("src/evidence.mjs");
const {createReaders,validateRange} = load("src/readers.mjs");
const {createVerification} = load("src/verification.mjs");
const {createIteration} = load("src/iteration.mjs");
const {createIo} = load("src/io.mjs");
const {createBatches} = load("src/batches.mjs");
const {createWalk} = load("src/walk.mjs");
const {operationEffect,mayCreateResource,uncertaintyCode} = load("src/effects.mjs");
const {createArchives} = load("src/archives.mjs");
const {createSha256,sha256} = load("src/sha256.mjs");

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

function validateFerryClientTypes(pair) { return checkClientTypes(pair); }

// `call` takes (operation, arguments, bytes, signal) and returns
// { result: typed metadata, bytes?: Uint8Array }. The native adapter
// owns DataSet/scalar and Base64 conversion; callers see objects and bytes.
function createFerry({ call }) {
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

Object.assign(exports,{validateFerryClientTypes,createFerry});
},
"src/efx.mjs":(load,exports)=>{
// Efx owns native semantics; this facade supplies typed scalar records and recovery IDs.
const {createSha256,sha256} = load("src/sha256.mjs");
const {createNativeReports} = load("src/native-content.mjs");
const {createEfxWrapper} = load("src/efx-package.mjs");
const {encodeIdentitySegment:encodeSegment,decodeIdentitySegment:decodeSegment} = load("src/identity.mjs");
const {exportEfxBundle} = load("src/efx-bundle.mjs");
const {acquireEfxContent,generateCallTemplates,generateReferenceMarkdown,searchEfxContent,analyzeEfxRelationships} = load("src/efx-content.mjs");
const provider = 'FerryEfx/FerryPlugin_Efx';
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const revision = value => typeof value === 'string' && /^-?(0|[1-9][0-9]*)$/.test(value);
function typedValue(changeId, field, value) {
  const row = { changeId, field };
  if (value === null) return { ...row, valueType: 'null' };
  if (typeof value === 'boolean') return { ...row, valueType: 'boolean', booleanValue: value };
  if (typeof value === 'bigint') return { ...row, valueType: 'integer', integerValue: String(value) };
  if (typeof value === 'number') {
    if (!Number.isSafeInteger(value)) throw new TypeError('Native integer fields require an exact integer or bigint');
    return { ...row, valueType: 'integer', integerValue: String(value) };
  }
  if (typeof value === 'string') return { ...row, valueType: 'string', stringValue: value };
  throw new TypeError('Native fields require a scalar typed value');
}
function changeRows(edits) {
  if (!Array.isArray(edits)) throw new TypeError('An explicit change collection is required');
  const changes = [], values = [], ids = new Set();
  for (const edit of edits) {
    if (!record(edit) || typeof edit.changeId !== 'string' || !edit.changeId || ids.has(edit.changeId) ||
        typeof edit.table !== 'string' || !['add', 'update', 'delete'].includes(edit.changeKind)) throw new TypeError('Invalid or duplicate change identity');
    ids.add(edit.changeId);
    if (edit.changeKind !== 'add' && (!revision(edit.sysRevId) || typeof edit.sysRowId !== 'string' || !edit.sysRowId))
      throw new TypeError('Original row identity and a lossless revision string are required');
    changes.push({ changeId: edit.changeId, table: edit.table, changeKind: edit.changeKind, sysRowId: edit.sysRowId, sysRevId: edit.sysRevId });
    if (edit.fields !== undefined && !record(edit.fields)) throw new TypeError('Fields must be an explicit patch');
    for (const [field, value] of Object.entries(edit.fields ?? {})) {
      if (value !== undefined) values.push(typedValue(edit.changeId, field, value));
    }
  }
  return { changes, values };
}
// Joined scalar records carry recursive native types without nested collection cells.
function typeRefRows(typeRef) {
  const typeRefs = [], typeArguments = [], active = new Set();
  const visit = value => {
    if (!record(value) || active.has(value)) throw new TypeError('A native type must be an acyclic object graph');
    active.add(value); const typeId = String(typeRefs.length);
    const { elementType, genericArguments = [], ...scalars } = value;
    if (!Array.isArray(genericArguments) || Object.values(scalars).some(cell => cell !== null && typeof cell === 'object')) throw new TypeError('Native type fields must be scalar');
    const row = { ...scalars, typeId }; typeRefs.push(row);
    if (elementType != null) row.elementTypeId = visit(elementType);
    genericArguments.forEach((argument, order) => typeArguments.push({ typeId, order, argumentTypeId: visit(argument) }));
    active.delete(value); return typeId;
  };
  return { typeRefId: visit(typeRef), typeRefs, typeArguments };
}
function createEfx({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal, bytes) => {
    args = structuredClone(args);
    if (bytes instanceof Uint8Array) bytes = bytes.slice();
    if (['selection.preview', 'export.selection'].includes(operation) && Array.isArray(args.rules))
      args.rules = args.rules.map(rule => {
        if (!Object.hasOwn(rule, 'value')) return rule;
        const { value, ...facts } = rule;
        const { changeId, field, ...cell } = typedValue('', '', value);
        return { ...facts, ...cell };
      });
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Efx is not callable in this native context.', retryable: false, uncertain: false } };
      if ((operation === 'libraries.stamps' || operation.startsWith('content.') || operation.startsWith('copy.')) && !found.value.plugins[address].operations?.includes(operation))
        return { ok: false, error: { code: 'CAPABILITY_UNAVAILABLE', message: `The installed Efx provider does not advertise ${operation}. Select an explicit consumer fallback.`, retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal, bytes);
    if (!result.ok) return { ...result, error: { ...result.error,
      ...(args.operationId ? { operationId: args.operationId } : {}), ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const changes = (operation, { edits, ...args }, signal) => call(operation, { ...args, ...changeRows(edits) }, signal);
  const draft = (operation, { edits = [], ...args }, signal) => {
    if (typeof args.draftRevision !== 'string' || !args.draftRevision) throw new TypeError('Caller draftRevision is required');
    return call(operation, { ...args, ...changeRows(edits) }, signal);
  };
  const reports = createNativeReports(call);
  let api;
  return api = Object.freeze({
    address, raw: call,
    reports,
    searchNative: args => reports.run('search', args),
    relationshipsNative: args => reports.run('relationships', { mode: 'lexical', ...args }),
    stamps: (args, signal) => call('libraries.stamps', args, signal),
    copyPreview: (args, signal) => call('copy.preview', args, signal),
    copyApply: ({ preview, operationId }, signal) => call('copy.apply', { ...preview.facts, planDigest: preview.planDigest, operationId }, signal),
    content: args => acquireEfxContent({ ...args, efx: api, ferry }),
    callTemplates: async args => generateCallTemplates(args.content ?? await api.content(args)),
    referenceMarkdown: async args => generateReferenceMarkdown(args.content ?? await api.content(args)),
    search: async args => searchEfxContent(args.content ?? await api.content(args), args),
    relationships: async (args = {}) => analyzeEfxRelationships(args.content ?? await api.content(args), args),
    describe: signal => call('schema.describe', {}, signal),
    defaults: signal => call('defaults.get', {}, signal),
    definition: (libraryId, signal) => call('definition.get', { libraryId }, signal),
    definitions: (libraryIds, signal) => call('definitions.get', { libraryIds }, signal),
    libraries: (options, signal) => call('libraries.search', { options }, signal),
    functions: (options, signal) => call('functions.search', { options }, signal),
    select: (args, signal) => call('selection.preview', args, signal),
    selectAll: async (args, signal) => {
      const items = [], cursors = new Set(), identities = new Set();
      let cursor, selection;
      do {
        const page = await call('selection.preview', { ...args, ...(cursor === undefined ? {} : { cursor }) }, signal);
        if (!page.ok) return page;
        if (selection && selection.selectionDigest !== page.value.selectionDigest)
          return { ok: false, error: { code: 'CONFLICT', message: 'Native selection changed while paging; preserve the preview and restart', uncertain: false, retryable: false } };
        selection = page.value;
        for (const item of page.value.items) {
          if (identities.has(item.libraryID))
            return { ok: false, error: { code: 'SELECTION_INCOMPLETE', message: 'A native selection page repeats an identity', uncertain: false, retryable: false } };
          identities.add(item.libraryID);
          items.push(item);
        }
        cursor = page.value.nextCursor;
        if (cursor && cursors.has(cursor))
          return { ok: false, error: { code: 'INTEGRITY', message: 'Native selection paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      if (items.length !== selection.count) return { ok: false, error: { code: 'SELECTION_INCOMPLETE', message: 'Complete selection count differs from its retained identities', uncertain: false, retryable: false } };
      return { ok: true, value: { ...selection, items, complete: true } };
    },
    closeCapture: (captureId, signal) => call('capture.close', { captureId }, signal),
    closeOperation: (operationId, signal) => call('operation.close', { operationId }, signal),
    wrap: args => createEfxWrapper({ ferry, ...args }),
    exportBundle: args => exportEfxBundle({ ferry, efx: api, ...args }),
    capture: (args, signal) => call('capture.open', args, signal),
    exportSelection: (args, signal) => call('export.selection', args, signal),
    export: (args, signal) => call('export.capture', args, signal),
    stageInput: args => stageOwnedInput(call, args),
    inspectImport: (args, signal) => call('import.inspect', args, signal),
    previewImport: (args, signal) => call('import.preview', args, signal),
    writeView: ({ baseDefinition, libraryId, functionId, representation, content, patches, operationId, edits = [], ...args }, signal) => {
      if (!record(baseDefinition) || typeof baseDefinition.sourceDigest !== 'string') throw new TypeError('The complete caller-read base definition is required');
      let table, row, field;
      if (['source.cs', 'usings.cs', 'workflow.json', 'workflow.native.xml', 'thumbnail.bin'].includes(representation)) {
        table = 'EfxFunction'; row = baseDefinition.efxFunction?.find(value => value.functionID === functionId);
        field = representation === 'source.cs' ? 'Body.Code' : representation === 'usings.cs' ? 'Body.Usings' : representation.startsWith('workflow.') ? 'Body.Workflow' : 'Thumbnail';
      } else if (representation === 'metadata.json') { table = functionId === undefined ? 'EfxLibrary' : 'EfxFunction'; row = baseDefinition[functionId === undefined ? 'efxLibrary' : 'efxFunction']?.find(value => functionId === undefined ? value.libraryID === libraryId : value.functionID === functionId); }
      else throw new TypeError('This representation needs explicit keyed changes or native import; a file replacement cannot infer collection deletion');
      if (!row) throw new TypeError('Selected native row is absent from the base definition');
      if (representation === 'thumbnail.bin' && content instanceof Uint8Array) { let binary = ''; for (const byte of content) binary += String.fromCharCode(byte); content = globalThis.btoa(binary); }
      if (field && content !== null && typeof content !== 'string') throw new TypeError('The selected view requires explicit text or thumbnail bytes');
      if (!field && !record(patches)) throw new TypeError('Metadata writes require explicit field patches');
      const request = { ...args, libraryId, operationId, expectedDigest: baseDefinition.sourceDigest,
        ...changeRows([...edits, { changeId: 'view', table, changeKind: 'update', sysRowId: row.sysRowID, sysRevId: row.sysRevID, fields: field ? { [field]: content } : patches }]) };
      if (representation === 'workflow.native.xml') return api.describe(signal).then(description => {
        if (!description.ok) return description;
        if (description.value.workflowFormat !== 'native-xml') return { ok: false, error: {
          code: 'REPRESENTATION_UNAVAILABLE', message: 'The installed Efx adapter does not accept native XML workflow patches.', uncertain: false, retryable: false } };
        return call('changes.apply', request, signal);
      });
      return call('changes.apply', request, signal);
    },
    preview: (args, signal) => changes('changes.preview', args, signal),
    apply: (args, signal) => changes('changes.apply', args, signal),
    create: (args, signal) => changes('library.create', args, signal),
    validateCode: (args, signal) => draft('validation.code', args, signal),
    completeCode: (args, signal) => draft('completion.code', args, signal),
    validateWorkflow: (args, signal) => draft('validation.workflow', args, signal),
    validateExpression: (args, signal) => draft('validation.expression', args, signal),
    completeExpression: (args, signal) => draft('completion.expression', args, signal),
    status: (operationId, signal) => call('operation.status', { operationId }, signal),
    reconcile: (operationId, signal) => call('operation.reconcile', { operationId }, signal),
    lifecycle: (action, args, signal) => call(`lifecycle.${action}`, args, signal),
    applyImportPlan: (args, signal) => call('import.managed', args, signal),
    import: (args, signal) => call('import.apply', args, signal),
    install: (args, signal) => call('install.apply', args, signal),
    location: (libraryId, representation, functionId, captureId) => ({ plugin: address,
      location: { libraryId, representation, ...(functionId === undefined ? {} : { functionId }), ...(captureId === undefined ? {} : { captureId }) } })
  });
}
// Bounded verified staging into a provider-owned input (Efx and Bpm share the input.* protocol).
// Staging never imports or installs anything.
async function stageOwnedInput(call, { inputId, source, chunkBytes, signal }) {
  if (!Number.isSafeInteger(source?.byteLength) || source.byteLength < 0 || typeof source.read !== 'function' ||
      !Number.isSafeInteger(chunkBytes) || chunkBytes < 1) throw new TypeError('A bounded source and explicit positive chunkBytes are required');
  const byteLength = source.byteLength, read = source.read.bind(source);
  let checksum = source.sha256;
  if (checksum === undefined) {
    const hash = createSha256();
    for (let offset = 0; offset < byteLength;) {
      signal?.throwIfAborted();
      const size = Math.min(chunkBytes, byteLength - offset), bytes = await read(offset, size, signal);
      if (!(bytes instanceof Uint8Array) || bytes.length !== size) throw new TypeError('Short input source read');
      hash.update(bytes); offset += size;
    }
    checksum = hash.digest();
  }
  if (!/^[a-f0-9]{64}$/.test(checksum)) throw new TypeError('Input SHA-256 is required');
  const validateReceipt = value => {
    if (typeof value?.id !== 'string' || value.id.toLowerCase().replaceAll('-', '') !== inputId.toLowerCase().replaceAll('-', '') ||
        value.closed === true || value.facts?.kind !== 'input' || value.facts.byteLength !== byteLength || value.facts.sha256 !== checksum)
      throw new TypeError('Input receipt differs from the retained identity or content facts');
  };
  const begun = await call('input.begin', { inputId, byteLength: String(byteLength), sha256: checksum }, signal);
  if (!begun.ok) return begun;
  validateReceipt(begun.value);
  let accepted = begun.value.acceptedBytes;
  if (!Number.isSafeInteger(accepted) || accepted < 0 || accepted > byteLength) throw new TypeError('Invalid input admission receipt');
  for (let offset = accepted; offset < byteLength;) {
    signal?.throwIfAborted();
    const size = Math.min(chunkBytes, byteLength - offset), bytes = await read(offset, size, signal);
    if (!(bytes instanceof Uint8Array) || bytes.length !== size) throw new TypeError('Short input source read');
    const written = await call('input.write', { inputId, offset: String(offset), chunkSha256: sha256(bytes) }, signal, bytes);
    if (!written.ok) return written;
    validateReceipt(written.value);
    if (written.value.acceptedBytes !== offset + size) throw new TypeError('Invalid input write receipt');
    offset += size;
  }
  const sealed = await call('input.seal', { inputId }, signal);
  if (sealed.ok) {
    validateReceipt(sealed.value);
    if (sealed.value.sealed !== true || sealed.value.acceptedBytes !== byteLength) throw new TypeError('Input seal was not verified');
  }
  return sealed.ok ? { ok: true, value: { ...sealed.value, inputId, inputSha256: checksum } } : sealed;
}
// Re-exported for callers of the efx entry point; identity.mjs owns the rule.
// The browser client bundler accepts only `export const|function`, not `export { } from`.
const encodeIdentitySegment = encodeSegment;
const decodeIdentitySegment = decodeSegment;

Object.assign(exports,{typedValue,changeRows,typeRefRows,createEfx,stageOwnedInput,encodeIdentitySegment,decodeIdentitySegment});
},
"src/sha256.mjs":(load,exports)=>{
// Incremental SHA-256, FIPS 180-4. State is private and never serialized.
const K = new Uint32Array([
  0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,
  0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,
  0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,
  0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,
  0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,
  0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,
  0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,
  0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2
]);
const IV = [0x6a09e667,0xbb67ae85,0x3c6ef372,0xa54ff53a,0x510e527f,0x9b05688c,0x1f83d9ab,0x5be0cd19];
const rotate = (x, n) => (x >>> n) | (x << (32 - n));

function createSha256() {
  const h = Uint32Array.from(IV), block = new Uint8Array(64), words = new Uint32Array(64);
  let buffered = 0, length = 0n, finished = false;
  function process() {
    for (let i = 0; i < 16; i++) {
      const p = i * 4;
      words[i] = ((block[p] << 24) | (block[p + 1] << 16) | (block[p + 2] << 8) | block[p + 3]) >>> 0;
    }
    for (let i = 16; i < 64; i++) {
      const x = words[i - 15], y = words[i - 2];
      words[i] = (words[i - 16] + (rotate(x, 7) ^ rotate(x, 18) ^ (x >>> 3)) +
        words[i - 7] + (rotate(y, 17) ^ rotate(y, 19) ^ (y >>> 10))) >>> 0;
    }
    let [a,b,c,d,e,f,g,q] = h;
    for (let i = 0; i < 64; i++) {
      const s1 = rotate(e,6) ^ rotate(e,11) ^ rotate(e,25);
      const t1 = (q + s1 + ((e & f) ^ (~e & g)) + K[i] + words[i]) >>> 0;
      const s0 = rotate(a,2) ^ rotate(a,13) ^ rotate(a,22);
      const t2 = (s0 + ((a & b) ^ (a & c) ^ (b & c))) >>> 0;
      q=g; g=f; f=e; e=(d+t1)>>>0; d=c; c=b; b=a; a=(t1+t2)>>>0;
    }
    const next=[a,b,c,d,e,f,g,q];
    for(let i=0;i<8;i++) h[i]=(h[i]+next[i])>>>0;
  }
  return {
    update(bytes) {
      if (finished || !(bytes instanceof Uint8Array)) throw new TypeError('SHA-256 requires unfinished Uint8Array input');
      length += BigInt(bytes.length);
      for (let i=0;i<bytes.length;i++) {
        block[buffered++] = bytes[i];
        if (buffered === 64) { process(); buffered = 0; }
      }
      return this;
    },
    digest() {
      if (finished) throw new Error('SHA-256 digest already read');
      finished = true;
      block[buffered++] = 0x80;
      if (buffered > 56) {
        block.fill(0, buffered); process(); buffered = 0;
      }
      block.fill(0, buffered, 56);
      const bits = length * 8n;
      for (let i=0;i<8;i++) block[63-i]=Number((bits >> BigInt(i*8)) & 0xffn);
      process();
      return Array.from(h, x => x.toString(16).padStart(8,'0')).join('');
    }
  };
}

function sha256(bytes) { return createSha256().update(bytes).digest(); }

Object.assign(exports,{createSha256,sha256});
},
"src/native-content.mjs":(load,exports)=>{
// Caller-driven report work and paged consumption never collect all bodies or hits.
function decodeNativeReportPage(page) {
  if (!Array.isArray(page.recordFields)) return page;
  const output = { ...page }, tables = ['hits', 'edges', 'coverage', 'outcomes'], seen = new Set();
  for (const table of tables) {
    if (!Array.isArray(page[table])) throw new TypeError('Native report table is absent');
    output[table] = page[table].map(() => ({}));
  }
  for (const field of page.recordFields) {
    if (!tables.includes(field.table) || !Number.isSafeInteger(field.rowIndex) || field.rowIndex < 0 || field.rowIndex >= output[field.table].length ||
      typeof field.path !== 'string' || !field.path.startsWith('/') || /~(?:[^01]|$)/.test(field.path) || !['null', 'object', 'scalar'].includes(field.kind))
      throw new TypeError('Invalid report field presence record');
    const identity = JSON.stringify([field.table, field.rowIndex, field.path]);
    if (seen.has(identity)) throw new TypeError('Duplicate report field presence record');
    seen.add(identity);
    const path = field.path.slice(1).split('/').map(part => part.replaceAll('~1', '/').replaceAll('~0', '~'));
    if (path.some(part => !part || ['__proto__', 'prototype', 'constructor'].includes(part))) throw new TypeError('Invalid report field path');
    let actual = page[field.table][field.rowIndex], destination = output[field.table][field.rowIndex];
    for (const name of path.slice(0, -1)) {
      actual = actual?.[name];
      if (!Object.hasOwn(destination, name)) destination[name] = {};
      destination = destination[name];
      if (!destination || typeof destination !== 'object' || Array.isArray(destination)) throw new TypeError('Conflicting report field presence');
    }
    const name = path.at(-1);
    let value;
    if (field.kind === 'null') value = null;
    else if (field.kind === 'object') value = {};
    else {
      value = actual?.[name];
      if (value === undefined || value === null || typeof value === 'object') throw new TypeError('Native report scalar differs from its presence record');
    }
    Object.defineProperty(destination, name, { value, enumerable: true, writable: true, configurable: true });
  }
  return output;
}
function createNativeReports(call) {
  const raw = (operation, args, signal) => call(`content.${operation}`, args, signal);
  const api = {
    status: (reportId, signal) => raw('status', { reportId }, signal),
    advance: (args, signal) => raw('advance', args, signal),
    page: async (args, signal) => {
      const result = await raw('page', args, signal);
      if (!result.ok) return result;
      try { return { ok: true, value: decodeNativeReportPage(result.value) }; }
      catch (error) { return { ok: false, error: { code: 'INTEGRITY', message: error.message, retryable: false, uncertain: false, reportId: args.reportId } }; }
    },
    close: (reportId, signal) => raw('close', { reportId }, signal),
    pages: async function* ({ reportId, pageSize, cursor, signal }) {
      const seen = new Set();
      if (cursor) seen.add(cursor);
      do {
        if (signal?.aborted) {
          yield { ok: false, error: { code: 'ABORTED', message: 'Report paging stopped; the owned report remains available', retryable: false, uncertain: false, reportId } };
          return;
        }
        const result = await api.page({ reportId, pageSize, ...(cursor == null ? {} : { cursor }) }, signal);
        if (!result.ok) { yield result; return; }
        if (result.value.nextCursor && seen.has(result.value.nextCursor)) {
          yield { ok: false, error: { code: 'INTEGRITY', message: 'Native report cursor did not advance', retryable: false, uncertain: false, reportId } };
          return;
        }
        yield result;
        cursor = result.value.nextCursor;
        if (cursor) seen.add(cursor);
      } while (cursor);
    },
    run: async (operation, { reportId = globalThis.crypto.randomUUID(), maxCharacters, maxResults, signal, onIntent, onProgress, ...args }) => {
      if (!['search', 'relationships'].includes(operation) || !Number.isSafeInteger(maxCharacters) || maxCharacters < 1 ||
        !Number.isSafeInteger(maxResults) || maxResults < 1) throw new TypeError('Explicit positive native advance work controls are required');
      const facts = structuredClone({ ...args, reportId });
      let lastAdvanceId;
      try {
        signal?.throwIfAborted();
        await onIntent?.({ operation: `content.${operation}`, ...facts });
        let result = await raw(operation, facts, signal);
        if (!result.ok) return { ...result, error: { ...result.error, reportId } };
        while (result.value.scanComplete !== true) {
          signal?.throwIfAborted();
          const advance = { reportId, advanceId: globalThis.crypto.randomUUID(), maxCharacters, maxResults };
          lastAdvanceId = advance.advanceId;
          await onIntent?.({ operation: 'content.advance', ...advance });
          result = await api.advance(advance, signal);
          if (!result.ok) return { ...result, error: { ...result.error, reportId, advanceId: advance.advanceId } };
          await onProgress?.(structuredClone(result.value));
        }
        return { ok: true, value: { ...result.value,
          pages: options => api.pages({ reportId, pageSize: facts.pageSize, ...options }),
          close: closeSignal => api.close(reportId, closeSignal) } };
      } catch (error) {
        return { ok: false, error: {
          code: typeof error.code === 'string' && /^[A-Z][A-Z0-9_]*$/.test(error.code) ? error.code
            : error.name === 'AbortError' || signal?.aborted ? 'ABORTED' : 'REPORT_DRIVER_FAILED',
          message: error.message ?? String(error), retryable: false, uncertain: error.uncertain === true,
          reportId, ...(lastAdvanceId ? { advanceId: lastAdvanceId } : {}) } };
      }
    }
  };
  return Object.freeze(api);
}

Object.assign(exports,{decodeNativeReportPage,createNativeReports});
},
"src/efx-package.mjs":(load,exports)=>{
const {sha256} = load("src/sha256.mjs");
const {encodeIdentitySegment} = load("src/identity.mjs");
const hex = /^[a-f0-9]{64}$/;
const assert = (value, message) => { if (!value) throw new TypeError(message); };
const canonical = value => Array.isArray(value) ? value.map(canonical) : value && typeof value === 'object' ? Object.fromEntries(Object.keys(value).sort().map(key => [key, canonical(value[key])])) : value;
function validatePackageManifest(manifest, entries) {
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
const validateManifestStructure = manifest => validatePackageManifest(manifest);
// ZIP creation and delivery belong to the existing Ferry archive provider.
function packageArchiveSources(manifest, sources) {
  assert(Array.isArray(sources) && sources.length === manifest.payloads.length, 'Every payload needs one exact Ferry source');
  return manifest.payloads.map((payload, i) => {
    const source = sources[i];
    assert(typeof source?.plugin === 'string' && source.plugin && source.location && typeof source.location === 'object' && !Array.isArray(source.location) &&
      (typeof source.byteLength === 'string' || Number.isSafeInteger(source.byteLength)) && String(source.byteLength) === payload.byteLength && source.sha256 === payload.sha256, 'Source facts differ from the manifest');
    return { source, entryName: payload.path, kind: 'file' };
  });
}
async function createEfxWrapper({ ferry, manifest, payloadSources, archivePlugin, requestId, inputId, fileName, chunkBytes, signal, onIntent }) {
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

Object.assign(exports,{validatePackageManifest,validateManifestStructure,packageArchiveSources,createEfxWrapper});
},
"src/identity.mjs":(load,exports)=>{
function encodeIdentitySegment(identity) {
  if (typeof identity !== 'string' || !identity) throw new TypeError('Exact native identity required');
  return encodeURIComponent(identity).replace(/[!'()*]/g, char => `%${char.charCodeAt(0).toString(16).toUpperCase()}`);
}
function decodeIdentitySegment(segment) {
  const value = decodeURIComponent(segment);
  if (encodeIdentitySegment(value) !== segment) throw new TypeError('Ambiguous native identity alias');
  return value;
}

Object.assign(exports,{encodeIdentitySegment,decodeIdentitySegment});
},
"src/efx-bundle.mjs":(load,exports)=>{
const {createEfxWrapper} = load("src/efx-package.mjs");
const {encodeIdentitySegment} = load("src/identity.mjs");
const {sha256} = load("src/sha256.mjs");

async function exportEfxBundle({ ferry, efx, selection, selectionDigest, exportOptions, profile, views = [],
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

Object.assign(exports,{exportEfxBundle});
},
"src/efx-content.mjs":(load,exports)=>{
// Derived tools over explicit, caller-scoped Efx content. No global cache or execution path.
const {sha256} = load("src/sha256.mjs");
const {own,nativeField:readNativeField,rows,required,now,emit,errorRecord,position,markdownCell:md,efxLibCall} = load("src/content-common.mjs");

const nativeField = readNativeField;
const statusFor = error => ['ACCESS_DENIED', 'EACCES', 'EPERM'].includes(error?.code) || [401, 403].includes(error?.status) ? 'denied' :
  ['ABORTED', 'ABORT_ERR', 'CANCELLED'].includes(error?.code) || error?.name === 'AbortError' ? 'cancelled' :
    ['REPRESENTATION_UNAVAILABLE', 'UNSUPPORTED_REPRESENTATION'].includes(error?.code) ? 'unsupported' : 'failed';
const json = value => JSON.stringify(value, null, 2);
const identity = row => ({ libraryId: nativeField(row, 'LibraryID'), functionId: nativeField(row, 'FunctionID') });

function exactNumbers(value) {
  if (typeof value === 'number' && (!Number.isFinite(value) || Number.isInteger(value) && !Number.isSafeInteger(value)))
    throw new TypeError('Content contains an unsafe integer; acquire the lossless efx-review/2 view');
  if (value && typeof value === 'object') for (const cell of Object.values(value)) exactNumbers(cell);
}

function definitionFromReview(review) {
  required(review?.schema === 'efx-review/2' && review.representation === 'definition.json' &&
    review.integerEncoding === 'SysRevID-and-unsafe-integers-as-decimal-strings', 'Unsupported definition review representation');
  const content = review.content;
  if (!content?.nativePackage) return content;
  const library = structuredClone(content.nativePackage.Library);
  required(library && Array.isArray(library.Functions), 'Native package definition lacks its Function inventory');
  const functions = library.Functions, signatures = [], libraryId = content.nativePackage.LibraryId;
  library.LibraryID = libraryId;
  for (const fn of functions) {
    fn.LibraryID = libraryId;
    for (const signature of fn.FunctionSignature ?? []) signatures.push({ ...signature, LibraryID: libraryId, FunctionID: fn.FunctionID });
    delete fn.FunctionSignature;
  }
  const refs = library.LibraryReferences ?? [];
  const definition = { EfxLibrary: [library], EfxFunction: functions, EfxFunctionSignature: signatures,
    EfxLibraryMapping: library.LibraryMappings ?? [] };
  ['Assembly', 'Table', 'Service', 'Library'].forEach((name, kind) => {
    definition[`EfxRef${name}`] = refs.filter(ref => Number(ref.ReferenceType) === kind);
  });
  delete library.Functions; delete library.LibraryReferences; delete library.LibraryMappings;
  return definition;
}

async function downloadDefinition(ferry, efx, item, chunkBytes, signal) {
  required(Number.isSafeInteger(chunkBytes) && chunkBytes > 0, 'Capture acquisition needs explicit positive chunkBytes');
  let bytes;
  const requestId = globalThis.crypto.randomUUID();
  const source = efx.location(item.libraryId, 'definition.json', undefined, item.captureId);
  const result = await ferry.download({ requestId, source, requestedChunkBytes: chunkBytes, signal, sink: {
    async prepare({ file }) { bytes = new Uint8Array(file.byteLength); return { acceptedBytes: 0 }; },
    async write(offset, part) { bytes.set(part, offset); },
    async finish() { return { byteLength: bytes.length, sha256: sha256(bytes) }; }
  } });
  if (!result.ok) return result;
  required(bytes instanceof Uint8Array && result.value.sha256 === sha256(bytes), 'Capture download did not verify its bytes');
  try {
    const review = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));
    return { ok: true, value: { definition: definitionFromReview(review), nativeSourceView: review.nativeSourceView,
      transfer: result.value, contentSha256: sha256(bytes), requestId, source } };
  } catch (error) { return { ok: false, error: { ...errorRecord(error), transfer: result.value, requestId, source } }; }
}

async function acquireEfxContent({ efx, ferry, selection, context, chunkBytes, signal, onProgress }) {
  required(Array.isArray(selection), 'An explicit selection is required');
  required(context && ['caller', 'environment', 'company'].every(key => typeof context[key] === 'string' && context[key]),
    'Caller/environment/company scope labels are required');
  const ids = new Set();
  for (const item of selection) {
    required(typeof item?.libraryId === 'string' && item.libraryId && !ids.has(item.libraryId), 'Select each exact library identity once');
    ids.add(item.libraryId);
    required(item.functionIds === undefined || Array.isArray(item.functionIds) && new Set(item.functionIds).size === item.functionIds.length &&
      item.functionIds.every(id => typeof id === 'string' && id), 'Function selection must contain unique exact identities');
    required(!(item.definition !== undefined && item.captureId !== undefined), 'Select one definition source per library');
  }
  // Copy before the first await: a caller editing its selection cannot change this operation.
  selection = structuredClone(selection); context = structuredClone(context);
  const report = { schema: 'efx-content/1', context, selection: selection.map(({ definition, ...item }) => item),
    startedAt: now(), completedAt: null, complete: true, items: [], outcomes: [] };
  for (const item of selection) {
    const startedAt = now(); let source, definition, transfer;
    try {
      signal?.throwIfAborted();
      if (item.definition !== undefined) {
        definition = item.definition;
        source = { ...item.provenance, kind: 'supplied-definition', permissionEvidence: 'content-possession-only',
          nativeSourceView: item.provenance?.nativeSourceView ?? definition.nativeSourceView ?? null,
          observedAt: item.provenance?.observedAt ?? null, captureId: item.provenance?.captureId ?? null };
      } else if (item.captureId !== undefined) {
        required(typeof item.captureId === 'string' && item.captureId, 'Exact captureId required');
        const result = await downloadDefinition(ferry, efx, item, chunkBytes, signal);
        if (!result.ok) throw result.error;
        definition = result.value.definition; transfer = result.value.transfer;
        source = { kind: 'verified-capture-view', captureId: item.captureId, nativeSourceView: result.value.nativeSourceView,
          observedAt: item.provenance?.observedAt ?? null, readAt: now(), contentSha256: result.value.contentSha256,
          permissionEvidence: 'authenticated-retained-content-read', transfer };
      } else {
        const result = await efx.definition(item.libraryId, signal);
        if (!result.ok) throw result.error;
        definition = result.value;
        source = { kind: 'live-definition', nativeSourceView: definition.nativeSourceView ?? null,
          observedAt: now(), permissionEvidence: 'authenticated-definition-read', captureId: null };
      }
      exactNumbers(definition);
      const library = rows(definition, 'EfxLibrary');
      required(Array.isArray(library) && library.length === 1 && nativeField(library[0], 'LibraryID') === item.libraryId,
        'Definition does not contain the exact selected library');
      for (const table of ['EfxFunction', 'EfxFunctionSignature']) required(Array.isArray(nativeField(definition, table)), `Definition lacks ${table}`);
      const functions = rows(definition, 'EfxFunction');
      required(functions.every(fn => nativeField(fn, 'LibraryID') === item.libraryId && typeof nativeField(fn, 'FunctionID') === 'string' && nativeField(fn, 'FunctionID')) &&
        new Set(functions.map(fn => nativeField(fn, 'FunctionID'))).size === functions.length, 'Invalid Function inventory identity');
      required(rows(definition, 'EfxFunctionSignature').every(row => nativeField(row, 'LibraryID') === item.libraryId &&
        functions.some(fn => nativeField(fn, 'FunctionID') === nativeField(row, 'FunctionID'))), 'Signature refers to a different or absent Function identity');
      const missing = (item.functionIds ?? []).filter(id => !functions.some(fn => nativeField(fn, 'FunctionID') === id));
      source = { ...source, context, sourceDigest: definition.sourceDigest ?? transfer?.file?.revision ?? null,
        suppliedCompleteness: item.provenance?.complete ?? null };
      report.items.push({ libraryId: item.libraryId, functionIds: item.functionIds ?? functions.map(fn => nativeField(fn, 'FunctionID')),
        definition: structuredClone(definition), provenance: source });
      const partial = missing.length > 0 || item.provenance?.complete === false;
      report.outcomes.push({ libraryId: item.libraryId, status: partial ? 'partial' : 'completed',
        missingFunctionIds: missing, startedAt, completedAt: now(), provenance: source });
      if (partial) report.complete = false;
    } catch (error) {
      report.complete = false;
      report.outcomes.push({ libraryId: item.libraryId, status: signal?.aborted ? 'cancelled' : statusFor(error),
        startedAt, completedAt: now(), error: errorRecord(error), ...(transfer ? { transfer } : {}) });
    }
    emit(onProgress, { completed: report.outcomes.length, total: selection.length, outcome: report.outcomes.at(-1) });
  }
  report.completedAt = now();
  return report;
}

function selectedFunctions(item) {
  return rows(item.definition, 'EfxFunction').filter(fn => item.functionIds.includes(nativeField(fn, 'FunctionID')));
}
function signature(item, fn) {
  const id = nativeField(fn, 'FunctionID');
  return rows(item.definition, 'EfxFunctionSignature').filter(row => nativeField(row, 'LibraryID') === item.libraryId && nativeField(row, 'FunctionID') === id);
}
const aliases = new Map(Object.entries({ 'System.Boolean': 'bool', 'System.Byte': 'byte', 'System.SByte': 'sbyte',
  'System.Int16': 'short', 'System.UInt16': 'ushort', 'System.Int32': 'int', 'System.UInt32': 'uint', 'System.Int64': 'long',
  'System.UInt64': 'ulong', 'System.Single': 'float', 'System.Double': 'double', 'System.Decimal': 'decimal',
  'System.Char': 'char', 'System.String': 'string', 'System.Object': 'object', 'System.DateTime': 'global::System.DateTime',
  'System.Guid': 'global::System.Guid', 'System.TimeSpan': 'global::System.TimeSpan', 'System.Data.DataSet': 'global::System.Data.DataSet' }));

function describeEfxType(row) {
  const nativeType = nativeField(row, 'DataType'), nativeTypeInfo = nativeField(row, 'DataTypeInfo') ?? null;
  function resolve(type) {
    if (aliases.has(type)) return aliases.get(type);
    if (typeof type !== 'string') return null;
    if (type.endsWith('[]')) { const inner = resolve(type.slice(0, -2)); return inner && `${inner}[]`; }
    const nullable = /^System\.Nullable(?:<(.+)>|`1\[(.+)\])$/.exec(type);
    if (nullable) {
      const inner = nullable[1] ?? nullable[2];
      return aliases.has(inner) && !['System.String', 'System.Object', 'System.Data.DataSet'].includes(inner) ? `${aliases.get(inner)}?` : null;
    }
    // Exact qualified CLR names are usable for declared complex types. Generic/assembly-qualified DTO strings need interpretation.
    return /^(?:[A-Za-z_][A-Za-z_0-9]*\.)+[A-Za-z_][A-Za-z_0-9]*$/.test(type) ? `global::${type.split('.').map(part => '@' + part).join('.')}` : null;
  }
  const csharp = resolve(nativeType);
  return { nativeType: nativeType ?? null, nativeTypeInfo, csharp,
    resolved: !!csharp && !nativeTypeInfo, reason: !csharp ? 'Unresolved native type syntax' : nativeTypeInfo ? 'Extended type metadata requires explicit interpretation' : null };
}

function artifact(text, format, mediaType, content, extra = {}) {
  const bytes = new TextEncoder().encode(text);
  return { format, formatVersion: 1, mediaType, text, bytes, byteLength: bytes.length, sha256: sha256(bytes), generatedAt: now(),
    provenance: content.items.map(item => ({ libraryId: item.libraryId, ...item.provenance })),
    coverage: { complete: content.complete, selection: content.selection, outcomes: content.outcomes }, ...extra };
}
const csharpString = text => '"' + Array.from(text).map(char => {
  const n = char.codePointAt(0);
  return char === '"' ? '\\"' : char === '\\' ? '\\\\' : n < 32 || n > 126 ? n > 65535 ? `\\U${n.toString(16).padStart(8, '0')}` : `\\u${n.toString(16).padStart(4, '0')}` : char;
}).join('') + '"';

const identifier = text => typeof text === 'string' && /^[A-Za-z_][A-Za-z0-9_]*$/.test(text);
const keywords = new Set(('abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while').split(' '));
const member = name => keywords.has(name) ? '@' + name : name;

function generateCallTemplates(content) {
  const templates = [];
  for (const item of content.items) for (const fn of selectedFunctions(item)) {
    const id = identity(fn), parameters = signature(item, fn).map(row => ({
      parameterId: nativeField(row, 'ParameterID'), name: nativeField(row, 'ArgumentName'), response: nativeField(row, 'Response'),
      order: nativeField(row, 'Order'), type: describeEfxType(row), description: nativeField(row, 'Description') ?? null,
      optional: nativeField(row, 'Optional') ?? null, defaultValue: nativeField(row, 'DefaultValue') ?? null }));
    const issues = parameters.filter(p => !p.type.resolved).map(p => ({ parameterId: p.parameterId, reason: p.type.reason, type: p.type }));
    const exactInteger = value => Number.isSafeInteger(value) || typeof value === 'string' && /^-?(0|[1-9][0-9]*)$/.test(value) && Number.isSafeInteger(Number(value));
    for (const response of [false, true]) {
      const group = parameters.filter(p => p.response === response);
      if (group.some(p => !exactInteger(p.order)) || new Set(group.map(p => Number(p.order))).size !== group.length)
        issues.push({ reason: 'Missing or duplicate parameter order', response });
      if (group.some(p => !exactInteger(p.parameterId) || typeof p.name !== 'string' || !p.name) || new Set(group.map(p => Number(p.parameterId))).size !== group.length)
        issues.push({ reason: 'Missing or duplicate parameter identity', response });
    }
    if (parameters.some(p => typeof p.response !== 'boolean')) issues.push({ reason: 'Unknown parameter direction' });
    const inputs = parameters.filter(p => p.response === false).sort((a,b) => Number(a.order)-Number(b.order));
    const outputs = parameters.filter(p => p.response === true).sort((a,b) => Number(a.order)-Number(b.order));
    const notice = ['// Generation never invokes the target. Readable metadata does not establish execution access.',
      ...(inputs.length ? ['// Input placeholders must be replaced.'] : [])];
    const placeholders = inputs.length ? ['T RequiredInput<T>(string name) => throw new global::System.NotImplementedException("Supply input " + name);',
      ...inputs.map((p,i) => `${p.type.csharp} input${i} = RequiredInput<${p.type.csharp}>(${csharpString(p.name)});`)] : [];
    const args = inputs.map((_,i) => `input${i}`).join(', ');
    const unresolved = '// No call emitted: unresolved signature. Inspect the accompanying issues and native type metadata.';
    // The Epicor typed accessor (12.2): no outputs -> void, one output -> the value.
    // Several outputs -> a ValueTuple in output Order named by the outputs.
    const nativeReason = issues.length ? 'Unresolved signature' : !identifier(id.libraryId) || !identifier(id.functionId)
      ? 'The library or Function ID is not a C# identifier, so there is no typed accessor; use CallLib' : null;
    const native = issues.length ? ['// Native call.', unresolved] : nativeReason ? ['// No native call emitted: ' + nativeReason + '.'] : [`// Native call: add a library reference to ${id.libraryId} in the calling library.`];
    if (!nativeReason) {
      const call = `this.EfxLib.${member(id.libraryId)}.${member(id.functionId)}(${args})`;
      native.push(`// From inside ${id.libraryId}, call this.ThisLib.${member(id.functionId)}(...) instead; it needs no reference.`, ...notice, ...placeholders);
      if (!outputs.length) native.push(call + ';');
      else if (outputs.length === 1) native.push(`${outputs[0].type.csharp} output0 = ${call}; // Output name: ${csharpString(outputs[0].name)}`);
      else native.push(`var outputs = ${call};`, ...outputs.map((p,i) =>
        `${p.type.csharp} output${i} = outputs.${identifier(p.name) ? member(p.name) : `Item${i+1}`}; // Output name: ${csharpString(p.name)}`));
    }
    const callLib = ['// CallLib call: add a library reference to CallLib.', ...notice];
    if (issues.length) callLib.push(unresolved);
    else callLib.push(...placeholders,
      `var (success, outputs, details) = EfxLib.CallLib.Call(${csharpString(id.libraryId)}, ${csharpString(id.functionId)}, ${inputs.length ? 'new object[] { '+args+' }' : 'global::System.Array.Empty<object>()'}, "Throw");`,
      ...outputs.map((p,i) => `${p.type.csharp} output${i} = (${p.type.csharp})outputs[${i}]; // Output name: ${csharpString(p.name)}`));
    // Each form is a block so both can sit in one method body; forms also carry each one alone for a separate copy choice.
    const block = (title, lines) => [title, '{', ...lines.map(line => '    ' + line), '}'];
    const combined = [...block('// 1. Native call (preferred)', native), '', ...block('// 2. CallLib call', callLib)];
    const scope = { ...content, items: [item] }, mediaType = 'text/plain; charset=utf-8';
    templates.push({ ...id, parameters, issues, complete: issues.length === 0,
      forms: [{ form: 'native', label: 'Native call', available: !nativeReason, reason: nativeReason, ...artifact(native.join('\n')+'\n', 'efx-call-csharp-native', mediaType, scope) },
        { form: 'callLib', label: 'CallLib call', available: !issues.length, reason: issues.length ? 'Unresolved signature' : null, ...artifact(callLib.join('\n')+'\n', 'efx-call-csharp-calllib', mediaType, scope) }],
      ...artifact(combined.join('\n')+'\n', 'efx-call-csharp', mediaType, scope, { formatVersion: 2 }) });
  }
  return { templates, complete: content.complete && templates.every(t => t.complete), coverage: content.outcomes };
}

function generateReferenceMarkdown(content) {
  const lines = ['# Selected Efx reference', '', 'Derived documentation. Browse visibility does not prove callability.', '',
    `Coverage complete: ${content.complete}. Source observations and generation time are separate facts.`, '',
    '## Selection and outcomes', '', '| Library | Outcome |', '|---|---|'];
  for (const outcome of content.outcomes) lines.push(`| ${md(outcome.libraryId)} | ${md(outcome.status)} |`);
  for (const item of content.items) {
    const library = rows(item.definition, 'EfxLibrary')[0];
    lines.push('', `## ${md(item.libraryId)}`, '', md(nativeField(library, 'Description')), '',
      `Source: ${md(item.provenance.nativeSourceView)}. Kind: ${md(item.provenance.kind)}. Capture: ${md(item.provenance.captureId)}.`,
      `Observed: ${md(item.provenance.observedAt)}. Digest: ${md(item.provenance.sourceDigest)}. Supplied completeness: ${md(item.provenance.suppliedCompleteness)}.`, '',
      '### Native library metadata', '', '| Field | Value |', '|---|---|');
    for (const [field, value] of Object.entries(library)) lines.push(`| ${md(field)} | ${md(typeof value === 'object' && value !== null ? json(value) : value)} |`);
    for (const fn of selectedFunctions(item)) {
      lines.push('', `### Function ${md(nativeField(fn, 'FunctionID'))}`, '', md(nativeField(fn, 'Description')), '',
        `Native kind: ${md(nativeField(fn, 'Kind'))}. Disabled: ${md(nativeField(fn, 'Disabled'))}.`, '',
        '| Direction | Order | Parameter ID | Name | Native type | Extended type | Description |', '|---|---|---|---|---|---|---|');
      for (const p of signature(item, fn).sort((a, b) => Number(nativeField(a, 'Response')) - Number(nativeField(b, 'Response')) || Number(nativeField(a, 'Order')) - Number(nativeField(b, 'Order')))) {
        const type = describeEfxType(p), response = nativeField(p, 'Response');
        lines.push(`| ${typeof response === 'boolean' ? response ? 'output' : 'input' : 'unknown'} | ${md(nativeField(p, 'Order'))} | ${md(nativeField(p, 'ParameterID'))} | ${md(nativeField(p, 'ArgumentName'))} | ${md(type.nativeType)} | ${md(type.nativeTypeInfo)} | ${md(nativeField(p, 'Description'))} |`);
      }
    }
    lines.push('', '### Declared references', '');
    for (const kind of ['Assembly', 'Service', 'Table', 'Library']) {
      lines.push(`- ${kind}: ${nativeField(item.definition, `EfxRef${kind}`) === undefined ? 'unknown' : md(json(rows(item.definition, `EfxRef${kind}`)))}`);
    }
  }
  return artifact(lines.join('\n') + '\n', 'efx-reference-markdown', 'text/markdown; charset=utf-8', content);
}

// XML byte inputs must be decoded before searching. Matching is against decoded XML text, not rendered XML.
function decodeXml(bytes) {
  required(bytes instanceof Uint8Array, 'XML bytes required');
  let encoding = bytes[0] === 0xff && bytes[1] === 0xfe ? 'utf-16le' : bytes[0] === 0xfe && bytes[1] === 0xff ? 'utf-16be' :
    bytes[0] === 0 && bytes[1] === 0x3c ? 'utf-16be' : bytes[0] === 0x3c && bytes[1] === 0 ? 'utf-16le' : 'utf-8';
  // The declaration is ASCII-compatible for other XML encodings. Do not decode its payload as UTF-8 first.
  const prefix = new TextDecoder(encoding, { fatal: false }).decode(bytes);
  const declared = /^﻿?<\?xml\s[^?]*encoding\s*=\s*["']([^"']+)["']/i.exec('﻿' + prefix)?.[1]?.toLowerCase();
  if (declared === 'utf-16') required(encoding.startsWith('utf-16'), 'XML UTF-16 declaration disagrees with its byte encoding');
  if (encoding.startsWith('utf-16') && declared && declared !== 'utf-16') required(declared === encoding, 'XML declaration disagrees with UTF-16 byte order');
  if (declared && !/^utf-16$/i.test(declared)) encoding = declared;
  return new TextDecoder(encoding, { fatal: true }).decode(bytes);
}

function contentDocuments(item, fields) {
  const docs = [], outcomes = [];
  const add = (id, representation, field, text) => {
    if (text !== undefined && text !== null) docs.push({ ...id, representation, field, text: String(text), provenance: item.provenance });
  };
  const lib = rows(item.definition, 'EfxLibrary')[0], lid = { libraryId: item.libraryId };
  if (fields.includes('names')) add(lid, 'metadata', 'LibraryID', item.libraryId);
  if (fields.includes('descriptions')) add(lid, 'metadata', 'Description', nativeField(lib, 'Description'));
  for (const fn of selectedFunctions(item)) {
    const id = identity(fn);
    if (fields.includes('names')) add(id, 'metadata', 'FunctionID', id.functionId);
    if (fields.includes('descriptions')) add(id, 'metadata', 'Description', nativeField(fn, 'Description'));
    if (fields.includes('signatures')) for (const row of signature(item, fn)) {
      for (const field of ['ArgumentName', 'Description', 'DataType', 'DataTypeInfo']) add({ ...id, parameterId: nativeField(row, 'ParameterID'), response: nativeField(row, 'Response') }, 'signature', field, nativeField(row, field));
    }
    const kind = Number(nativeField(fn, 'Kind'));
    if (kind === 2 && (fields.includes('source') || fields.includes('usings'))) {
      try {
        const body = nativeField(fn, 'Body');
        const parsed = typeof body === 'string' ? JSON.parse(body) : body;
        for (const [category, field] of [['source', 'Code'], ['usings', 'Usings']]) if (fields.includes(category)) {
          required(typeof parsed?.[field] === 'string', `Native body lacks ${field}`);
          add(id, `${category}.cs`, field, parsed[field]);
        }
      } catch (error) { outcomes.push({ ...id, representation: 'code-body', status: 'failed', error: errorRecord(error) }); }
    } else if (kind !== 2 && fields.includes('workflow')) {
      const body = nativeField(fn, 'Body');
      if (typeof body === 'string' && /^\s*</.test(body)) add(id, 'workflow.native.xml', 'Body', body);
      else if (body instanceof Uint8Array) {
        try { add(id, 'workflow.native.xml', 'Body', decodeXml(body)); }
        catch (error) { outcomes.push({ ...id, representation: 'workflow.native.xml', status: 'unsupported', error: errorRecord(error) }); }
      }
      else outcomes.push({ ...id, representation: 'workflow', status: 'unsupported', reason: 'No recognized native XML body' });
    }
  }
  return { docs, outcomes };
}

async function searchEfxContent(content, { query, caseSensitive, fields = ['names', 'descriptions', 'signatures', 'source', 'usings', 'workflow'], signal, onResult, onProgress } = {}) {
  required(typeof query === 'string' && query.length > 0 && typeof caseSensitive === 'boolean', 'Literal query and explicit caseSensitive are required');
  required(Array.isArray(fields) && new Set(fields).size === fields.length && fields.every(f => ['names', 'descriptions', 'signatures', 'source', 'usings', 'workflow'].includes(f)), 'Unknown or duplicate search field');
  const report = { schema: 'efx-search/1', selection: content.selection, context: content.context, query,
    options: { caseSensitive, fields, matching: 'literal; ECMAScript Unicode simple case folding when insensitive' },
    startedAt: now(), matches: [], outcomes: [...content.outcomes], complete: content.complete };
  // Escaped literal regex preserves original offsets even where lowercasing would change string length.
  const pattern = new RegExp(query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), caseSensitive ? 'gu' : 'giu');
  for (const item of content.items) {
    const { docs, outcomes } = contentDocuments(item, fields);
    report.outcomes.push(...outcomes);
    if (outcomes.length) report.complete = false;
    for (const doc of docs) {
      if (signal?.aborted) {
        report.complete = false;
        report.outcomes.push({ ...identityForDoc(doc), representation: doc.representation, field: doc.field, status: 'cancelled' });
        continue;
      }
      pattern.lastIndex = 0;
      let match;
      while ((match = pattern.exec(doc.text))) {
        const offset = match.index, before = doc.text.slice(0, offset), matchEnd = offset + match[0].length;
        const lineStart = Math.max(before.lastIndexOf('\n'), before.lastIndexOf('\r')) + 1;
        const end = doc.text.slice(matchEnd).search(/[\r\n]/), lineEnd = end < 0 ? doc.text.length : matchEnd + end;
        const result = { ...identityForDoc(doc), representation: doc.representation, field: doc.field, ...position(doc.text, offset), length: match[0].length,
          excerpt: doc.text.slice(lineStart, lineEnd), provenance: doc.provenance };
        report.matches.push(result);
        emit(onResult, result);
        if (signal?.aborted) break;
      }
      const cancelled = !!signal?.aborted;
      if (cancelled) report.complete = false;
      report.outcomes.push({ ...identityForDoc(doc), representation: doc.representation, field: doc.field, status: cancelled ? 'cancelled' : 'completed', provenance: doc.provenance });
      emit(onProgress, { documentsCompleted: report.outcomes.filter(o => o.field && o.status === 'completed').length, matches: report.matches.length, outcome: report.outcomes.at(-1) });
      // Yield to the caller/event loop between representations so an AbortSignal can be observed.
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  report.completedAt = now();
  return report;
}
function identityForDoc(doc) {
  return { libraryId: doc.libraryId, ...(doc.functionId === undefined ? {} : { functionId: doc.functionId }),
    ...(doc.parameterId === undefined ? {} : { parameterId: doc.parameterId, response: doc.response }) };
}

// A small lexical recognizer, deliberately not a C# parser or semantic call graph.
// Unsupported string syntax marks the representation unsupported instead of scanning inside it.
function sourceTokens(text) {
  const tokens = [];
  let offset = 0;
  while (offset < text.length) {
    const rest = text.slice(offset), start = offset;
    let match;
    if ((match = /^\s+/.exec(rest))) { offset += match[0].length; continue; }
    if (rest[0] === '#') throw Object.assign(new Error('Preprocessor directives require compilation context'), { code: 'UNSUPPORTED_REPRESENTATION' });
    if (rest.startsWith('//')) { const end = rest.search(/[\r\n]/); offset += end < 0 ? rest.length : end; continue; }
    if (rest.startsWith('/*')) { const end = rest.indexOf('*/', 2); required(end >= 0, 'Unterminated source comment'); offset += end + 2; continue; }
    if (/^(?:\$+@?"|@\$"|""")/.test(rest)) throw Object.assign(new Error('Interpolated/raw strings require a wider C# parser'), { code: 'UNSUPPORTED_REPRESENTATION' });
    if (rest.startsWith('@"')) {
      offset += 2;
      let value = '', closed = false;
      while (offset < text.length) {
        if (text[offset] === '"') {
          if (text[offset + 1] === '"') { value += '"'; offset += 2; continue; }
          offset++;
          closed = true;
          break;
        }
        value += text[offset++];
      }
      required(closed, 'Unterminated verbatim string');
      tokens.push({ kind: 'string', value, offset: start });
      continue;
    }
    if (rest[0] === '"' || rest[0] === "'") {
      const quote = rest[0];
      offset++;
      let value = '', closed = false;
      while (offset < text.length) {
        let char = text[offset++];
        if (char === quote) { closed = true; break; }
        if (char === '\\') {
          char = text[offset++];
          const simple = { '0': '\0', a: '\x07', b: '\b', f: '\f', n: '\n', r: '\r', t: '\t', v: '\x0b', "'": "'", '"': '"', '\\': '\\' };
          if (own(simple, char)) char = simple[char];
          else if (['u', 'U', 'x'].includes(char)) {
            const count = char === 'u' ? 4 : char === 'U' ? 8 : null;
            const digits = count ? text.slice(offset, offset + count) : /^[0-9a-fA-F]{1,4}/.exec(text.slice(offset))?.[0];
            required(digits && /^[0-9a-fA-F]+$/.test(digits) && (!count || digits.length === count), 'Invalid C# string escape');
            offset += digits.length;
            char = String.fromCodePoint(parseInt(digits, 16));
          } else throw new TypeError('Unsupported C# string escape');
        }
        value += char;
      }
      required(closed, 'Unterminated source string');
      tokens.push({ kind: quote === '"' ? 'string' : 'character', value, offset: start });
      continue;
    }
    if ((match = /^@?[A-Za-z_][A-Za-z_0-9]*/.exec(rest))) { tokens.push({ kind: 'identifier', value: match[0].replace(/^@/, ''), offset }); offset += match[0].length; continue; }
    tokens.push({ kind: 'punctuation', value: text[offset], offset });
    offset++;
  }
  return tokens;
}

async function analyzeEfxRelationships(content, { signal, onResult, onProgress } = {}) {
  const report = { schema: 'efx-relationships/1', selection: content.selection, context: content.context, startedAt: now(), complete: content.complete,
    relationships: [], outcomes: [...content.outcomes], limitations: ['Lexical observations are not semantic bindings or proof of execution.',
      'External callers, REST clients, schedules, dynamic calls and unselected content are outside this observation.'] };
  const add = row => { report.relationships.push(row); emit(onResult, row); };
  for (const item of content.items) {
    if (signal?.aborted) { report.complete = false; report.outcomes.push({ libraryId: item.libraryId, status: 'cancelled' }); continue; }
    const references = nativeField(item.definition, 'EfxRefLibrary');
    if (references === undefined) {
      report.complete = false;
      report.outcomes.push({ libraryId: item.libraryId, representation: 'references/libraries.json', status: 'unsupported' });
    }
    else for (const ref of references) {
      const target = nativeField(ref, 'LibraryRef') ?? nativeField(ref, 'ReferenceID') ?? null;
      add({ kind: 'declared-library-dependency', from: { libraryId: item.libraryId }, to: { libraryId: target },
        nativeReference: structuredClone(ref), method: 'native-declared-reference', provenance: item.provenance });
      if (!target) {
        report.complete = false;
        report.outcomes.push({ libraryId: item.libraryId, representation: 'references/libraries.json', status: 'unsupported', reason: 'Declared reference has no recognized target identity' });
      }
    }
    const { docs, outcomes } = contentDocuments(item, ['source', 'workflow']);
    report.outcomes.push(...outcomes);
    if (outcomes.length) report.complete = false;
    for (const doc of docs) {
      const id = identityForDoc(doc);
      if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...id, representation: doc.representation, status: 'cancelled' }); continue; }
      if (doc.representation !== 'source.cs') {
        report.complete = false;
        report.outcomes.push({ ...id, representation: doc.representation, status: 'unsupported', reason: 'Workflow invocation-node semantics are not qualified by this lexical helper' });
        continue;
      }
      try {
        const tokens = sourceTokens(doc.text);
        for (let i = 0; i < tokens.length; i++) {
          const call = efxLibCall(tokens, i);
          if (!call) continue;
          add({ kind: call.kind, from: id, to: call.to, reason: call.reason, method: 'csharp-lexical-efxlib/1', representation: doc.representation,
            ...position(doc.text, call.offset), provenance: doc.provenance });
          if (signal?.aborted) break;
        }
        const cancelled = !!signal?.aborted;
        if (cancelled) report.complete = false;
        report.outcomes.push({ ...id, representation: doc.representation, status: cancelled ? 'cancelled' : 'completed', method: 'csharp-lexical-efxlib/1', provenance: doc.provenance });
      } catch (error) {
        report.complete = false;
        report.outcomes.push({ ...id, representation: doc.representation, status: statusFor(error), error: errorRecord(error) });
      }
      emit(onProgress, { relationships: report.relationships.length, outcome: report.outcomes.at(-1) });
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  report.completedAt = now();
  return report;
}

Object.assign(exports,{nativeField,acquireEfxContent,describeEfxType,generateCallTemplates,generateReferenceMarkdown,decodeXml,searchEfxContent,sourceTokens,analyzeEfxRelationships});
},
"src/content-common.mjs":(load,exports)=>{
// Helpers shared by the Efx and BPM content tools (efx-content.mjs, bpm-content.mjs).

const own = (value, key) => Object.prototype.hasOwnProperty.call(value ?? {}, key);
const lower = name => name[0].toLowerCase() + name.slice(1);
// Native field names may arrive PascalCase or camelCase; read either spelling.
const nativeField = (value, name) => own(value, name) ? value[name] : value?.[lower(name)];
const rows = (definition, table) => nativeField(definition, table) ?? [];
const required = (ok, message) => { if (!ok) throw new TypeError(message); };
const now = () => new Date().toISOString();
const emit = (callback, value) => { if (callback) callback(structuredClone(value)); };
const errorRecord = error => ({ code: error.code ?? 'CONTENT_ERROR', message: error.message ?? String(error), ...error });

function position(text, offset) {
  const lines = text.slice(0, offset).split(/\r\n|\r|\n/);
  return { offset, line: lines.length, column: lines.at(-1).length + 1, coordinateUnits: 'UTF-16 code units; offset zero-based; line/column one-based' };
}

// Escapes a value for one Markdown table cell.
const markdownCell = value => String(value ?? 'unknown').replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;')
  .replaceAll('|', '&#124;').replace(/[\r\n]/g, '<br>').replace(/([\\`*_\[\]])/g, '\\$1');

// Recognizes `EfxLib.<library>.<function>(` at token i, also as `this.EfxLib...`.
// Returns null when the tokens there are not such a call. CallLib.Call/Packed/Rest/RestNamed
// resolve their target only from two standalone string literals; CallLib.Get stays unresolved.
function efxLibCall(tokens, i) {
  const group = tokens.slice(i, i + 6);
  if (group.length < 6 || group[0].kind !== 'identifier' || group[0].value !== 'EfxLib' || group[1].value !== '.' || group[2].kind !== 'identifier' ||
    group[3].value !== '.' || group[4].kind !== 'identifier' || group[5].value !== '(') return null;
  if (tokens[i - 1]?.value === '.' && !(tokens[i - 2]?.value === 'this' && tokens[i - 2]?.kind === 'identifier')) return null;
  const library = group[2].value, fn = group[4].value;
  let to = { libraryId: library, functionId: fn }, kind = 'inferred-source-call', reason;
  if (library === 'CallLib' && fn === 'Get') {
    to = null; kind = 'unresolved-source-call'; reason = 'Acquired Call delegates can invoke targets not resolved by this lexical helper';
  }
  if (library === 'CallLib' && ['Call', 'Packed', 'Rest', 'RestNamed'].includes(fn)) {
    const a = tokens[i + 6], comma = tokens[i + 7], b = tokens[i + 8], after = tokens[i + 9];
    if (a?.kind === 'string' && comma?.value === ',' && b?.kind === 'string' && [',', ')'].includes(after?.value)) to = { libraryId: a.value, functionId: b.value };
    else { to = null; kind = 'unresolved-source-call'; reason = 'Target arguments are not two standalone string literals'; }
  }
  return { kind, to, reason, offset: group[0].offset };
}

Object.assign(exports,{own,nativeField,rows,required,now,emit,errorRecord,position,markdownCell,efxLibCall});
},
"src/client-types.mjs":(load,exports)=>{
const {sha256} = load("src/sha256.mjs");
function checkClientTypes({ runtimeDescriptor, typesDescriptor, declarations }) {
  const expected = runtimeDescriptor?.declarations;
  if (runtimeDescriptor?.contract !== 'ferry/browser-client/1' || expected?.contract !== 'ferry/browser-types/1' ||
    typesDescriptor?.contract !== expected.contract || typeof declarations !== 'string') throw new TypeError('Installed client declarations are unavailable or have an unsupported contract');
  const bytes = new TextEncoder().encode(declarations);
  if (expected.sourceSha256 !== runtimeDescriptor.sha256 || typesDescriptor.sourceSha256 !== runtimeDescriptor.sha256 ||
    expected.sha256 !== typesDescriptor.sha256 || expected.bytes !== typesDescriptor.bytes ||
    expected.entryPoint !== typesDescriptor.entryPoint || expected.bytes !== bytes.length || sha256(bytes) !== expected.sha256)
    throw new TypeError('Installed runtime and declarations do not belong to the same build');
  return { declarations, descriptor: structuredClone(typesDescriptor) };
}

Object.assign(exports,{checkClientTypes});
},
"src/bpm.mjs":(load,exports)=>{
// Bpm owns native BPM semantics; this facade supplies typed scalar records, recovery IDs and conveniences.
const {changeRows,typedValue,stageOwnedInput} = load("src/efx.mjs");
const {createNativeReports} = load("src/native-content.mjs");
const {acquireBpmContent,searchBpmContent,generateBpmReferenceMarkdown,analyzeBpmRelationships} = load("src/bpm-content.mjs");
const provider = 'FerryBpm/FerryPlugin_Bpm';
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const sources = ['BO', 'DB', 'DQ'];
const requireSource = source => { if (!sources.includes(source)) throw new TypeError('Bpm source must be BO, DB or DQ'); return source; };
const workflowText = workflow => typeof workflow === 'string' ? workflow : JSON.stringify(workflow);
const same = (a, b) => typeof a === 'string' && typeof b === 'string' && a.toLowerCase() === b.toLowerCase();

// Directive types: method/BAQ 1 pre, 2 base, 3 post. Data types: 0 in-transaction, 1 standard.
const directiveTypes = Object.freeze({
  BO: Object.freeze({ pre: 1, base: 2, post: 3 }),
  DQ: Object.freeze({ pre: 1, base: 2, post: 3 }),
  DB: Object.freeze({ inTransaction: 0, standard: 1 })
});
function directiveTypeName(source, type) {
  const names = Object.entries(directiveTypes[requireSource(source)] ?? {});
  return names.find(([, value]) => value === Number(type))?.[0] ?? null;
}

// Where Epicor stores a compiled directive in Ice.CustomizationStore. Epicor does not document this naming.
// Treat the result as a hint and list the folder to confirm the assembly. Disabled directives have no stored assembly.
function compiledLocation(source, methodCode) {
  requireSource(source);
  if (typeof methodCode !== 'string' || !methodCode) throw new TypeError('Exact methodCode required');
  const dot = methodCode.lastIndexOf('.'), method = methodCode.slice(dot + 1), head = methodCode.slice(0, dot);
  const first = head.indexOf('.'), system = head.slice(0, first), rest = head.slice(first + 1);
  const observation = 'This naming pattern requires target verification. List the folder to select a version and payload.';
  if (source === 'BO') return { plugin: 'FerryCustomizationStore/FerryPlugin_CustomizationStore', folder: 'BO', assembly: `${system}.Bpm.${rest}.${method}`, observation };
  if (source === 'DB') return { plugin: 'FerryCustomizationStore/FerryPlugin_CustomizationStore', folder: 'DT', assembly: `${system}.${rest}.Bpm.Triggers`, observation };
  const slash = rest.indexOf('/');
  if (slash < 0) throw new TypeError('A BAQ method code is Ice.<company>/<queryId>.<method>');
  return { plugin: 'FerryCustomizationStore/FerryPlugin_CustomizationStore', folder: 'Ubaq',
    assembly: `Ice.Ubaq.${(rest.slice(0, slash) + '.' + rest.slice(slash + 1)).replaceAll('_', '.')}.${method}`, observation };
}

function createBpm({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal, bytes) => {
    args = structuredClone(args);
    if (bytes instanceof Uint8Array) bytes = bytes.slice();
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Bpm is not callable in this native context.', retryable: false, uncertain: false } };
      if ((operation.startsWith('content.') || operation.startsWith('copy.')) && !found.value.plugins[address].operations?.includes(operation))
        return { ok: false, error: { code: 'CAPABILITY_UNAVAILABLE', message: `The installed Bpm provider does not advertise ${operation}. Select an explicit consumer fallback.`, retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal, bytes);
    if (!result.ok) return { ...result, error: { ...result.error,
      ...(args.operationId ? { operationId: args.operationId } : {}), ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const changes = (operation, { edits = [], ...args }, signal) => call(operation, { ...args, ...changeRows(edits) }, signal);
  const draft = (operation, { edits = [], ...args }, signal) => {
    if (typeof args.draftRevision !== 'string' || !args.draftRevision) throw new TypeError('Caller draftRevision is required');
    return call(operation, { ...args, ...changeRows(edits) }, signal);
  };
  // Finds a directive row in a caller-read method definition (the SDK decodes native rows with camelCase names).
  const directiveRow = (baseDefinition, directiveId) => {
    if (!record(baseDefinition) || typeof baseDefinition.sourceDigest !== 'string') throw new TypeError('The complete caller-read method definition is required');
    const row = (baseDefinition.bpDirective ?? []).find(value => same(value.directiveID, directiveId));
    if (!row) throw new TypeError('Selected directive is absent from the base definition');
    return row;
  };
  const methodOf = baseDefinition => {
    const row = baseDefinition.bpMethod?.[0];
    if (!row) throw new TypeError('The base definition has no method row');
    return { source: row.source, methodCode: row.bpMethodCode };
  };
  const reports = createNativeReports(call);
  let api;
  return api = Object.freeze({
    address, raw: call, directiveTypes, directiveTypeName, compiledLocation,
    reports,
    searchNative: args => reports.run('search', args),
    relationshipsNative: args => reports.run('relationships', { mode: 'lexical', ...args }),
    describe: signal => call('schema.describe', {}, signal),
    copyPreview: (args, signal) => call('copy.preview', args, signal),
    copyApply: ({ preview, operationId }, signal) => call('copy.apply', { ...preview.facts, planDigest: preview.planDigest, operationId }, signal),
    // directiveCounts adds DirectiveCount/EnabledDirectiveCount per method (one extra native call per page),
    // so callers can leave out empty hooks.
    methods: ({ source, systemCode, businessObject, pageSize, cursor, directiveCounts } = {}, signal) =>
      call('methods.list', { source: requireSource(source), pageSize, ...(systemCode === undefined ? {} : { systemCode }), ...(businessObject === undefined ? {} : { businessObject }), ...(cursor === undefined ? {} : { cursor }), ...(directiveCounts ? { directiveCounts: true } : {}) }, signal),
    methodsAll: async (args, signal) => {
      if (!Number.isSafeInteger(args?.pageSize) || args.pageSize < 1) throw new TypeError('methodsAll pages with an explicit positive pageSize');
      const items = [], cursors = new Set(); let cursor, digest;
      do {
        const page = await api.methods({ ...args, ...(cursor === undefined ? {} : { cursor }) }, signal); if (!page.ok) return page;
        if (digest !== undefined && page.value.selectionDigest !== digest) return { ok: false, error: { code: 'CONFLICT', message: 'The native selection changed while paging', uncertain: false, retryable: false } };
        digest = page.value.selectionDigest; items.push(...page.value.items); cursor = page.value.nextCursor ?? undefined;
        if (cursor && cursors.has(cursor)) return { ok: false, error: { code: 'INTEGRITY', message: 'Native method paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      return { ok: true, value: { items, selectionDigest: digest, complete: true, consistency: 'separate native pages; methods can move between pages when they change' } };
    },
    readObject: ({ source, businessObject }, signal) => call('methods.read', { source: requireSource(source), businessObject }, signal),
    method: (source, methodCode, signal) => call('method.get', { source: requireSource(source), methodCode }, signal),
    directives: ({ source, ...filters } = {}, signal) => call('directives.list', { source: requireSource(source), ...filters }, signal),
    workflow: async (directiveId, signal) => {
      const result = await call('workflow.get', { directiveId }, signal);
      return result.ok ? { ok: true, value: { ...result.value, workflow: JSON.parse(result.value.workflowJson) } } : result;
    },
    context: ({ source, methodCode, directiveId, workflow }, signal) =>
      call('context.get', { source: requireSource(source), methodCode, directiveId, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    preview: (args, signal) => changes('changes.preview', args, signal),
    apply: (args, signal) => changes('changes.apply', args, signal),
    // Convenience: one directive's field and/or workflow change, bound to the caller-read definition and row revision.
    writeDirective: ({ baseDefinition, directiveId, fields = {}, workflow, operationId, validation, edits = [] }, signal) => {
      const row = directiveRow(baseDefinition, directiveId);
      if (!record(fields)) throw new TypeError('Directive fields must be an explicit patch');
      const patch = { ...fields, ...(workflow === undefined ? {} : { 'Body.Workflow': workflowText(workflow) }) };
      if (!Object.keys(patch).length && !edits.length) throw new TypeError('The directive write changes nothing');
      return changes('changes.apply', { ...methodOf(baseDefinition), operationId, expectedDigest: baseDefinition.sourceDigest,
        ...(validation === undefined ? {} : { validation }),
        edits: [...edits, ...(Object.keys(patch).length ? [{ changeId: 'directive', table: 'BpDirective', changeKind: 'update', sysRowId: row.sysRowID, sysRevId: row.sysRevID, fields: patch }] : [])] }, signal);
    },
    setEnabled: ({ baseDefinition, directiveId, enabled, operationId, validation = enabled ? 'require' : 'none' }, signal) =>
      api.writeDirective({ baseDefinition, directiveId, fields: { IsEnabled: enabled === true }, operationId, validation }, signal),
    deleteDirective: ({ baseDefinition, directiveId, operationId }, signal) => {
      const row = directiveRow(baseDefinition, directiveId);
      return changes('changes.apply', { ...methodOf(baseDefinition), operationId, expectedDigest: baseDefinition.sourceDigest,
        edits: [{ changeId: 'delete', table: 'BpDirective', changeKind: 'delete', sysRowId: row.sysRowID, sysRevId: row.sysRevID }] }, signal);
    },
    createDirective: ({ source, methodCode, directiveType, expectedDigest, operationId, fields = {}, workflow, validation }, signal) => {
      if (!Number.isSafeInteger(directiveType)) throw new TypeError('An explicit numeric directiveType is required');
      if (!record(fields)) throw new TypeError('Directive fields must be an explicit patch');
      const values = Object.entries({ ...fields, ...(workflow === undefined ? {} : { 'Body.Workflow': workflowText(workflow) }) })
        .filter(([, value]) => value !== undefined).map(([field, value]) => typedValue('directive', field, value));
      return call('directive.create', { source: requireSource(source), methodCode, directiveType, expectedDigest, operationId, values,
        ...(validation === undefined ? {} : { validation }) }, signal);
    },
    validateDirective: ({ workflow, ...args }, signal) => draft('validation.directive', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    validateCode: ({ workflow, ...args }, signal) => draft('validation.code', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    completeCode: ({ workflow, ...args }, signal) => draft('completion.code', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    validateExpression: ({ workflow, ...args }, signal) => draft('validation.expression', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    completeExpression: ({ workflow, ...args }, signal) => draft('completion.expression', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    authoring: (name, args = {}, signal) => call(`authoring.${name}`, args, signal),
    capture: (args, signal) => call('capture.open', args, signal),
    export: (args, signal) => call('export.capture', args, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId }, signal),
    stageInput: args => stageOwnedInput(call, args),
    inspectImport: (args, signal) => call('import.inspect', args, signal),
    previewImport: (args, signal) => call('import.preview', args, signal),
    import: (args, signal) => call('import.apply', args, signal),
    registerMethods: (args, signal) => call('methods.register', args, signal),
    prepareTriggers: (args, signal) => call('triggers.prepare', args, signal),
    regenerateUbaq: (args, signal) => call('ubaq.regenerate', args, signal),
    updateGroup: (args, signal) => call('group.update', args, signal),
    deleteGroup: (args, signal) => call('group.delete', args, signal),
    status: (operationId, signal) => call('operation.status', { operationId }, signal),
    reconcile: (operationId, signal) => call('operation.reconcile', { operationId }, signal),
    closeOperation: (operationId, signal) => call('operation.close', { operationId }, signal),
    content: args => acquireBpmContent({ ...args, bpm: api }),
    search: async args => searchBpmContent(args.content ?? await api.content(args), args),
    referenceMarkdown: async args => generateBpmReferenceMarkdown(args.content ?? await api.content(args)),
    relationships: async (args = {}) => analyzeBpmRelationships(args.content ?? await api.content(args), args),
    location: (source, methodCode, representation, directiveId, captureId) => ({ plugin: address,
      location: { source: requireSource(source), methodCode, representation, ...(directiveId === undefined ? {} : { directiveId }), ...(captureId === undefined ? {} : { captureId }) } }),
    packageLocation: captureId => ({ plugin: address, location: { representation: 'package.bpm', captureId } })
  });
}

Object.assign(exports,{directiveTypes,directiveTypeName,compiledLocation,createBpm});
},
"src/bpm-content.mjs":(load,exports)=>{
// Derived BPM tools over one explicit content acquisition. Reports return directly with complete/outcomes;
// they never re-read native state silently and never claim that an absent observation means unused.
const {sourceTokens} = load("src/efx-content.mjs");
const {directiveTypeName} = load("src/bpm.mjs");
const {nativeField:readNativeField,rows,required,now,emit,errorRecord,position,markdownCell:md,efxLibCall} = load("src/content-common.mjs");

const nativeField = readNativeField;
const same = (a, b) => typeof a === 'string' && typeof b === 'string' && a.toLowerCase() === b.toLowerCase();
// The type name comes from bpm.mjs, so Markdown and bpm.directiveTypeName always agree. The import is circular,
// but the function is only called after both modules have loaded.
const typeName = (source, type) =>
  (['BO', 'DB', 'DQ'].includes(source) && type != null && type !== '' ? directiveTypeName(source, type) : null) ?? type;

// selection: [{ source, methodCode, directiveIds?, definition?, provenance? }]. A supplied definition establishes
// possession, not current native permission. Live workflow JSON is read once per selected directive with a body.
async function acquireBpmContent({ bpm, selection, context = {}, includeWorkflow = true, signal, onProgress }) {
  required(Array.isArray(selection) && selection.length > 0, 'An explicit nonempty selection is required');
  const keys = new Set();
  for (const item of selection) {
    required(['BO', 'DB', 'DQ'].includes(item?.source) && typeof item.methodCode === 'string' && item.methodCode, 'Each selection names an exact source and methodCode');
    const key = item.source + '\u0000' + item.methodCode; required(!keys.has(key), 'Select each method exactly once'); keys.add(key);
    required(item.directiveIds === undefined || Array.isArray(item.directiveIds), 'directiveIds must be an explicit array when present');
  }
  const report = { schema: 'bpm-content/1', selection: structuredClone(selection.map(({ definition, ...rest }) => rest)), context: structuredClone(context),
    startedAt: now(), items: [], outcomes: [], complete: true };
  for (const item of selection) {
    const id = { source: item.source, methodCode: item.methodCode };
    if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...id, status: 'cancelled' }); continue; }
    let definition = item.definition, provenance = item.provenance ?? null;
    if (!definition) {
      const read = await bpm.method(item.source, item.methodCode, signal);
      if (!read.ok) { report.complete = false; report.outcomes.push({ ...id, status: ['ACCESS_DENIED'].includes(read.error?.code) ? 'denied' : 'failed', error: read.error }); continue; }
      definition = read.value; provenance = { observedAt: now(), nativeSourceView: 'BpMethodSvc.GetRowsEx', sourceDigest: definition.sourceDigest };
    }
    const directives = rows(definition, 'BpDirective').filter(row => item.directiveIds === undefined || item.directiveIds.some(selected => same(selected, nativeField(row, 'DirectiveID'))));
    if (item.directiveIds) for (const selected of item.directiveIds) if (!directives.some(row => same(selected, nativeField(row, 'DirectiveID')))) {
      report.complete = false; report.outcomes.push({ ...id, directiveId: selected, status: 'failed', error: { code: 'NOT_FOUND', message: 'Selected directive is absent from the method' } });
    }
    const workflows = {};
    if (includeWorkflow) for (const row of directives) {
      const directiveId = nativeField(row, 'DirectiveID');
      if (!nativeField(row, 'Body')) continue;
      if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...id, directiveId, representation: 'workflow.json', status: 'cancelled' }); continue; }
      const read = await bpm.workflow(directiveId, signal);
      if (read.ok) workflows[directiveId] = read.value.workflowJson;
      else { report.complete = false; report.outcomes.push({ ...id, directiveId, representation: 'workflow.json', status: 'failed', error: read.error }); }
    }
    report.items.push({ ...id, definition, directives: directives.map(row => nativeField(row, 'DirectiveID')), workflows, provenance });
    report.outcomes.push({ ...id, status: 'completed' });
    emit(onProgress, { methodsCompleted: report.items.length, outcome: report.outcomes.at(-1) });
  }
  report.completedAt = now();
  return report;
}

// Custom code lives in workflow objects whose $type names a CustomCode action or condition, in a Code string.
function extractDirectiveCode(workflowJson) {
  const snippets = [];
  const walk = (value, path, nodeId) => {
    if (Array.isArray(value)) { value.forEach((item, index) => walk(item, `${path}[${index}]`, nodeId)); return; }
    if (!value || typeof value !== 'object') return;
    const id = typeof value.Id === 'string' ? value.Id : typeof value.NodeId === 'string' ? value.NodeId : nodeId;
    const type = typeof value.$type === 'string' ? value.$type : '';
    if (/CustomCode/.test(type) && typeof value.Code === 'string') snippets.push({ nodeId: id ?? null, widget: type, path: `${path}.Code`, code: value.Code });
    for (const [key, child] of Object.entries(value)) if (key !== 'Code' || !/CustomCode/.test(type)) walk(child, `${path}.${key}`, id);
  };
  walk(typeof workflowJson === 'string' ? JSON.parse(workflowJson) : workflowJson, '$', undefined);
  return snippets;
}

function documents(item, fields) {
  const docs = [], outcomes = [];
  const add = (identity, representation, field, text) => { if (text !== undefined && text !== null && text !== '') docs.push({ ...identity, representation, field, text: String(text), provenance: item.provenance }); };
  const method = { source: item.source, methodCode: item.methodCode };
  if (fields.includes('names')) add(method, 'metadata.json', 'BpMethodCode', item.methodCode);
  for (const row of rows(item.definition, 'BpDirective').filter(r => item.directives.some(id => same(id, nativeField(r, 'DirectiveID'))))) {
    const directiveId = nativeField(row, 'DirectiveID'), id = { ...method, directiveId };
    if (fields.includes('names')) add(id, 'metadata.json', 'Name', nativeField(row, 'Name'));
    if (fields.includes('descriptions')) add(id, 'metadata.json', 'Description', nativeField(row, 'Description'));
    if (fields.includes('groups')) add(id, 'metadata.json', 'DirectiveGroup', nativeField(row, 'DirectiveGroup'));
    const workflow = item.workflows[directiveId];
    if (fields.includes('code')) {
      if (workflow === undefined) { if (nativeField(row, 'Body')) outcomes.push({ ...id, representation: 'code', status: 'unsupported', reason: 'No live workflow JSON was acquired for this directive' }); }
      else try { for (const snippet of extractDirectiveCode(workflow)) add({ ...id, nodeId: snippet.nodeId }, 'code', snippet.path, snippet.code); }
      catch (error) { outcomes.push({ ...id, representation: 'code', status: 'failed', error: errorRecord(error) }); }
    }
    if (fields.includes('workflow')) {
      if (workflow !== undefined) add(id, 'workflow.json', 'workflow', workflow);
      else add(id, 'workflow.native.xml', 'Body', nativeField(row, 'Body'));
    }
  }
  return { docs, outcomes };
}
const identityOf = doc => ({ source: doc.source, methodCode: doc.methodCode, ...(doc.directiveId === undefined ? {} : { directiveId: doc.directiveId }), ...(doc.nodeId === undefined ? {} : { nodeId: doc.nodeId }) });
const searchFields = ['names', 'descriptions', 'groups', 'code', 'workflow'];

async function searchBpmContent(content, { query, caseSensitive, fields = searchFields, signal, onResult, onProgress } = {}) {
  required(typeof query === 'string' && query.length > 0 && typeof caseSensitive === 'boolean', 'Literal query and explicit caseSensitive are required');
  required(Array.isArray(fields) && new Set(fields).size === fields.length && fields.every(f => searchFields.includes(f)), 'Unknown or duplicate search field');
  const report = { schema: 'bpm-search/1', selection: content.selection, context: content.context, query,
    options: { caseSensitive, fields, matching: 'literal; ECMAScript Unicode simple case folding when insensitive' }, startedAt: now(), matches: [], outcomes: [...content.outcomes], complete: content.complete };
  const pattern = new RegExp(query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), caseSensitive ? 'gu' : 'giu');
  for (const item of content.items) {
    const { docs, outcomes } = documents(item, fields); report.outcomes.push(...outcomes); if (outcomes.length) report.complete = false;
    for (const doc of docs) {
      if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...identityOf(doc), representation: doc.representation, field: doc.field, status: 'cancelled' }); continue; }
      pattern.lastIndex = 0; let match;
      while ((match = pattern.exec(doc.text))) {
        const offset = match.index, matchEnd = offset + match[0].length, before = doc.text.slice(0, offset);
        const lineStart = Math.max(before.lastIndexOf('\n'), before.lastIndexOf('\r')) + 1;
        const end = doc.text.slice(matchEnd).search(/[\r\n]/), lineEnd = end < 0 ? doc.text.length : matchEnd + end;
        const result = { ...identityOf(doc), representation: doc.representation, field: doc.field, ...position(doc.text, offset), length: match[0].length,
          excerpt: doc.text.slice(lineStart, lineEnd), provenance: doc.provenance };
        report.matches.push(result); emit(onResult, result);
        if (signal?.aborted) break;
      }
      const cancelled = !!signal?.aborted; if (cancelled) report.complete = false;
      report.outcomes.push({ ...identityOf(doc), representation: doc.representation, field: doc.field, status: cancelled ? 'cancelled' : 'completed' });
      emit(onProgress, { matches: report.matches.length, outcome: report.outcomes.at(-1) });
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  report.completedAt = now(); return report;
}

function generateBpmReferenceMarkdown(content) {
  const lines = ['# BPM reference', '', `Generated ${now()} from ${content.items.length} method(s); content ${content.complete ? 'complete' : 'incomplete'} for the selection.`, ''];
  for (const item of content.items) {
    const method = rows(item.definition, 'BpMethod')[0] ?? {};
    lines.push(`## ${md(item.methodCode)}`, '', '| Fact | Value |', '|---|---|',
      `| Source | ${md(item.source)} |`, `| Business object | ${md(nativeField(method, 'BusinessObject'))} |`,
      `| Pre / base / post processing | ${md(nativeField(method, 'HasPreProcessing'))} / ${md(nativeField(method, 'HasBaseProcessing'))} / ${md(nativeField(method, 'HasPostProcessing'))} |`,
      `| Source digest | ${md(item.definition.sourceDigest ?? item.provenance?.sourceDigest)} |`, '');
    const args = rows(item.definition, 'BpArgument');
    if (args.length) { lines.push('### Arguments', '', '| Order | Name | Type | Direction |', '|---|---|---|---|');
      for (const arg of args) lines.push(`| ${md(nativeField(arg, 'Order'))} | ${md(nativeField(arg, 'BpArgumentName'))} | ${md(nativeField(arg, 'Type'))} | ${md(nativeField(arg, 'Direction'))} |`); lines.push(''); }
    const directives = rows(item.definition, 'BpDirective').filter(r => item.directives.some(id => same(id, nativeField(r, 'DirectiveID'))));
    if (directives.length) { lines.push('### Directives', '', '| Name | Type | Enabled | Group | Order | Up to date | Custom code blocks |', '|---|---|---|---|---|---|---|');
      for (const row of directives) {
        const workflow = item.workflows[nativeField(row, 'DirectiveID')];
        let blocks = 'not acquired'; try { if (workflow !== undefined) blocks = String(extractDirectiveCode(workflow).length); } catch { blocks = 'unreadable'; }
        lines.push(`| ${md(nativeField(row, 'Name'))} | ${md(typeName(item.source, nativeField(row, 'DirectiveType')))} | ${md(nativeField(row, 'IsEnabled'))} | ${md(nativeField(row, 'DirectiveGroup'))} | ${md(nativeField(row, 'Order'))} | ${md(nativeField(row, 'IsUpToDate'))} | ${md(blocks)} |`);
      } lines.push(''); }
  }
  if (content.outcomes.some(o => o.status !== 'completed')) {
    lines.push('## Coverage', '', '| Item | Status |', '|---|---|');
    for (const outcome of content.outcomes.filter(o => o.status !== 'completed')) lines.push(`| ${md([outcome.methodCode, outcome.directiveId, outcome.representation].filter(Boolean).join(' / '))} | ${md(outcome.status)} |`);
    lines.push('');
  }
  const text = lines.join('\n'), bytes = new TextEncoder().encode(text);
  return { format: 'bpm-reference-markdown/1', mediaType: 'text/markdown; charset=utf-8', text, bytes, generatedAt: now(), complete: content.complete };
}

// Lexical and declared-widget observations only: not semantic bindings or proof of execution.
async function analyzeBpmRelationships(content, { signal, onResult, onProgress } = {}) {
  const report = { schema: 'bpm-relationships/1', selection: content.selection, context: content.context, startedAt: now(), complete: content.complete,
    relationships: [], outcomes: [...content.outcomes], limitations: ['Lexical and widget-field observations are not semantic bindings or proof of execution.',
      'Widget field names for Function and service calls are recorded as observed; their meaning is not qualified.',
      'Other directives, external callers, schedules and unselected content are outside this observation.'] };
  const add = row => { report.relationships.push(row); emit(onResult, row); };
  for (const item of content.items) {
    for (const directiveId of item.directives) {
      const id = { source: item.source, methodCode: item.methodCode, directiveId }, workflow = item.workflows[directiveId];
      if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...id, status: 'cancelled' }); continue; }
      if (workflow === undefined) { continue; }
      let parsed;
      try { parsed = JSON.parse(workflow); } catch (error) { report.complete = false; report.outcomes.push({ ...id, representation: 'workflow.json', status: 'failed', error: errorRecord(error) }); continue; }
      // Declared widgets: Function and service invocations carry their targets in widget fields.
      const walk = (value, path) => {
        if (Array.isArray(value)) { value.forEach((child, index) => walk(child, `${path}[${index}]`)); return; }
        if (!value || typeof value !== 'object') return;
        const type = typeof value.$type === 'string' ? value.$type : '';
        if (/InvokeEpicorFunction|InvokeBOMethod|InvokeMethod|InvokeExternalMethod/.test(type)) {
          const fields = Object.fromEntries(Object.entries(value).filter(([key, cell]) => /Library|Function|Service|Method|BO|Assembly/i.test(key) && (typeof cell === 'string' || typeof cell === 'number')));
          add({ kind: /EpicorFunction/.test(type) ? 'declared-widget-function-call' : 'declared-widget-method-call', from: id, widget: type, path, fields, method: 'workflow-widget-fields/1', provenance: item.provenance });
        }
        for (const [key, child] of Object.entries(value)) walk(child, `${path}.${key}`);
      };
      walk(parsed, '$');
      for (const snippet of extractDirectiveCode(parsed)) {
        try {
          const tokens = sourceTokens(snippet.code);
          for (let i = 0; i < tokens.length; i++) {
            const call = efxLibCall(tokens, i);
            if (!call) continue;
            add({ kind: call.kind, from: { ...id, nodeId: snippet.nodeId }, to: call.to, reason: call.reason, method: 'csharp-lexical-efxlib/1', path: snippet.path,
              ...position(snippet.code, call.offset), provenance: item.provenance });
          }
          report.outcomes.push({ ...id, nodeId: snippet.nodeId, representation: 'code', status: 'completed', method: 'csharp-lexical-efxlib/1' });
        } catch (error) { report.complete = false; report.outcomes.push({ ...id, nodeId: snippet.nodeId, representation: 'code', status: error.code === 'UNSUPPORTED_REPRESENTATION' ? 'unsupported' : 'failed', error: errorRecord(error) }); }
      }
      emit(onProgress, { relationships: report.relationships.length, outcome: report.outcomes.at(-1) });
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  report.completedAt = now(); return report;
}

Object.assign(exports,{nativeField,acquireBpmContent,extractDirectiveCode,searchBpmContent,generateBpmReferenceMarkdown,analyzeBpmRelationships});
},
"src/baq.mjs":(load,exports)=>{
// Baq owns native BAQ semantics; this facade supplies typed arguments, recovery IDs and a definition comparison.
// The provider is read-only: it lists and reads definitions, exports native .baq archives and captures results.
const provider = 'FerryBaq/FerryPlugin_Baq';
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const requireId = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('An explicit pageSize (0 or more) is required'); return value; };

// Cells that describe a stored row rather than the query: identities, revisions and audit stamps.
const volatileFields = new Set(['sysRowID', 'sysRevID', 'rowMod', 'bitFlag', 'company', 'glbCompany', 'lastUpdated', 'lastUpdatedBy', 'specifiedProperties']);
const guidText = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
// Natural keys for the designer tables whose identity is known from the native shape. Other tables are
// compared as sets of whole rows, so they report added and removed rows but never "changed".
const tableKeys = {
  dynamicQueryDesigner: () => 'query',
  querySubQueryDesigner: row => row.name,
  queryTableDesigner: row => `${row.subQueryID}/${row.tableID}`,
  queryFieldDesigner: row => `${row.subQueryID}/${row.alias || `${row.tableID}.${row.fieldName}`}`,
  queryFieldAttributeDesigner: row => `${row.subQueryID}/${row.tableID}.${row.fieldName}/${row.attributeName}`,
  queryWhereItemDesigner: row => `${row.subQueryID}/${row.tableID}/${row.seq}`,
  queryParameterDesigner: row => row.parameterID
};
const stable = value => JSON.stringify(value, (key, cell) => record(cell) ? Object.fromEntries(Object.entries(cell).sort(([a], [b]) => a < b ? -1 : a > b ? 1 : 0)) : cell);

// Rows of one definition without stored-row identity. Subquery GUIDs become subquery names, so two
// environments (or an exported and re-imported copy) compare by meaning. With ignoreGeneratedIds, other
// GUID-valued *ID cells are dropped too, because Epicor generates them per row.
function normalize(definition, ignoreGeneratedIds) {
  if (!record(definition) || !Array.isArray(definition.dynamicQueryDesigner)) throw new TypeError('A complete query.get definition is required');
  const subqueryNames = new Map((definition.querySubQueryDesigner ?? []).map(row => [String(row.subQueryID).toLowerCase(), row.name]));
  const tables = {};
  for (const [table, rows] of Object.entries(definition)) {
    if (!Array.isArray(rows)) continue;
    tables[table] = rows.map(row => {
      const clean = {};
      for (const [field, value] of Object.entries(row)) {
        if (volatileFields.has(field)) continue;
        if (field === 'subQueryID' || field === 'originSubQueryID') { clean[field] = subqueryNames.get(String(value).toLowerCase()) ?? value; continue; }
        if (ignoreGeneratedIds && /ID$/.test(field) && typeof value === 'string' && guidText.test(value)) continue;
        clean[field] = value;
      }
      return clean;
    });
  }
  return tables;
}

// Compares two definitions from query.get (for example two environments, or before and after an edit).
// Returns { same, tables: [{ table, added, removed, changed: [{ key, fields: [{ field, left, right }] }] }] }.
function compareDefinitions(left, right, { ignoreGeneratedIds = true } = {}) {
  const a = normalize(left, ignoreGeneratedIds), b = normalize(right, ignoreGeneratedIds);
  const tables = [];
  for (const table of [...new Set([...Object.keys(a), ...Object.keys(b)])].sort()) {
    const keyOf = tableKeys[table] ?? (row => stable(row));
    const index = rows => { const map = new Map(); for (const row of rows ?? []) { const key = keyOf(row); map.set(key, [...(map.get(key) ?? []), row]); } return map; };
    const leftRows = index(a[table]), rightRows = index(b[table]);
    const added = [], removed = [], changed = [];
    for (const key of [...new Set([...leftRows.keys(), ...rightRows.keys()])]) {
      const l = leftRows.get(key) ?? [], r = rightRows.get(key) ?? [];
      if (!l.length) { added.push(key); continue; }
      if (!r.length) { removed.push(key); continue; }
      if (l.length !== 1 || r.length !== 1) { if (stable(l) !== stable(r)) changed.push({ key, fields: [{ field: '*', left: l.length, right: r.length }] }); continue; }
      const fields = [...new Set([...Object.keys(l[0]), ...Object.keys(r[0])])].sort()
        .filter(field => stable(l[0][field] ?? null) !== stable(r[0][field] ?? null))
        .map(field => ({ field, left: l[0][field] ?? null, right: r[0][field] ?? null }));
      if (fields.length) changed.push({ key, fields });
    }
    if (added.length || removed.length || changed.length) tables.push({ table, added, removed, changed });
  }
  return { same: tables.length === 0, tables };
}

function createBaq({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Baq is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    if (!result.ok) return { ...result, error: { ...result.error, ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const listArgs = ({ pageSize, cursor, prefix, authorId, isShared, systemFlag, updatable, extQuery } = {}) => ({ pageSize: requirePageSize(pageSize),
    ...Object.fromEntries(Object.entries({ cursor, prefix, authorId, isShared, systemFlag, updatable, extQuery }).filter(([, value]) => value !== undefined)) });
  let api;
  return api = Object.freeze({
    address, raw: call, compareDefinitions,
    describe: signal => call('schema.describe', {}, signal),
    queries: (args, signal) => call('queries.list', listArgs(args), signal),
    // Every page of one selection. Native pages can shift when queries change while paging.
    queriesAll: async (args, signal) => {
      if (!Number.isSafeInteger(args?.pageSize) || args.pageSize < 1) throw new TypeError('queriesAll pages with an explicit positive pageSize');
      const items = [], cursors = new Set(); let cursor;
      do {
        const page = await api.queries({ ...args, ...(cursor === undefined ? {} : { cursor }) }, signal); if (!page.ok) return page;
        items.push(...page.value.items); cursor = page.value.nextCursor ?? undefined;
        if (cursor && cursors.has(cursor)) return { ok: false, error: { code: 'INTEGRITY', message: 'Native query paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      return { ok: true, value: { items, complete: true, consistency: 'separate native pages; queries can move between pages when they change' } };
    },
    query: (queryId, signal) => call('query.get', { queryId: requireId('queryId', queryId) }, signal),
    // Native .baq archives: one query gives export.baq, several give export.zip with manifest.json.
    exportQueries: ({ captureId, queryIds }, signal) => {
      if (!Array.isArray(queryIds) || !queryIds.length) throw new TypeError('Select at least one queryId');
      return call('export.capture', { captureId: requireId('captureId', captureId), queryIds: queryIds.map(id => requireId('queryId', id)) }, signal);
    },
    // Runs a BAQ on the server into a CSV or JSON Lines capture. An updatable BAQ runs
    // too; its GetList BPM directives run as the caller and the receipt says updatable.
    // maxRows and maxPages are optional caller-chosen limits with no default; the receipt's truncated and
    // stopReason say whether a limit (or cancelCapture) cut the result short.
    captureResults: ({ captureId, queryId, format = 'csv', pageSize, parameters = {}, maxRows, maxPages }, signal) => {
      if (!['csv', 'jsonl'].includes(format)) throw new TypeError('format must be csv or jsonl');
      if (!record(parameters)) throw new TypeError('parameters is an object of parameterId to value');
      for (const [name, value] of Object.entries({ maxRows, maxPages }))
        if (value !== undefined && (!Number.isSafeInteger(value) || value < 1 || value > 2147483647)) throw new TypeError(`${name} is a whole number from 1; omit it to capture the whole result`);
      return call('results.capture', { captureId: requireId('captureId', captureId), queryId: requireId('queryId', queryId), format, pageSize: requirePageSize(pageSize),
        // Epicor execution parameters are text; one value type keeps the native collection uniform.
        parameters: Object.entries(parameters).map(([parameterId, value]) => ({ parameterId, value: value === null ? null : String(value) })),
        ...(maxRows === undefined ? {} : { maxRows }), ...(maxPages === undefined ? {} : { maxPages }) }, signal);
    },
    // Asks a running results capture to stop before its next native execution; it keeps the rows it has.
    cancelCapture: (captureId, signal) => call('capture.cancel', { captureId: requireId('captureId', captureId) }, signal),
    captureStatus: (captureId, signal) => call('capture.status', { captureId: requireId('captureId', captureId) }, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId: requireId('captureId', captureId) }, signal),
    // Download sources for ferry.download / files: a live view of one query, or a retained capture's file.
    location: (queryId, representation = 'definition.json') => ({ plugin: address, location: { queryId: requireId('queryId', queryId), representation } }),
    captureLocation: captureId => ({ plugin: address, location: { captureId: requireId('captureId', captureId) } })
  });
}

Object.assign(exports,{compareDefinitions,createBaq});
},
"src/reports.mjs":(load,exports)=>{
// Reports owns native report semantics; this facade supplies typed arguments, recovery IDs and the Epicor
// report-folder hash. Layout reads use ExportSsrsRdl only; writes publish through ExtractAndUploadReportsZip.
const {stageOwnedInput} = load("src/efx.mjs");
const {sha256} = load("src/sha256.mjs");
const provider = 'FerryReports/FerryPlugin_Reports';
const requireId = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requireInt = (name, value) => { if (!Number.isSafeInteger(value)) throw new TypeError(`An integer ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('An explicit pageSize (0 or more) is required'); return value; };
const defined = values => Object.fromEntries(Object.entries(values).filter(([, value]) => value !== undefined));

// The Epicor report folder hash (GetReportHash): the layouts' bytes concatenated in name order (".rdl" removed),
// SHA-256, lowercase hex. Epicor compares it with the custom report store's ContentHash before it redeploys.
// files: [{ name, bytes: Uint8Array }]. Ordering uses the invariant collation the Epicor default comparer gives
// for ordinary report names; names that differ only by culture-sensitive characters are not qualified.
function reportFolderHash(files) {
  if (!Array.isArray(files) || files.some(file => typeof file?.name !== 'string' || !(file.bytes instanceof Uint8Array))) throw new TypeError('files are { name, bytes: Uint8Array } records');
  const key = name => name.endsWith('.rdl') ? name.slice(0, -4) : name;
  const ordered = [...files].sort((a, b) => key(a.name).localeCompare(key(b.name), 'en-US-u-co-standard'));
  const total = new Uint8Array(ordered.reduce((sum, file) => sum + file.bytes.length, 0));
  let offset = 0; for (const file of ordered) { total.set(file.bytes, offset); offset += file.bytes.length; }
  return sha256(total);
}

function createReports({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal, bytes) => {
    args = structuredClone(args);
    if (bytes instanceof Uint8Array) bytes = bytes.slice();
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Reports is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal, bytes);
    if (!result.ok) return { ...result, error: { ...result.error,
      ...(args.operationId ? { operationId: args.operationId } : {}), ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const paged = (operation, { pageSize, ...rest } = {}, signal) => call(operation, { pageSize: requirePageSize(pageSize), ...defined(rest) }, signal);
  const write = (operation, args, signal) => call(operation, { operationId: requireId('operationId', args?.operationId), ...defined(args) }, signal);
  return Object.freeze({
    address, raw: call, reportFolderHash,
    describe: signal => call('schema.describe', {}, signal),
    styles: (args, signal) => paged('styles.list', args, signal),
    style: (reportId, styleNum, signal) => call('style.get', { reportId: requireId('reportId', reportId), styleNum: requireInt('styleNum', styleNum) }, signal),
    rdds: (args, signal) => paged('rdds.list', args, signal),
    rdd: (rptDefId, signal) => call('rdd.get', { rptDefId: requireId('rptDefId', rptDefId) }, signal),
    rdl: (path, signal) => call('rdl.get', { path: requireId('path', path) }, signal),
    // Main and subreport layouts of a style (or an explicit printProgram), per-path status and folder hashes.
    layouts: (args, signal) => {
      if (args?.printProgram !== undefined) return call('layouts.resolve', { printProgram: requireId('printProgram', args.printProgram) }, signal);
      return call('layouts.resolve', { reportId: requireId('reportId', args?.reportId), styleNum: requireInt('styleNum', args?.styleNum) }, signal);
    },
    history: (printProgram, signal) => call('history.list', { printProgram: requireId('printProgram', printProgram) }, signal),
    // printProgram here is the stored full path a history.list row returns.
    historyVersion: (storedPrintProgram, version, signal) => call('history.get', { printProgram: requireId('storedPrintProgram', storedPrintProgram), version: requireInt('version', version) }, signal),
    structuredOutputs: (args, signal) => paged('structuredOutputs.list', args, signal),
    structuredOutput: (id, signal) => call('structuredOutput.get', { structuredOutputDefId: requireId('structuredOutputDefId', id) }, signal),
    eis: (args, signal) => paged('eis.list', args, signal),
    ei: (eftHeadUid, signal) => call('ei.get', { eftHeadUid: requireInt('eftHeadUid', eftHeadUid) }, signal),
    exportPackage: ({ captureId, styles, rdds, paths, structuredOutputs, eis, includeLayouts, includeRdd, includeImages }, signal) => {
      if (![styles, rdds, paths, structuredOutputs, eis].some(list => Array.isArray(list) && list.length)) throw new TypeError('Select at least one style, rdd, path, structured output or electronic interface');
      return call('export.capture', { captureId: requireId('captureId', captureId), ...defined({
        styles: styles?.map(s => ({ reportId: requireId('reportId', s?.reportId), styleNum: requireInt('styleNum', s?.styleNum) })),
        rdds, paths, structuredOutputs, eis, includeLayouts, includeRdd, includeImages }) }, signal);
    },
    captureStatus: (captureId, signal) => call('capture.status', { captureId: requireId('captureId', captureId) }, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId: requireId('captureId', captureId) }, signal),
    // Staging never publishes or imports anything; a write names the sealed inputId.
    stageInput: args => stageOwnedInput(call, args),
    publishLayouts: ({ operationId, inputId, printProgram, path }, signal) => write('rdl.publish', { operationId, inputId: requireId('inputId', inputId), printProgram: requireId('printProgram', printProgram), path }, signal),
    restoreHistory: ({ operationId, printProgram, storedPrintProgram, version }, signal) => write('history.restore', { operationId, printProgram: requireId('printProgram', printProgram), storedPrintProgram: requireId('storedPrintProgram', storedPrintProgram), version: requireInt('version', version) }, signal),
    importRdd: ({ operationId, inputId, targetRptDefId }, signal) => write('rdd.import', { operationId, inputId: requireId('inputId', inputId), targetRptDefId }, signal),
    importStyle: ({ operationId, inputId, allCompanies, targetStyleNum, imagesInputId }, signal) => {
      if (typeof allCompanies !== 'boolean') throw new TypeError('allCompanies must be stated explicitly');
      return write('style.import', { operationId, inputId: requireId('inputId', inputId), allCompanies, targetStyleNum, imagesInputId }, signal);
    },
    copyStyle: ({ operationId, reportId, styleNum, folder, overwrite }, signal) => write('style.copy', { operationId, reportId: requireId('reportId', reportId), styleNum: requireInt('styleNum', styleNum), folder: requireId('folder', folder), overwrite }, signal),
    importStructuredOutput: ({ operationId, inputId }, signal) => write('structuredOutput.import', { operationId, inputId: requireId('inputId', inputId) }, signal),
    importEi: ({ operationId, inputId, formatVersion }, signal) => write('ei.import', { operationId, inputId: requireId('inputId', inputId), formatVersion: requireId('formatVersion', formatVersion) }, signal),
    operationStatus: (operationId, signal) => call('operation.status', { operationId: requireId('operationId', operationId) }, signal),
    reconcile: (operationId, signal) => call('operation.reconcile', { operationId: requireId('operationId', operationId) }, signal),
    closeOperation: (operationId, signal) => call('operation.close', { operationId: requireId('operationId', operationId) }, signal),
    // Download sources for ferry.download / files.
    layoutLocation: path => ({ plugin: address, location: { kind: 'rdl', path: requireId('path', path) } }),
    rddLocation: rptDefId => ({ plugin: address, location: { kind: 'rdd', rptDefId: requireId('rptDefId', rptDefId) } }),
    styleLocation: (reportId, styleNum) => ({ plugin: address, location: { kind: 'style', reportId: requireId('reportId', reportId), styleNum: requireInt('styleNum', styleNum) } }),
    historyLocation: (storedPrintProgram, version) => ({ plugin: address, location: { kind: 'history', printProgram: requireId('storedPrintProgram', storedPrintProgram), version: requireInt('version', version) } }),
    eiLocation: (eftHeadUid) => ({ plugin: address, location: { kind: 'ei', eftHeadUid: requireInt('eftHeadUid', eftHeadUid) } }),
    captureLocation: captureId => ({ plugin: address, location: { captureId: requireId('captureId', captureId) } })
  });
}

Object.assign(exports,{reportFolderHash,createReports});
},
"src/report-store.mjs":(load,exports)=>{
// ReportStore reads the current custom report store (Ice.CustomReportStore) read-only. Its drift check takes the
// report-server folder hash from Reports layouts.resolve, so this facade composes the two when given a Reports SDK.
const provider = 'FerryReportStore/FerryPlugin_ReportStore';
const requireId = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const defined = values => Object.fromEntries(Object.entries(values).filter(([, value]) => value !== undefined));
// A row is named by its display path (reports/CustomReports/...). When a tenant has rows under several report
// roots, it is named by the exact stored path a list row returns.
const rowKey = args => {
  if (args?.storedPrintProgram !== undefined) return { storedPrintProgram: requireId('storedPrintProgram', args.storedPrintProgram) };
  return { printProgram: requireId('printProgram', args?.printProgram) };
};

function createReportStore({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'ReportStore is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    return result.ok ? { ok: true, value: result.value?.result ?? result.value } : result;
  };
  return Object.freeze({
    address, raw: call,
    describe: signal => call('describe', {}, signal),
    // pageSize 0 (or omitted) returns every row in one native query.
    list: ({ pageSize, prefix, cursor } = {}, signal) => {
      if (pageSize !== undefined && (!Number.isSafeInteger(pageSize) || pageSize < 0)) throw new TypeError('pageSize is 0 or a positive integer');
      return call('store.list', defined({ pageSize, prefix, cursor }), signal);
    },
    get: (args, signal) => call('store.get', rowKey(args), signal),
    driftCheck: (args, signal) => call('drift.check', { ...rowKey(args), reportHash: requireId('reportHash', args?.reportHash) }, signal),
    // Resolves the layouts through Reports, then checks one folder's hash against the stored row. folder defaults to
    // the only folder resolved; a print program spanning several folders needs it named.
    async drift({ reports, printProgram, storedPrintProgram, folder }, signal) {
      if (typeof reports?.layouts !== 'function') throw new TypeError('A Reports SDK is required');
      const resolved = await reports.layouts({ printProgram: requireId('printProgram', printProgram) }, signal);
      if (!resolved.ok) return resolved;
      const folders = resolved.value.folders ?? [];
      const chosen = folder === undefined ? (folders.length === 1 ? folders[0] : undefined) : folders.find(f => f.folder === folder);
      if (!chosen) return { ok: false, error: { code: 'INVALID_REQUEST', message: `Name one folder of: ${folders.map(f => f.folder).join(', ')}`, retryable: false, uncertain: false } };
      if (!resolved.value.complete) return { ok: false, error: { code: 'LAYOUT_UNAVAILABLE', message: 'Not every layout of this print program could be read, so its folder hash is incomplete.', retryable: false, uncertain: false, context: { layouts: resolved.value.layouts } } };
      return call('drift.check', { ...rowKey({ printProgram, storedPrintProgram }), reportHash: chosen.reportHash }, signal);
    }
  });
}

Object.assign(exports,{createReportStore});
},
"src/table.mjs":(load,exports)=>{
// Table reads rows from any BAQ-queryable Epicor table through the FerryTable provider. The provider builds an
// unsaved one-table BAQ from structured selections and runs it as the caller. This facade validates arguments,
// encodes where items for the typed boundary and restores rows under their exact field names.
const provider = 'FerryTable/FerryPlugin_Table';
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const requireText = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('An explicit pageSize (0 or more) is required'); return value; };
const defined = values => Object.fromEntries(Object.entries(values).filter(([, value]) => value !== undefined));
const pascal = name => name[0].toUpperCase() + name.slice(1);
const operators = new Set(['eq', 'ne', 'lt', 'le', 'gt', 'ge', 'between', 'startsWith', 'contains', 'endsWith', 'like', 'in', 'notIn', 'isNull', 'notNull']);
const grouped = new Set(['in', 'notIn', 'between']);

// Where values travel as text and the provider converts them by the field's SQL type. A JavaScript Date is
// refused: Epicor date-times have no time zone, so the caller states the exact ISO text it means.
function valueText(value) {
  if (typeof value === 'string') return value;
  if (typeof value === 'bigint') return value.toString();
  if (typeof value === 'boolean') return value ? 'true' : 'false';
  if (typeof value === 'number' && Number.isFinite(value)) return String(value);
  throw new TypeError('Where values are strings, finite numbers, bigints or booleans; write dates as ISO text');
}

// {field, op, value} and {field, op: in|notIn|between, values: [...]} become flat {field, op, value, set}
// records. Each grouped item gets its own set label, so two in-lists on one field stay separate groups.
function encodeWhere(where = []) {
  if (!Array.isArray(where)) throw new TypeError('where is an array of {field, op, value | values}');
  const items = [];
  where.forEach((item, index) => {
    if (!record(item)) throw new TypeError('where items are objects');
    const field = requireText('where field', item.field), op = item.op;
    if (!operators.has(op)) throw new TypeError(`Unknown where operator: ${op}`);
    if (op === 'isNull' || op === 'notNull') {
      if (item.value !== undefined || item.values !== undefined) throw new TypeError(`${op} takes no value`);
      items.push({ field, op });
    } else if (grouped.has(op)) {
      const values = item.values;
      if (!Array.isArray(values) || !values.length) throw new TypeError(`${op} needs a nonempty values array`);
      if (op === 'between' && values.length !== 2) throw new TypeError('between needs [low, high]');
      for (const value of values) items.push({ field, op, value: valueText(value), set: `w${index}` });
    } else {
      if (item.values !== undefined) throw new TypeError(`${op} takes one value`);
      items.push({ field, op, value: valueText(item.value) });
    }
  });
  return items;
}

function encodeOrder(orderBy = []) {
  if (!Array.isArray(orderBy)) throw new TypeError('orderBy is an array of {field, direction}');
  return orderBy.map(item => {
    const entry = typeof item === 'string' ? { field: item } : item;
    if (!record(entry)) throw new TypeError('orderBy items are field names or {field, direction}');
    const direction = entry.direction ?? 'asc';
    if (direction !== 'asc' && direction !== 'desc') throw new TypeError('direction is asc or desc');
    return { field: requireText('orderBy field', entry.field), direction };
  });
}

function selection({ table, fields, where, orderBy } = {}) {
  if (fields !== undefined && (!Array.isArray(fields) || fields.some(field => typeof field !== 'string' || !field))) throw new TypeError('fields is an array of field names');
  return defined({ table: requireText('table (Schema.Table)', table), fields, where: where === undefined ? undefined : encodeWhere(where),
    orderBy: orderBy === undefined ? undefined : encodeOrder(orderBy) });
}

// The typed boundary names row columns after the fields; the generic decoder camel-cases them. The retained
// native dataset keeps the column names, so rows come back under exact field names in column order. Decimal
// and Int64 cells stay exact strings, as the column encodings say.
function restoreRows(value) {
  const columns = value?.columns ?? [];
  const native = Array.isArray(value?.dataSet?.Rows) ? value.dataSet.Rows : null;
  const source = native ?? value?.rows ?? [];
  return source.map(row => Object.fromEntries(columns.map(column => {
    const key = native ? pascal(column.name) : column.name[0].toLowerCase() + column.name.slice(1);
    const cell = Object.hasOwn(row, key) ? row[key] : Object.hasOwn(row, column.name) ? row[column.name] : null;
    return [column.name, cell === undefined ? null : cell];
  })));
}

function createTable({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Table is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    if (!result.ok) return { ...result, error: { ...result.error, ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const tablesArgs = ({ pageSize, cursor, prefix, schema } = {}) =>
    defined({ pageSize: pageSize === undefined ? undefined : requirePageSize(pageSize), cursor, prefix, schema });
  const queryArgs = args => ({ ...selection(args), pageSize: requirePageSize(args?.pageSize),
    ...defined({ cursor: args?.cursor, withTotal: args?.withTotal === undefined ? undefined : args.withTotal === true }) });
  let api;
  return api = Object.freeze({
    address, raw: call, encodeWhere, restoreRows,
    describe: signal => call('schema.describe', {}, signal),
    tables: (args, signal) => call('tables.list', tablesArgs(args), signal),
    // Every page of one catalog selection.
    tablesAll: async (args = {}, signal) => {
      const items = [], cursors = new Set(); let cursor;
      do {
        const page = await api.tables({ ...args, pageSize: args.pageSize ?? 0, ...(cursor === undefined ? {} : { cursor }) }, signal); if (!page.ok) return page;
        items.push(...page.value.tables); cursor = page.value.nextCursor ?? undefined;
        if (cursor && cursors.has(cursor)) return { ok: false, error: { code: 'INTEGRITY', message: 'Table catalog paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      return { ok: true, value: { tables: items, complete: true } };
    },
    table: (table, signal) => call('table.describe', { table: requireText('table (Schema.Table)', table) }, signal),
    // One page. pageSize 0 runs the query once and returns every row in this reply.
    query: (args, signal) => {
      const sent = queryArgs(args); // argument errors throw before anything is sent, as in the other facades
      return call('rows.query', sent, signal).then(result => result.ok ? { ok: true, value: { ...result.value, rows: restoreRows(result.value) } } : result);
    },
    // Async iteration over native pages of one selection. Each page is a fresh execution (see consistency).
    pages: async function* (args, signal) {
      if (!Number.isSafeInteger(args?.pageSize) || args.pageSize < 1) throw new TypeError('pages() needs a positive pageSize');
      const cursors = new Set(); let cursor = args.cursor;
      do {
        const page = await api.query({ ...args, ...(cursor === undefined ? {} : { cursor }) }, signal);
        if (!page.ok) { yield page; return; }
        yield page;
        cursor = page.value.nextCursor ?? undefined;
        if (cursor && cursors.has(cursor)) { yield { ok: false, error: { code: 'INTEGRITY', message: 'Native row paging did not advance', uncertain: false, retryable: false } }; return; }
        if (cursor) cursors.add(cursor);
      } while (cursor);
    },
    // Writes the selection to an owned results.csv or results.jsonl on the server. One execution
    // (pageSize 0) is much faster than many small pages on a large table, with the same bytes.
    capture: ({ captureId, format = 'csv', pageSize, ...rest } = {}, signal) => {
      if (!['csv', 'jsonl'].includes(format)) throw new TypeError('format must be csv or jsonl');
      return call('rows.capture', { captureId: requireText('captureId', captureId), ...selection(rest), format, pageSize: requirePageSize(pageSize) }, signal);
    },
    captureStatus: (captureId, signal) => call('capture.status', { captureId: requireText('captureId', captureId) }, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId: requireText('captureId', captureId) }, signal),
    // Download source for ferry.download / files over a retained capture.
    captureLocation: captureId => ({ plugin: address, location: { captureId: requireText('captureId', captureId) } })
  });
}

Object.assign(exports,{encodeWhere,restoreRows,createTable});
},
"src/attachments.mjs":(load,exports)=>{
// Attachments owns native attachment semantics; this facade supplies typed arguments, recovery IDs and locations.
// The provider is read-only: it lists attachments and document types, checks storage and captures stored files.
const provider = 'FerryAttachments/FerryPlugin_Attachments';
const requireId = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('An explicit pageSize (0 or more) is required'); return value; };
const requireRef = value => { if (!Number.isSafeInteger(value) || value < 1 || value > 2147483647) throw new TypeError('xFileRefNum is a positive Int32'); return value; };
const requireRefs = values => {
  if (!Array.isArray(values) || !values.length) throw new TypeError('Select at least one xFileRefNum');
  if (new Set(values.map(requireRef)).size !== values.length) throw new TypeError('xFileRefNums must be unique');
  return values;
};
const recordFields = ['relatedToSchemaName', 'relatedToFile', 'foreignSysRowId', 'key1', 'key2', 'key3', 'key4', 'key5', 'key6'];
const pick = (source, names) => Object.fromEntries(names.filter(name => source?.[name] !== undefined).map(name => [name, source[name]]));

function createAttachments({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Attachments is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    if (!result.ok) return { ...result, error: { ...result.error, ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const listArgs = (args = {}) => {
    const selection = pick(args, [...recordFields, 'cursor']);
    if (args.xFileRefNum !== undefined) selection.xFileRefNum = requireRef(args.xFileRefNum);
    return { pageSize: requirePageSize(args.pageSize), ...selection };
  };
  let api;
  return api = Object.freeze({
    address, raw: call,
    describe: signal => call('schema.describe', {}, signal),
    // Non-credential document type facts: storage kind, link-only, size and extension settings.
    docTypes: signal => call('docTypes.list', {}, signal),
    // One native page of attachment links, filtered by exact record fields. Native pages can shift while paging.
    list: (args, signal) => call('attachments.list', listArgs(args), signal),
    listAll: async (args, signal) => {
      if (!Number.isSafeInteger(args?.pageSize) || args.pageSize < 1) throw new TypeError('listAll pages with an explicit positive pageSize');
      const items = [], cursors = new Set(); let cursor;
      do {
        const page = await api.list({ ...args, ...(cursor === undefined ? {} : { cursor }) }, signal); if (!page.ok) return page;
        items.push(...page.value.items); cursor = page.value.nextCursor || undefined;
        if (cursor && cursors.has(cursor)) return { ok: false, error: { code: 'INTEGRITY', message: 'Native attachment paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      return { ok: true, value: { items, complete: true, consistency: 'separate native pages; attachments can move between pages when they change' } };
    },
    // Every table that has attachments, in table order (business-object reads only).
    tables: signal => call('attachments.tables', {}, signal),
    // One page of a table's records (distinct key tuples) with attachment counts, in key order; a record never
    // splits across pages. Follow nextCursor.
    records: ({ relatedToFile, relatedToSchemaName, pageSize, cursor } = {}, signal) => {
      if (!Number.isSafeInteger(pageSize) || pageSize < 1) throw new TypeError('records pages with an explicit positive pageSize');
      return call('attachments.records', { relatedToFile: requireId('relatedToFile', relatedToFile), pageSize, ...(relatedToSchemaName ? { relatedToSchemaName } : {}), ...(cursor ? { cursor } : {}) }, signal);
    },
    // One status per reference: exists, missingAtSource, linkOnly, notFound, storageNotConfigured, accessDenied or error.
    check: (xFileRefNums, signal) => call('files.check', { xFileRefNums: requireRefs(xFileRefNums) }, signal),
    // One reference captures as its file; several give files.zip with manifest.json and per-reference outcomes.
    capture: ({ captureId, xFileRefNums }, signal) => call('files.capture', { captureId: requireId('captureId', captureId), xFileRefNums: requireRefs(xFileRefNums) }, signal),
    captureStatus: (captureId, signal) => call('capture.status', { captureId: requireId('captureId', captureId) }, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId: requireId('captureId', captureId) }, signal),
    // Download sources for ferry.download / files: one live attachment, or a retained capture's file.
    location: xFileRefNum => ({ plugin: address, location: { xFileRefNum: requireRef(xFileRefNum) } }),
    captureLocation: captureId => ({ plugin: address, location: { captureId: requireId('captureId', captureId) } }),
    // A record folder for files.list: its attachments are listed as {xFileRefNum} files.
    recordLocation: record => {
      if (typeof record?.relatedToFile !== 'string' || !record.relatedToFile) throw new TypeError('A record location needs relatedToFile');
      return { plugin: address, location: pick(record, recordFields) };
    }
  });
}

Object.assign(exports,{createAttachments});
},
"src/system-monitor.mjs":(load,exports)=>{
// SystemMonitor owns native task, schedule, report-output and BAQ report submission semantics; this facade
// supplies typed arguments, exact Int64 identities and complete-paging helpers. Operations see the caller's
// own rows in the current company unless a security manager selects { userId } or { allUsers: true }.
// Report outputs are ordinary Ferry files: use location() with ferry.download or ferry.files.* to read,
// stat or delete them.
const provider = 'FerrySystemMonitor/FerryPlugin_SystemMonitor';
const states = ['active', 'history', 'all'];
const formats = ['PDF', 'Excel', 'Word', 'CSV', 'XML'];
const uuid = /^[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}$/i;
// The scope selector shared by listings: omitted (the caller), one exact userId, or allUsers.
const scopeArgs = ({ userId, allUsers } = {}) => {
  if (userId !== undefined && (typeof userId !== 'string' || !userId)) throw new TypeError('userId is an exact user ID');
  if (allUsers !== undefined && typeof allUsers !== 'boolean') throw new TypeError('allUsers is true or false');
  if (userId !== undefined && allUsers) throw new TypeError('Choose userId or allUsers, not both');
  return { ...(userId === undefined ? {} : { userId }), ...(allUsers ? { allUsers } : {}) };
};
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const requireText = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 1) throw new TypeError('An explicit positive pageSize is required'); return value; };
// Int64 identities travel as decimal text. A safe integer is accepted and converted without loss.
const int64Text = (name, value) => {
  if (Number.isSafeInteger(value) && value > 0) return String(value);
  if (typeof value === 'bigint' && value > 0n) return value.toString();
  if (typeof value === 'string' && /^[1-9][0-9]{0,18}$/.test(value)) return value;
  throw new TypeError(`${name} is a positive Int64 as decimal text or a safe integer`);
};
const defined = values => Object.fromEntries(Object.entries(values).filter(([, value]) => value !== undefined));

function createSystemMonitor({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'SystemMonitor is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    if (!result.ok) return result;
    return { ok: true, value: result.value?.result ?? result.value };
  };
  // Follows one selection's pages; refuses a continuation that does not advance.
  const all = async (fetch, collect, next, argument) => {
    const items = [], seen = new Set(); let position;
    do {
      const page = await fetch(position); if (!page.ok) return page;
      items.push(...(collect(page.value) ?? [])); position = next(page.value) ?? undefined;
      if (position !== undefined && seen.has(String(position))) return { ok: false, error: { code: 'INTEGRITY', message: `Native ${argument} paging did not advance`, retryable: false, uncertain: false } };
      if (position !== undefined) seen.add(String(position));
    } while (position !== undefined);
    return { ok: true, value: items };
  };
  const taskArgs = ({ state, pageSize, cursor, from, to, status, taskType, userId, allUsers } = {}) => {
    if (!states.includes(state)) throw new TypeError(`state must be one of ${states.join(', ')}`);
    return { state, pageSize: requirePageSize(pageSize), ...defined({ cursor, from, to, status, taskType }), ...scopeArgs({ userId, allUsers }) };
  };
  let api;
  return api = Object.freeze({
    address, raw: call,
    describe: signal => call('schema.describe', {}, signal),
    // Exact one-row probes. Omit a revision for a baseline; then pass back the returned revisions.
    // Added and changed rows are detected; purged or deleted rows are not.
    changes: ({ taskRevision, reportRevision, userId, allUsers } = {}, signal) => call('changes.check', { ...defined({
      taskRevision: taskRevision === undefined || taskRevision === null ? undefined : String(taskRevision),
      reportRevision: reportRevision === undefined || reportRevision === null ? undefined : String(reportRevision) }), ...scopeArgs({ userId, allUsers }) }, signal),
    tasks: (args, signal) => call('tasks.list', taskArgs(args), signal),
    tasksAll: async (args, signal) => {
      const { cursor: _ignored, ...first } = args ?? {};
      const listed = await all(cursor => api.tasks({ ...first, ...(cursor === undefined ? {} : { cursor }) }, signal), value => value.tasks, value => value.nextCursor, 'task');
      return listed.ok ? { ok: true, value: { tasks: listed.value, complete: true, consistency: 'separate native pages; tasks can move between pages while new tasks are added' } } : listed;
    },
    // The task plus its failure reason, taken from the task log when Epicor left ErrorMsg empty.
    task: (sysTaskNum, signal) => call('task.get', { sysTaskNum: int64Text('sysTaskNum', sysTaskNum) }, signal),
    log: ({ sysTaskNum, pageSize, afterEntry, errorsOnly } = {}, signal) => {
      if (afterEntry !== undefined && (!Number.isSafeInteger(afterEntry) || afterEntry < 0)) throw new TypeError('afterEntry is a nonnegative entry number');
      if (errorsOnly !== undefined && typeof errorsOnly !== 'boolean') throw new TypeError('errorsOnly is true or false');
      return call('task.log', { sysTaskNum: int64Text('sysTaskNum', sysTaskNum), pageSize: requirePageSize(pageSize), ...defined({ afterEntry, errorsOnly }) }, signal);
    },
    logAll: async (args, signal) => {
      const { afterEntry: start, ...rest } = args ?? {};
      const listed = await all(after => api.log({ ...rest, ...(after === undefined ? (start === undefined ? {} : { afterEntry: start }) : { afterEntry: after }) }, signal), value => value.entries, value => value.nextAfterEntry, 'log');
      return listed.ok ? { ok: true, value: { entries: listed.value, complete: true, consistency: 'keyset by EntryNum; a running task can append later entries' } } : listed;
    },
    // A cancel request for the caller's own running task, guarded by the revision last read.
    // An uncertain outcome is reconciled by reading the task again, never by repeating blindly.
    cancel: ({ sysTaskNum, expectedRevision } = {}, signal) => call('task.cancel', { sysTaskNum: int64Text('sysTaskNum', sysTaskNum), expectedRevision: requireText('expectedRevision', expectedRevision) }, signal),
    schedules: (scope, signal) => call('schedules.list', scopeArgs(scope), signal),
    // userId names another owner's schedule (security managers only).
    removeSchedule: ({ agentId, agentSchedNum, agentTaskNum, expectedRevision, userId } = {}, signal) => {
      if (!Number.isSafeInteger(agentTaskNum) || agentTaskNum < 1) throw new TypeError('agentTaskNum is a positive integer');
      return call('schedule.remove', { agentId: requireText('agentId', agentId), agentSchedNum: int64Text('agentSchedNum', agentSchedNum), agentTaskNum,
        expectedRevision: requireText('expectedRevision', expectedRevision), ...scopeArgs({ userId }) }, signal);
    },
    // A BAQ report's options (by seq), styles and defaults, for building a submission.
    reportParameters: (reportId, signal) => call('reports.parameters', { reportId: requireText('reportId', reportId) }, signal),
    // Runs a BAQ report once, now. Persist submissionId first: repeating it never submits again. It returns
    // the task that already carries it, so an uncertain reply is reconciled by calling again with the same ID.
    submitReport: ({ submissionId, reportId, action = 'generate', format, styleNum, title, archiveCode, options = {}, printer } = {}, signal) => {
      if (typeof submissionId !== 'string' || !uuid.test(submissionId)) throw new TypeError('submissionId is a UUID the caller persists before submitting');
      if (!['generate', 'print'].includes(action)) throw new TypeError("action is 'generate' or 'print'");
      if (format !== undefined && !formats.includes(format)) throw new TypeError(`format is one of ${formats.join(', ')}`);
      if (action === 'print' && !record(printer)) throw new TypeError('Printing needs printer { printerId, copies? }');
      if (action !== 'print' && printer !== undefined) throw new TypeError('A printer applies only to the print action');
      if (!record(options)) throw new TypeError('options maps option seq to value');
      const optionRows = Object.entries(options).map(([seq, value]) => {
        if (!/^-?[0-9]+$/.test(seq)) throw new TypeError('Option keys are seq numbers from reportParameters');
        return { seq: Number(seq), value: value === null || value === undefined ? null : value instanceof Date ? value.toISOString() : String(value) };
      });
      for (const [name, value] of [['styleNum', styleNum], ['archiveCode', archiveCode]])
        if (value !== undefined && (!Number.isSafeInteger(value) || value < 0)) throw new TypeError(`${name} is a nonnegative integer`);
      return call('reports.submit', { submissionId, reportId: requireText('reportId', reportId), action, ...defined({ format, styleNum, title, archiveCode }),
        ...(optionRows.length ? { options: optionRows } : {}), ...(printer ? { printer: { printerId: requireText('printerId', printer.printerId), ...defined({ copies: printer.copies }) } } : {}) }, signal);
    },
    // A submission's phase and task (null until the agent creates it); close releases only Ferry's record.
    submissionStatus: (submissionId, signal) => call('reports.status', { submissionId: requireText('submissionId', submissionId) }, signal),
    closeSubmission: (submissionId, signal) => call('reports.close', { submissionId: requireText('submissionId', submissionId) }, signal),
    printers: ({ pageSize, cursor } = {}, signal) => call('printers.list', { pageSize: requirePageSize(pageSize), ...defined({ cursor }) }, signal),
    // File locations for ferry.download and ferry.files: one output, or a listing of outputs.
    location: reportId => ({ plugin: address, location: { reportId: requireText('reportId', reportId) } }),
    outputsLocation: (sysTaskNum, scope) => ({ plugin: address, location: { ...(sysTaskNum === undefined ? {} : { sysTaskNum: int64Text('sysTaskNum', sysTaskNum) }), ...scopeArgs(scope) } }),
    states, formats
  });
}

// Native History, not the outcome text, says whether a task has ended; an unrecognised status can still be active.
const isTaskActive = task => Boolean(record(task) && task.history === false);

Object.assign(exports,{createSystemMonitor,isTaskActive});
},
"src/evidence.mjs":(load,exports)=>{
const {evidenceIdentity,createEvidenceArtifact,importHar,importEventXml,normalizeTaskParameters,materializeEvidenceDataset,compareEvidence,transformEvidence,exportEvidenceCsv,prepareEvidenceBundle} = load("src/evidence-content.mjs");

const evidenceProviders = Object.freeze({
  logs: 'FerryLogs/FerryPlugin_Logs', windows: 'FerryWindowsEvents/FerryPlugin_WindowsEvents', posting: 'FerryPostingLogs/FerryPlugin_PostingLogs',
  bo: 'FerryBOExport/FerryPlugin_BOExport', db: 'FerryDbExport/FerryPlugin_DbExport'
});
const fault = (code, message, context) => { throw Object.assign(Error(message), { code, context, typedFailure: true }); };
const exactGuid = value => typeof value === 'string' && /^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(value) && !/^0+$/.test(value.replaceAll('-', '')) ? value.replaceAll('-', '').toLowerCase() : null;
const clone = value => structuredClone(value);
const failure = error => ({ code: error.code ?? 'OPERATION_FAILED', message: error.message ?? String(error), retryable: error.retryable === true, uncertain: error.uncertain === true, ...(error.context ? { context: clone(error.context) } : {}) });
const unwrap = result => { if (!result?.ok) throw Object.assign(Error(result?.error?.message ?? 'Source operation failed'), result?.error, { typedFailure: true }); return result.value; };

function createEvidence({ ferry }) {
  const safe = async work => { try { return { ok: true, value: await work() }; } catch (error) { return { ok: false, error: failure(error) }; } };
  const call = async (plugin, operation, args, signal) => {
    const result = await ferry.pluginCall(plugin, operation, args, signal);
    if (!result.ok) return result;
    return { ok: true, value: result.value?.result ?? result.value };
  };
  function provider(plugin) {
    if (typeof plugin !== 'string' || !plugin) throw TypeError('An explicit evidence provider address is required');
    return Object.freeze({ address: plugin,
      catalog: signal => call(plugin, 'sources.list', {}, signal),
      query: (selection, signal) => call(plugin, 'query', { selection }, signal),
      detail: (selection, signal) => call(plugin, 'details', { selection }, signal),
      nearby: (selection, signal) => call(plugin, 'nearby', { selection }, signal),
      statistics: (selection, signal) => call(plugin, 'statistics', { selection }, signal),
      capture: ({ captureId, selection, signal }) => safe(async () => {
        if (!exactGuid(captureId)) fault('INVALID_REQUEST', 'Retain a nonempty capture GUID before dispatch');
        const receipt = unwrap(await call(plugin, 'capture.open', { captureId, selection }, signal));
        if (exactGuid(receipt.captureId) !== exactGuid(captureId) || receipt.ready !== true || !Array.isArray(receipt.artifacts))
          fault('INVALID_CONTRACT', 'Evidence capture did not return its complete retained identity', { plugin, captureId });
        const seen = new Set();
        for (const artifact of receipt.artifacts) {
          if (typeof artifact.representation !== 'string' || !artifact.representation || seen.has(artifact.representation) ||
            !Number.isSafeInteger(artifact.byteLength) || artifact.byteLength < 0 || !/^[a-f0-9]{64}$/.test(artifact.sha256 ?? '') ||
            exactGuid(artifact.captureId) !== exactGuid(captureId))
            fault('INVALID_CONTRACT', 'Evidence artifact has invalid identity or content facts', { plugin, captureId });
          seen.add(artifact.representation);
        }
        return { ...receipt, plugin, artifacts: receipt.artifacts.map(artifact => ({ ...artifact,
          source: { plugin, location: { captureId: receipt.captureId, representation: artifact.representation }, expectedRevision: artifact.sha256 } })) };
      }).then(result => { if (!result.ok) result.error.context = { ...result.error.context, plugin, captureId }; return result; }),
      status: (captureId, signal) => call(plugin, 'capture.status', { captureId }, signal),
      close: (captureId, signal) => safe(async () => {
        const receipt = unwrap(await call(plugin, 'capture.close', { captureId }, signal));
        if (receipt.closed !== true || exactGuid(receipt.captureId) !== exactGuid(captureId)) fault('CLEANUP_PENDING', 'Evidence capture closure was not confirmed', { plugin, captureId });
        return receipt;
      }) });
  }

  async function probe({ source, recursive = false, pageSize, sampleBytes = 0, snapshotId, signal, onCandidate }) {
    if (!source?.plugin || !source.location || !Number.isSafeInteger(sampleBytes) || sampleBytes < 0)
      fault('INVALID_REQUEST', 'Probe requires an exact Ferry source and nonnegative exact sampleBytes');
    if (sampleBytes && !exactGuid(snapshotId)) fault('INVALID_REQUEST', 'Sample acquisition requires a retained snapshot GUID');
    const selected = clone(source), sourceId = evidenceIdentity(selected), observedAt = new Date().toISOString();
    const stat = await ferry.files.stat(selected, signal);
    if (!stat.ok) return { source: selected, sourceId, observedAt, status: ({ ACCESS_DENIED: 'denied', NOT_CONFIGURED: 'unconfigured', UNSUPPORTED_OPERATION: 'unsupported', UNSUPPORTED_PLATFORM: 'unsupported', PLUGIN_UNAVAILABLE: 'unavailable', NOT_FOUND: 'missing' })[stat.error.code] ?? 'failed', complete: false, sampleRead: false, errors: [clone(stat.error)], candidates: [] };
    if (!stat.value?.exists) return { source: selected, sourceId, observedAt, status: 'missing', complete: true, sampleRead: false, errors: [], candidates: [] };
    const candidates = [], errors = [], facts = stat.value.file;
    let sampleRead = false, sample = null, listingComplete = true, candidateCount = 0, listingCoverage = null;
    const visit = async file => {
      if (file.kind === 'directory') return;
      const item = { source: { plugin: selected.plugin, location: clone(file.location) }, metadata: clone(file) };
      item.sourceId = evidenceIdentity(item.source);
      candidateCount++;
      if (sampleBytes && !sampleRead) {
        const opened = await ferry.readers.open({ source: item.source, snapshotId, signal });
        if (opened.ok) {
          const reader = opened.value;
          try {
            const bytes = unwrap(await reader.read(0, sampleBytes, signal));
            let text = null;
            try { text = new TextDecoder('utf-8', { fatal: true }).decode(bytes, { stream: bytes.length < reader.facts.byteLength }); } catch { /* Original remains a valid byte source. */ }
            sample = { sourceId: item.sourceId, snapshotId, byteLength: reader.facts.byteLength, contentSha256: reader.facts.contentSha256,
              sampledBytes: bytes.length, completeFileSample: bytes.length === reader.facts.byteLength, wholeObjectBuffering: reader.facts.wholeObjectBuffering ?? null,
              formatHint: text === null ? 'unknown-bytes' : /<(?:[\w.-]+:)?Events?\b/.test(text) ? 'windows-event-xml' : /<\?xml|<[\w:.-]+\b/.test(text) ? 'xml-records' : /^\s*\{/.test(text) ? 'json-candidate' : 'unknown-text' };
            sampleRead = true;
          } catch (error) { errors.push(failure(error)); }
          finally { const closed = await reader.close(); if (!closed.ok) { errors.push(clone(closed.error)); item.cleanupPending = true; } }
        } else { errors.push(clone(opened.error)); item.readError = clone(opened.error); }
        // A GUID is one logical acquisition. Never reuse it against another file after an attempted open.
        if (!sampleRead) sample = { sourceId: item.sourceId, snapshotId, attempted: true, readSucceeded: false };
      }
      if (onCandidate) await onCandidate(clone(item)); else candidates.push(item);
    };
    if (facts?.kind !== 'directory') await visit(facts);
    else {
      const iterator = recursive ? ferry.directories.walk({ source: selected, pageSize, kind: 'file', onError: 'continueIndependent', signal }) :
        ferry.files.entries({ plugin: selected.plugin, location: selected.location, ...(pageSize === undefined ? {} : { pageSize }), kind: 'file', recursive: false, signal });
      for await (const result of iterator) {
        if (!result.ok) { errors.push(clone(result.error)); continue; }
        await visit(result.value.file ?? result.value);
        if (sample?.attempted) sampleBytes = 0;
      }
      const completion = await iterator.completion;
      listingCoverage = clone(completion);
      listingComplete = completion.complete === true;
      for (const error of completion.errors ?? []) if (!errors.some(existing => existing.code === error.code && existing.message === error.message)) errors.push(clone(error));
    }
    return { source: selected, sourceId, observedAt, status: !listingComplete ? 'incomplete-listing' : sampleRead ? 'sample-read' : candidateCount === 0 ? 'readable-empty' : 'listed',
      complete: listingComplete, sampleRead, sample, candidates, candidateCount, errors, recursive, listingCoverage, membershipConsistency: 'live-observation' };
  }

  return Object.freeze({ providers: evidenceProviders, provider,
    logs: provider(evidenceProviders.logs), windows: provider(evidenceProviders.windows), posting: provider(evidenceProviders.posting),
    bo: provider(evidenceProviders.bo), db: provider(evidenceProviders.db),
    catalog: async signal => safe(async () => {
      const registry = unwrap(await ferry.plugins.list({}, signal));
      return { schema: 'ferry.evidence.sources/1', observedAt: new Date().toISOString(),
        providers: clone(registry.plugins), accessMeaning: 'descriptors-do-not-grant-source-read', activeLoggerConfiguration: 'not-inferred' };
    }),
    probe: options => safe(() => probe(options)),
    discover: options => safe(async () => {
      const { candidates = [], resolveConfiguration, signal, ...probeOptions } = options ?? {};
      if (!Array.isArray(candidates)) fault('INVALID_REQUEST', 'Discovery candidates must be an explicit collection');
      let resolved = [];
      if (resolveConfiguration) {
        resolved = await resolveConfiguration({ signal });
        if (!Array.isArray(resolved)) fault('INVALID_CONTRACT', 'Configuration resolver must return explicit candidates with their origin');
      }
      const outcomes = [], seen = new Set(), sampleIds = new Set();
      // Validate all sample identities before opening any reader. One retained ID
      // cannot mean acquisitions against two candidates, including after a failure.
      if (probeOptions.sampleBytes) for (const candidate of [...candidates, ...resolved]) {
        const source = candidate.source ?? candidate, sourceId = evidenceIdentity(source);
        if (seen.has(sourceId)) continue;
        seen.add(sourceId);
        const snapshot = exactGuid(candidate.snapshotId ?? probeOptions.snapshotId);
        if (!snapshot || sampleIds.has(snapshot)) fault('INVALID_REQUEST', 'Discovery samples require a distinct retained nonempty snapshot GUID per source candidate');
        sampleIds.add(snapshot);
      }
      seen.clear();
      for (const candidate of [...candidates, ...resolved]) {
        signal?.throwIfAborted();
        const source = candidate.source ?? candidate, id = evidenceIdentity(source);
        if (seen.has(id)) { outcomes.find(outcome => outcome.sourceId === id).origins.push(clone(candidate.origin ?? { kind: 'explicit-selection' })); continue; }
        seen.add(id);
        const outcome = await safe(() => probe({ ...probeOptions, source, signal,
          // Callers supply one retained sample identity per candidate; there is no hidden fresh-ID retry.
          snapshotId: candidate.snapshotId ?? probeOptions.snapshotId }));
        const result = outcome.ok ? outcome.value : { source: clone(source), sourceId: id, complete: false, status: 'failed', sampleRead: false, errors: [outcome.error], candidates: [] };
        outcomes.push({ ...result, origin: clone(candidate.origin ?? { kind: 'explicit-selection' }), origins: [clone(candidate.origin ?? { kind: 'explicit-selection' })] });
      }
      return { schema: 'ferry.evidence.discovery/1', outcomes, complete: outcomes.every(outcome => outcome.complete), configurationResolved: !!resolveConfiguration };
    }),
    artifact: createEvidenceArtifact, importHar, importEventXml, normalizeTaskParameters, dataset: materializeEvidenceDataset, compare: compareEvidence, transform: transformEvidence,
    csv: exportEvidenceCsv, prepareBundle: prepareEvidenceBundle,
    bundle: ({ plugin, requestId, prepared, manifestSource, pageSize, signal }) => safe(async () => {
      if (!exactGuid(requestId) || !prepared?.manifestArtifact || !manifestSource?.plugin || !manifestSource.location)
        fault('INVALID_REQUEST', 'Bundle needs a retained archive request GUID and explicitly staged manifest source');
      const currentManifest = createEvidenceArtifact({ document: prepared.manifest, fileName: 'evidence-manifest.json' });
      if (currentManifest.sha256 !== prepared.manifestArtifact.sha256 || currentManifest.byteLength !== prepared.manifestArtifact.byteLength)
        fault('CONFLICT', 'Prepared bundle manifest changed after its byte artifact was created');
      let archive;
      try {
        const entries = [...prepared.entries, { entryName: 'evidence-manifest.json', kind: 'file', source: clone(manifestSource) }];
        archive = unwrap(await ferry.archives.create({ plugin, requestId, entries, signal }));
        if (exactGuid(archive.archiveId) !== exactGuid(requestId) || !Number.isSafeInteger(archive.byteLength) || archive.byteLength < 0 || !/^[a-f0-9]{64}$/.test(archive.sha256 ?? ''))
          fault('INVALID_CONTRACT', 'Finished archive receipt differs from the retained request or lacks exact content facts');
        const expected = new Map(prepared.manifest.entries.map(entry => [entry.entryName, entry]));
        expected.set('evidence-manifest.json', prepared.manifestArtifact);
        // Verify bytes captured inside the finished archive. A preflight stat or
        // source-reader check alone leaves a race before archive construction.
        const iterator = ferry.files.entries({ plugin, location: { archiveId: archive.archiveId, view: 'entry', path: '' },
          recursive: true, kind: 'file', ...(pageSize === undefined ? {} : { pageSize }), signal });
        const seen = new Set();
        for await (const result of iterator) {
          const file = unwrap(result), name = file.location?.path, facts = expected.get(name);
          if (!facts || seen.has(name) || file.byteLength !== facts.byteLength || file.provider?.verified !== true || file.provider.contentSha256 !== facts.sha256)
            fault('INTEGRITY', 'Finished archive does not match its declared evidence bytes', { entryName: name });
          seen.add(name);
        }
        const completion = await iterator.completion;
        if (!completion.complete || seen.size !== expected.size) fault('INTEGRITY', 'Finished evidence archive inventory is incomplete', { completion });
        return { ...archive, plugin, bundleVerified: true, evidenceComplete: prepared.manifest.complete, manifestSha256: prepared.manifestArtifact.sha256 };
      } catch (error) { error.context = { ...error.context, plugin, requestId, ...(archive ? { archive: clone(archive) } : {}) }; throw error; }
    }) });
}

Object.assign(exports,{evidenceProviders,createEvidence});
},
"src/evidence-content.mjs":(load,exports)=>{
const {sha256} = load("src/sha256.mjs");

// Content operations borrow supplied content. They perform no source I/O or upload.
const encoder = new TextEncoder();
const fail = (code, message) => { throw Object.assign(Error(message), { code, typedFailure: true }); };
const own = (object, key) => Object.hasOwn(object, key);
const object = value => value !== null && typeof value === 'object' && !Array.isArray(value);

function canonicalEvidence(value) {
  const active = new Set();
  function visit(current) {
    if (current === null) return 'null';
    if (typeof current === 'bigint') fail('INVALID_CONTENT', 'Encode long and decimal values as exact text with an explicit schema; BigInt must not alias a JSON string identity');
    if (typeof current === 'number') {
      if (!Number.isFinite(current) || Number.isInteger(current) && !Number.isSafeInteger(current))
        fail('LOSSY_VALUE', 'Evidence numbers must be finite and integral values must be exact; supply long/decimal text with its schema');
      return JSON.stringify(current);
    }
    if (typeof current === 'string' || typeof current === 'boolean') return JSON.stringify(current);
    if (typeof current !== 'object' || current instanceof Date || current instanceof Uint8Array)
      fail('INVALID_CONTENT', 'Evidence needs explicit JSON values; retain dates and binary values in their declared representation');
    if (active.has(current)) fail('INVALID_CONTENT', 'Evidence contains a cycle');
    active.add(current);
    let result;
    if (Array.isArray(current)) {
      for (let index = 0; index < current.length; index++) if (!own(current, index)) fail('INVALID_CONTENT', 'Sparse evidence arrays are not supported');
      result = '[' + current.map(visit).join(',') + ']';
    } else {
      const prototype = Object.getPrototypeOf(current);
      if (prototype !== Object.prototype && prototype !== null) fail('INVALID_CONTENT', 'Evidence objects must be plain records');
      result = '{' + Object.keys(current).sort().map(key => JSON.stringify(key) + ':' + visit(current[key])).join(',') + '}';
    }
    active.delete(current);
    return result;
  }
  return visit(value);
}

function evidenceIdentity(source) {
  if (!object(source)) fail('INVALID_SOURCE', 'An explicit evidence source is required');
  return sha256(encoder.encode(canonicalEvidence(source)));
}

function createEvidenceArtifact({ document, fileName = 'evidence.json' }) {
  if (typeof fileName !== 'string' || !fileName) fail('INVALID_CONTENT', 'Artifact filename is required');
  const text = canonicalEvidence(document), bytes = encoder.encode(text + '\n');
  return Object.freeze({ fileName, byteLength: bytes.length, sha256: sha256(bytes), representation: 'ferry.evidence.json/1',
    read: async (offset, length, signal) => {
      signal?.throwIfAborted();
      if (!Number.isSafeInteger(offset) || offset < 0 || !Number.isSafeInteger(length) || length < 1)
        fail('INVALID_REQUEST', 'Artifact reads require a nonnegative exact offset and positive exact length');
      return bytes.slice(offset, Math.min(bytes.length, offset + length));
    } });
}

function importHar(text, { source, originalSha256 } = {}) {
  if (typeof text !== 'string') fail('INVALID_CONTENT', 'HAR content must be text');
  let input;
  try { input = JSON.parse(text); } catch { fail('PARSE_FAILURE', 'HAR is not valid JSON'); }
  if (!Array.isArray(input?.log?.entries)) fail('PARSE_FAILURE', 'HAR must contain log.entries');
  canonicalEvidence(input); // Refuse a parsed unsafe integer rather than silently exporting its rounded value.
  const hash = originalSha256 ?? sha256(encoder.encode(text));
  if (!/^[a-f0-9]{64}$/.test(hash)) fail('INVALID_CONTENT', 'Original SHA-256 must be exact lowercase hexadecimal');
  const origin = source ?? { kind: 'supplied-content', format: 'har' };
  const sourceId = evidenceIdentity(origin);
  const records = input.log.entries.map((entry, index) => {
    if (!object(entry?.request) || !object(entry?.response) || typeof entry.request.url !== 'string' || typeof entry.request.method !== 'string')
      fail('PARSE_FAILURE', 'HAR entry is missing its request/response contract');
    return { sourceId, originalSha256: hash, ordinal: String(index + 1), identity: sourceId + ':' + hash + ':' + (index + 1),
      method: entry.request.method, url: entry.request.url, status: entry.response.status ?? null,
      startedText: entry.startedDateTime ?? null, durationMs: entry.time ?? null,
      request: structuredClone(entry.request), response: structuredClone(entry.response), timings: structuredClone(entry.timings ?? null),
      originalEntry: structuredClone(entry) };
  });
  return { schema: 'ferry.evidence.har/1', source: structuredClone(origin), sourceId, originalSha256: hash,
    originalRepresentation: originalSha256 ? 'caller-asserted-original-hash' : 'supplied-text-utf8',
    complete: true, records, coverage: { part: 'supplied-HAR', complete: true, records: records.length, uploaded: false } };
}

function xmlDocument(xml, parseXml) {
  if (typeof xml !== 'string') fail('INVALID_CONTENT', 'XML content must be text');
  // Inspect real declarations, without rejecting the same text inside a comment or CDATA.
  const declarations = xml.replace(/<!--[\s\S]*?-->|<!\[CDATA\[[\s\S]*?\]\]>/g, '');
  if (/<!DOCTYPE|<!ENTITY/i.test(declarations)) fail('UNSUPPORTED_FORMAT', 'Evidence XML must not contain DTD or entity declarations');
  const parse = parseXml ?? (globalThis.DOMParser ? value => new globalThis.DOMParser().parseFromString(value, 'application/xml') : null);
  if (!parse) fail('CODEC_UNAVAILABLE', 'An XML DOM parser is required in this runtime; supply parseXml or use the native codec');
  const document = parse(xml);
  const root = document?.documentElement;
  // Chromium can retain the attempted root and insert an XHTML parsererror.
  // Restrict markers to document/root children so a recorded UserData element
  // with that name does not become a false parser failure.
  const errorNamespaces = new Set(['http://www.mozilla.org/newlayout/xml/parsererror.xml', 'http://www.w3.org/1999/xhtml']);
  const errorMarkers = Array.from(document?.getElementsByTagNameNS?.('*', 'parsererror') ?? []).some(node => errorNamespaces.has(node.namespaceURI) && (node.parentNode === document || node.parentNode === root));
  if (!root || root.localName === 'parsererror' || errorMarkers)
    fail('PARSE_FAILURE', 'Evidence XML is not a valid document');
  return document;
}
const children = element => Array.from(element?.childNodes ?? []).filter(node => node.nodeType === 1);
const child = (element, name) => children(element).find(node => node.localName === name);
const textOf = (element, name) => child(element, name)?.textContent ?? null;

function importEventXml(xml, { source, originalSha256, parseXml, serializeXml } = {}) {
  const document = xmlDocument(xml, parseXml), root = document.documentElement;
  const events = root.localName === 'Event' ? [root] : root.localName === 'Events' ? children(root) : null;
  if (!events || events.some(event => event.localName !== 'Event')) fail('UNSUPPORTED_FORMAT', 'Expected Windows Event or Events XML; EVTX bytes need a qualified binary codec');
  const hash = originalSha256 ?? sha256(encoder.encode(xml));
  if (!/^[a-f0-9]{64}$/.test(hash)) fail('INVALID_CONTENT', 'Original SHA-256 must be exact lowercase hexadecimal');
  const origin = source ?? { kind: 'supplied-content', format: 'windows-event-xml' }, sourceId = evidenceIdentity(origin);
  const serialize = serializeXml ?? (globalThis.XMLSerializer ? element => new globalThis.XMLSerializer().serializeToString(element) : null);
  const records = events.map((event, index) => {
    const system = child(event, 'System');
    if (!system) fail('PARSE_FAILURE', 'Event has no System metadata');
    const eventData = child(event, 'EventData'), userData = child(event, 'UserData'), rendering = child(event, 'RenderingInfo');
    const fields = [];
    for (const [position, data] of children(eventData).entries()) fields.push({ name: data.getAttribute('Name') || 'Value ' + (position + 1), value: data.textContent });
    const positioned = (elements, prefix) => {
      const positions = new Map();
      return elements.map(element => {
        const name = '{' + (element.namespaceURI ?? '') + '}' + element.localName, ordinal = (positions.get(name) ?? 0) + 1;
        positions.set(name, ordinal); return { element, path: prefix + name + '[' + ordinal + ']' };
      });
    };
    const pending = positioned(children(userData), '').reverse();
    while (pending.length) {
      const { element, path } = pending.pop(), nodes = children(element);
      if (!nodes.length) fields.push({ name: 'UserData/' + path, value: element.textContent });
      for (const attribute of Array.from(element.attributes ?? [])) if (attribute.namespaceURI !== 'http://www.w3.org/2000/xmlns/')
        fields.push({ name: 'UserData/' + path + '/@{' + (attribute.namespaceURI ?? '') + '}' + attribute.localName, value: attribute.value });
      for (const item of positioned(nodes, path + '/').reverse()) pending.push(item);
    }
    const message = textOf(rendering, 'Message');
    return { sourceId, originalSha256: hash, ordinal: String(index + 1), identity: sourceId + ':' + hash + ':' + (index + 1),
      eventRecordIdText: textOf(system, 'EventRecordID'), eventIdText: textOf(system, 'EventID'), channel: textOf(system, 'Channel'),
      machine: textOf(system, 'Computer'), provider: child(system, 'Provider')?.getAttribute('Name') ?? null,
      timeText: child(system, 'TimeCreated')?.getAttribute('SystemTime') ?? null, levelText: textOf(system, 'Level'),
      activityId: child(system, 'Correlation')?.getAttribute('ActivityID') ?? null,
      relatedActivityId: child(system, 'Correlation')?.getAttribute('RelatedActivityID') ?? null,
      message, messageStatus: message ? 'available' : 'not-recorded', fields,
      eventXml: serialize ? serialize(event) : null, eventXmlRepresentation: serialize ? 'serialized-event-element' : 'unavailable' };
  });
  return { schema: 'ferry.evidence.windows-event-xml/1', source: structuredClone(origin), sourceId, originalSha256: hash,
    originalRepresentation: originalSha256 ? 'caller-asserted-original-hash' : 'supplied-text-utf8',
    complete: true, originalXml: xml, records, coverage: { part: 'supplied-Event-XML', complete: true, records: records.length, uploaded: false } };
}

function normalizeTaskParameters(rows) {
  if (!Array.isArray(rows)) fail('INVALID_CONTENT', 'Task parameter rows must be an explicit collection');
  const slots = ['ParamCharacter', 'ParamLogical', 'ParamInteger', 'ParamLong', 'ParamDecimal', 'ParamDate', 'ParamToken'];
  const declared = { string: 'ParamCharacter', character: 'ParamCharacter', nvarchar: 'ParamCharacter', boolean: 'ParamLogical', bool: 'ParamLogical', bit: 'ParamLogical',
    int: 'ParamInteger', int32: 'ParamInteger', integer: 'ParamInteger', long: 'ParamLong', int64: 'ParamLong', decimal: 'ParamDecimal', numeric: 'ParamDecimal',
    date: 'ParamDate', datetime: 'ParamDate' };
  return rows.map(row => {
    if (!object(row)) fail('INVALID_CONTENT', 'Task parameter must be a record');
    canonicalEvidence(row);
    const originalType = row.ParamDataType ?? '', type = String(originalType).replace(/^System\./i, '').trim().toLowerCase();
    const originalSlots = slots.filter(slot => own(row, slot)).map(slot => ({ slot, value: structuredClone(row[slot]), isNull: row[slot] === null }));
    let selected = declared[type], resolution = selected ? (own(row, selected) ? 'declared' : 'missing-slot') : 'unknown';
    if (!selected) {
      const populated = originalSlots.filter(slot => !slot.isNull);
      if (populated.length === 1) { selected = populated[0].slot; resolution = type ? 'unknown-type-inferred' : 'inferred'; }
      else if (populated.length > 1) resolution = 'ambiguous';
    }
    return { name: row.ParamName ?? null, label: row.ParamLabel ?? null, originalType, resolution, selectedSlot: selected ?? null,
      value: selected && own(row, selected) ? structuredClone(row[selected]) : null, originalSlots, original: structuredClone(row) };
  });
}

function materializeEvidenceDataset(model) {
  if (model?.schema !== 'ferry.evidence.dataset/1' || !Array.isArray(model.tables) || !Array.isArray(model.columns) || !Array.isArray(model.cells))
    fail('INVALID_CONTENT', 'Expected a typed Ferry native dataset evidence page');
  canonicalEvidence(model);
  const tables = new Map();
  for (const table of model.tables) {
    if (typeof table.name !== 'string' || !table.name || tables.has(table.name) || !Number.isSafeInteger(table.rowCount) || table.rowCount < 0)
      fail('INVALID_CONTENT', 'Dataset table identity or row count is invalid');
    tables.set(table.name, { ...structuredClone(table), columns: [], rows: Array.from({ length: table.rowCount }, (_, row) => ({ row, cells: Object.create(null) })) });
  }
  for (const column of model.columns) {
    const table = tables.get(column.table);
    if (!table || typeof column.name !== 'string' || table.columns.some(value => value.name === column.name)) fail('INVALID_CONTENT', 'Unknown or duplicate dataset column');
    table.columns.push(structuredClone(column));
  }
  for (const cell of model.cells) {
    const table = tables.get(cell.table), row = table?.rows[cell.row];
    if (!row || !Number.isSafeInteger(cell.row) || cell.row < 0 || !table.columns.some(column => column.name === cell.column) || own(row.cells, cell.column) || typeof cell.isNull !== 'boolean' || typeof cell.valueType !== 'string' || (cell.isNull ? cell.valueText !== null : typeof cell.valueText !== 'string'))
      fail('INVALID_CONTENT', 'Dataset cell identity, type or nullness is invalid');
    Object.defineProperty(row.cells, cell.column, { value: structuredClone(cell), enumerable: true });
  }
  return { schema: 'ferry.evidence.materialized-dataset/1', tables: [...tables.values()], typeAuthority: model.typeAuthority,
    timeSemantics: model.timeSemantics, interpretation: 'exact typed cell facts; values are not silently converted to JavaScript numbers or UTC' };
}

function compareEvidence(left, right) {
  canonicalEvidence(left); canonicalEvidence(right);
  const differences = [], pending = [{ left, right, path: '', leftPresent: true, rightPresent: true }];
  while (pending.length) {
    const item = pending.pop(), a = item.left, b = item.right;
    if (!item.leftPresent || !item.rightPresent) { differences.push(item); continue; }
    if (Object.is(a, b)) continue;
    const arrays = Array.isArray(a) && Array.isArray(b), records = object(a) && object(b);
    if (arrays || records) {
      const keys = [...new Set([...Object.keys(a), ...Object.keys(b)])].sort();
      for (const key of keys.reverse()) pending.push({ left: a[key], right: b[key], path: item.path + '/' + key.replaceAll('~', '~0').replaceAll('/', '~1'), leftPresent: own(a, key), rightPresent: own(b, key) });
    } else differences.push(item);
  }
  return { schema: 'ferry.evidence.comparison/1', policy: 'explicit-json-values-and-array-position', complete: true,
    equal: differences.length === 0, leftSha256: sha256(encoder.encode(canonicalEvidence(left))), rightSha256: sha256(encoder.encode(canonicalEvidence(right))),
    differences: differences.map(item => ({ path: item.path, leftPresent: item.leftPresent, rightPresent: item.rightPresent,
      ...(item.leftPresent ? { left: item.left } : {}), ...(item.rightPresent ? { right: item.right } : {}) })) };
}

function transformEvidence(document, { recipe, transform }) {
  if (!object(recipe) || typeof transform !== 'function') fail('INVALID_REQUEST', 'An explicit transformation recipe and function are required');
  const originalSha256 = sha256(encoder.encode(canonicalEvidence(document))), result = transform(structuredClone(document));
  const derivativeSha256 = sha256(encoder.encode(canonicalEvidence(result)));
  return { schema: 'ferry.evidence.derivative/1', originalSha256, derivativeSha256, recipe: structuredClone(recipe), document: result };
}

function exportEvidenceCsv(rows, { columns, spreadsheetSafe = true } = {}) {
  if (!Array.isArray(rows) || !Array.isArray(columns) || columns.some(column => typeof column !== 'string') || new Set(columns).size !== columns.length)
    fail('INVALID_REQUEST', 'CSV needs explicit rows and unique scalar column names');
  const cell = value => {
    if (value !== null && value !== undefined && !['string', 'number', 'boolean', 'bigint'].includes(typeof value)) fail('INVALID_CONTENT', 'CSV is a scalar projection; nested evidence needs a structured representation');
    if (value !== undefined) canonicalEvidence(value);
    let text = value == null ? '' : String(value);
    if (spreadsheetSafe && /^\s*[=+@-]/.test(text)) text = "'" + text;
    return '"' + text.replaceAll('"', '""') + '"';
  };
  return { text: [columns.map(cell).join(','), ...rows.map(row => columns.map(column => cell(row[column])).join(','))].join('\r\n'),
    projection: { columns: [...columns], nullAndMissing: 'empty-cell', spreadsheetSafe, originalValuesUnchanged: true } };
}

function prepareEvidenceBundle({ entries, outcomes, selection, generatedAt }) {
  if (!Array.isArray(entries) || !Array.isArray(outcomes) || !object(selection) || typeof generatedAt !== 'string')
    fail('INVALID_REQUEST', 'Bundle requires explicit entries, outcomes, selection and generation time');
  const names = new Set();
  for (const entry of entries) {
    if (typeof entry.entryName !== 'string' || !entry.entryName || names.has(entry.entryName) || entry.entryName === 'evidence-manifest.json' ||
      !entry.source?.plugin || !object(entry.source.location) || !Number.isSafeInteger(entry.byteLength) || entry.byteLength < 0 || !/^[a-f0-9]{64}$/.test(entry.sha256 ?? ''))
      fail('INVALID_REQUEST', 'Bundle entries need unique names, exact Ferry sources and retained immutable content facts');
    names.add(entry.entryName);
  }
  const manifest = { schema: 'ferry.evidence.bundle/1', generatedAt, selection: structuredClone(selection),
    consistency: 'independent-captures', complete: outcomes.every(outcome => outcome.complete === true && outcome.ok === true),
    entries: entries.map(entry => ({ entryName: entry.entryName, source: structuredClone(entry.source), byteLength: entry.byteLength, sha256: entry.sha256 })),
    outcomes: structuredClone(outcomes) };
  return { manifest, manifestArtifact: createEvidenceArtifact({ document: manifest, fileName: 'evidence-manifest.json' }),
    entries: entries.map(entry => ({ entryName: entry.entryName, kind: 'file', source: structuredClone(entry.source) })) };
}

Object.assign(exports,{canonicalEvidence,evidenceIdentity,createEvidenceArtifact,importHar,importEventXml,normalizeTaskParameters,materializeEvidenceDataset,compareEvidence,transformEvidence,exportEvidenceCsv,prepareEvidenceBundle});
},
"src/readers.mjs":(load,exports)=>{
const {sha256} = load("src/sha256.mjs");
const {intentDigest} = load("src/io-contract.mjs");

const safeLength = n => Number.isSafeInteger(n) && n >= 0;
const hex = /^[a-f0-9]{64}$/;
const normalizedGuid = value => typeof value === 'string' && /^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(value) ? value.replaceAll('-', '').toLowerCase() : null;
const fault = (code, message, context) => { throw Object.assign(Error(message), { code, typedFailure: true, context }); };
const freeze = value => {
  if (value && typeof value === 'object') { for (const child of Object.values(value)) freeze(child); Object.freeze(value); }
  return value;
};
function validateRange(answer, offset, length, facts, { requireBytesRead = true, strictRevision = false } = {}) {
  const bytes = answer?.bytes, result = answer?.result;
  if (!(bytes instanceof Uint8Array) || bytes.length !== length || result?.offset !== offset ||
    requireBytesRead && result?.bytesRead !== bytes.length || sha256(bytes) !== result?.sha256 ||
    (strictRevision ? result?.revision !== facts.revision : (result?.revision ?? null) !== (facts.revision ?? null)) ||
    facts.contentSha256 && result?.contentSha256 !== facts.contentSha256)
    fault('INTEGRITY', 'Captured source returned an invalid range');
  return bytes;
}

function createReaders({ invoke, resultOf }) {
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

Object.assign(exports,{safeLength,validateRange,createReaders});
},
"src/io-contract.mjs":(load,exports)=>{
const {sha256} = load("src/sha256.mjs");

const ioContractVersion = 1;
const ioCollections = Object.freeze({
  ioOperations: ['operation', 'route'],
  ioPolicies: ['operation', 'policyKind', 'value'],
  ioConditions: ['operation', 'tokenKind', 'enforcementPoint'],
  ioMetadata: ['field'],
  ioRelations: ['relation', 'evidenceKind']
});

// Typed, length-delimited UTF-8 records preserve null/absence and case. Object
// fields use ordinal UTF-16 ordering; arrays retain order; -0 normalizes to 0.
function canonicalIntent(value) {
  const encoder = new TextEncoder();
  const record = (tag, text) => `${tag}${encoder.encode(text).length}:${text}`;
  const visit = item => {
    if (item === null) return 'n0:';
    if (typeof item === 'string') return record('s', item);
    if (typeof item === 'boolean') return item ? 'b1:1' : 'b1:0';
    if (typeof item === 'number') {
      if (!Number.isFinite(item) || Number.isInteger(item) && !Number.isSafeInteger(item))
        throw new TypeError('I/O facts require exactly representable numbers');
      if (Number.isInteger(item)) return record('d', String(item));
      const bytes = new Uint8Array(8);
      new DataView(bytes.buffer).setFloat64(0, item, false);
      return record('f', [...bytes].map(byte => byte.toString(16).padStart(2, '0')).join(''));
    }
    if (Array.isArray(item)) return record('a', item.map(visit).join(''));
    if (item && Object.getPrototypeOf(item) === Object.prototype)
      return record('o', Object.keys(item).sort().map(key => visit(key) + visit(item[key])).join(''));
    throw new TypeError('I/O facts must contain only typed JSON values');
  };
  return encoder.encode(visit(value));
}
const intentDigest = value => sha256(canonicalIntent(value));

function validateIoDescriptor(descriptor) {
  if (descriptor.ioContractVersion === undefined) {
    if (Object.keys(ioCollections).some(name => descriptor[name]?.length))
      throw new TypeError('I/O semantics require a descriptor version');
    return descriptor;
  }
  if (descriptor.ioContractVersion !== ioContractVersion) throw new TypeError('Unsupported I/O descriptor version');
  for (const [collection, keys] of Object.entries(ioCollections)) {
    const rows = descriptor[collection];
    if (!Array.isArray(rows)) throw new TypeError(`Missing ${collection}`);
    const seen = new Set();
    for (const row of rows) {
      if (!row || typeof row !== 'object' || Array.isArray(row)) throw new TypeError(`Invalid ${collection} row`);
      for (const value of Object.values(row)) {
        if (value !== null && !['string', 'boolean', 'number'].includes(typeof value))
          throw new TypeError(`Non-scalar ${collection} cell`);
        canonicalIntent(value);
      }
      if (keys.some(key => typeof row[key] !== 'string' || !row[key])) throw new TypeError(`Missing ${collection} identity`);
      const id = intentDigest(keys.map(key => row[key]));
      if (seen.has(id)) throw new TypeError(`Duplicate ${collection} identity`);
      seen.add(id);
      if ('support' in row && !['supported', 'unavailable', 'unknown'].includes(row.support))
        throw new TypeError(`Invalid ${collection} support`);
      if ('atomic' in row && row.atomic !== null && typeof row.atomic !== 'boolean')
        throw new TypeError('Atomic must be boolean or null');
    }
  }
  return descriptor;
}

Object.assign(exports,{ioContractVersion,ioCollections,canonicalIntent,intentDigest,validateIoDescriptor});
},
"src/verification.mjs":(load,exports)=>{
const {createSha256} = load("src/sha256.mjs");
const {safeLength} = load("src/readers.mjs");

function createVerification({ readers, resultOf }) {
  async function hash(options = {}) {
    const { reader: borrowed, requestedChunkBytes, signal } = options;
    if (!safeLength(requestedChunkBytes) || requestedChunkBytes < 1)
      return { ok: false, error: { code: 'INVALID_REQUEST', message: 'Positive requestedChunkBytes required', retryable: false, uncertain: false } };
    const acquired = borrowed ? { ok: true, value: borrowed } : await readers.open(options);
    if (!acquired.ok) return acquired;
    const reader = acquired.value;
    const result = await resultOf(async () => {
      if (signal?.aborted) throw Object.assign(Error('Verification canceled'), { code: 'ABORTED', typedFailure: true });
      const digest = createSha256();
      for (let offset = 0; offset < reader.facts.byteLength;) {
        const count = Math.min(requestedChunkBytes, reader.facts.byteLength - offset);
        const range = await reader.read(offset, count, signal);
        if (!range.ok) throw Object.assign(Error(range.error.message), range.error, { typedFailure: true });
        digest.update(range.value); offset += count;
      }
      const sha256 = digest.digest();
      if (sha256 !== reader.facts.contentSha256) throw Object.assign(Error('Captured whole-file hash mismatch'), { code: 'INTEGRITY' });
      return { ...reader.facts, sha256 };
    });
    if (!borrowed) {
      const closed = await reader.close();
      if (!closed.ok) {
        const cleanup = { cleanupPending: true, cleanupErrors: [{ ...closed.error, snapshotId: reader.facts.snapshotId }] };
        if (result.ok) Object.assign(result.value, cleanup);
        else result.error.context = { ...result.error.context, ...cleanup };
      }
    }
    return result;
  }
  async function verify(options = {}) {
    const measured = await hash(options);
    if (!measured.ok) return measured;
    const expected = options.expected;
    if (!expected || expected.byteLength !== measured.value.byteLength || expected.sha256 !== measured.value.sha256)
      return { ok: false, error: { code: 'INTEGRITY', message: 'Expected content differs from capture', retryable: false,
        uncertain: false, context: { measured: measured.value, expected } } };
    return measured;
  }
  async function compare({ left, right, requestedChunkBytes, signal } = {}) {
    const a = await hash({ ...left, requestedChunkBytes, signal });
    if (!a.ok) return a;
    const b = await hash({ ...right, requestedChunkBytes, signal });
    if (!b.ok) { b.error.context = { ...b.error.context, left: a.value }; return b; }
    return { ok: true, value: { equal: a.value.byteLength === b.value.byteLength && a.value.sha256 === b.value.sha256,
      left: a.value, right: b.value } };
  }
  return { hash, verify, compare };
}

Object.assign(exports,{createVerification});
},
"src/iteration.mjs":(load,exports)=>{
const {intentDigest} = load("src/io-contract.mjs");

const failure = (code, message) => ({ ok: false, error: { code, message, retryable: false, uncertain: false } });
function createIteration({ list }) {
  function pages(options = {}) {
    const { signal, checkpoint, ...selection } = options;
    const fixed = structuredClone(selection);
    const selectionDigest = intentDigest(fixed);
    let resolve, started = false, finished = false;
    const completion = new Promise(done => { resolve = done; });
    let cursor = checkpoint?.cursor ?? fixed.cursor ?? null;
    const errors = [], seen = new Set();
    // A provider page may be whole yet still omit native entries it cannot address. Keep the
    // first such report so a finished iteration is never mistaken for a complete inventory.
    let omission = null;
    const finish = complete => {
      if (!finished) { finished = true; resolve({ complete, selectionDigest, checkpoint: { selectionDigest, cursor, complete }, errors,
        ...(omission && { incomplete: true, incompleteReason: omission.incompleteReason ?? null, omittedEntries: omission.omittedEntries ?? null }) }); }
    };
    async function* run() {
      try {
        if (checkpoint && checkpoint.selectionDigest !== selectionDigest) {
          const error = failure('CONFLICT', 'Listing checkpoint belongs to another selection');
          errors.push(error.error); yield error; return;
        }
        if (checkpoint?.complete === true) { finish(true); return; }
        while (true) {
          if (signal?.aborted) { const error = failure('ABORTED', 'Listing canceled'); errors.push(error.error); yield error; return; }
          if (cursor !== null) seen.add(cursor);
          const page = await list({ ...fixed, cursor }, signal);
          if (!page.ok) { errors.push(page.error); yield page; return; }
          if (!Array.isArray(page.value?.files)) {
            const error = failure('INVALID_CONTRACT', 'Listing omitted its entries'); errors.push(error.error); yield error; return;
          }
          const next = page.value.nextCursor ?? null;
          if (next !== null && (typeof next !== 'string' || !next || seen.has(next))) {
            const error = failure('INVALID_CONTRACT', 'Listing cursor did not advance'); errors.push(error.error); yield error; return;
          }
          if (page.value.incomplete === true) omission ??= page.value;
          const pageCursor = cursor;
          cursor = next;
          yield { ...page, checkpoint: { selectionDigest, cursor: pageCursor, nextCursor: next } };
          if (cursor === null) { finish(true); return; }
        }
      } catch (cause) {
        const error = failure(cause.code ?? 'OPERATION_FAILED', cause.message ?? String(cause));
        errors.push(error.error); yield error;
      } finally { finish(false); }
    }
    const iterator = run();
    // Explicit return also settles an iterator that was never started.
    return { completion, [Symbol.asyncIterator]() { return this; },
      next(...args) { started = true; return iterator.next(...args); },
      async return(value) { if (!started) finish(false); return iterator.return(value); },
      async throw(error) { finish(false); return iterator.throw(error); }
    };
  }
  function entries(options = {}) {
    const source = pages(options);
    let checkpoint = options.checkpoint, first = true, entryError;
    let resolve;
    const completion = new Promise(done => { resolve = done; });
    const finish = async () => {
      const result = await source.completion;
      resolve({ ...result, complete: result.complete && !entryError,
        checkpoint: { ...(checkpoint ?? result.checkpoint), complete: result.complete && !entryError },
        errors: entryError ? [...result.errors, entryError] : result.errors });
    };
    async function* run() {
      try {
        for await (const page of source) {
          if (!page.ok) { yield page; return; }
          const pageDigest = intentDigest(page.value.files);
          const offset = first ? options.checkpoint?.entryOffset ?? 0 : 0;
          if (!Number.isSafeInteger(offset) || offset < 0 || offset > page.value.files.length ||
              (first && options.checkpoint?.pageDigest && options.checkpoint.pageDigest !== pageDigest)) {
            const result = failure('CONFLICT', 'Partially consumed listing page changed; checkpoint cannot skip entries');
            entryError = result.error; yield result; return;
          }
          first = false;
          for (let index = offset; index < page.value.files.length; index++) {
            checkpoint = { selectionDigest: page.checkpoint.selectionDigest, cursor: page.checkpoint.cursor, pageDigest, entryOffset: index + 1 };
            yield { ok: true, value: page.value.files[index] };
          }
          checkpoint = { selectionDigest: page.checkpoint.selectionDigest, cursor: page.checkpoint.nextCursor };
        }
      } finally { await source.return(); await finish(); }
    }
    const iterator = run();
    return { completion, [Symbol.asyncIterator]() { return this; },
      next: (...args) => iterator.next(...args),
      async return(value) { await source.return(); const result = await iterator.return(value); await finish(); return result; },
      async throw(error) { await source.return(); await finish(); return iterator.throw(error); } };
  }
  return { pages, entries };
}

Object.assign(exports,{createIteration});
},
"src/io.mjs":(load,exports)=>{
const failure = (code, message, context) => { throw Object.assign(Error(message), { code, typedFailure: true, context }); };
const propagate = result => {
  if (!result.ok) throw Object.assign(Error(result.error.message), result.error, { typedFailure: true });
  return result.value;
};
function createIo({ invoke, resultOf, readers, upload, transfers }) {
  const call = async (operation, options = {}) => {
    const { signal, ...args } = options;
    return (await invoke(operation, args, undefined, signal)).result;
  };
  const operations = Object.fromEntries(['plan', 'status', 'list', 'advance', 'reconcile', 'cancel', 'close', 'cleanup'].map(name =>
    [name, options => resultOf(async () => {
      if (name === 'plan' && (await call('settings.effective', { signal: options?.signal })).ioContractVersion !== 1)
        failure('UNSUPPORTED_OPERATION', 'Installed host lacks I/O extension 1');
      return call(`io.${name}`, options);
    })]));
  const run = operation => async (options = {}) => {
    const { requestId, signal, mode = 'start', onProgress, ...facts } = options;
    let state, reader;
    const outcome = await resultOf(async () => {
      if (!/^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(requestId ?? ''))
        failure('INVALID_REQUEST', 'Caller-retained request GUID is required');
      if (!['start', 'resume'].includes(mode)) failure('INVALID_REQUEST', 'mode must be start or resume');
      if (['copy', 'move'].includes(operation) && (!Number.isSafeInteger(facts.requestedChunkBytes) || facts.requestedChunkBytes < 1))
        failure('INVALID_REQUEST', 'Positive requestedChunkBytes required');
      const intent = structuredClone({ ...facts, operation });
      const settings = await call('settings.effective', { signal });
      if (settings.ioContractVersion !== 1) failure('UNSUPPORTED_OPERATION', 'Installed host lacks I/O extension 1');
      state = await call('io.begin', { requestId, intent, mode, ioContractVersion: 1, signal });
      while (!['complete', 'partial', 'cancelled', 'closed', 'unknown'].includes(state.phase)) {
        if (signal?.aborted) failure('ABORTED', 'Driver stopped; retained operation remains available for status', { operation: state });
        const previousPhase = state.phase, previousSequence = state.checkpointSequence;
        if (['captureIntent', 'removalIntent', 'mutationIntent', 'metadataIntent'].includes(state.phase)) {
          state = await call('io.reconcile', { requestId, signal });
          if (state.phase === previousPhase) failure('RECOVERY_REQUIRED', 'Original effect remains unresolved', { operation: state });
          continue;
        }
        if (state.phase === 'transfer') {
          state = await call('io.advance', { requestId, signal });
          if (state.phase !== 'uploadIntent') failure('INVALID_CONTRACT', 'Coordinator did not reserve upload intent', { operation: state });
          continue;
        }
        if (state.phase === 'uploadIntent') {
          if (!state.capture || !state.source || !state.snapshotId || !state.uploadId)
            failure('INVALID_CONTRACT', 'Coordinator omitted retained transfer facts', { operation: state });
          const retained = await transfers.status({ requestId: state.uploadId }, signal);
          if (!retained.ok) failure('RECOVERY_REQUIRED', 'Retained child upload is unavailable; it cannot be recreated', { operation: state, childError: retained.error });
          if (['publishing', 'uncertain'].includes(retained.value.phase)) {
            const reconciled = propagate(await transfers.reconcile({ requestId: state.uploadId }, signal));
            if (reconciled.status !== 'complete' && reconciled.status !== 'notCommitted') failure('PUBLICATION_UNCERTAIN', 'Original child publication remains unresolved', { operation: state });
          }
          const reopen = async () => propagate(await readers.reopen({ source: state.source, snapshotId: state.snapshotId,
            expected: { byteLength: state.capture.byteLength, contentSha256: state.capture.contentSha256,
              revision: state.capture.revision ?? null }, fileName: state.fileName, signal }));
          // The host may already have copied and verified the capture into the
          // child stage on the server (same-host copy). Publication then needs
          // only the retained facts; the capture is reopened only if a byte is
          // ever requested, so no bytes cross the client.
          const staged = retained.value.phase === 'ready' && retained.value.acceptedBytes === state.capture.byteLength;
          let source;
          if (staged) source = { fileName: state.fileName ?? 'capture.bin', byteLength: state.capture.byteLength,
            sha256: state.capture.contentSha256,
            read: async (offset, length, readSignal) => { reader ??= await reopen(); return reader.asSource().read(offset, length, readSignal); } };
          else { reader = await reopen(); source = reader.asSource(); }
          // The parent owns this capture. The driver borrows it and never closes
          // it on transport failure or cancellation.
          propagate(await upload({ requestId: state.uploadId, source, destination: intent.destination,
            onExists: intent.onExists, requestedChunkBytes: intent.requestedChunkBytes, signal, onProgress }, requestId));
        }
        state = await call('io.advance', { requestId, signal });
        if (state.phase === previousPhase && state.checkpointSequence === previousSequence) failure('RECOVERY_REQUIRED', 'Coordinator did not advance; inspect retained children', { operation: state });
      }
      if (state.phase === 'unknown') failure('OPERATION_UNCERTAIN', 'Operation has an unresolved effect', { operation: state });
      if (state.outcome !== 'complete') failure('PARTIAL_OPERATION', 'Requested operation did not fully complete', { operation: state });
      if (state.phase === 'closed') return state;
      // Host owns exact child cleanup and persists it alongside the parent.
      const parentClose = await operations.close({ requestId });
      const cleanupErrors = [parentClose].filter(result => !result.ok).map(result => result.error);
      if (cleanupErrors.length || parentClose.value?.cleanupPending) return { ...state, cleanupPending: true,
        cleanupErrors, parentCleanup: parentClose };
      return { ...state, cleanupPending: false };
    });
    if (!outcome.ok) {
      if (state) {
        const retained = await operations.status({ requestId });
        if (retained.ok) state = retained.value;
      }
      outcome.error.requestId = requestId;
      outcome.error.context = { ...outcome.error.context, operation: state ?? outcome.error.context?.operation ?? null };
    }
    return outcome;
  };
  return { operations, copy: run('copy'), move: run('move'), remove: run('remove'),
    rename: run('rename'), setMetadata: run('setMetadata'),
    directories: Object.fromEntries(['create', 'ensure', 'remove', 'rename', 'move'].map(name => [name, run(`directory.${name}`)])) };
}

Object.assign(exports,{createIo});
},
"src/batches.mjs":(load,exports)=>{
const {intentDigest} = load("src/io-contract.mjs");

// Incremental exact selections: add accepts one item or an async iterable. Each
// native call persists one immutable item; execution never re-enumerates a tree.
function createBatches({ invoke, resultOf, files, directories }) {
  const call = async (operation, options = {}) => {
    const { signal, ...provided } = options;
    const args = structuredClone(provided);
    if (operation === 'plan' && (await invoke('settings.effective', {}, undefined, signal)).result.ioContractVersion !== 1)
      throw Object.assign(Error('Installed host lacks I/O extension 1'), { code: 'UNSUPPORTED_OPERATION', typedFailure: true });
    return (await invoke(`batch.${operation}`, args, undefined, signal)).result;
  };
  const api = Object.fromEntries(['plan', 'seal', 'status', 'reconcile', 'cancel', 'close'].map(operation =>
    [operation, options => resultOf(() => call(operation, options))]));
  api.add = async options => resultOf(async () => {
    const { item, items, ...args } = options;
    const wireItem = item => ({ ...item, dependencies: item.dependencies?.map(itemId => ({ itemId })) });
    if (item) return call('add', { ...args, item: wireItem(item) });
    if (!items?.[Symbol.iterator] && !items?.[Symbol.asyncIterator]) throw Object.assign(Error('An item or iterable selection is required'), { code: 'INVALID_REQUEST' });
    let count = 0;
    for await (const selected of items) { await call('add', { ...args, item: wireItem(selected) }); count++; }
    return { added: count, requestId: args.requestId };
  });
  api.execute = async (options = {}) => resultOf(async () => {
    const { requestId, concurrency, pageSize, signal, lockWaitMs } = options;
    if (!Number.isSafeInteger(concurrency) || concurrency < 1 || !Number.isSafeInteger(pageSize) || pageSize < 1)
      throw Object.assign(Error('Positive caller-selected concurrency and pageSize are required'), { code: 'INVALID_REQUEST' });
    if (lockWaitMs !== undefined && (!Number.isSafeInteger(lockWaitMs) || lockWaitMs < 0))
      throw Object.assign(Error('lockWaitMs must be a nonnegative whole number of milliseconds'), { code: 'INVALID_REQUEST' });
    // Optional host lock wait for this driver's own batch calls; omitted uses the host default.
    const wait = lockWaitMs === undefined ? {} : { lockWaitMs };
    let state = await call('status', { requestId, pageSize, signal, ...wait });
    if (!['sealed', 'executing', 'complete', 'partial'].includes(state.phase))
      throw Object.assign(Error('Seal the exact selection before execution'), { code: 'INVALID_REQUEST' });
    const running = new Set(), attempted = new Set(), executionErrors = []; let scheduling = true;
    async function launch(claim) {
      const intent = claim.intent, operation = intent.operation;
      const method = operation.startsWith('directory.') ? directories[operation.slice(10)] : files[operation];
      if (typeof method !== 'function') throw Object.assign(Error('Unsupported batch item operation'), { code: 'UNSUPPORTED_OPERATION' });
      const { operation: _, ...facts } = intent;
      const outcome = await method({ ...facts, requestId: claim.childRequestId,
        mode: claim.newlyClaimed ? 'start' : 'resume', signal });
      if (!outcome.ok) executionErrors.push({ itemId: claim.itemId, ...outcome.error });
      // Do not send this outcome as authority. Reconciliation reads the child.
      await call('reconcile', { requestId, itemId: claim.itemId, ...wait });
      return outcome;
    }
    try { while (scheduling || running.size) {
      if (signal?.aborted) scheduling = false;
      while (scheduling && running.size < concurrency) {
        const claim = await call('claim', { requestId, signal, ...wait, excludeItemIds: [...attempted].map(itemId => ({ itemId })) });
        if (!claim.itemId) { scheduling = false; break; }
        attempted.add(claim.itemId);
        const work = launch(claim).catch(error => { executionErrors.push({ itemId: claim.itemId, code: error.code ?? 'OPERATION_FAILED', message: error.message }); });
        running.add(work);
        work.then(() => running.delete(work), () => running.delete(work));
      }
      if (running.size) {
        await Promise.race(running);
        scheduling = !signal?.aborted;
      }
    } } finally { await Promise.allSettled([...running]); }
    const final = await call('status', { requestId, pageSize, ...wait });
    if (!final.complete) throw Object.assign(Error(signal?.aborted ? 'Batch driver stopped; retained claims remain inspectable' : 'Selected batch requirements are incomplete'),
      { code: signal?.aborted ? 'ABORTED' : 'PARTIAL_OPERATION', typedFailure: true, context: { batch: final, executionErrors } });
    return final;
  });
  api.addTree = async (options = {}) => resultOf(async () => {
    const { destinationFor, signal, ...provided } = options;
    const { requestId, source, operation, onExists, sourceRemoval, condition, aliasPolicy,
      requestedChunkBytes, metadata, pageSize, onError, unknownLinks } = structuredClone(provided);
    if (!['copy', 'move', 'remove'].includes(operation) || !source?.plugin ||
      operation !== 'remove' && typeof destinationFor !== 'function')
      throw Object.assign(Error('Tree selection requires source, operation and explicit destination mapping'), { code: 'INVALID_REQUEST' });
    if (operation !== 'remove' && aliasPolicy !== 'allowUnproven')
      throw Object.assign(Error('Tree destination physical relation requires explicit allowUnproven until a relation adapter proves it'), { code: 'CAPABILITY_UNKNOWN', typedFailure: true });
    if (operation === 'remove' && condition?.mode !== 'unguarded')
      throw Object.assign(Error('Tree removal requires explicit unguarded condition selection'), { code: 'UNSUPPORTED_CONDITION', typedFailure: true });
    const directoriesToRemove = [], directoryItems = new Map(), children = new Map();
    const identity = value => intentDigest(value);
    const add = async (itemId, intent, dependencies) => {
      const added = await api.add({ requestId, item: { itemId, intent, dependencies }, signal });
      if (!added.ok) throw Object.assign(Error(added.error.message), added.error, { typedFailure: true });
    };
    async function directory(selected, parent) {
      const key = identity(selected), parentKey = parent ? identity(parent) : null;
      children.set(key, []);
      if (operation !== 'remove') {
        const ensureId = `ensure:${key}`;
        const destination = await destinationFor(selected, { kind: 'directory', parent });
        if (identity(destination) === key) throw Object.assign(Error('Tree destination equals its source'), { code: 'CONFLICT' });
        if (!parent && destination.plugin === source.plugin && destination.location?.folder === source.location.folder &&
          typeof source.location.path === 'string' && typeof destination.location?.path === 'string' &&
          (destination.location.path === source.location.path || destination.location.path.startsWith(source.location.path ? source.location.path + '/' : '')))
          throw Object.assign(Error('Tree destination is inside the selected source'), { code: 'CONFLICT' });
        await add(ensureId, { operation: 'directory.ensure', source: destination, parents: 'require' }, parentKey && directoryItems.has(parentKey) ? [directoryItems.get(parentKey)] : []);
        directoryItems.set(key, ensureId);
        if (operation === 'move') children.get(key).push(ensureId);
      }
      if (operation !== 'copy') {
        const removeId = `rmdir:${key}`;
        directoriesToRemove.push({ key, selected, removeId });
        if (parentKey && children.has(parentKey)) children.get(parentKey).push(removeId);
      }
    }
    await directory(source, null);
    // unknownLinks is passed only when given, so the walk applies its own default ('refuse').
    // 'walk' is caller-accepted risk; marked links are still refused below.
    const walk = directories.walk({ source, onError, pageSize, signal, ...(unknownLinks === undefined ? {} : { unknownLinks }) });
    let selectedFiles = 0;
    for await (const entry of walk) {
      if (!entry.ok) throw Object.assign(Error(entry.error.message), entry.error, { typedFailure: true, context: { ...entry.error.context, requestId, selectionIncomplete: true } });
      const file = entry.value, selected = file.source, parentKey = identity(file.parent);
      if (file.link === true || file.provider?.link === true)
        throw Object.assign(Error('Tree work cannot infer link copy or removal semantics from a non-following walk'),
          { code: 'UNSUPPORTED_POLICY', typedFailure: true, context: { requestId, source: selected, selectionIncomplete: true } });
      if (file.kind === 'directory') { await directory(selected, file.parent); continue; }
      const itemId = `${operation}:${identity(selected)}`;
      const intent = operation === 'remove'
        ? { operation: 'remove', source: selected, condition }
        : { operation, source: selected, destination: await destinationFor(selected, file), onExists,
          aliasPolicy, requestedChunkBytes, ...(sourceRemoval ? { sourceRemoval } : {}), ...(metadata ? { metadata } : {}) };
      await add(itemId, intent, directoryItems.has(parentKey) ? [directoryItems.get(parentKey)] : []);
      children.get(parentKey)?.push(itemId); selectedFiles++;
    }
    const coverage = await walk.completion;
    if (!coverage.complete) throw Object.assign(Error('Tree selection is incomplete and was not sealed'), { code: 'PARTIAL_OPERATION', typedFailure: true, context: { requestId, coverage } });
    for (const row of directoriesToRemove.reverse())
      await add(row.removeId, { operation: 'directory.remove', source: row.selected }, children.get(row.key));
    await call('selectionComplete', { requestId, observation: { complete: true,
      selectionDigest: coverage.checkpoint.selectionDigest, subtreeCount: coverage.outcomes.length } });
    return { requestId, selectedFiles, selectionCoverage: coverage, sealed: false };
  });
  return api;
}

// Mirrors the ID the host gives a batch item's execute child (childId in server/IoBatches.cs).
function batchChildId(batchId, itemId) {
  return intentDigest({ batchId: batchId.replaceAll('-', '').toLowerCase(), itemId, step: 'execute' }).slice(0, 32);
}

Object.assign(exports,{createBatches,batchChildId});
},
"src/walk.mjs":(load,exports)=>{
const {intentDigest} = load("src/io-contract.mjs");

function createWalk({ files, plugins }) {
  return function walk(options = {}) {
    const { signal, ...provided } = options;
    const { source, onError, linkPolicy = 'doNotFollow', unknownLinks = 'refuse', pageSize, kind = 'both', nameContains = '', checkpoint, ...filters } = structuredClone(provided);
    if (!['stop', 'continueIndependent'].includes(onError)) throw new TypeError('Walk requires an explicit onError policy');
    if (!['both', 'file', 'directory'].includes(kind) || typeof nameContains !== 'string') throw new TypeError('Invalid walk filter');
    // unknownLinks decides what happens when the provider does not declare link-safe listings
    // (ioRelations link/logicalEntriesOnly/supported). 'refuse' (default) reports CAPABILITY_UNKNOWN
    // per subdirectory. 'walk' is a risk the caller accepts. It descends into every
    // directory the provider does not mark as a link. Such a directory may still be a junction or
    // symbolic link the provider cannot see, or part of a server-side cycle.
    if (!['refuse', 'walk'].includes(unknownLinks)) throw new TypeError("unknownLinks must be 'refuse' or 'walk'");
    let resolve, started = false;
    const completion = new Promise(done => { resolve = done; });
    // The default is left out of the digest so checkpoints and digests without this option stay valid.
    const selectionDigest = intentDigest({ source, onError, linkPolicy, ...(unknownLinks === 'refuse' ? {} : { unknownLinks }), pageSize, kind, nameContains, ...filters });
    const outcomes = structuredClone(checkpoint?.outcomes ?? []), queue = structuredClone(checkpoint?.queue ?? [{ source, parent: null }]), seen = new Set(checkpoint?.seen ?? []);
    let exhausted = false, skippedLinks = checkpoint?.skippedLinks ?? 0;
    const finish = () => resolve({ complete: exhausted && outcomes.every(row => row.complete),
      membershipConsistency: 'liveObservation', outcomes, skippedLinks, remaining: queue.length,
      checkpoint: { selectionDigest, queue: structuredClone(queue), seen: [...seen], outcomes: structuredClone(outcomes), skippedLinks } });
    const error = (code, message, source) => ({ ok: false, error: { code, message, retryable: false, uncertain: false, context: { source } } });
    async function* run() {
      try {
        if (checkpoint && checkpoint.selectionDigest !== selectionDigest) { yield error('CONFLICT', 'Walk checkpoint belongs to another selection', source); return; }
        if (linkPolicy !== 'doNotFollow') { yield error('UNSUPPORTED_POLICY', 'Following links is not supported by this walker', source); return; }
        const discovery = await plugins.refresh({}, signal);
        if (!discovery.ok) { yield discovery; return; }
        const descriptor = discovery.value.plugins?.[source?.plugin];
        if (!descriptor || !source?.location) { yield error('PLUGIN_UNAVAILABLE', 'Walk requires an available provider and location', source); return; }
        const knownNoTraversalLinks = descriptor.ioRelations?.some(row => row.relation === 'link' && row.evidenceKind === 'logicalEntriesOnly' && row.support === 'supported');
        // Entries the provider marks as links are still skipped below; 'walk' only changes unmarked directories.
        const descendUnmarked = knownNoTraversalLinks || unknownLinks === 'walk';
        while (queue.length) {
          const current = queue[0];
          if (signal?.aborted) { yield error('ABORTED', 'Walk stopped', current.source); return; }
          const identity = intentDigest(current.source);
          if (seen.has(identity)) { outcomes.push({ source: current.source, complete: false, reason: 'cycleOrDuplicate' }); queue.shift(); continue; }
          const entries = files.entries({ ...filters, plugin: current.source.plugin, location: current.source.location,
            pageSize, recursive: false, kind: 'both', signal, ...(current.checkpoint ? { checkpoint: current.checkpoint } : {}) });
          let subtreeFailed = current.failed ?? false;
          try { for await (const entry of entries) {
            if (!entry.ok) { subtreeFailed = true; yield entry; if (onError === 'stop') return; continue; }
            const file = entry.value;
            let traversalError;
            if (file.kind === 'directory' && (file.link === true || file.provider?.link === true)) skippedLinks++;
            else if (file.kind === 'directory' && !descendUnmarked) {
              subtreeFailed = true;
              traversalError = error('CAPABILITY_UNKNOWN', 'Provider cannot establish non-following traversal for this directory', { plugin: current.source.plugin, location: file.location });
            } else if (file.kind === 'directory') queue.push({ source: { plugin: current.source.plugin, location: file.location }, parent: current.source });
            if ((kind === 'both' || kind === file.kind) && (file.fileName ?? '').toLowerCase().includes(nameContains.toLowerCase()))
              yield { ok: true, value: { ...file, parent: current.source, source: { plugin: current.source.plugin, location: file.location } } };
            if (traversalError) {
              yield traversalError;
              if (onError === 'stop') return;
            }
          } } finally { await entries.return(); const partial = await entries.completion; current.checkpoint = partial.checkpoint; current.failed = subtreeFailed; }
          const coverage = await entries.completion;
          outcomes.push({ source: current.source, complete: coverage.complete && !subtreeFailed, checkpoint: coverage.checkpoint });
          seen.add(identity); queue.shift();
        }
        queue.length = 0; exhausted = true;
      } finally { finish(); }
    }
    const iterator = run();
    return { completion, [Symbol.asyncIterator]() { return this; },
      next(...args) { started = true; return iterator.next(...args); },
      async return(value) { if (!started) finish(); return iterator.return(value); },
      async throw(reason) { finish(); return iterator.throw(reason); } };
  };
}

Object.assign(exports,{createWalk});
},
"src/effects.mjs":(load,exports)=>{
// Effects are server descriptor facts, never request arguments or authorization.
const effectKinds = Object.freeze(['read', 'ownedState', 'publication', 'nativeMutation', 'execution', 'unknown']);
function operationEffect(operation, args = {}, descriptor) {
  if (['io.plan', 'io.status', 'io.list', 'batch.status', 'batch.items', 'bundle.status'].includes(operation)) return 'read';
  if (['bundle.begin', 'bundle.close'].includes(operation)) return 'ownedState';
  if (operation === 'bundle.advance') return 'unknown';
  if (['io.begin', 'io.seal', 'io.cancel', 'io.close', 'io.cleanup', 'batch.begin', 'batch.plan', 'batch.claim', 'batch.add',
    'batch.seal', 'batch.cancel', 'batch.close', 'readers.open', 'readers.close'].includes(operation)) return 'ownedState';
  if (['io.advance', 'io.execute', 'io.reconcile', 'batch.advance', 'batch.execute', 'batch.reconcile'].includes(operation)) return 'unknown';
  if (operation.startsWith('io.') || operation.startsWith('batch.') || operation.startsWith('readers.')) return 'unknown';
  if (['upload.publish', 'upload.reconcile'].includes(operation)) return 'publication';
  if (['upload.begin', 'upload.write', 'upload.advance', 'upload.cancel', 'upload.close', 'upload.cleanup',
    'upload.cleanup.scan', 'upload.acquire', 'batch.selectionComplete'].includes(operation)) return 'ownedState';
  if (operation === 'plugin.call') {
    // Known mutations form a floor; stale/malformed declarations cannot make
    // a possibly committed mutation look like a harmless transport failure.
    if (['publish', 'archive.save'].includes(args.pluginOperation)) return 'publication';
    if (['delete', 'updateMetadata', 'rename', 'move', 'directory.create', 'directory.ensure',
      'directory.remove', 'directory.rename', 'directory.move'].includes(args.pluginOperation)) return 'nativeMutation';
    if (['read.begin', 'read.close'].includes(args.pluginOperation)) return 'ownedState';
    if (args.pluginOperation === 'read.status') return 'read';
    const declared = descriptor?.operationEffects?.find(row => row.operation === args.pluginOperation);
    if (declared) {
      if (!effectKinds.includes(declared.effect)) throw new TypeError('Invalid provider operation effect');
      return declared.effect;
    }
    // An undeclared provider operation may have committed something; treat it as unknown.
    return 'unknown';
  }
  if (['delete', 'updateMetadata'].includes(operation)) return 'nativeMutation';
  if (['settings.effective', 'plugins.list', 'plugins.refresh', 'stat', 'list', 'read', 'upload.status', 'upload.status.acquire'].includes(operation)) return 'read';
  return 'unknown';
}
const mayCommit = effect => ['publication', 'nativeMutation', 'execution', 'unknown'].includes(effect);
const mayCreateResource = effect => effect === 'ownedState' || mayCommit(effect);
const uncertaintyCode = effect => effect === 'publication' ? 'PUBLICATION_UNCERTAIN' : 'OPERATION_UNCERTAIN';

Object.assign(exports,{effectKinds,operationEffect,mayCommit,mayCreateResource,uncertaintyCode});
},
"src/archives.mjs":(load,exports)=>{
// Archive orchestration stays optional: select the provider address explicitly.
function createArchives({ invoke, resultOf, download }) {
  const uuid = () => globalThis.crypto.randomUUID();
  function joined(items, field) {
    if (!Array.isArray(items)) throw Object.assign(Error(`${field} must be an array`), { code: 'INVALID_REQUEST' });
    const sources = [], sourceLocations = {};
    const records = items.map((item, index) => {
      const { source, ...record } = item;
      if (source !== undefined) {
        if (!source?.plugin || !source.location) throw Object.assign(Error('A Ferry source needs plugin and location'), { code: 'INVALID_REQUEST' });
        const sourceKey = `s${index}`;
        sources.push({ sourceKey, plugin: source.plugin, expectedRevision: source.expectedRevision });
        sourceLocations[sourceKey] = source.location;
        record.sourceKey = sourceKey;
      }
      if (field === 'changes') record.changeId ??= `c${index}`;
      return record;
    });
    return { [field]: records, sources, sourceLocations };
  }
  const run = (operation, transform = value => value) => async (options = {}) => {
    const { plugin, signal, requestId = uuid(), ...args } = options;
    const outcome = await resultOf(async () => {
      if (typeof plugin !== 'string' || !plugin) throw Object.assign(Error('Explicit archive plugin is required'), { code: 'INVALID_REQUEST' });
      for (const field of ['maxArchiveBytes', 'maxEntryBytes', 'maxTotalBytes', 'maxEntries', 'maxSources', 'requestedChunkBytes']) {
        if (args[field] !== undefined && (!Number.isSafeInteger(args[field]) || args[field] < 1))
          throw Object.assign(Error(`${field} must be a positive safe integer`), { code: 'INVALID_REQUEST' });
      }
      const result = (await invoke('plugin.call', { plugin, pluginOperation: operation,
        arguments: { ...transform(args), requestId } }, undefined, signal)).result;
      for (const value of [result?.byteLength, result?.receipt?.byteLength]) {
        if (value !== undefined && value !== null && (!Number.isSafeInteger(value) || value < 0)) {
          const publication = operation === 'archive.save' || operation === 'archive.reconcile';
          throw Object.assign(Error('Archive byteLength cannot be represented exactly by the numeric SDK contract'),
            publication ? { code: 'PUBLICATION_UNCERTAIN', uncertain: true } : { code: 'INVALID_CONTRACT', typedFailure: true });
        }
      }
      return result;
    }, operation === 'archive.save' ? 'publishing' : undefined);
    if (!outcome.ok) outcome.error.requestId = requestId;
    return outcome;
  };
  function expandDirectoryChanges(changes) {
    if (!Array.isArray(changes)) return changes;
    return changes.flatMap(change => {
      if (change.action !== 'replace' || !change.entryName?.endsWith('/')) return [change];
      const { entries = [], ...replacement } = change;
      if (!Array.isArray(entries)) throw Object.assign(Error('Directory replacement entries must be an array'), { code: 'INVALID_REQUEST' });
      return [{ ...replacement, kind: 'directory' }, ...entries.map(entry => ({
        ...entry, action: 'add', entryName: change.entryName + entry.entryName
      }))];
    });
  }
  const api = {
    create: run('archive.create', ({ entries, ...args }) => ({ ...args, ...joined(entries, 'entries') })),
    open: run('archive.open'),
    edit: run('archive.edit', ({ changes, ...args }) => ({ ...args, ...joined(expandDirectoryChanges(changes), 'changes') })),
    save: run('archive.save'), status: run('archive.status'), reconcile: run('archive.reconcile'),
    cancel: run('archive.cancel'), close: run('archive.close')
  };
  const editOne = action => async (options = {}) => {
    const { entryName, newEntryName, recursive, ...args } = options;
    if (!args.requestId || !args.archiveId || !/^[a-f0-9]{64}$/.test(args.expectedArchiveSha256 ?? ''))
      return { ok: false, error: { code: 'INVALID_REQUEST', message: 'Retained edit requestId, archiveId and expected archive hash are required', retryable: false, uncertain: false } };
    return api.edit({ ...args, changes: [{ action, entryName, ...(newEntryName === undefined ? {} : { newEntryName }),
      ...(recursive === undefined ? {} : { recursive }) }] });
  };
  api.renameEntry = editOne('rename');
  // A ZIP entry move is a rename to a new path; the archive provider has no separate move.
  api.moveEntry = editOne('rename');
  api.removeEntry = editOne('delete');
  api.ensureDirectory = async (options = {}) => {
    const { plugin, requestId, archiveId, expectedArchiveSha256, entryName, signal, ...args } = options;
    const outcome = await resultOf(async () => {
      if (!requestId || !archiveId || !/^[a-f0-9]{64}$/.test(expectedArchiveSha256 ?? '') ||
        typeof entryName !== 'string' || !entryName.endsWith('/'))
        throw Object.assign(Error('Retained edit identity, archive hash and directory entry ending in / are required'), { code: 'INVALID_REQUEST' });
      const stat = (await invoke('stat', { plugin, arguments: { location: { archiveId, view: 'entry', path: entryName } } }, undefined, signal)).result;
      // Entry revisions include the entry path. archive.edit validates the
      // retained parent archive hash, including the existing-directory case.
      if (stat.exists && stat.file?.kind !== 'directory')
        throw Object.assign(Error('Archive directory selection changed'), { code: 'CONFLICT' });
      const edited = await api.edit({ plugin, requestId, archiveId, expectedArchiveSha256, signal, ...args,
        changes: stat.exists ? [] : [{ action: 'add', kind: 'directory', entryName }] });
      if (!edited.ok) throw Object.assign(Error(edited.error.message), edited.error, { typedFailure: true });
      return edited.value;
    });
    if (!outcome.ok) outcome.error.requestId = requestId;
    return outcome;
  };
  api.downloadZip = async ({ plugin, archive, entries, fileName, requestId = uuid(), downloadRequestId = uuid(), ...options }) => {
    const owned = archive === undefined;
    const prepared = owned ? await api.create({ plugin, entries, fileName, requestId, signal: options.signal }) : { ok: true, value: archive };
    if (!prepared.ok) return prepared;
    const handle = prepared.value;
    const result = await download({ ...options, requestId: downloadRequestId, source: { plugin, location: handle.location } });
    if (!result.ok) {
      result.error.archive = handle; result.error.creationRequestId = handle.requestId;
      result.error.downloadRequestId = downloadRequestId;
      return result;
    }
    if (owned) {
      const closed = await api.close({ plugin, requestId: handle.requestId });
      if (!closed.ok) return { ok: true, value: { ...result.value, cleanupPending: true, cleanupError: closed.error, archive: handle } };
    }
    return result;
  };
  return api;
}

Object.assign(exports,{createArchives});
},
"src/epicor-call.mjs":(load,exports)=>{
const {operationEffect,mayCreateResource,uncertaintyCode} = load("src/effects.mjs");
const {requestDataSet,resultDataSet,errorDataSet} = load("src/datasets.mjs");

function encode(bytes) {
  if (!(bytes instanceof Uint8Array)) throw new TypeError('Ferry bytes must be Uint8Array');
  let binary = '';
  for (let offset = 0; offset < bytes.length; offset += 32768)
    binary += String.fromCharCode(...bytes.subarray(offset, offset + 32768));
  return btoa(binary);
}
function decode(value) {
  if (typeof value !== 'string') throw new TypeError('Invalid Ferry Base64 response');
  const binary = atob(value), bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes;
}
function epicorFailure(error, effect) {
  const detail = error?.error ?? error;
  const message = error?.error?.message ?? error?.message ?? 'Epicor request failed';
  const status = error?.status ?? error?.response?.status ?? null;
  const explicitUncertainty = detail?.uncertain === true || ['PUBLICATION_UNCERTAIN', 'OPERATION_UNCERTAIN'].includes(detail?.code);
  const aborted = detail?.name === 'AbortError' || detail?.code === 'ABORT_ERR' || detail?.code === 'ABORTED';
  if (/^[A-Z][A-Z0-9_]*$/.test(detail?.code ?? '') && typeof detail?.retryable === 'boolean' &&
      typeof detail?.uncertain === 'boolean' && !['EPICOR_FAILURE', 'TRANSPORT_ERROR', 'ABORT_ERR', 'ABORTED'].includes(detail.code)) {
    const cleanupErrors = Array.isArray(detail.context?.cleanupErrors) ? detail.context.cleanupErrors.map(row =>
      Object.fromEntries(['action', 'resource', 'code', 'message'].map(field =>
        [field, typeof row?.[field] === 'string' ? row[field] : '']))) : [];
    return { ok: false, error: { code: explicitUncertainty ? (['PUBLICATION_UNCERTAIN', 'OPERATION_UNCERTAIN'].includes(detail.code) ? detail.code : uncertaintyCode(effect)) : detail.code,
      message: String(message), context: { epicorMessage: typeof detail.context?.epicorMessage === 'string' ? detail.context.epicorMessage : String(message),
        ...(cleanupErrors.length ? { cleanupErrors } : {}), ...(detail.context?.errorData ? { errorData: errorDataSet(detail.context.errorData) } : {}) }, status,
      retryable: !explicitUncertainty && detail.retryable, uncertain: explicitUncertainty } };
  }
  const denied = !explicitUncertainty && (status === 401 || status === 403 || /^You have no rights to call this method\s*$/i.test(message));
  const uncertain = explicitUncertainty || mayCreateResource(effect) && !denied;
  return { ok: false, error: {
    code: uncertain ? uncertaintyCode(effect) : denied ? 'ACCESS_DENIED' : aborted ? 'ABORTED' : 'EPICOR_FAILURE',
    message: denied ? 'You do not have access to this Ferry operation.' : 'Epicor could not complete the Ferry call.',
    context: { epicorMessage: String(message), ...(aborted ? { aborted: true } : {}) }, status, retryable: false, uncertain
  } };
}

// `invoke` is the application's authenticated Epicor Function caller. It accepts
// { library, function, parameters } and returns native scalars and datasets.
function createEpicorCall({ invoke, library = 'Ferry', functionId = 'Dispatch' }) {
  if (typeof invoke !== 'function') throw new TypeError('Authenticated Epicor invoke function is required');
  const descriptors = new Map();
  const adapter = async (operation, args = {}, bytes, signal) => {
    signal?.throwIfAborted?.();
    if (['plugins.list', 'plugins.refresh'].includes(operation)) descriptors.clear();
    const effect = operationEffect(operation, args, descriptors.get(args.plugin));
    let request, encoded;
    try { request = requestDataSet(operation, args); encoded = bytes === undefined ? '' : encode(bytes); }
    catch (error) { return { result: { ok: false, error: { code: 'INVALID_REQUEST',
      message: error.message, context: null, retryable: false, uncertain: false } } }; }
    let native;
    try {
      native = await invoke({ library, function: functionId, parameters: {
        iOperation: operation, iRequest: request, iBase64: encoded
      } }, signal);
    } catch (error) { return { result: epicorFailure(error, effect) }; }
    const values = native?.scalars ?? native?.parameters ?? native;
    if (native?.ok === false) return { result: epicorFailure(native, effect) };
    const datasets = native?.datasets ?? native?.parameters ?? native;
    if (typeof values?.oSuccess !== 'boolean' || typeof values?.oBase64 !== 'string' ||
        typeof values?.oNextCursor !== 'string' || typeof values?.oErrorCode !== 'string' ||
        typeof values?.oErrorMessage !== 'string' || typeof values?.oEpicorMessage !== 'string' ||
        typeof values?.oRetryable !== 'boolean' || typeof values?.oUncertain !== 'boolean')
      return { result: epicorFailure({ message: 'Epicor returned an invalid Ferry Function response.' }, effect) };
    let typedErrors;
    try { typedErrors = errorDataSet(datasets?.oErrorData ?? {}); }
    catch { return { result: epicorFailure({ message: 'Invalid Ferry error dataset.' }, effect) }; }
    const cleanupErrors = (datasets?.oErrorData?.CleanupErrors ?? []).map(row => ({
      action: String(row.Action ?? ''), resource: String(row.Resource ?? ''),
      code: String(row.Code ?? ''), message: String(row.Message ?? '')
    }));
    if (!values.oSuccess) return { result: { ok: false, error: {
      code: /^[A-Z][A-Z0-9_]*$/.test(values.oErrorCode) ? values.oErrorCode : 'OPERATION_FAILED', message: values.oErrorMessage || 'Ferry request failed.',
      context: values.oEpicorMessage || cleanupErrors.length || Object.keys(typedErrors).length ? {
        errorData: typedErrors,
        ...(values.oEpicorMessage ? { epicorMessage: values.oEpicorMessage } : {}),
        ...(cleanupErrors.length ? { cleanupErrors } : {}) } : null,
      retryable: values.oRetryable, uncertain: values.oUncertain
    } } };
    const byteRead = operation === 'read' || operation === 'plugin.call' && args.pluginOperation === 'read';
    if (!byteRead && values.oBase64 !== '') {
      if (mayCreateResource(effect)) return { result: epicorFailure({ message: 'Ferry returned unexpected file bytes after an operation that can change state.' }, effect) };
      return { result: { ok: false, error: { code: 'INTEGRITY',
        message: 'Ferry returned unexpected file bytes.', context: null, retryable: false, uncertain: false } } };
    }
    let value;
    try { value = resultDataSet(operation, datasets?.oData, values.oNextCursor, datasets?.oErrorData ?? {}); }
    catch { return { result: epicorFailure({ message: 'Epicor returned an invalid Ferry result dataset.' }, effect) }; }
    if (['plugins.list', 'plugins.refresh'].includes(operation)) {
      descriptors.clear();
      if (value.plugins) for (const [id, descriptor] of Object.entries(value.plugins)) descriptors.set(id, descriptor);
    }
    try { return { result: { ok: true, value }, bytes: byteRead ? decode(values.oBase64) : undefined }; }
    catch { return { result: { ok: false, error: { code: 'INTEGRITY',
      message: 'Ferry returned invalid file bytes.', context: null, retryable: false, uncertain: false } } }; }
  };
  adapter.operationEffect = (operation, args) => operationEffect(operation, args, descriptors.get(args?.plugin));
  return adapter;
}

Object.assign(exports,{createEpicorCall});
},
"src/datasets.mjs":(load,exports)=>{
const {ioCollections,validateIoDescriptor} = load("src/io-contract.mjs");
const camel = value => value ? value[0].toLowerCase() + value.slice(1) : value;
const pascal = value => value ? value[0].toUpperCase() + value.slice(1) : value;
const unsafe = new Set(['__proto__', 'prototype', 'constructor']);
const field = name => {
  if (typeof name !== 'string' || !name || name.includes('__') || unsafe.has(name))
    throw new TypeError('Invalid native dataset field name');
  return name;
};
const object = value => value && typeof value === 'object' && !Array.isArray(value);
const scalar = cell => {
  if (cell !== null && !['string', 'number', 'boolean'].includes(typeof cell)) throw new TypeError('Non-scalar native cell');
  if (typeof cell === 'number' && (!Number.isFinite(cell) || Number.isInteger(cell) && !Number.isSafeInteger(cell)))
    throw new TypeError('Lossy native number');
  return cell;
};
const unique = (target, name, value) => {
  if (Object.hasOwn(target, name)) throw new TypeError(`Duplicate native field or table: ${name}`);
  Object.defineProperty(target, name, { value, enumerable: true, configurable: true, writable: true });
};

function requestDataSet(operation, args = {}) {
  if (!object(args)) throw new TypeError('Ferry arguments must be an object');
  const pluginOperation = ['plugin.call', 'stat', 'read', 'list', 'updateMetadata', 'delete'].includes(operation);
  if (pluginOperation && args.arguments != null) {
    if (!object(args.arguments)) throw new TypeError('Provider arguments must be an object');
    for (const name of Object.keys(args.arguments))
      if (['plugin', 'pluginoperation'].includes(name.toLowerCase()))
        throw new TypeError(`Reserved provider routing field: ${name}`);
  }
  const request = pluginOperation
    ? { plugin: args.plugin, ...(args.pluginOperation === undefined ? {} : { pluginOperation: args.pluginOperation }),
      ...(args.arguments ?? {}) }
    : args;
  const dataset = {};
  const collections = [];
  const add = (value, path) => {
    const row = {};
    const names = new Set();
    for (const [name, item] of Object.entries(value)) {
      field(name);
      if (item === undefined) continue;
      const normalized = pascal(name);
      if (names.has(normalized)) throw new TypeError(`Duplicate native field: ${normalized}`);
      names.add(normalized);
      const childPath = path === 'Request' ? pascal(name) : `${path}__${pascal(name)}`;
      if (childPath === 'CollectionTables') throw new TypeError('CollectionTables is reserved transport metadata');
      if (Array.isArray(item)) {
        collections.push({ Path: childPath });
        unique(dataset, childPath, item.map(entry => {
          if (!object(entry)) return { Value: scalar(entry) };
          const record = {};
          for (const [key, cell] of Object.entries(entry)) {
            field(key);
            if (cell !== undefined) unique(record, pascal(key), scalar(cell));
          }
          return record;
        }));
      } else if (object(item)) add(item, childPath);
      else unique(row, normalized, scalar(item));
    }
    unique(dataset, path, [row]);
  };
  add(request, 'Request');
  if (collections.length) dataset.CollectionTables = collections;
  return dataset;
}

function assign(target, path, value) {
  const parts = path.map(part => camel(field(part)));
  let current = target;
  for (const name of parts.slice(0, -1)) {
    if (Object.hasOwn(current, name) && !object(current[name])) throw new TypeError(`Conflicting native field path: ${name}`);
    if (!Object.hasOwn(current, name)) unique(current, name, {});
    current = current[name];
  }
  unique(current, parts.at(-1), value);
}
function dataRow(row) {
  if (!object(row)) throw new TypeError('Invalid native dataset row');
  const value = {};
  for (const [column, cell] of Object.entries(row)) {
    assign(value, column.split('__'), scalar(cell));
  }
  return value;
}
const rows = (dataset, name) => {
  const table = dataset[name] ?? [];
  if (!Array.isArray(table)) throw new TypeError(`Invalid ${name} dataset table`);
  return table;
};
const arrayValues = table => table.map(row => {
  const value = dataRow(row);
  return Object.keys(row).length === 1 && Object.hasOwn(row, 'Value') ? value.value : value;
});

function descriptor(dataset, root, pluginId) {
  const selected = name => rows(dataset, name).filter(row => pluginId === undefined || row.PluginId === pluginId);
  const withoutPlugin = row => {
    const result = dataRow(row);
    delete result.pluginId;
    return result;
  };
  root.operations = selected('Operations').map(row => scalar(row.Value));
  root.operationEffects = selected('OperationEffects').map(withoutPlugin);
  for (const name of Object.keys(ioCollections)) root[name] = selected(pascal(name)).map(withoutPlugin);
  // A DataTable has a shared column set. Mixed discovery pads legacy rows with
  // DBNull/null when another provider advertises the additive I/O version.
  if (root.ioContractVersion === null) {
    if (Object.keys(ioCollections).some(name => root[name].length))
      throw new TypeError('I/O semantics require a descriptor version');
    delete root.ioContractVersion;
  }
  root.locationFields = selected('LocationFields').map(withoutPlugin);
  root.metadataFields = selected('MetadataFields').map(withoutPlugin);
  root.enums ??= {};
  root.capabilities ??= {};
  for (const [table, destination] of [['EnumValues', root.enums], ['CapabilityValues', root.capabilities]])
    for (const row of selected(table)) (destination[field(row.Field)] ??= []).push(scalar(row.Value));
  return validateIoDescriptor(root);
}

function resultDataSet(operation, dataset, nextCursor = '', errorData = {}) {
  if (!object(dataset) || !object(errorData)) throw new TypeError('Invalid native Ferry dataset');
  if (rows(dataset, 'Result').length > 1) throw new TypeError('Multiple singular result records');
  let value = rows(dataset, 'Result').length ? dataRow(rows(dataset, 'Result')[0]) : {};
  if (operation === 'list') {
    value.files = rows(dataset, 'Files').map(dataRow);
    value.nextCursor = nextCursor || null;
  } else if (operation === 'stat' || operation === 'updateMetadata') {
    const files = rows(dataset, 'Files');
    if (files.length > 1) throw new TypeError('Stat returned multiple file records');
    if (files.length) value.file = dataRow(files[0]);
  } else if (Object.hasOwn(dataset, 'Plugins')) {
    value.plugins = {};
    for (const row of rows(dataset, 'Plugins')) {
      const plugin = dataRow(row), id = plugin.pluginId;
      if (typeof id !== 'string' || !id || Object.hasOwn(value.plugins, id))
        throw new TypeError('Invalid native plugin identity');
      delete plugin.pluginId;
      unique(value.plugins, id, descriptor(dataset, plugin, id));
    }
    for (const table of ['Operations', 'OperationEffects', 'LocationFields', 'MetadataFields', 'EnumValues',
      'CapabilityValues', ...Object.keys(ioCollections).map(pascal)])
      for (const row of rows(dataset, table)) {
        dataRow(row);
        if (typeof row.PluginId !== 'string' || !Object.hasOwn(value.plugins, row.PluginId))
          throw new TypeError(`Orphan native descriptor row: ${table}`);
      }
    value.errors = rows(errorData, 'DiscoveryErrors').map(dataRow);
  } else if (Object.hasOwn(value, 'contractVersion') && Object.hasOwn(dataset, 'Operations')) {
    value = descriptor(dataset, value);
  } else {
    for (const [name, table] of Object.entries(dataset)) {
      if (name === 'Result') continue;
      if (!Array.isArray(table)) throw new TypeError(`Invalid ${name} dataset table`);
      assign(value, name.split('__'), arrayValues(table));
    }
    if (nextCursor || Object.hasOwn(value, 'pageComplete') || operation === 'upload.cleanup.scan') value.nextCursor = nextCursor || null;
  }
  if (Array.isArray(value.metadataOutcomes)) for (const outcome of value.metadataOutcomes) {
    if (outcome.valueType === undefined || outcome.valueType === null) continue;
    const kind = outcome.valueType;
    if (!['null', 'string', 'boolean', 'number'].includes(kind)) throw new TypeError('Invalid metadata outcome value type');
    const observed = kind === 'null' ? null : outcome[`${kind}Value`];
    if (kind !== 'null' && typeof observed !== kind) throw new TypeError('Metadata outcome scalar discriminator mismatch');
    outcome.observedValue = observed;
  }
  const restoreDifferences = current => {
    if (!object(current)) return;
    if (Array.isArray(current.differences)) for (const difference of current.differences) {
      for (const name of ['expected', 'actual']) {
        const kind = difference[`${name}ValueType`];
        if (kind === undefined || kind === null) continue;
        if (!['null', 'string', 'boolean', 'number', 'json'].includes(kind)) throw new TypeError('Invalid difference value type');
        const cell = kind === 'null' ? null : difference[`${name}${pascal(kind)}Value`];
        if (kind !== 'null' && typeof cell !== (kind === 'json' ? 'string' : kind)) throw new TypeError('Difference scalar discriminator mismatch');
        difference[name] = kind === 'json' ? JSON.parse(cell) : cell;
      }
    }
    for (const child of Object.values(current)) if (object(child)) restoreDifferences(child);
  };
  restoreDifferences(value);
  value.dataSet = dataset;
  return value;
}

// Preserve every scalar error table, including empty collections, without coercion.
function errorDataSet(dataset) {
  if (!object(dataset)) throw new TypeError('Invalid Ferry error dataset');
  const result = {};
  for (const [name, table] of Object.entries(dataset)) {
    field(name);
    if (!Array.isArray(table)) throw new TypeError('Invalid error table');
    result[name] = table.map(row => {
      if (!object(row)) throw new TypeError('Invalid error row');
      for (const [column, cell] of Object.entries(row)) {
        field(column);
        if (cell !== null && !['string','boolean','number'].includes(typeof cell)) throw new TypeError('Non-scalar error cell');
        if (typeof cell === 'number' && (!Number.isFinite(cell) || Number.isInteger(cell) && !Number.isSafeInteger(cell))) throw new TypeError('Lossy error number');
      }
      return { ...row };
    });
  }
  return result;
}

Object.assign(exports,{requestDataSet,dataRow,resultDataSet,errorDataSet});
},
"src/blob-source.mjs":(load,exports)=>{
// Browser File and Blob source. Each read materializes only the requested range.
function createBlobSource(blob, { fileName = blob?.name, sha256 } = {}) {
  if (!blob || typeof blob.slice !== 'function' || !Number.isSafeInteger(blob.size) || blob.size < 0 ||
    typeof fileName !== 'string' || fileName.length === 0)
    throw new TypeError('A Blob and fileName are required');
  return {
    fileName, byteLength: blob.size, ...(sha256 ? { sha256 } : {}),
    async read(offset, length, signal) {
      signal?.throwIfAborted?.();
      if (!Number.isSafeInteger(offset) || offset < 0 || !Number.isSafeInteger(length) || length < 0)
        throw new RangeError('Invalid Blob read range');
      const bytes = new Uint8Array(await blob.slice(offset, offset + length).arrayBuffer());
      signal?.throwIfAborted?.();
      return bytes;
    }
  };
}

Object.assign(exports,{createBlobSource});
}};
const cache=Object.create(null); function load(id){if(cache[id])return cache[id]; const exports=cache[id]={}; modules[id](load,exports); return exports;}
return Object.freeze({createFerry:load("src/ferry.mjs").createFerry,createEpicorCall:load("src/epicor-call.mjs").createEpicorCall,createBlobSource:load("src/blob-source.mjs").createBlobSource,validateFerryClientTypes:load("src/ferry.mjs").validateFerryClientTypes});
})();
export const createFerry = factories.createFerry;
export const createEpicorCall = factories.createEpicorCall;
export const createBlobSource = factories.createBlobSource;
export const validateFerryClientTypes = factories.validateFerryClientTypes;
