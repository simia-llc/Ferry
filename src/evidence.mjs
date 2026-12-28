import { evidenceIdentity, createEvidenceArtifact, importHar, importEventXml, normalizeTaskParameters, materializeEvidenceDataset, compareEvidence, transformEvidence, exportEvidenceCsv, prepareEvidenceBundle } from './evidence-content.mjs';

export const evidenceProviders = Object.freeze({
  logs: 'FerryLogs/FerryPlugin_Logs', windows: 'FerryWindowsEvents/FerryPlugin_WindowsEvents', posting: 'FerryPostingLogs/FerryPlugin_PostingLogs',
  bo: 'FerryBOExport/FerryPlugin_BOExport', db: 'FerryDbExport/FerryPlugin_DbExport'
});
const fault = (code, message, context) => { throw Object.assign(Error(message), { code, context, typedFailure: true }); };
const exactGuid = value => typeof value === 'string' && /^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(value) && !/^0+$/.test(value.replaceAll('-', '')) ? value.replaceAll('-', '').toLowerCase() : null;
const clone = value => structuredClone(value);
const failure = error => ({ code: error.code ?? 'OPERATION_FAILED', message: error.message ?? String(error), retryable: error.retryable === true, uncertain: error.uncertain === true, ...(error.context ? { context: clone(error.context) } : {}) });
const unwrap = result => { if (!result?.ok) throw Object.assign(Error(result?.error?.message ?? 'Source operation failed'), result?.error, { typedFailure: true }); return result.value; };

export function createEvidence({ ferry }) {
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
