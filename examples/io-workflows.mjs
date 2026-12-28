// Application supplies authenticated Ferry, exact endpoints, retained IDs and
// resource choices. These examples perform no I/O on import.
export async function copyWithRecovery(ferry, retainedOptions, persist) {
  await persist({ requestId: retainedOptions.requestId, options: retainedOptions, phase: 'requested' });
  const result = await ferry.files.copy(retainedOptions);
  await persist({ requestId: retainedOptions.requestId, result });
  // Inspect/reconcile this ID. Never retry an unknown effect under a fresh ID.
  return result;
}
export async function inspectOriginal(ferry, requestId) {
  return ferry.io.status({ requestId });
}
export async function visitEntries(ferry, selection, accept) {
  const entries = ferry.files.entries(selection);
  for await (const entry of entries) {
    if (!entry.ok) break; // completion retains errors and the exact checkpoint
    if (await accept(entry.value) === false) break;
  }
  return entries.completion;
}
export async function executeExactBatch(ferry, { requestId, items, onError, concurrency, pageSize, signal }) {
  for (const step of [
    () => ferry.batches.plan({ requestId, onError, selectionBasis: 'explicitItems', signal }),
    () => ferry.batches.add({ requestId, items, signal }),
    () => ferry.batches.seal({ requestId, signal }),
    () => ferry.batches.execute({ requestId, concurrency, pageSize, signal })
  ]) {
    const result = await step();
    if (!result.ok) return result;
  }
  // Page all outcomes and explicitly close after application audit requirements.
  return ferry.batches.status({ requestId, pageSize });
}
