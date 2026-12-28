import { intentDigest } from './io-contract.mjs';

export function createWalk({ files, plugins }) {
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
