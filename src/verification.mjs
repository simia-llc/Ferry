import { createSha256 } from './sha256.mjs';
import { safeLength } from './readers.mjs';

export function createVerification({ readers, resultOf }) {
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
