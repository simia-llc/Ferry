// Table reads rows from any BAQ-queryable Epicor table through the FerryTable provider. The provider builds an
// unsaved one-table BAQ from structured selections and runs it as the caller. This facade validates arguments,
// encodes where items for the typed boundary and restores rows under their exact field names.
const provider = 'FerryTable/FerryPlugin_Table';
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const requireText = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('An explicit pageSize (0 or more) is required'); return value; };
const defined = values => Object.fromEntries(Object.entries(values).filter(([, value]) => value !== undefined));
const pascal = name => name[0].toUpperCase() + name.slice(1);
const operators = new Set(['eq', 'ne', 'lt', 'le', 'gt', 'ge', 'between', 'startsWith', 'contains', 'endsWith', 'like', 'in', 'notIn', 'isNull', 'notNull']);
const grouped = new Set(['in', 'notIn', 'between']);

// Where values travel as text and the provider converts them by the field's SQL type. A JavaScript Date is
// refused: Epicor date-times have no time zone, so the caller states the exact ISO text it means.
function valueText(value) {
  if (typeof value === 'string') return value;
  if (typeof value === 'bigint') return value.toString();
  if (typeof value === 'boolean') return value ? 'true' : 'false';
  if (typeof value === 'number' && Number.isFinite(value)) return String(value);
  throw new TypeError('Where values are strings, finite numbers, bigints or booleans; write dates as ISO text');
}

// {field, op, value} and {field, op: in|notIn|between, values: [...]} become flat {field, op, value, set}
// records. Each grouped item gets its own set label, so two in-lists on one field stay separate groups.
export function encodeWhere(where = []) {
  if (!Array.isArray(where)) throw new TypeError('where is an array of {field, op, value | values}');
  const items = [];
  where.forEach((item, index) => {
    if (!record(item)) throw new TypeError('where items are objects');
    const field = requireText('where field', item.field), op = item.op;
    if (!operators.has(op)) throw new TypeError(`Unknown where operator: ${op}`);
    if (op === 'isNull' || op === 'notNull') {
      if (item.value !== undefined || item.values !== undefined) throw new TypeError(`${op} takes no value`);
      items.push({ field, op });
    } else if (grouped.has(op)) {
      const values = item.values;
      if (!Array.isArray(values) || !values.length) throw new TypeError(`${op} needs a nonempty values array`);
      if (op === 'between' && values.length !== 2) throw new TypeError('between needs [low, high]');
      for (const value of values) items.push({ field, op, value: valueText(value), set: `w${index}` });
    } else {
      if (item.values !== undefined) throw new TypeError(`${op} takes one value`);
      items.push({ field, op, value: valueText(item.value) });
    }
  });
  return items;
}

function encodeOrder(orderBy = []) {
  if (!Array.isArray(orderBy)) throw new TypeError('orderBy is an array of {field, direction}');
  return orderBy.map(item => {
    const entry = typeof item === 'string' ? { field: item } : item;
    if (!record(entry)) throw new TypeError('orderBy items are field names or {field, direction}');
    const direction = entry.direction ?? 'asc';
    if (direction !== 'asc' && direction !== 'desc') throw new TypeError('direction is asc or desc');
    return { field: requireText('orderBy field', entry.field), direction };
  });
}

function selection({ table, fields, where, orderBy } = {}) {
  if (fields !== undefined && (!Array.isArray(fields) || fields.some(field => typeof field !== 'string' || !field))) throw new TypeError('fields is an array of field names');
  return defined({ table: requireText('table (Schema.Table)', table), fields, where: where === undefined ? undefined : encodeWhere(where),
    orderBy: orderBy === undefined ? undefined : encodeOrder(orderBy) });
}

// The typed boundary names row columns after the fields; the generic decoder camel-cases them. The retained
// native dataset keeps the column names, so rows come back under exact field names in column order. Decimal
// and Int64 cells stay exact strings, as the column encodings say.
export function restoreRows(value) {
  const columns = value?.columns ?? [];
  const native = Array.isArray(value?.dataSet?.Rows) ? value.dataSet.Rows : null;
  const source = native ?? value?.rows ?? [];
  return source.map(row => Object.fromEntries(columns.map(column => {
    const key = native ? pascal(column.name) : column.name[0].toLowerCase() + column.name.slice(1);
    const cell = Object.hasOwn(row, key) ? row[key] : Object.hasOwn(row, column.name) ? row[column.name] : null;
    return [column.name, cell === undefined ? null : cell];
  })));
}

export function createTable({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Table is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    if (!result.ok) return { ...result, error: { ...result.error, ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const tablesArgs = ({ pageSize, cursor, prefix, schema } = {}) =>
    defined({ pageSize: pageSize === undefined ? undefined : requirePageSize(pageSize), cursor, prefix, schema });
  const queryArgs = args => ({ ...selection(args), pageSize: requirePageSize(args?.pageSize),
    ...defined({ cursor: args?.cursor, withTotal: args?.withTotal === undefined ? undefined : args.withTotal === true }) });
  let api;
  return api = Object.freeze({
    address, raw: call, encodeWhere, restoreRows,
    describe: signal => call('schema.describe', {}, signal),
    tables: (args, signal) => call('tables.list', tablesArgs(args), signal),
    // Every page of one catalog selection.
    tablesAll: async (args = {}, signal) => {
      const items = [], cursors = new Set(); let cursor;
      do {
        const page = await api.tables({ ...args, pageSize: args.pageSize ?? 0, ...(cursor === undefined ? {} : { cursor }) }, signal); if (!page.ok) return page;
        items.push(...page.value.tables); cursor = page.value.nextCursor ?? undefined;
        if (cursor && cursors.has(cursor)) return { ok: false, error: { code: 'INTEGRITY', message: 'Table catalog paging did not advance', uncertain: false, retryable: false } };
        if (cursor) cursors.add(cursor);
      } while (cursor);
      return { ok: true, value: { tables: items, complete: true } };
    },
    table: (table, signal) => call('table.describe', { table: requireText('table (Schema.Table)', table) }, signal),
    // One page. pageSize 0 runs the query once and returns every row in this reply.
    query: (args, signal) => {
      const sent = queryArgs(args); // argument errors throw before anything is sent, as in the other facades
      return call('rows.query', sent, signal).then(result => result.ok ? { ok: true, value: { ...result.value, rows: restoreRows(result.value) } } : result);
    },
    // Async iteration over native pages of one selection. Each page is a fresh execution (see consistency).
    pages: async function* (args, signal) {
      if (!Number.isSafeInteger(args?.pageSize) || args.pageSize < 1) throw new TypeError('pages() needs a positive pageSize');
      const cursors = new Set(); let cursor = args.cursor;
      do {
        const page = await api.query({ ...args, ...(cursor === undefined ? {} : { cursor }) }, signal);
        if (!page.ok) { yield page; return; }
        yield page;
        cursor = page.value.nextCursor ?? undefined;
        if (cursor && cursors.has(cursor)) { yield { ok: false, error: { code: 'INTEGRITY', message: 'Native row paging did not advance', uncertain: false, retryable: false } }; return; }
        if (cursor) cursors.add(cursor);
      } while (cursor);
    },
    // Writes the selection to an owned results.csv or results.jsonl on the server. One execution
    // (pageSize 0) is much faster than many small pages on a large table, with the same bytes.
    capture: ({ captureId, format = 'csv', pageSize, ...rest } = {}, signal) => {
      if (!['csv', 'jsonl'].includes(format)) throw new TypeError('format must be csv or jsonl');
      return call('rows.capture', { captureId: requireText('captureId', captureId), ...selection(rest), format, pageSize: requirePageSize(pageSize) }, signal);
    },
    captureStatus: (captureId, signal) => call('capture.status', { captureId: requireText('captureId', captureId) }, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId: requireText('captureId', captureId) }, signal),
    // Download source for ferry.download / files over a retained capture.
    captureLocation: captureId => ({ plugin: address, location: { captureId: requireText('captureId', captureId) } })
  });
}
