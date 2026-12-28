import { intentDigest } from '../src/io-contract.mjs';
import { normalizeIoId } from './io-store.mjs';

const fail = (code, message, operation) => { throw Object.assign(Error(message), { code, retryable: false,
  uncertain: ['OPERATION_UNCERTAIN', 'PUBLICATION_UNCERTAIN'].includes(code), context: operation ? { operation } : null }); };
const childId = (id, step) => intentDigest({ id, step }).slice(0, 32);
const terminal = state => ['complete', 'partial', 'cancelled', 'closed'].includes(state.phase);

// Adapters are host-owned capabilities. No client boolean, phase or receipt is
// accepted as proof. Native implementation must enforce the same transitions.
export function createIoCoordinator({ store, adapters, admissionsEnabled = () => true, fault = async () => {} }) {
  async function begin({ requestId, intent, mode = 'start' }) {
    const id = normalizeIoId(requestId), requestDigest = intentDigest(intent);
    return store.locked(id, async () => {
      if (await store.hasReservation(id)) {
        const prior = await store.load(id);
        if (prior.state.requestDigest !== requestDigest) fail('CONFLICT', 'Operation identity has different intent');
        return prior.state;
      }
      if (mode !== 'start') fail('RECOVERY_REQUIRED', 'Resume cannot create a missing operation');
      if (!admissionsEnabled()) fail('UNSUPPORTED_OPERATION', 'New I/O admissions are disabled');
      const plan = await adapters.plan(intent);
      if (!plan.eligible) fail(plan.code ?? 'UNSUPPORTED_OPERATION', plan.message ?? 'No eligible route');
      const state = { ioContractVersion: 1, requestId: id, requestDigest, intent: structuredClone(intent), plan,
        phase: 'admitted', outcome: 'notStarted', destination: { status: 'notAttempted' }, sourceDisposition: 'retained',
        attribution: 'unknown', children: { snapshotId: childId(id, 'capture'), uploadId: childId(id, 'upload'), mutationId: childId(id, 'mutation') },
        cleanupPending: false, metadataOutcomes: [] };
      await store.reserve(id, requestDigest);
      await store.append(id, state);
      return state;
    });
  }
  async function status({ requestId }) { return (await store.load(requestId)).state; }
  async function advance({ requestId }) {
    return store.locked(requestId, async () => {
      let checkpoint = await store.load(requestId), state = checkpoint.state;
      const save = async () => { checkpoint = await store.append(requestId, state, checkpoint); };
      if (terminal(state)) return state;
      if (state.phase.endsWith('Intent') || state.phase === 'unknown') fail('RECOVERY_REQUIRED', 'Inspect or reconcile the original operation before advancing', state);
      await adapters.revalidate(state);
      if (state.phase === 'admitted') {
        state.phase = 'captureIntent'; await save(); await fault('beforeCapture', state);
        const capture = await adapters.capture(state);
        await fault('afterCapture', state);
        if (!Number.isSafeInteger(capture?.byteLength) || capture.byteLength < 0 || !/^[a-f0-9]{64}$/.test(capture.contentSha256 ?? ''))
          fail('INTEGRITY', 'Provider capture facts are invalid', state);
        state.capture = capture; state.phase = 'transfer'; await save(); return state;
      }
      if (state.phase === 'transfer') {
        // SDK moves bytes using retained child IDs; host reads the child itself.
        const receipt = await adapters.publication(state);
        if (!receipt) return state;
        if (receipt.requestId !== state.children.uploadId || receipt.ownerDigest !== intentDigest(store.scope) ||
          receipt.byteLength !== state.capture.byteLength || receipt.sha256 !== state.capture.contentSha256 ||
          intentDigest(receipt.requestedDestination) !== intentDigest(state.intent.destination) ||
          receipt.onExists !== state.intent.onExists || receipt.destinationVerified !== true)
          fail('INTEGRITY', 'Authoritative child receipt does not match the operation', state);
        state.destination = { status: 'verified', receipt }; state.attribution = 'operationReceipt';
        state.phase = 'destinationVerified'; state.outcome = 'partial'; await save(); return state;
      }
      if (state.phase === 'destinationVerified') {
        if (state.intent.metadata?.mode && state.intent.metadata.mode !== 'none') {
          state.phase = 'metadataIntent'; await save();
          const result = await adapters.metadata(state);
          state.metadataOutcomes = result.outcomes;
          if (!result.requirementsSatisfied) { state.phase = 'partial'; await save(); return state; }
        }
        state.phase = state.intent.operation === 'move' ? 'removalReady' : 'complete';
        if (state.phase === 'complete') state.outcome = 'complete';
        await save(); return state;
      }
      if (state.phase === 'removalReady') {
        // Revalidation includes captured identity/condition and the actual
        // provider's removal semantics, never a caller-supplied later revision.
        await adapters.validateRemoval(state);
        state.phase = 'removalIntent'; await save(); await fault('beforeRemoval', state);
        let removal;
        try { removal = await adapters.remove(state); await fault('afterRemoval', state); }
        catch (error) {
          state.sourceDisposition = 'removalUnknown'; state.phase = 'unknown'; state.outcome = 'unknown';
          state.removalError = { code: error.code ?? 'OPERATION_UNCERTAIN', message: error.message };
          await save(); fail('OPERATION_UNCERTAIN', 'Source removal requires reconciliation', state);
        }
        state.sourceDisposition = removal.removed ? 'removed' : removal.changed ? 'changed' : 'retained';
        state.phase = removal.removed ? 'complete' : 'partial'; state.outcome = state.phase;
        state.removal = removal; await save(); return state;
      }
      fail('RECOVERY_REQUIRED', 'Unknown coordinator phase', state);
    });
  }
  async function reconcile({ requestId }) {
    return store.locked(requestId, async () => {
      const checkpoint = await store.load(requestId), state = checkpoint.state;
      if (state.phase === 'captureIntent') {
        const capture = await adapters.captureStatus(state);
        if (capture) { state.capture = capture; state.phase = 'transfer'; await store.append(requestId, state, checkpoint); }
      } else if (state.phase === 'removalIntent' || state.phase === 'unknown') {
        const evidence = await adapters.removalEvidence(state);
        // Mere absence cannot attribute deletion to this operation.
        if (evidence?.attribution === 'operationReceipt' && evidence.requestId === state.children.mutationId) {
          state.removal = evidence; state.sourceDisposition = evidence.removed ? 'removed' : 'retained';
          state.phase = evidence.removed ? 'complete' : 'partial'; state.outcome = state.phase;
          await store.append(requestId, state, checkpoint);
        }
      }
      return state;
    });
  }
  async function cancel({ requestId }) {
    return store.locked(requestId, async () => {
      const checkpoint = await store.load(requestId), state = checkpoint.state;
      if (terminal(state)) return state;
      if (state.phase.endsWith('Intent') || state.phase === 'unknown') fail('RECOVERY_REQUIRED', 'Cancellation cannot erase an unresolved effect', state);
      state.phase = 'cancelled'; state.outcome = state.destination.status === 'verified' ? 'partial' : 'notCommitted';
      await store.append(requestId, state, checkpoint); return state;
    });
  }
  async function close({ requestId, acknowledgePartial = false }) {
    return store.locked(requestId, async () => {
      const checkpoint = await store.load(requestId), state = checkpoint.state;
      if (!terminal(state) || state.phase === 'partial' && !acknowledgePartial) fail('RECOVERY_REQUIRED', 'Settle and acknowledge known partial outcomes before close', state);
      const cleanup = await adapters.cleanup(state);
      state.cleanupPending = cleanup.pending; state.cleanupErrors = cleanup.errors ?? [];
      if (!cleanup.pending) state.phase = 'closed';
      await store.append(requestId, state, checkpoint); return state;
    });
  }
  return { begin, status, advance, reconcile, cancel, close };
}
