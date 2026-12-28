import { intentDigest } from './io-contract.mjs';

const failure = (code, message) => ({ ok: false, error: { code, message, retryable: false, uncertain: false } });
export function createIteration({ list }) {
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
