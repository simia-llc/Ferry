// Bpm owns native BPM semantics; this facade supplies typed scalar records, recovery IDs and conveniences.
import { changeRows, typedValue, stageOwnedInput } from './efx.mjs';
import { createNativeReports } from './native-content.mjs';
import { acquireBpmContent, searchBpmContent, generateBpmReferenceMarkdown, analyzeBpmRelationships } from './bpm-content.mjs';
const provider = 'FerryBpm/FerryPlugin_Bpm';
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const sources = ['BO', 'DB', 'DQ'];
const requireSource = source => { if (!sources.includes(source)) throw new TypeError('Bpm source must be BO, DB or DQ'); return source; };
const workflowText = workflow => typeof workflow === 'string' ? workflow : JSON.stringify(workflow);
const same = (a, b) => typeof a === 'string' && typeof b === 'string' && a.toLowerCase() === b.toLowerCase();

// Directive types: method/BAQ 1 pre, 2 base, 3 post. Data types: 0 in-transaction, 1 standard.
export const directiveTypes = Object.freeze({
  BO: Object.freeze({ pre: 1, base: 2, post: 3 }),
  DQ: Object.freeze({ pre: 1, base: 2, post: 3 }),
  DB: Object.freeze({ inTransaction: 0, standard: 1 })
});
export function directiveTypeName(source, type) {
  const names = Object.entries(directiveTypes[requireSource(source)] ?? {});
  return names.find(([, value]) => value === Number(type))?.[0] ?? null;
}

// Where Epicor stores a compiled directive in Ice.CustomizationStore. Epicor does not document this naming.
// Treat the result as a hint and list the folder to confirm the assembly. Disabled directives have no stored assembly.
export function compiledLocation(source, methodCode) {
  requireSource(source);
  if (typeof methodCode !== 'string' || !methodCode) throw new TypeError('Exact methodCode required');
  const dot = methodCode.lastIndexOf('.'), method = methodCode.slice(dot + 1), head = methodCode.slice(0, dot);
  const first = head.indexOf('.'), system = head.slice(0, first), rest = head.slice(first + 1);
  const observation = 'This naming pattern requires target verification. List the folder to select a version and payload.';
  if (source === 'BO') return { plugin: 'FerryCustomizationStore/FerryPlugin_CustomizationStore', folder: 'BO', assembly: `${system}.Bpm.${rest}.${method}`, observation };
  if (source === 'DB') return { plugin: 'FerryCustomizationStore/FerryPlugin_CustomizationStore', folder: 'DT', assembly: `${system}.${rest}.Bpm.Triggers`, observation };
  const slash = rest.indexOf('/');
  if (slash < 0) throw new TypeError('A BAQ method code is Ice.<company>/<queryId>.<method>');
  return { plugin: 'FerryCustomizationStore/FerryPlugin_CustomizationStore', folder: 'Ubaq',
    assembly: `Ice.Ubaq.${(rest.slice(0, slash) + '.' + rest.slice(slash + 1)).replaceAll('_', '.')}.${method}`, observation };
}

export function createBpm({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal, bytes) => {
    args = structuredClone(args);
    if (bytes instanceof Uint8Array) bytes = bytes.slice();
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Bpm is not callable in this native context.', retryable: false, uncertain: false } };
      if ((operation.startsWith('content.') || operation.startsWith('copy.')) && !found.value.plugins[address].operations?.includes(operation))
        return { ok: false, error: { code: 'CAPABILITY_UNAVAILABLE', message: `The installed Bpm provider does not advertise ${operation}. Select an explicit consumer fallback.`, retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal, bytes);
    if (!result.ok) return { ...result, error: { ...result.error,
      ...(args.operationId ? { operationId: args.operationId } : {}), ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const changes = (operation, { edits = [], ...args }, signal) => call(operation, { ...args, ...changeRows(edits) }, signal);
  const draft = (operation, { edits = [], ...args }, signal) => {
    if (typeof args.draftRevision !== 'string' || !args.draftRevision) throw new TypeError('Caller draftRevision is required');
    return call(operation, { ...args, ...changeRows(edits) }, signal);
  };
  // Finds a directive row in a caller-read method definition (the SDK decodes native rows with camelCase names).
  const directiveRow = (baseDefinition, directiveId) => {
    if (!record(baseDefinition) || typeof baseDefinition.sourceDigest !== 'string') throw new TypeError('The complete caller-read method definition is required');
    const row = (baseDefinition.bpDirective ?? []).find(value => same(value.directiveID, directiveId));
    if (!row) throw new TypeError('Selected directive is absent from the base definition');
    return row;
  };
  const methodOf = baseDefinition => {
    const row = baseDefinition.bpMethod?.[0];
    if (!row) throw new TypeError('The base definition has no method row');
    return { source: row.source, methodCode: row.bpMethodCode };
  };
  const reports = createNativeReports(call);
  let api;
  return api = Object.freeze({
    address, raw: call, directiveTypes, directiveTypeName, compiledLocation,
    reports,
    searchNative: args => reports.run('search', args),
    relationshipsNative: args => reports.run('relationships', { mode: 'lexical', ...args }),
    describe: signal => call('schema.describe', {}, signal),
    copyPreview: (args, signal) => call('copy.preview', args, signal),
    copyApply: ({ preview, operationId }, signal) => call('copy.apply', { ...preview.facts, planDigest: preview.planDigest, operationId }, signal),
    // directiveCounts adds DirectiveCount/EnabledDirectiveCount per method (one extra native call per page),
    // so callers can leave out empty hooks.
    methods: ({ source, systemCode, businessObject, pageSize, cursor, directiveCounts } = {}, signal) =>
      call('methods.list', { source: requireSource(source), pageSize, ...(systemCode === undefined ? {} : { systemCode }), ...(businessObject === undefined ? {} : { businessObject }), ...(cursor === undefined ? {} : { cursor }), ...(directiveCounts ? { directiveCounts: true } : {}) }, signal),
    methodsAll: async (args, signal) => {
      if (!Number.isSafeInteger(args?.pageSize) || args.pageSize < 1) throw new TypeError('methodsAll pages with an explicit positive pageSize');
      const items = [], cursors = new Set(); let cursor, digest;
      do {
        const page = await api.methods({ ...args, ...(cursor === undefined ? {} : { cursor }) }, signal); if (!page.ok) return page;
        if (digest !== undefined && page.value.selectionDigest !== digest) return { ok: false, error: { code: 'CONFLICT', message: 'The native selection changed while paging', uncertain: false, retryable: false } };
        digest = page.value.selectionDigest; items.push(...page.value.items); cursor = page.value.nextCursor ?? undefined;
        if (cursor && cursors.has(cursor)) return { ok: false, error: { code: 'INTEGRITY', message: 'Native method paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      return { ok: true, value: { items, selectionDigest: digest, complete: true, consistency: 'separate native pages; methods can move between pages when they change' } };
    },
    readObject: ({ source, businessObject }, signal) => call('methods.read', { source: requireSource(source), businessObject }, signal),
    method: (source, methodCode, signal) => call('method.get', { source: requireSource(source), methodCode }, signal),
    directives: ({ source, ...filters } = {}, signal) => call('directives.list', { source: requireSource(source), ...filters }, signal),
    workflow: async (directiveId, signal) => {
      const result = await call('workflow.get', { directiveId }, signal);
      return result.ok ? { ok: true, value: { ...result.value, workflow: JSON.parse(result.value.workflowJson) } } : result;
    },
    context: ({ source, methodCode, directiveId, workflow }, signal) =>
      call('context.get', { source: requireSource(source), methodCode, directiveId, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    preview: (args, signal) => changes('changes.preview', args, signal),
    apply: (args, signal) => changes('changes.apply', args, signal),
    // Convenience: one directive's field and/or workflow change, bound to the caller-read definition and row revision.
    writeDirective: ({ baseDefinition, directiveId, fields = {}, workflow, operationId, validation, edits = [] }, signal) => {
      const row = directiveRow(baseDefinition, directiveId);
      if (!record(fields)) throw new TypeError('Directive fields must be an explicit patch');
      const patch = { ...fields, ...(workflow === undefined ? {} : { 'Body.Workflow': workflowText(workflow) }) };
      if (!Object.keys(patch).length && !edits.length) throw new TypeError('The directive write changes nothing');
      return changes('changes.apply', { ...methodOf(baseDefinition), operationId, expectedDigest: baseDefinition.sourceDigest,
        ...(validation === undefined ? {} : { validation }),
        edits: [...edits, ...(Object.keys(patch).length ? [{ changeId: 'directive', table: 'BpDirective', changeKind: 'update', sysRowId: row.sysRowID, sysRevId: row.sysRevID, fields: patch }] : [])] }, signal);
    },
    setEnabled: ({ baseDefinition, directiveId, enabled, operationId, validation = enabled ? 'require' : 'none' }, signal) =>
      api.writeDirective({ baseDefinition, directiveId, fields: { IsEnabled: enabled === true }, operationId, validation }, signal),
    deleteDirective: ({ baseDefinition, directiveId, operationId }, signal) => {
      const row = directiveRow(baseDefinition, directiveId);
      return changes('changes.apply', { ...methodOf(baseDefinition), operationId, expectedDigest: baseDefinition.sourceDigest,
        edits: [{ changeId: 'delete', table: 'BpDirective', changeKind: 'delete', sysRowId: row.sysRowID, sysRevId: row.sysRevID }] }, signal);
    },
    createDirective: ({ source, methodCode, directiveType, expectedDigest, operationId, fields = {}, workflow, validation }, signal) => {
      if (!Number.isSafeInteger(directiveType)) throw new TypeError('An explicit numeric directiveType is required');
      if (!record(fields)) throw new TypeError('Directive fields must be an explicit patch');
      const values = Object.entries({ ...fields, ...(workflow === undefined ? {} : { 'Body.Workflow': workflowText(workflow) }) })
        .filter(([, value]) => value !== undefined).map(([field, value]) => typedValue('directive', field, value));
      return call('directive.create', { source: requireSource(source), methodCode, directiveType, expectedDigest, operationId, values,
        ...(validation === undefined ? {} : { validation }) }, signal);
    },
    validateDirective: ({ workflow, ...args }, signal) => draft('validation.directive', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    validateCode: ({ workflow, ...args }, signal) => draft('validation.code', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    completeCode: ({ workflow, ...args }, signal) => draft('completion.code', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    validateExpression: ({ workflow, ...args }, signal) => draft('validation.expression', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    completeExpression: ({ workflow, ...args }, signal) => draft('completion.expression', { ...args, ...(workflow === undefined ? {} : { workflowJson: workflowText(workflow) }) }, signal),
    authoring: (name, args = {}, signal) => call(`authoring.${name}`, args, signal),
    capture: (args, signal) => call('capture.open', args, signal),
    export: (args, signal) => call('export.capture', args, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId }, signal),
    stageInput: args => stageOwnedInput(call, args),
    inspectImport: (args, signal) => call('import.inspect', args, signal),
    previewImport: (args, signal) => call('import.preview', args, signal),
    import: (args, signal) => call('import.apply', args, signal),
    registerMethods: (args, signal) => call('methods.register', args, signal),
    prepareTriggers: (args, signal) => call('triggers.prepare', args, signal),
    regenerateUbaq: (args, signal) => call('ubaq.regenerate', args, signal),
    updateGroup: (args, signal) => call('group.update', args, signal),
    deleteGroup: (args, signal) => call('group.delete', args, signal),
    status: (operationId, signal) => call('operation.status', { operationId }, signal),
    reconcile: (operationId, signal) => call('operation.reconcile', { operationId }, signal),
    closeOperation: (operationId, signal) => call('operation.close', { operationId }, signal),
    content: args => acquireBpmContent({ ...args, bpm: api }),
    search: async args => searchBpmContent(args.content ?? await api.content(args), args),
    referenceMarkdown: async args => generateBpmReferenceMarkdown(args.content ?? await api.content(args)),
    relationships: async (args = {}) => analyzeBpmRelationships(args.content ?? await api.content(args), args),
    location: (source, methodCode, representation, directiveId, captureId) => ({ plugin: address,
      location: { source: requireSource(source), methodCode, representation, ...(directiveId === undefined ? {} : { directiveId }), ...(captureId === undefined ? {} : { captureId }) } }),
    packageLocation: captureId => ({ plugin: address, location: { representation: 'package.bpm', captureId } })
  });
}
