import { sha256 } from './sha256.mjs';

// Content operations borrow supplied content. They perform no source I/O or upload.
const encoder = new TextEncoder();
const fail = (code, message) => { throw Object.assign(Error(message), { code, typedFailure: true }); };
const own = (object, key) => Object.hasOwn(object, key);
const object = value => value !== null && typeof value === 'object' && !Array.isArray(value);

export function canonicalEvidence(value) {
  const active = new Set();
  function visit(current) {
    if (current === null) return 'null';
    if (typeof current === 'bigint') fail('INVALID_CONTENT', 'Encode long and decimal values as exact text with an explicit schema; BigInt must not alias a JSON string identity');
    if (typeof current === 'number') {
      if (!Number.isFinite(current) || Number.isInteger(current) && !Number.isSafeInteger(current))
        fail('LOSSY_VALUE', 'Evidence numbers must be finite and integral values must be exact; supply long/decimal text with its schema');
      return JSON.stringify(current);
    }
    if (typeof current === 'string' || typeof current === 'boolean') return JSON.stringify(current);
    if (typeof current !== 'object' || current instanceof Date || current instanceof Uint8Array)
      fail('INVALID_CONTENT', 'Evidence needs explicit JSON values; retain dates and binary values in their declared representation');
    if (active.has(current)) fail('INVALID_CONTENT', 'Evidence contains a cycle');
    active.add(current);
    let result;
    if (Array.isArray(current)) {
      for (let index = 0; index < current.length; index++) if (!own(current, index)) fail('INVALID_CONTENT', 'Sparse evidence arrays are not supported');
      result = '[' + current.map(visit).join(',') + ']';
    } else {
      const prototype = Object.getPrototypeOf(current);
      if (prototype !== Object.prototype && prototype !== null) fail('INVALID_CONTENT', 'Evidence objects must be plain records');
      result = '{' + Object.keys(current).sort().map(key => JSON.stringify(key) + ':' + visit(current[key])).join(',') + '}';
    }
    active.delete(current);
    return result;
  }
  return visit(value);
}

export function evidenceIdentity(source) {
  if (!object(source)) fail('INVALID_SOURCE', 'An explicit evidence source is required');
  return sha256(encoder.encode(canonicalEvidence(source)));
}

export function createEvidenceArtifact({ document, fileName = 'evidence.json' }) {
  if (typeof fileName !== 'string' || !fileName) fail('INVALID_CONTENT', 'Artifact filename is required');
  const text = canonicalEvidence(document), bytes = encoder.encode(text + '\n');
  return Object.freeze({ fileName, byteLength: bytes.length, sha256: sha256(bytes), representation: 'ferry.evidence.json/1',
    read: async (offset, length, signal) => {
      signal?.throwIfAborted();
      if (!Number.isSafeInteger(offset) || offset < 0 || !Number.isSafeInteger(length) || length < 1)
        fail('INVALID_REQUEST', 'Artifact reads require a nonnegative exact offset and positive exact length');
      return bytes.slice(offset, Math.min(bytes.length, offset + length));
    } });
}

export function importHar(text, { source, originalSha256 } = {}) {
  if (typeof text !== 'string') fail('INVALID_CONTENT', 'HAR content must be text');
  let input;
  try { input = JSON.parse(text); } catch { fail('PARSE_FAILURE', 'HAR is not valid JSON'); }
  if (!Array.isArray(input?.log?.entries)) fail('PARSE_FAILURE', 'HAR must contain log.entries');
  canonicalEvidence(input); // Refuse a parsed unsafe integer rather than silently exporting its rounded value.
  const hash = originalSha256 ?? sha256(encoder.encode(text));
  if (!/^[a-f0-9]{64}$/.test(hash)) fail('INVALID_CONTENT', 'Original SHA-256 must be exact lowercase hexadecimal');
  const origin = source ?? { kind: 'supplied-content', format: 'har' };
  const sourceId = evidenceIdentity(origin);
  const records = input.log.entries.map((entry, index) => {
    if (!object(entry?.request) || !object(entry?.response) || typeof entry.request.url !== 'string' || typeof entry.request.method !== 'string')
      fail('PARSE_FAILURE', 'HAR entry is missing its request/response contract');
    return { sourceId, originalSha256: hash, ordinal: String(index + 1), identity: sourceId + ':' + hash + ':' + (index + 1),
      method: entry.request.method, url: entry.request.url, status: entry.response.status ?? null,
      startedText: entry.startedDateTime ?? null, durationMs: entry.time ?? null,
      request: structuredClone(entry.request), response: structuredClone(entry.response), timings: structuredClone(entry.timings ?? null),
      originalEntry: structuredClone(entry) };
  });
  return { schema: 'ferry.evidence.har/1', source: structuredClone(origin), sourceId, originalSha256: hash,
    originalRepresentation: originalSha256 ? 'caller-asserted-original-hash' : 'supplied-text-utf8',
    complete: true, records, coverage: { part: 'supplied-HAR', complete: true, records: records.length, uploaded: false } };
}

function xmlDocument(xml, parseXml) {
  if (typeof xml !== 'string') fail('INVALID_CONTENT', 'XML content must be text');
  // Inspect real declarations, without rejecting the same text inside a comment or CDATA.
  const declarations = xml.replace(/<!--[\s\S]*?-->|<!\[CDATA\[[\s\S]*?\]\]>/g, '');
  if (/<!DOCTYPE|<!ENTITY/i.test(declarations)) fail('UNSUPPORTED_FORMAT', 'Evidence XML must not contain DTD or entity declarations');
  const parse = parseXml ?? (globalThis.DOMParser ? value => new globalThis.DOMParser().parseFromString(value, 'application/xml') : null);
  if (!parse) fail('CODEC_UNAVAILABLE', 'An XML DOM parser is required in this runtime; supply parseXml or use the native codec');
  const document = parse(xml);
  const root = document?.documentElement;
  // Chromium can retain the attempted root and insert an XHTML parsererror.
  // Restrict markers to document/root children so a recorded UserData element
  // with that name does not become a false parser failure.
  const errorNamespaces = new Set(['http://www.mozilla.org/newlayout/xml/parsererror.xml', 'http://www.w3.org/1999/xhtml']);
  const errorMarkers = Array.from(document?.getElementsByTagNameNS?.('*', 'parsererror') ?? []).some(node => errorNamespaces.has(node.namespaceURI) && (node.parentNode === document || node.parentNode === root));
  if (!root || root.localName === 'parsererror' || errorMarkers)
    fail('PARSE_FAILURE', 'Evidence XML is not a valid document');
  return document;
}
const children = element => Array.from(element?.childNodes ?? []).filter(node => node.nodeType === 1);
const child = (element, name) => children(element).find(node => node.localName === name);
const textOf = (element, name) => child(element, name)?.textContent ?? null;

export function importEventXml(xml, { source, originalSha256, parseXml, serializeXml } = {}) {
  const document = xmlDocument(xml, parseXml), root = document.documentElement;
  const events = root.localName === 'Event' ? [root] : root.localName === 'Events' ? children(root) : null;
  if (!events || events.some(event => event.localName !== 'Event')) fail('UNSUPPORTED_FORMAT', 'Expected Windows Event or Events XML; EVTX bytes need a qualified binary codec');
  const hash = originalSha256 ?? sha256(encoder.encode(xml));
  if (!/^[a-f0-9]{64}$/.test(hash)) fail('INVALID_CONTENT', 'Original SHA-256 must be exact lowercase hexadecimal');
  const origin = source ?? { kind: 'supplied-content', format: 'windows-event-xml' }, sourceId = evidenceIdentity(origin);
  const serialize = serializeXml ?? (globalThis.XMLSerializer ? element => new globalThis.XMLSerializer().serializeToString(element) : null);
  const records = events.map((event, index) => {
    const system = child(event, 'System');
    if (!system) fail('PARSE_FAILURE', 'Event has no System metadata');
    const eventData = child(event, 'EventData'), userData = child(event, 'UserData'), rendering = child(event, 'RenderingInfo');
    const fields = [];
    for (const [position, data] of children(eventData).entries()) fields.push({ name: data.getAttribute('Name') || 'Value ' + (position + 1), value: data.textContent });
    const positioned = (elements, prefix) => {
      const positions = new Map();
      return elements.map(element => {
        const name = '{' + (element.namespaceURI ?? '') + '}' + element.localName, ordinal = (positions.get(name) ?? 0) + 1;
        positions.set(name, ordinal); return { element, path: prefix + name + '[' + ordinal + ']' };
      });
    };
    const pending = positioned(children(userData), '').reverse();
    while (pending.length) {
      const { element, path } = pending.pop(), nodes = children(element);
      if (!nodes.length) fields.push({ name: 'UserData/' + path, value: element.textContent });
      for (const attribute of Array.from(element.attributes ?? [])) if (attribute.namespaceURI !== 'http://www.w3.org/2000/xmlns/')
        fields.push({ name: 'UserData/' + path + '/@{' + (attribute.namespaceURI ?? '') + '}' + attribute.localName, value: attribute.value });
      for (const item of positioned(nodes, path + '/').reverse()) pending.push(item);
    }
    const message = textOf(rendering, 'Message');
    return { sourceId, originalSha256: hash, ordinal: String(index + 1), identity: sourceId + ':' + hash + ':' + (index + 1),
      eventRecordIdText: textOf(system, 'EventRecordID'), eventIdText: textOf(system, 'EventID'), channel: textOf(system, 'Channel'),
      machine: textOf(system, 'Computer'), provider: child(system, 'Provider')?.getAttribute('Name') ?? null,
      timeText: child(system, 'TimeCreated')?.getAttribute('SystemTime') ?? null, levelText: textOf(system, 'Level'),
      activityId: child(system, 'Correlation')?.getAttribute('ActivityID') ?? null,
      relatedActivityId: child(system, 'Correlation')?.getAttribute('RelatedActivityID') ?? null,
      message, messageStatus: message ? 'available' : 'not-recorded', fields,
      eventXml: serialize ? serialize(event) : null, eventXmlRepresentation: serialize ? 'serialized-event-element' : 'unavailable' };
  });
  return { schema: 'ferry.evidence.windows-event-xml/1', source: structuredClone(origin), sourceId, originalSha256: hash,
    originalRepresentation: originalSha256 ? 'caller-asserted-original-hash' : 'supplied-text-utf8',
    complete: true, originalXml: xml, records, coverage: { part: 'supplied-Event-XML', complete: true, records: records.length, uploaded: false } };
}

export function normalizeTaskParameters(rows) {
  if (!Array.isArray(rows)) fail('INVALID_CONTENT', 'Task parameter rows must be an explicit collection');
  const slots = ['ParamCharacter', 'ParamLogical', 'ParamInteger', 'ParamLong', 'ParamDecimal', 'ParamDate', 'ParamToken'];
  const declared = { string: 'ParamCharacter', character: 'ParamCharacter', nvarchar: 'ParamCharacter', boolean: 'ParamLogical', bool: 'ParamLogical', bit: 'ParamLogical',
    int: 'ParamInteger', int32: 'ParamInteger', integer: 'ParamInteger', long: 'ParamLong', int64: 'ParamLong', decimal: 'ParamDecimal', numeric: 'ParamDecimal',
    date: 'ParamDate', datetime: 'ParamDate' };
  return rows.map(row => {
    if (!object(row)) fail('INVALID_CONTENT', 'Task parameter must be a record');
    canonicalEvidence(row);
    const originalType = row.ParamDataType ?? '', type = String(originalType).replace(/^System\./i, '').trim().toLowerCase();
    const originalSlots = slots.filter(slot => own(row, slot)).map(slot => ({ slot, value: structuredClone(row[slot]), isNull: row[slot] === null }));
    let selected = declared[type], resolution = selected ? (own(row, selected) ? 'declared' : 'missing-slot') : 'unknown';
    if (!selected) {
      const populated = originalSlots.filter(slot => !slot.isNull);
      if (populated.length === 1) { selected = populated[0].slot; resolution = type ? 'unknown-type-inferred' : 'inferred'; }
      else if (populated.length > 1) resolution = 'ambiguous';
    }
    return { name: row.ParamName ?? null, label: row.ParamLabel ?? null, originalType, resolution, selectedSlot: selected ?? null,
      value: selected && own(row, selected) ? structuredClone(row[selected]) : null, originalSlots, original: structuredClone(row) };
  });
}

export function materializeEvidenceDataset(model) {
  if (model?.schema !== 'ferry.evidence.dataset/1' || !Array.isArray(model.tables) || !Array.isArray(model.columns) || !Array.isArray(model.cells))
    fail('INVALID_CONTENT', 'Expected a typed Ferry native dataset evidence page');
  canonicalEvidence(model);
  const tables = new Map();
  for (const table of model.tables) {
    if (typeof table.name !== 'string' || !table.name || tables.has(table.name) || !Number.isSafeInteger(table.rowCount) || table.rowCount < 0)
      fail('INVALID_CONTENT', 'Dataset table identity or row count is invalid');
    tables.set(table.name, { ...structuredClone(table), columns: [], rows: Array.from({ length: table.rowCount }, (_, row) => ({ row, cells: Object.create(null) })) });
  }
  for (const column of model.columns) {
    const table = tables.get(column.table);
    if (!table || typeof column.name !== 'string' || table.columns.some(value => value.name === column.name)) fail('INVALID_CONTENT', 'Unknown or duplicate dataset column');
    table.columns.push(structuredClone(column));
  }
  for (const cell of model.cells) {
    const table = tables.get(cell.table), row = table?.rows[cell.row];
    if (!row || !Number.isSafeInteger(cell.row) || cell.row < 0 || !table.columns.some(column => column.name === cell.column) || own(row.cells, cell.column) || typeof cell.isNull !== 'boolean' || typeof cell.valueType !== 'string' || (cell.isNull ? cell.valueText !== null : typeof cell.valueText !== 'string'))
      fail('INVALID_CONTENT', 'Dataset cell identity, type or nullness is invalid');
    Object.defineProperty(row.cells, cell.column, { value: structuredClone(cell), enumerable: true });
  }
  return { schema: 'ferry.evidence.materialized-dataset/1', tables: [...tables.values()], typeAuthority: model.typeAuthority,
    timeSemantics: model.timeSemantics, interpretation: 'exact typed cell facts; values are not silently converted to JavaScript numbers or UTC' };
}

export function compareEvidence(left, right) {
  canonicalEvidence(left); canonicalEvidence(right);
  const differences = [], pending = [{ left, right, path: '', leftPresent: true, rightPresent: true }];
  while (pending.length) {
    const item = pending.pop(), a = item.left, b = item.right;
    if (!item.leftPresent || !item.rightPresent) { differences.push(item); continue; }
    if (Object.is(a, b)) continue;
    const arrays = Array.isArray(a) && Array.isArray(b), records = object(a) && object(b);
    if (arrays || records) {
      const keys = [...new Set([...Object.keys(a), ...Object.keys(b)])].sort();
      for (const key of keys.reverse()) pending.push({ left: a[key], right: b[key], path: item.path + '/' + key.replaceAll('~', '~0').replaceAll('/', '~1'), leftPresent: own(a, key), rightPresent: own(b, key) });
    } else differences.push(item);
  }
  return { schema: 'ferry.evidence.comparison/1', policy: 'explicit-json-values-and-array-position', complete: true,
    equal: differences.length === 0, leftSha256: sha256(encoder.encode(canonicalEvidence(left))), rightSha256: sha256(encoder.encode(canonicalEvidence(right))),
    differences: differences.map(item => ({ path: item.path, leftPresent: item.leftPresent, rightPresent: item.rightPresent,
      ...(item.leftPresent ? { left: item.left } : {}), ...(item.rightPresent ? { right: item.right } : {}) })) };
}

export function transformEvidence(document, { recipe, transform }) {
  if (!object(recipe) || typeof transform !== 'function') fail('INVALID_REQUEST', 'An explicit transformation recipe and function are required');
  const originalSha256 = sha256(encoder.encode(canonicalEvidence(document))), result = transform(structuredClone(document));
  const derivativeSha256 = sha256(encoder.encode(canonicalEvidence(result)));
  return { schema: 'ferry.evidence.derivative/1', originalSha256, derivativeSha256, recipe: structuredClone(recipe), document: result };
}

export function exportEvidenceCsv(rows, { columns, spreadsheetSafe = true } = {}) {
  if (!Array.isArray(rows) || !Array.isArray(columns) || columns.some(column => typeof column !== 'string') || new Set(columns).size !== columns.length)
    fail('INVALID_REQUEST', 'CSV needs explicit rows and unique scalar column names');
  const cell = value => {
    if (value !== null && value !== undefined && !['string', 'number', 'boolean', 'bigint'].includes(typeof value)) fail('INVALID_CONTENT', 'CSV is a scalar projection; nested evidence needs a structured representation');
    if (value !== undefined) canonicalEvidence(value);
    let text = value == null ? '' : String(value);
    if (spreadsheetSafe && /^\s*[=+@-]/.test(text)) text = "'" + text;
    return '"' + text.replaceAll('"', '""') + '"';
  };
  return { text: [columns.map(cell).join(','), ...rows.map(row => columns.map(column => cell(row[column])).join(','))].join('\r\n'),
    projection: { columns: [...columns], nullAndMissing: 'empty-cell', spreadsheetSafe, originalValuesUnchanged: true } };
}

export function prepareEvidenceBundle({ entries, outcomes, selection, generatedAt }) {
  if (!Array.isArray(entries) || !Array.isArray(outcomes) || !object(selection) || typeof generatedAt !== 'string')
    fail('INVALID_REQUEST', 'Bundle requires explicit entries, outcomes, selection and generation time');
  const names = new Set();
  for (const entry of entries) {
    if (typeof entry.entryName !== 'string' || !entry.entryName || names.has(entry.entryName) || entry.entryName === 'evidence-manifest.json' ||
      !entry.source?.plugin || !object(entry.source.location) || !Number.isSafeInteger(entry.byteLength) || entry.byteLength < 0 || !/^[a-f0-9]{64}$/.test(entry.sha256 ?? ''))
      fail('INVALID_REQUEST', 'Bundle entries need unique names, exact Ferry sources and retained immutable content facts');
    names.add(entry.entryName);
  }
  const manifest = { schema: 'ferry.evidence.bundle/1', generatedAt, selection: structuredClone(selection),
    consistency: 'independent-captures', complete: outcomes.every(outcome => outcome.complete === true && outcome.ok === true),
    entries: entries.map(entry => ({ entryName: entry.entryName, source: structuredClone(entry.source), byteLength: entry.byteLength, sha256: entry.sha256 })),
    outcomes: structuredClone(outcomes) };
  return { manifest, manifestArtifact: createEvidenceArtifact({ document: manifest, fileName: 'evidence-manifest.json' }),
    entries: entries.map(entry => ({ entryName: entry.entryName, kind: 'file', source: structuredClone(entry.source) })) };
}
