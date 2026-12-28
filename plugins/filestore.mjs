import { createHash } from 'node:crypto';

const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const fail = (message, code = 'INVALID_REQUEST') => { throw Object.assign(new Error(message),
  { code, retryable: false, uncertain: code === 'PUBLICATION_UNCERTAIN' }); };
const isId = value => typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value);
const text = value => typeof value === 'string' && value.length > 0 && !/[\x00-\x1f]/.test(value);

// The adapter owns FileStore's native identity, exact tuple lookup, and BO calls.
// readAllBytes/create/replace are whole-buffer operations. No safe size is claimed.
export function createFileStorePlugin({ fileStore, staging }) {
  if (!fileStore || !staging)
    fail('Invalid FileStore adapter');
  const definition = {
    contractVersion: 1, name: 'Epicor FileStore', operations: ['stat', 'read', 'publish', 'reconcile', 'list', 'updateMetadata', 'delete'],
    locationFields: [
      { name: 'id', type: 'guid', required: false },
      { name: 'fileName', type: 'string', required: false },
      { name: 'fileType', type: 'string', required: false },
      { name: 'expectedRevision', type: 'string', required: false },
      { name: 'relatedToSchemaName', type: 'string', required: false },
      { name: 'relatedToTable', type: 'string', required: false },
      { name: 'foreignSysRowID', type: 'guid', required: false }
    ], metadataFields: [
      { name: 'category', type: 'string', editable: true, filterable: true },
      { name: 'fileType', type: 'string', editable: true, filterable: false },
      { name: 'secCode', type: 'string', editable: false, filterable: false },
      { name: 'relatedToSchemaName', type: 'string', editable: true, filterable: true },
      { name: 'relatedToTable', type: 'string', editable: true, filterable: true },
      { name: 'foreignSysRowID', type: 'guid', editable: true, filterable: true }
    ],
    enums: {}, capabilities: { rangeRead: false, publication: 'whole-object', recordedClockOffsetMinutes: 0,
      wholeObjectBuffering: true, objectSizeLimit: 'unknown', replacement: ['fail', 'replace'] }
  };
  function location(input, { publishing = false } = {}) {
    if (!input || typeof input !== 'object' || Array.isArray(input)) fail('Invalid FileStore location');
    if (input.id !== undefined && !isId(input.id)) fail('Invalid FileStore ID');
    if (input.fileName !== undefined && (!text(input.fileName) || /[\\/]/.test(input.fileName))) fail('Invalid FileStore filename');
    for (const name of ['relatedToSchemaName', 'relatedToTable'])
      if (input[name] !== undefined && !text(input[name])) fail(`Invalid ${name}`);
    if (input.foreignSysRowID !== undefined && !isId(input.foreignSysRowID)) fail('Invalid foreignSysRowID');
    if (publishing && !input.fileName) fail('FileStore publication needs a filename');
    if (!publishing && !input.id && !input.fileName) fail('FileStore location needs an ID or filename');
    return input;
  }
  async function resolve(input) {
    const target = location(input);
    if (target.id) return fileStore.get(target.id);
    const rows = await fileStore.findExact(target);
    if (rows.length > 1) fail('Ambiguous FileStore location; use exact ID', 'CONFLICT');
    return rows[0] ?? null;
  }
  const targetKey = target => JSON.stringify(Object.fromEntries(Object.entries(target).sort(([a], [b]) => a.localeCompare(b))));
  function checkOperation(prior, args) {
    if (!prior.target || prior.onExists !== args.onExists || prior.byteLength !== args.byteLength ||
        prior.sha256 !== args.sha256 || targetKey(prior.target) !== targetKey(args.location))
      fail('Operation identity does not retain the same destination and content facts', 'CONFLICT');
  }
  function matchesCreation(row, target) {
    return ['fileName', 'fileType', 'relatedToSchemaName', 'relatedToTable', 'foreignSysRowID']
      .every(field => (row[field] ?? '') === (target[field] ?? ''));
  }
  async function stat(input, validateOnly, onExists) {
    if (validateOnly) {
      const target = location(input, { publishing: true });
      if (onExists === 'replace') {
        if (!target.id) fail('Replacement requires exact FileStore ID');
        const current = await resolve(target);
        if (!current) fail('FileStore replacement target disappeared', 'NOT_FOUND');
        if (typeof target.expectedRevision !== 'string' || !target.expectedRevision)
          fail('Replacement requires the FileStore revision from stat');
        if (target.expectedRevision !== current.revision) fail('FileStore revision changed', 'CONFLICT');
      }
      return { valid: true };
    }
    const row = await resolve(input);
    if (!row) return { exists: false };
    return { exists: true, file: fileInfo(row) };
  }
  function fileInfo(row) {
    return { location: { id: row.id }, kind: 'file', fileName: row.fileName,
      contentType: null, byteLength: row.byteLength, revision: row.revision ?? null,
      createdAt: row.createdAt ?? null, modifiedAt: row.modifiedAt ?? null,
      createdBy: row.createdBy ?? null, modifiedBy: row.modifiedBy ?? null,
      provider: { category: row.category ?? '', fileType: row.fileType ?? '',
        secCode: row.secCode ?? '', relatedToSchemaName: row.relatedToSchemaName ?? '',
        relatedToTable: row.relatedToTable ?? '', foreignSysRowID: row.foreignSysRowID ?? '' } };
  }
  async function list(args) {
    if (!Number.isSafeInteger(args.pageSize) || args.pageSize < 1) fail('Positive pageSize required');
    if (args.cursor !== undefined && (!Number.isSafeInteger(Number(args.cursor)) || Number(args.cursor) < 0))
      fail('Invalid list cursor');
    const kind = args.kind ?? 'both';
    if (!['file', 'directory', 'both'].includes(kind)) fail('Invalid list kind');
    if (args.nameContains !== undefined && typeof args.nameContains !== 'string') fail('Invalid nameContains');
    if (kind === 'directory') return { files: [], nextCursor: null };
    // The storage adapter must filter before pagination, exactly as the native plugin does.
    const page = await fileStore.listPage({ ...args, kind });
    return { files: page.rows.map(fileInfo), nextCursor: page.nextCursor ?? null };
  }
  async function updateMetadata(args) {
    const target = location(args.location);
    if (!target.id) fail('Exact FileStore ID required');
    if (typeof args.expectedRevision !== 'string' || !args.expectedRevision) fail('Expected revision required');
    const patch = args.patch;
    if (!patch || typeof patch !== 'object' || Array.isArray(patch) || !Object.keys(patch).length)
      fail('Metadata patch required');
    if (Object.keys(patch).some(key => !['fileName', 'provider'].includes(key))) fail('Unknown common metadata field');
    if (patch.fileName !== undefined && (!text(patch.fileName) || /[\\/]/.test(patch.fileName)))
      fail('Invalid filename');
    if (patch.provider !== undefined) {
      if (!patch.provider || typeof patch.provider !== 'object' || Array.isArray(patch.provider)) fail('Invalid provider metadata');
      const allowed = ['category', 'fileType', 'relatedToSchemaName', 'relatedToTable', 'foreignSysRowID'];
      if (Object.keys(patch.provider).some(key => !allowed.includes(key))) fail('Unsupported provider metadata');
      if (Object.values(patch.provider).some(value => value !== null && typeof value !== 'string')) fail('FileStore metadata values must be strings or null');
      if (patch.provider.foreignSysRowID && !isId(patch.provider.foreignSysRowID)) fail('Invalid foreignSysRowID');
    }
    const row = await fileStore.updateMetadata(target.id, patch, args.expectedRevision);
    return { file: fileInfo(row) };
  }
  async function read(input, offset, length) {
    if (!Number.isSafeInteger(offset) || offset < 0 || !Number.isSafeInteger(length) || length < 1)
      fail('Invalid FileStore read range');
    const row = await resolve(input);
    if (!row) fail('FileStore record not found', 'NOT_FOUND');
    const bytes = await fileStore.readAllBytes(row.id);
    if (bytes.length !== row.byteLength) fail('FileStore read length changed', 'INTEGRITY');
    const part = bytes.subarray(offset, Math.min(offset + length, bytes.length));
    return { bytes: part, offset, byteLength: bytes.length, bytesRead: part.length,
      sha256: sha(part), contentSha256: sha(bytes), revision: row.revision ?? null };
  }
  async function publish(args) {
    const target = location(args.location, { publishing: true });
    if (!isId(args.operationId)) fail('Invalid operation ID');
    if (!Number.isSafeInteger(args.byteLength) || args.byteLength < 0)
      fail('Invalid FileStore publication length');
    if (typeof args.sha256 !== 'string' || !/^[a-f0-9]{64}$/.test(args.sha256)) fail('Invalid FileStore publication hash');
    if (args.onExists !== 'fail' && args.onExists !== 'replace') fail('Invalid replacement policy');
    const previous = await fileStore.findOperation(args.operationId);
    if (previous) checkOperation(previous, args);
    if (previous?.status === 'complete') {
      const row = await fileStore.get(previous.id);
      if (!row || row.byteLength !== args.byteLength) fail('Prior FileStore publication changed');
      const bytes = await fileStore.readAllBytes(row.id);
      if (sha(bytes) !== args.sha256) fail('Prior FileStore publication hash changed');
      return { status: 'complete', destination: { location: { id: row.id } },
        byteLength: bytes.length, sha256: args.sha256, destinationVerified: true, id: row.id };
    }
    if (previous && previous.status !== 'complete') {
      const reconciled = await fileStore.reconcileOperation(args.operationId, previous);
      if (!reconciled?.id) fail('Prior FileStore publication needs exact native reconciliation', 'PUBLICATION_UNCERTAIN');
      const actual = await fileStore.readAllBytes(reconciled.id);
      if (actual.length !== args.byteLength || sha(actual) !== args.sha256)
        fail('Reconciled FileStore content mismatch');
      await fileStore.completeOperation(args.operationId, reconciled.id);
      return { status: 'complete', destination: { location: { id: reconciled.id } },
        byteLength: actual.length, sha256: args.sha256, destinationVerified: true, id: reconciled.id };
    }
    const current = await resolve(target);
    if (current && args.onExists === 'fail') fail('FileStore target exists', 'CONFLICT');
    if (target.id && !current) fail('Exact replacement target missing', 'NOT_FOUND');
    if (args.onExists === 'replace') {
      if (!target.id) fail('Replacement requires exact FileStore ID');
      if (typeof target.expectedRevision !== 'string' || !target.expectedRevision)
        fail('Replacement requires the FileStore revision from stat');
      if (current.revision !== target.expectedRevision) fail('FileStore revision changed', 'CONFLICT');
    }
    const bytes = await staging.readWhole(args.stagingRef);
    if (bytes.length !== args.byteLength || sha(bytes) !== args.sha256) fail('Staged bytes failed verification', 'INTEGRITY');
    await fileStore.startOperation(args.operationId, { target: structuredClone(target), onExists: args.onExists, beforeId: current?.id ?? null,
      byteLength: bytes.length, sha256: args.sha256 });
    let id;
    try {
      id = current ? await fileStore.replace(current.id, bytes, target) :
        await fileStore.create(bytes, { ...target, category: `Ferry.${args.operationId.replaceAll('-', '')}` });
      await fileStore.completeOperation(args.operationId, id);
      const actual = await fileStore.readAllBytes(id);
      if (actual.length !== bytes.length || sha(actual) !== args.sha256) fail('FileStore readback mismatch', 'PUBLICATION_UNCERTAIN');
      return { status: 'complete', destination: { location: { id } }, byteLength: actual.length,
        sha256: args.sha256, destinationVerified: true, id };
    } catch (error) {
      try { await fileStore.markUncertain(args.operationId, error.message); }
      catch (checkpointError) { error.checkpointError = checkpointError; }
      Object.assign(error, { code: 'PUBLICATION_UNCERTAIN', uncertain: true, retryable: false });
      throw error;
    }
  }
  async function reconcile(args) {
    const target = location(args.location);
    if (!isId(args.operationId) || !Number.isSafeInteger(args.byteLength) || args.byteLength < 0 ||
      !/^[a-f0-9]{64}$/.test(args.sha256)) fail('Invalid reconciliation facts');
    const prior = await fileStore.findOperation(args.operationId);
    if (prior) checkOperation(prior, args);
    let row;
    if (args.onExists === 'replace') {
      if (!target.id || !target.expectedRevision) fail('Replacement reconciliation requires exact ID and expected revision');
      row = await resolve(target);
      if (!row || row.fileName !== target.fileName) return { status: 'unknown' };
      if (row.revision === target.expectedRevision) return { status: 'notCommitted' };
    } else if (args.onExists === 'fail') {
      row = prior?.id ? await fileStore.get(prior.id) : null;
      if (!row && prior && typeof fileStore.reconcileOperation === 'function') {
        const recovered = await fileStore.reconcileOperation(args.operationId, prior);
        if (recovered?.status === 'notCommitted') return { status: 'notCommitted' };
        if (recovered?.id) row = await fileStore.get(recovered.id);
      }
      if (!row) return { status: 'unknown' };
      if (!matchesCreation(row, target)) return { status: 'unknown' };
    } else fail('Invalid replacement policy');
    const bytes = await fileStore.readAllBytes(row.id);
    if (bytes.length !== args.byteLength || sha(bytes) !== args.sha256) return { status: 'unknown' };
    if (args.onExists === 'fail' && prior) await fileStore.completeOperation(args.operationId, row.id);
    return { status: 'complete', destination: { location: { id: row.id } },
      byteLength: bytes.length, sha256: args.sha256, destinationVerified: true,
      attribution: args.onExists === 'fail' ? 'operationMarker' : 'observedEquivalentState' };
  }
  async function run(operation, args = {}) {
    switch (operation) {
      case 'describe': return structuredClone(definition);
      case 'stat': return stat(args.location, args.validateOnly, args.onExists);
      case 'list': return list(args);
      case 'updateMetadata': return updateMetadata(args);
      case 'read': return read(args.location, args.offset, args.length);
      case 'publish': return publish(args);
      case 'reconcile': return reconcile(args);
      case 'delete': {
        const target = location(args.location);
        if (!target.id) fail('FileStore deletion requires exact ID');
        await fileStore.delete(target.id, args.expectedRevision);
        return { deleted: !(await fileStore.get(target.id)) };
      }
      default: fail(`Unsupported FileStore operation: ${operation}`);
    }
  }
  return { run, definition };
}
