const failure = (code, message, context) => { throw Object.assign(Error(message), { code, typedFailure: true, context }); };
const propagate = result => {
  if (!result.ok) throw Object.assign(Error(result.error.message), result.error, { typedFailure: true });
  return result.value;
};
export function createIo({ invoke, resultOf, readers, upload, transfers }) {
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
