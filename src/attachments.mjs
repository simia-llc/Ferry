// Attachments owns native attachment semantics; this facade supplies typed arguments, recovery IDs and locations.
// The provider is read-only: it lists attachments and document types, checks storage and captures stored files.
const provider = 'FerryAttachments/FerryPlugin_Attachments';
const requireId = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('An explicit pageSize (0 or more) is required'); return value; };
const requireRef = value => { if (!Number.isSafeInteger(value) || value < 1 || value > 2147483647) throw new TypeError('xFileRefNum is a positive Int32'); return value; };
const requireRefs = values => {
  if (!Array.isArray(values) || !values.length) throw new TypeError('Select at least one xFileRefNum');
  if (new Set(values.map(requireRef)).size !== values.length) throw new TypeError('xFileRefNums must be unique');
  return values;
};
const recordFields = ['relatedToSchemaName', 'relatedToFile', 'foreignSysRowId', 'key1', 'key2', 'key3', 'key4', 'key5', 'key6'];
const pick = (source, names) => Object.fromEntries(names.filter(name => source?.[name] !== undefined).map(name => [name, source[name]]));

export function createAttachments({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Attachments is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    if (!result.ok) return { ...result, error: { ...result.error, ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const listArgs = (args = {}) => {
    const selection = pick(args, [...recordFields, 'cursor']);
    if (args.xFileRefNum !== undefined) selection.xFileRefNum = requireRef(args.xFileRefNum);
    return { pageSize: requirePageSize(args.pageSize), ...selection };
  };
  let api;
  return api = Object.freeze({
    address, raw: call,
    describe: signal => call('schema.describe', {}, signal),
    // Non-credential document type facts: storage kind, link-only, size and extension settings.
    docTypes: signal => call('docTypes.list', {}, signal),
    // One native page of attachment links, filtered by exact record fields. Native pages can shift while paging.
    list: (args, signal) => call('attachments.list', listArgs(args), signal),
    listAll: async (args, signal) => {
      if (!Number.isSafeInteger(args?.pageSize) || args.pageSize < 1) throw new TypeError('listAll pages with an explicit positive pageSize');
      const items = [], cursors = new Set(); let cursor;
      do {
        const page = await api.list({ ...args, ...(cursor === undefined ? {} : { cursor }) }, signal); if (!page.ok) return page;
        items.push(...page.value.items); cursor = page.value.nextCursor || undefined;
        if (cursor && cursors.has(cursor)) return { ok: false, error: { code: 'INTEGRITY', message: 'Native attachment paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      return { ok: true, value: { items, complete: true, consistency: 'separate native pages; attachments can move between pages when they change' } };
    },
    // Every table that has attachments, in table order (business-object reads only).
    tables: signal => call('attachments.tables', {}, signal),
    // One page of a table's records (distinct key tuples) with attachment counts, in key order; a record never
    // splits across pages. Follow nextCursor.
    records: ({ relatedToFile, relatedToSchemaName, pageSize, cursor } = {}, signal) => {
      if (!Number.isSafeInteger(pageSize) || pageSize < 1) throw new TypeError('records pages with an explicit positive pageSize');
      return call('attachments.records', { relatedToFile: requireId('relatedToFile', relatedToFile), pageSize, ...(relatedToSchemaName ? { relatedToSchemaName } : {}), ...(cursor ? { cursor } : {}) }, signal);
    },
    // One status per reference: exists, missingAtSource, linkOnly, notFound, storageNotConfigured, accessDenied or error.
    check: (xFileRefNums, signal) => call('files.check', { xFileRefNums: requireRefs(xFileRefNums) }, signal),
    // One reference captures as its file; several give files.zip with manifest.json and per-reference outcomes.
    capture: ({ captureId, xFileRefNums }, signal) => call('files.capture', { captureId: requireId('captureId', captureId), xFileRefNums: requireRefs(xFileRefNums) }, signal),
    captureStatus: (captureId, signal) => call('capture.status', { captureId: requireId('captureId', captureId) }, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId: requireId('captureId', captureId) }, signal),
    // Download sources for ferry.download / files: one live attachment, or a retained capture's file.
    location: xFileRefNum => ({ plugin: address, location: { xFileRefNum: requireRef(xFileRefNum) } }),
    captureLocation: captureId => ({ plugin: address, location: { captureId: requireId('captureId', captureId) } }),
    // A record folder for files.list: its attachments are listed as {xFileRefNum} files.
    recordLocation: record => {
      if (typeof record?.relatedToFile !== 'string' || !record.relatedToFile) throw new TypeError('A record location needs relatedToFile');
      return { plugin: address, location: pick(record, recordFields) };
    }
  });
}
