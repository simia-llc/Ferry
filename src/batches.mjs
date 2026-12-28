import { intentDigest } from './io-contract.mjs';

// Incremental exact selections: add accepts one item or an async iterable. Each
// native call persists one immutable item; execution never re-enumerates a tree.
export function createBatches({ invoke, resultOf, files, directories }) {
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
export function batchChildId(batchId, itemId) {
  return intentDigest({ batchId: batchId.replaceAll('-', '').toLowerCase(), itemId, step: 'execute' }).slice(0, 32);
}
