// Baq owns native BAQ semantics; this facade supplies typed arguments, recovery IDs and a definition comparison.
// The provider is read-only: it lists and reads definitions, exports native .baq archives and captures results.
const provider = 'FerryBaq/FerryPlugin_Baq';
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const requireId = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('An explicit pageSize (0 or more) is required'); return value; };

// Cells that describe a stored row rather than the query: identities, revisions and audit stamps.
const volatileFields = new Set(['sysRowID', 'sysRevID', 'rowMod', 'bitFlag', 'company', 'glbCompany', 'lastUpdated', 'lastUpdatedBy', 'specifiedProperties']);
const guidText = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
// Natural keys for the designer tables whose identity is known from the native shape. Other tables are
// compared as sets of whole rows, so they report added and removed rows but never "changed".
const tableKeys = {
  dynamicQueryDesigner: () => 'query',
  querySubQueryDesigner: row => row.name,
  queryTableDesigner: row => `${row.subQueryID}/${row.tableID}`,
  queryFieldDesigner: row => `${row.subQueryID}/${row.alias || `${row.tableID}.${row.fieldName}`}`,
  queryFieldAttributeDesigner: row => `${row.subQueryID}/${row.tableID}.${row.fieldName}/${row.attributeName}`,
  queryWhereItemDesigner: row => `${row.subQueryID}/${row.tableID}/${row.seq}`,
  queryParameterDesigner: row => row.parameterID
};
const stable = value => JSON.stringify(value, (key, cell) => record(cell) ? Object.fromEntries(Object.entries(cell).sort(([a], [b]) => a < b ? -1 : a > b ? 1 : 0)) : cell);

// Rows of one definition without stored-row identity. Subquery GUIDs become subquery names, so two
// environments (or an exported and re-imported copy) compare by meaning. With ignoreGeneratedIds, other
// GUID-valued *ID cells are dropped too, because Epicor generates them per row.
function normalize(definition, ignoreGeneratedIds) {
  if (!record(definition) || !Array.isArray(definition.dynamicQueryDesigner)) throw new TypeError('A complete query.get definition is required');
  const subqueryNames = new Map((definition.querySubQueryDesigner ?? []).map(row => [String(row.subQueryID).toLowerCase(), row.name]));
  const tables = {};
  for (const [table, rows] of Object.entries(definition)) {
    if (!Array.isArray(rows)) continue;
    tables[table] = rows.map(row => {
      const clean = {};
      for (const [field, value] of Object.entries(row)) {
        if (volatileFields.has(field)) continue;
        if (field === 'subQueryID' || field === 'originSubQueryID') { clean[field] = subqueryNames.get(String(value).toLowerCase()) ?? value; continue; }
        if (ignoreGeneratedIds && /ID$/.test(field) && typeof value === 'string' && guidText.test(value)) continue;
        clean[field] = value;
      }
      return clean;
    });
  }
  return tables;
}

// Compares two definitions from query.get (for example two environments, or before and after an edit).
// Returns { same, tables: [{ table, added, removed, changed: [{ key, fields: [{ field, left, right }] }] }] }.
export function compareDefinitions(left, right, { ignoreGeneratedIds = true } = {}) {
  const a = normalize(left, ignoreGeneratedIds), b = normalize(right, ignoreGeneratedIds);
  const tables = [];
  for (const table of [...new Set([...Object.keys(a), ...Object.keys(b)])].sort()) {
    const keyOf = tableKeys[table] ?? (row => stable(row));
    const index = rows => { const map = new Map(); for (const row of rows ?? []) { const key = keyOf(row); map.set(key, [...(map.get(key) ?? []), row]); } return map; };
    const leftRows = index(a[table]), rightRows = index(b[table]);
    const added = [], removed = [], changed = [];
    for (const key of [...new Set([...leftRows.keys(), ...rightRows.keys()])]) {
      const l = leftRows.get(key) ?? [], r = rightRows.get(key) ?? [];
      if (!l.length) { added.push(key); continue; }
      if (!r.length) { removed.push(key); continue; }
      if (l.length !== 1 || r.length !== 1) { if (stable(l) !== stable(r)) changed.push({ key, fields: [{ field: '*', left: l.length, right: r.length }] }); continue; }
      const fields = [...new Set([...Object.keys(l[0]), ...Object.keys(r[0])])].sort()
        .filter(field => stable(l[0][field] ?? null) !== stable(r[0][field] ?? null))
        .map(field => ({ field, left: l[0][field] ?? null, right: r[0][field] ?? null }));
      if (fields.length) changed.push({ key, fields });
    }
    if (added.length || removed.length || changed.length) tables.push({ table, added, removed, changed });
  }
  return { same: tables.length === 0, tables };
}

export function createBaq({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Baq is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    if (!result.ok) return { ...result, error: { ...result.error, ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const listArgs = ({ pageSize, cursor, prefix, authorId, isShared, systemFlag, updatable, extQuery } = {}) => ({ pageSize: requirePageSize(pageSize),
    ...Object.fromEntries(Object.entries({ cursor, prefix, authorId, isShared, systemFlag, updatable, extQuery }).filter(([, value]) => value !== undefined)) });
  let api;
  return api = Object.freeze({
    address, raw: call, compareDefinitions,
    describe: signal => call('schema.describe', {}, signal),
    queries: (args, signal) => call('queries.list', listArgs(args), signal),
    // Every page of one selection. Native pages can shift when queries change while paging.
    queriesAll: async (args, signal) => {
      if (!Number.isSafeInteger(args?.pageSize) || args.pageSize < 1) throw new TypeError('queriesAll pages with an explicit positive pageSize');
      const items = [], cursors = new Set(); let cursor;
      do {
        const page = await api.queries({ ...args, ...(cursor === undefined ? {} : { cursor }) }, signal); if (!page.ok) return page;
        items.push(...page.value.items); cursor = page.value.nextCursor ?? undefined;
        if (cursor && cursors.has(cursor)) return { ok: false, error: { code: 'INTEGRITY', message: 'Native query paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      return { ok: true, value: { items, complete: true, consistency: 'separate native pages; queries can move between pages when they change' } };
    },
    query: (queryId, signal) => call('query.get', { queryId: requireId('queryId', queryId) }, signal),
    // Native .baq archives: one query gives export.baq, several give export.zip with manifest.json.
    exportQueries: ({ captureId, queryIds }, signal) => {
      if (!Array.isArray(queryIds) || !queryIds.length) throw new TypeError('Select at least one queryId');
      return call('export.capture', { captureId: requireId('captureId', captureId), queryIds: queryIds.map(id => requireId('queryId', id)) }, signal);
    },
    // Runs a BAQ on the server into a CSV or JSON Lines capture. An updatable BAQ runs
    // too; its GetList BPM directives run as the caller and the receipt says updatable.
    // maxRows and maxPages are optional caller-chosen limits with no default; the receipt's truncated and
    // stopReason say whether a limit (or cancelCapture) cut the result short.
    captureResults: ({ captureId, queryId, format = 'csv', pageSize, parameters = {}, maxRows, maxPages }, signal) => {
      if (!['csv', 'jsonl'].includes(format)) throw new TypeError('format must be csv or jsonl');
      if (!record(parameters)) throw new TypeError('parameters is an object of parameterId to value');
      for (const [name, value] of Object.entries({ maxRows, maxPages }))
        if (value !== undefined && (!Number.isSafeInteger(value) || value < 1 || value > 2147483647)) throw new TypeError(`${name} is a whole number from 1; omit it to capture the whole result`);
      return call('results.capture', { captureId: requireId('captureId', captureId), queryId: requireId('queryId', queryId), format, pageSize: requirePageSize(pageSize),
        // Epicor execution parameters are text; one value type keeps the native collection uniform.
        parameters: Object.entries(parameters).map(([parameterId, value]) => ({ parameterId, value: value === null ? null : String(value) })),
        ...(maxRows === undefined ? {} : { maxRows }), ...(maxPages === undefined ? {} : { maxPages }) }, signal);
    },
    // Asks a running results capture to stop before its next native execution; it keeps the rows it has.
    cancelCapture: (captureId, signal) => call('capture.cancel', { captureId: requireId('captureId', captureId) }, signal),
    captureStatus: (captureId, signal) => call('capture.status', { captureId: requireId('captureId', captureId) }, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId: requireId('captureId', captureId) }, signal),
    // Download sources for ferry.download / files: a live view of one query, or a retained capture's file.
    location: (queryId, representation = 'definition.json') => ({ plugin: address, location: { queryId: requireId('queryId', queryId), representation } }),
    captureLocation: captureId => ({ plugin: address, location: { captureId: requireId('captureId', captureId) } })
  });
}
