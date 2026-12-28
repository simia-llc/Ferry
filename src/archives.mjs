// Archive orchestration stays optional: select the provider address explicitly.
export function createArchives({ invoke, resultOf, download }) {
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
