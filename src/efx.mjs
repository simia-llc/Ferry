// Efx owns native semantics; this facade supplies typed scalar records and recovery IDs.
import { createSha256, sha256 } from './sha256.mjs';
import { createNativeReports } from './native-content.mjs';
import { createEfxWrapper } from './efx-package.mjs';
import { encodeIdentitySegment as encodeSegment, decodeIdentitySegment as decodeSegment } from './identity.mjs';
import { exportEfxBundle } from './efx-bundle.mjs';
import { acquireEfxContent, generateCallTemplates, generateReferenceMarkdown, searchEfxContent, analyzeEfxRelationships } from './efx-content.mjs';
const provider = 'FerryEfx/FerryPlugin_Efx';
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const revision = value => typeof value === 'string' && /^-?(0|[1-9][0-9]*)$/.test(value);
export function typedValue(changeId, field, value) {
  const row = { changeId, field };
  if (value === null) return { ...row, valueType: 'null' };
  if (typeof value === 'boolean') return { ...row, valueType: 'boolean', booleanValue: value };
  if (typeof value === 'bigint') return { ...row, valueType: 'integer', integerValue: String(value) };
  if (typeof value === 'number') {
    if (!Number.isSafeInteger(value)) throw new TypeError('Native integer fields require an exact integer or bigint');
    return { ...row, valueType: 'integer', integerValue: String(value) };
  }
  if (typeof value === 'string') return { ...row, valueType: 'string', stringValue: value };
  throw new TypeError('Native fields require a scalar typed value');
}
export function changeRows(edits) {
  if (!Array.isArray(edits)) throw new TypeError('An explicit change collection is required');
  const changes = [], values = [], ids = new Set();
  for (const edit of edits) {
    if (!record(edit) || typeof edit.changeId !== 'string' || !edit.changeId || ids.has(edit.changeId) ||
        typeof edit.table !== 'string' || !['add', 'update', 'delete'].includes(edit.changeKind)) throw new TypeError('Invalid or duplicate change identity');
    ids.add(edit.changeId);
    if (edit.changeKind !== 'add' && (!revision(edit.sysRevId) || typeof edit.sysRowId !== 'string' || !edit.sysRowId))
      throw new TypeError('Original row identity and a lossless revision string are required');
    changes.push({ changeId: edit.changeId, table: edit.table, changeKind: edit.changeKind, sysRowId: edit.sysRowId, sysRevId: edit.sysRevId });
    if (edit.fields !== undefined && !record(edit.fields)) throw new TypeError('Fields must be an explicit patch');
    for (const [field, value] of Object.entries(edit.fields ?? {})) {
      if (value !== undefined) values.push(typedValue(edit.changeId, field, value));
    }
  }
  return { changes, values };
}
// Joined scalar records carry recursive native types without nested collection cells.
export function typeRefRows(typeRef) {
  const typeRefs = [], typeArguments = [], active = new Set();
  const visit = value => {
    if (!record(value) || active.has(value)) throw new TypeError('A native type must be an acyclic object graph');
    active.add(value); const typeId = String(typeRefs.length);
    const { elementType, genericArguments = [], ...scalars } = value;
    if (!Array.isArray(genericArguments) || Object.values(scalars).some(cell => cell !== null && typeof cell === 'object')) throw new TypeError('Native type fields must be scalar');
    const row = { ...scalars, typeId }; typeRefs.push(row);
    if (elementType != null) row.elementTypeId = visit(elementType);
    genericArguments.forEach((argument, order) => typeArguments.push({ typeId, order, argumentTypeId: visit(argument) }));
    active.delete(value); return typeId;
  };
  return { typeRefId: visit(typeRef), typeRefs, typeArguments };
}
export function createEfx({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal, bytes) => {
    args = structuredClone(args);
    if (bytes instanceof Uint8Array) bytes = bytes.slice();
    if (['selection.preview', 'export.selection'].includes(operation) && Array.isArray(args.rules))
      args.rules = args.rules.map(rule => {
        if (!Object.hasOwn(rule, 'value')) return rule;
        const { value, ...facts } = rule;
        const { changeId, field, ...cell } = typedValue('', '', value);
        return { ...facts, ...cell };
      });
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Efx is not callable in this native context.', retryable: false, uncertain: false } };
      if ((operation === 'libraries.stamps' || operation.startsWith('content.') || operation.startsWith('copy.')) && !found.value.plugins[address].operations?.includes(operation))
        return { ok: false, error: { code: 'CAPABILITY_UNAVAILABLE', message: `The installed Efx provider does not advertise ${operation}. Select an explicit consumer fallback.`, retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal, bytes);
    if (!result.ok) return { ...result, error: { ...result.error,
      ...(args.operationId ? { operationId: args.operationId } : {}), ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const changes = (operation, { edits, ...args }, signal) => call(operation, { ...args, ...changeRows(edits) }, signal);
  const draft = (operation, { edits = [], ...args }, signal) => {
    if (typeof args.draftRevision !== 'string' || !args.draftRevision) throw new TypeError('Caller draftRevision is required');
    return call(operation, { ...args, ...changeRows(edits) }, signal);
  };
  const reports = createNativeReports(call);
  let api;
  return api = Object.freeze({
    address, raw: call,
    reports,
    searchNative: args => reports.run('search', args),
    relationshipsNative: args => reports.run('relationships', { mode: 'lexical', ...args }),
    stamps: (args, signal) => call('libraries.stamps', args, signal),
    copyPreview: (args, signal) => call('copy.preview', args, signal),
    copyApply: ({ preview, operationId }, signal) => call('copy.apply', { ...preview.facts, planDigest: preview.planDigest, operationId }, signal),
    content: args => acquireEfxContent({ ...args, efx: api, ferry }),
    callTemplates: async args => generateCallTemplates(args.content ?? await api.content(args)),
    referenceMarkdown: async args => generateReferenceMarkdown(args.content ?? await api.content(args)),
    search: async args => searchEfxContent(args.content ?? await api.content(args), args),
    relationships: async (args = {}) => analyzeEfxRelationships(args.content ?? await api.content(args), args),
    describe: signal => call('schema.describe', {}, signal),
    defaults: signal => call('defaults.get', {}, signal),
    definition: (libraryId, signal) => call('definition.get', { libraryId }, signal),
    definitions: (libraryIds, signal) => call('definitions.get', { libraryIds }, signal),
    libraries: (options, signal) => call('libraries.search', { options }, signal),
    functions: (options, signal) => call('functions.search', { options }, signal),
    select: (args, signal) => call('selection.preview', args, signal),
    selectAll: async (args, signal) => {
      const items = [], cursors = new Set(), identities = new Set();
      let cursor, selection;
      do {
        const page = await call('selection.preview', { ...args, ...(cursor === undefined ? {} : { cursor }) }, signal);
        if (!page.ok) return page;
        if (selection && selection.selectionDigest !== page.value.selectionDigest)
          return { ok: false, error: { code: 'CONFLICT', message: 'Native selection changed while paging; preserve the preview and restart', uncertain: false, retryable: false } };
        selection = page.value;
        for (const item of page.value.items) {
          if (identities.has(item.libraryID))
            return { ok: false, error: { code: 'SELECTION_INCOMPLETE', message: 'A native selection page repeats an identity', uncertain: false, retryable: false } };
          identities.add(item.libraryID);
          items.push(item);
        }
        cursor = page.value.nextCursor;
        if (cursor && cursors.has(cursor))
          return { ok: false, error: { code: 'INTEGRITY', message: 'Native selection paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      if (items.length !== selection.count) return { ok: false, error: { code: 'SELECTION_INCOMPLETE', message: 'Complete selection count differs from its retained identities', uncertain: false, retryable: false } };
      return { ok: true, value: { ...selection, items, complete: true } };
    },
    closeCapture: (captureId, signal) => call('capture.close', { captureId }, signal),
    closeOperation: (operationId, signal) => call('operation.close', { operationId }, signal),
    wrap: args => createEfxWrapper({ ferry, ...args }),
    exportBundle: args => exportEfxBundle({ ferry, efx: api, ...args }),
    capture: (args, signal) => call('capture.open', args, signal),
    exportSelection: (args, signal) => call('export.selection', args, signal),
    export: (args, signal) => call('export.capture', args, signal),
    stageInput: args => stageOwnedInput(call, args),
    inspectImport: (args, signal) => call('import.inspect', args, signal),
    previewImport: (args, signal) => call('import.preview', args, signal),
    writeView: ({ baseDefinition, libraryId, functionId, representation, content, patches, operationId, edits = [], ...args }, signal) => {
      if (!record(baseDefinition) || typeof baseDefinition.sourceDigest !== 'string') throw new TypeError('The complete caller-read base definition is required');
      let table, row, field;
      if (['source.cs', 'usings.cs', 'workflow.json', 'workflow.native.xml', 'thumbnail.bin'].includes(representation)) {
        table = 'EfxFunction'; row = baseDefinition.efxFunction?.find(value => value.functionID === functionId);
        field = representation === 'source.cs' ? 'Body.Code' : representation === 'usings.cs' ? 'Body.Usings' : representation.startsWith('workflow.') ? 'Body.Workflow' : 'Thumbnail';
      } else if (representation === 'metadata.json') { table = functionId === undefined ? 'EfxLibrary' : 'EfxFunction'; row = baseDefinition[functionId === undefined ? 'efxLibrary' : 'efxFunction']?.find(value => functionId === undefined ? value.libraryID === libraryId : value.functionID === functionId); }
      else throw new TypeError('This representation needs explicit keyed changes or native import; a file replacement cannot infer collection deletion');
      if (!row) throw new TypeError('Selected native row is absent from the base definition');
      if (representation === 'thumbnail.bin' && content instanceof Uint8Array) { let binary = ''; for (const byte of content) binary += String.fromCharCode(byte); content = globalThis.btoa(binary); }
      if (field && content !== null && typeof content !== 'string') throw new TypeError('The selected view requires explicit text or thumbnail bytes');
      if (!field && !record(patches)) throw new TypeError('Metadata writes require explicit field patches');
      const request = { ...args, libraryId, operationId, expectedDigest: baseDefinition.sourceDigest,
        ...changeRows([...edits, { changeId: 'view', table, changeKind: 'update', sysRowId: row.sysRowID, sysRevId: row.sysRevID, fields: field ? { [field]: content } : patches }]) };
      if (representation === 'workflow.native.xml') return api.describe(signal).then(description => {
        if (!description.ok) return description;
        if (description.value.workflowFormat !== 'native-xml') return { ok: false, error: {
          code: 'REPRESENTATION_UNAVAILABLE', message: 'The installed Efx adapter does not accept native XML workflow patches.', uncertain: false, retryable: false } };
        return call('changes.apply', request, signal);
      });
      return call('changes.apply', request, signal);
    },
    preview: (args, signal) => changes('changes.preview', args, signal),
    apply: (args, signal) => changes('changes.apply', args, signal),
    create: (args, signal) => changes('library.create', args, signal),
    validateCode: (args, signal) => draft('validation.code', args, signal),
    completeCode: (args, signal) => draft('completion.code', args, signal),
    validateWorkflow: (args, signal) => draft('validation.workflow', args, signal),
    validateExpression: (args, signal) => draft('validation.expression', args, signal),
    completeExpression: (args, signal) => draft('completion.expression', args, signal),
    status: (operationId, signal) => call('operation.status', { operationId }, signal),
    reconcile: (operationId, signal) => call('operation.reconcile', { operationId }, signal),
    lifecycle: (action, args, signal) => call(`lifecycle.${action}`, args, signal),
    applyImportPlan: (args, signal) => call('import.managed', args, signal),
    import: (args, signal) => call('import.apply', args, signal),
    install: (args, signal) => call('install.apply', args, signal),
    location: (libraryId, representation, functionId, captureId) => ({ plugin: address,
      location: { libraryId, representation, ...(functionId === undefined ? {} : { functionId }), ...(captureId === undefined ? {} : { captureId }) } })
  });
}
// Bounded verified staging into a provider-owned input (Efx and Bpm share the input.* protocol).
// Staging never imports or installs anything.
export async function stageOwnedInput(call, { inputId, source, chunkBytes, signal }) {
  if (!Number.isSafeInteger(source?.byteLength) || source.byteLength < 0 || typeof source.read !== 'function' ||
      !Number.isSafeInteger(chunkBytes) || chunkBytes < 1) throw new TypeError('A bounded source and explicit positive chunkBytes are required');
  const byteLength = source.byteLength, read = source.read.bind(source);
  let checksum = source.sha256;
  if (checksum === undefined) {
    const hash = createSha256();
    for (let offset = 0; offset < byteLength;) {
      signal?.throwIfAborted();
      const size = Math.min(chunkBytes, byteLength - offset), bytes = await read(offset, size, signal);
      if (!(bytes instanceof Uint8Array) || bytes.length !== size) throw new TypeError('Short input source read');
      hash.update(bytes); offset += size;
    }
    checksum = hash.digest();
  }
  if (!/^[a-f0-9]{64}$/.test(checksum)) throw new TypeError('Input SHA-256 is required');
  const validateReceipt = value => {
    if (typeof value?.id !== 'string' || value.id.toLowerCase().replaceAll('-', '') !== inputId.toLowerCase().replaceAll('-', '') ||
        value.closed === true || value.facts?.kind !== 'input' || value.facts.byteLength !== byteLength || value.facts.sha256 !== checksum)
      throw new TypeError('Input receipt differs from the retained identity or content facts');
  };
  const begun = await call('input.begin', { inputId, byteLength: String(byteLength), sha256: checksum }, signal);
  if (!begun.ok) return begun;
  validateReceipt(begun.value);
  let accepted = begun.value.acceptedBytes;
  if (!Number.isSafeInteger(accepted) || accepted < 0 || accepted > byteLength) throw new TypeError('Invalid input admission receipt');
  for (let offset = accepted; offset < byteLength;) {
    signal?.throwIfAborted();
    const size = Math.min(chunkBytes, byteLength - offset), bytes = await read(offset, size, signal);
    if (!(bytes instanceof Uint8Array) || bytes.length !== size) throw new TypeError('Short input source read');
    const written = await call('input.write', { inputId, offset: String(offset), chunkSha256: sha256(bytes) }, signal, bytes);
    if (!written.ok) return written;
    validateReceipt(written.value);
    if (written.value.acceptedBytes !== offset + size) throw new TypeError('Invalid input write receipt');
    offset += size;
  }
  const sealed = await call('input.seal', { inputId }, signal);
  if (sealed.ok) {
    validateReceipt(sealed.value);
    if (sealed.value.sealed !== true || sealed.value.acceptedBytes !== byteLength) throw new TypeError('Input seal was not verified');
  }
  return sealed.ok ? { ok: true, value: { ...sealed.value, inputId, inputSha256: checksum } } : sealed;
}
// Re-exported for callers of the efx entry point; identity.mjs owns the rule.
// The browser client bundler accepts only `export const|function`, not `export { } from`.
export const encodeIdentitySegment = encodeSegment;
export const decodeIdentitySegment = decodeSegment;
