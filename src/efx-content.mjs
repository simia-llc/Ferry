// Derived tools over explicit, caller-scoped Efx content. No global cache or execution path.
import { sha256 } from './sha256.mjs';
import { own, nativeField as readNativeField, rows, required, now, emit, errorRecord, position, markdownCell as md, efxLibCall } from './content-common.mjs';

export const nativeField = readNativeField;
const statusFor = error => ['ACCESS_DENIED', 'EACCES', 'EPERM'].includes(error?.code) || [401, 403].includes(error?.status) ? 'denied' :
  ['ABORTED', 'ABORT_ERR', 'CANCELLED'].includes(error?.code) || error?.name === 'AbortError' ? 'cancelled' :
    ['REPRESENTATION_UNAVAILABLE', 'UNSUPPORTED_REPRESENTATION'].includes(error?.code) ? 'unsupported' : 'failed';
const json = value => JSON.stringify(value, null, 2);
const identity = row => ({ libraryId: nativeField(row, 'LibraryID'), functionId: nativeField(row, 'FunctionID') });

function exactNumbers(value) {
  if (typeof value === 'number' && (!Number.isFinite(value) || Number.isInteger(value) && !Number.isSafeInteger(value)))
    throw new TypeError('Content contains an unsafe integer; acquire the lossless efx-review/2 view');
  if (value && typeof value === 'object') for (const cell of Object.values(value)) exactNumbers(cell);
}

function definitionFromReview(review) {
  required(review?.schema === 'efx-review/2' && review.representation === 'definition.json' &&
    review.integerEncoding === 'SysRevID-and-unsafe-integers-as-decimal-strings', 'Unsupported definition review representation');
  const content = review.content;
  if (!content?.nativePackage) return content;
  const library = structuredClone(content.nativePackage.Library);
  required(library && Array.isArray(library.Functions), 'Native package definition lacks its Function inventory');
  const functions = library.Functions, signatures = [], libraryId = content.nativePackage.LibraryId;
  library.LibraryID = libraryId;
  for (const fn of functions) {
    fn.LibraryID = libraryId;
    for (const signature of fn.FunctionSignature ?? []) signatures.push({ ...signature, LibraryID: libraryId, FunctionID: fn.FunctionID });
    delete fn.FunctionSignature;
  }
  const refs = library.LibraryReferences ?? [];
  const definition = { EfxLibrary: [library], EfxFunction: functions, EfxFunctionSignature: signatures,
    EfxLibraryMapping: library.LibraryMappings ?? [] };
  ['Assembly', 'Table', 'Service', 'Library'].forEach((name, kind) => {
    definition[`EfxRef${name}`] = refs.filter(ref => Number(ref.ReferenceType) === kind);
  });
  delete library.Functions; delete library.LibraryReferences; delete library.LibraryMappings;
  return definition;
}

async function downloadDefinition(ferry, efx, item, chunkBytes, signal) {
  required(Number.isSafeInteger(chunkBytes) && chunkBytes > 0, 'Capture acquisition needs explicit positive chunkBytes');
  let bytes;
  const requestId = globalThis.crypto.randomUUID();
  const source = efx.location(item.libraryId, 'definition.json', undefined, item.captureId);
  const result = await ferry.download({ requestId, source, requestedChunkBytes: chunkBytes, signal, sink: {
    async prepare({ file }) { bytes = new Uint8Array(file.byteLength); return { acceptedBytes: 0 }; },
    async write(offset, part) { bytes.set(part, offset); },
    async finish() { return { byteLength: bytes.length, sha256: sha256(bytes) }; }
  } });
  if (!result.ok) return result;
  required(bytes instanceof Uint8Array && result.value.sha256 === sha256(bytes), 'Capture download did not verify its bytes');
  try {
    const review = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));
    return { ok: true, value: { definition: definitionFromReview(review), nativeSourceView: review.nativeSourceView,
      transfer: result.value, contentSha256: sha256(bytes), requestId, source } };
  } catch (error) { return { ok: false, error: { ...errorRecord(error), transfer: result.value, requestId, source } }; }
}

export async function acquireEfxContent({ efx, ferry, selection, context, chunkBytes, signal, onProgress }) {
  required(Array.isArray(selection), 'An explicit selection is required');
  required(context && ['caller', 'environment', 'company'].every(key => typeof context[key] === 'string' && context[key]),
    'Caller/environment/company scope labels are required');
  const ids = new Set();
  for (const item of selection) {
    required(typeof item?.libraryId === 'string' && item.libraryId && !ids.has(item.libraryId), 'Select each exact library identity once');
    ids.add(item.libraryId);
    required(item.functionIds === undefined || Array.isArray(item.functionIds) && new Set(item.functionIds).size === item.functionIds.length &&
      item.functionIds.every(id => typeof id === 'string' && id), 'Function selection must contain unique exact identities');
    required(!(item.definition !== undefined && item.captureId !== undefined), 'Select one definition source per library');
  }
  // Copy before the first await: a caller editing its selection cannot change this operation.
  selection = structuredClone(selection); context = structuredClone(context);
  const report = { schema: 'efx-content/1', context, selection: selection.map(({ definition, ...item }) => item),
    startedAt: now(), completedAt: null, complete: true, items: [], outcomes: [] };
  for (const item of selection) {
    const startedAt = now(); let source, definition, transfer;
    try {
      signal?.throwIfAborted();
      if (item.definition !== undefined) {
        definition = item.definition;
        source = { ...item.provenance, kind: 'supplied-definition', permissionEvidence: 'content-possession-only',
          nativeSourceView: item.provenance?.nativeSourceView ?? definition.nativeSourceView ?? null,
          observedAt: item.provenance?.observedAt ?? null, captureId: item.provenance?.captureId ?? null };
      } else if (item.captureId !== undefined) {
        required(typeof item.captureId === 'string' && item.captureId, 'Exact captureId required');
        const result = await downloadDefinition(ferry, efx, item, chunkBytes, signal);
        if (!result.ok) throw result.error;
        definition = result.value.definition; transfer = result.value.transfer;
        source = { kind: 'verified-capture-view', captureId: item.captureId, nativeSourceView: result.value.nativeSourceView,
          observedAt: item.provenance?.observedAt ?? null, readAt: now(), contentSha256: result.value.contentSha256,
          permissionEvidence: 'authenticated-retained-content-read', transfer };
      } else {
        const result = await efx.definition(item.libraryId, signal);
        if (!result.ok) throw result.error;
        definition = result.value;
        source = { kind: 'live-definition', nativeSourceView: definition.nativeSourceView ?? null,
          observedAt: now(), permissionEvidence: 'authenticated-definition-read', captureId: null };
      }
      exactNumbers(definition);
      const library = rows(definition, 'EfxLibrary');
      required(Array.isArray(library) && library.length === 1 && nativeField(library[0], 'LibraryID') === item.libraryId,
        'Definition does not contain the exact selected library');
      for (const table of ['EfxFunction', 'EfxFunctionSignature']) required(Array.isArray(nativeField(definition, table)), `Definition lacks ${table}`);
      const functions = rows(definition, 'EfxFunction');
      required(functions.every(fn => nativeField(fn, 'LibraryID') === item.libraryId && typeof nativeField(fn, 'FunctionID') === 'string' && nativeField(fn, 'FunctionID')) &&
        new Set(functions.map(fn => nativeField(fn, 'FunctionID'))).size === functions.length, 'Invalid Function inventory identity');
      required(rows(definition, 'EfxFunctionSignature').every(row => nativeField(row, 'LibraryID') === item.libraryId &&
        functions.some(fn => nativeField(fn, 'FunctionID') === nativeField(row, 'FunctionID'))), 'Signature refers to a different or absent Function identity');
      const missing = (item.functionIds ?? []).filter(id => !functions.some(fn => nativeField(fn, 'FunctionID') === id));
      source = { ...source, context, sourceDigest: definition.sourceDigest ?? transfer?.file?.revision ?? null,
        suppliedCompleteness: item.provenance?.complete ?? null };
      report.items.push({ libraryId: item.libraryId, functionIds: item.functionIds ?? functions.map(fn => nativeField(fn, 'FunctionID')),
        definition: structuredClone(definition), provenance: source });
      const partial = missing.length > 0 || item.provenance?.complete === false;
      report.outcomes.push({ libraryId: item.libraryId, status: partial ? 'partial' : 'completed',
        missingFunctionIds: missing, startedAt, completedAt: now(), provenance: source });
      if (partial) report.complete = false;
    } catch (error) {
      report.complete = false;
      report.outcomes.push({ libraryId: item.libraryId, status: signal?.aborted ? 'cancelled' : statusFor(error),
        startedAt, completedAt: now(), error: errorRecord(error), ...(transfer ? { transfer } : {}) });
    }
    emit(onProgress, { completed: report.outcomes.length, total: selection.length, outcome: report.outcomes.at(-1) });
  }
  report.completedAt = now();
  return report;
}

function selectedFunctions(item) {
  return rows(item.definition, 'EfxFunction').filter(fn => item.functionIds.includes(nativeField(fn, 'FunctionID')));
}
function signature(item, fn) {
  const id = nativeField(fn, 'FunctionID');
  return rows(item.definition, 'EfxFunctionSignature').filter(row => nativeField(row, 'LibraryID') === item.libraryId && nativeField(row, 'FunctionID') === id);
}
const aliases = new Map(Object.entries({ 'System.Boolean': 'bool', 'System.Byte': 'byte', 'System.SByte': 'sbyte',
  'System.Int16': 'short', 'System.UInt16': 'ushort', 'System.Int32': 'int', 'System.UInt32': 'uint', 'System.Int64': 'long',
  'System.UInt64': 'ulong', 'System.Single': 'float', 'System.Double': 'double', 'System.Decimal': 'decimal',
  'System.Char': 'char', 'System.String': 'string', 'System.Object': 'object', 'System.DateTime': 'global::System.DateTime',
  'System.Guid': 'global::System.Guid', 'System.TimeSpan': 'global::System.TimeSpan', 'System.Data.DataSet': 'global::System.Data.DataSet' }));

export function describeEfxType(row) {
  const nativeType = nativeField(row, 'DataType'), nativeTypeInfo = nativeField(row, 'DataTypeInfo') ?? null;
  function resolve(type) {
    if (aliases.has(type)) return aliases.get(type);
    if (typeof type !== 'string') return null;
    if (type.endsWith('[]')) { const inner = resolve(type.slice(0, -2)); return inner && `${inner}[]`; }
    const nullable = /^System\.Nullable(?:<(.+)>|`1\[(.+)\])$/.exec(type);
    if (nullable) {
      const inner = nullable[1] ?? nullable[2];
      return aliases.has(inner) && !['System.String', 'System.Object', 'System.Data.DataSet'].includes(inner) ? `${aliases.get(inner)}?` : null;
    }
    // Exact qualified CLR names are usable for declared complex types. Generic/assembly-qualified DTO strings need interpretation.
    return /^(?:[A-Za-z_][A-Za-z_0-9]*\.)+[A-Za-z_][A-Za-z_0-9]*$/.test(type) ? `global::${type.split('.').map(part => '@' + part).join('.')}` : null;
  }
  const csharp = resolve(nativeType);
  return { nativeType: nativeType ?? null, nativeTypeInfo, csharp,
    resolved: !!csharp && !nativeTypeInfo, reason: !csharp ? 'Unresolved native type syntax' : nativeTypeInfo ? 'Extended type metadata requires explicit interpretation' : null };
}

function artifact(text, format, mediaType, content, extra = {}) {
  const bytes = new TextEncoder().encode(text);
  return { format, formatVersion: 1, mediaType, text, bytes, byteLength: bytes.length, sha256: sha256(bytes), generatedAt: now(),
    provenance: content.items.map(item => ({ libraryId: item.libraryId, ...item.provenance })),
    coverage: { complete: content.complete, selection: content.selection, outcomes: content.outcomes }, ...extra };
}
const csharpString = text => '"' + Array.from(text).map(char => {
  const n = char.codePointAt(0);
  return char === '"' ? '\\"' : char === '\\' ? '\\\\' : n < 32 || n > 126 ? n > 65535 ? `\\U${n.toString(16).padStart(8, '0')}` : `\\u${n.toString(16).padStart(4, '0')}` : char;
}).join('') + '"';

const identifier = text => typeof text === 'string' && /^[A-Za-z_][A-Za-z0-9_]*$/.test(text);
const keywords = new Set(('abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while').split(' '));
const member = name => keywords.has(name) ? '@' + name : name;

export function generateCallTemplates(content) {
  const templates = [];
  for (const item of content.items) for (const fn of selectedFunctions(item)) {
    const id = identity(fn), parameters = signature(item, fn).map(row => ({
      parameterId: nativeField(row, 'ParameterID'), name: nativeField(row, 'ArgumentName'), response: nativeField(row, 'Response'),
      order: nativeField(row, 'Order'), type: describeEfxType(row), description: nativeField(row, 'Description') ?? null,
      optional: nativeField(row, 'Optional') ?? null, defaultValue: nativeField(row, 'DefaultValue') ?? null }));
    const issues = parameters.filter(p => !p.type.resolved).map(p => ({ parameterId: p.parameterId, reason: p.type.reason, type: p.type }));
    const exactInteger = value => Number.isSafeInteger(value) || typeof value === 'string' && /^-?(0|[1-9][0-9]*)$/.test(value) && Number.isSafeInteger(Number(value));
    for (const response of [false, true]) {
      const group = parameters.filter(p => p.response === response);
      if (group.some(p => !exactInteger(p.order)) || new Set(group.map(p => Number(p.order))).size !== group.length)
        issues.push({ reason: 'Missing or duplicate parameter order', response });
      if (group.some(p => !exactInteger(p.parameterId) || typeof p.name !== 'string' || !p.name) || new Set(group.map(p => Number(p.parameterId))).size !== group.length)
        issues.push({ reason: 'Missing or duplicate parameter identity', response });
    }
    if (parameters.some(p => typeof p.response !== 'boolean')) issues.push({ reason: 'Unknown parameter direction' });
    const inputs = parameters.filter(p => p.response === false).sort((a,b) => Number(a.order)-Number(b.order));
    const outputs = parameters.filter(p => p.response === true).sort((a,b) => Number(a.order)-Number(b.order));
    const notice = ['// Generation never invokes the target. Readable metadata does not establish execution access.',
      ...(inputs.length ? ['// Input placeholders must be replaced.'] : [])];
    const placeholders = inputs.length ? ['T RequiredInput<T>(string name) => throw new global::System.NotImplementedException("Supply input " + name);',
      ...inputs.map((p,i) => `${p.type.csharp} input${i} = RequiredInput<${p.type.csharp}>(${csharpString(p.name)});`)] : [];
    const args = inputs.map((_,i) => `input${i}`).join(', ');
    const unresolved = '// No call emitted: unresolved signature. Inspect the accompanying issues and native type metadata.';
    // The Epicor typed accessor (12.2): no outputs -> void, one output -> the value.
    // Several outputs -> a ValueTuple in output Order named by the outputs.
    const nativeReason = issues.length ? 'Unresolved signature' : !identifier(id.libraryId) || !identifier(id.functionId)
      ? 'The library or Function ID is not a C# identifier, so there is no typed accessor; use CallLib' : null;
    const native = issues.length ? ['// Native call.', unresolved] : nativeReason ? ['// No native call emitted: ' + nativeReason + '.'] : [`// Native call: add a library reference to ${id.libraryId} in the calling library.`];
    if (!nativeReason) {
      const call = `this.EfxLib.${member(id.libraryId)}.${member(id.functionId)}(${args})`;
      native.push(`// From inside ${id.libraryId}, call this.ThisLib.${member(id.functionId)}(...) instead; it needs no reference.`, ...notice, ...placeholders);
      if (!outputs.length) native.push(call + ';');
      else if (outputs.length === 1) native.push(`${outputs[0].type.csharp} output0 = ${call}; // Output name: ${csharpString(outputs[0].name)}`);
      else native.push(`var outputs = ${call};`, ...outputs.map((p,i) =>
        `${p.type.csharp} output${i} = outputs.${identifier(p.name) ? member(p.name) : `Item${i+1}`}; // Output name: ${csharpString(p.name)}`));
    }
    const callLib = ['// CallLib call: add a library reference to CallLib.', ...notice];
    if (issues.length) callLib.push(unresolved);
    else callLib.push(...placeholders,
      `var (success, outputs, details) = EfxLib.CallLib.Call(${csharpString(id.libraryId)}, ${csharpString(id.functionId)}, ${inputs.length ? 'new object[] { '+args+' }' : 'global::System.Array.Empty<object>()'}, "Throw");`,
      ...outputs.map((p,i) => `${p.type.csharp} output${i} = (${p.type.csharp})outputs[${i}]; // Output name: ${csharpString(p.name)}`));
    // Each form is a block so both can sit in one method body; forms also carry each one alone for a separate copy choice.
    const block = (title, lines) => [title, '{', ...lines.map(line => '    ' + line), '}'];
    const combined = [...block('// 1. Native call (preferred)', native), '', ...block('// 2. CallLib call', callLib)];
    const scope = { ...content, items: [item] }, mediaType = 'text/plain; charset=utf-8';
    templates.push({ ...id, parameters, issues, complete: issues.length === 0,
      forms: [{ form: 'native', label: 'Native call', available: !nativeReason, reason: nativeReason, ...artifact(native.join('\n')+'\n', 'efx-call-csharp-native', mediaType, scope) },
        { form: 'callLib', label: 'CallLib call', available: !issues.length, reason: issues.length ? 'Unresolved signature' : null, ...artifact(callLib.join('\n')+'\n', 'efx-call-csharp-calllib', mediaType, scope) }],
      ...artifact(combined.join('\n')+'\n', 'efx-call-csharp', mediaType, scope, { formatVersion: 2 }) });
  }
  return { templates, complete: content.complete && templates.every(t => t.complete), coverage: content.outcomes };
}

export function generateReferenceMarkdown(content) {
  const lines = ['# Selected Efx reference', '', 'Derived documentation. Browse visibility does not prove callability.', '',
    `Coverage complete: ${content.complete}. Source observations and generation time are separate facts.`, '',
    '## Selection and outcomes', '', '| Library | Outcome |', '|---|---|'];
  for (const outcome of content.outcomes) lines.push(`| ${md(outcome.libraryId)} | ${md(outcome.status)} |`);
  for (const item of content.items) {
    const library = rows(item.definition, 'EfxLibrary')[0];
    lines.push('', `## ${md(item.libraryId)}`, '', md(nativeField(library, 'Description')), '',
      `Source: ${md(item.provenance.nativeSourceView)}. Kind: ${md(item.provenance.kind)}. Capture: ${md(item.provenance.captureId)}.`,
      `Observed: ${md(item.provenance.observedAt)}. Digest: ${md(item.provenance.sourceDigest)}. Supplied completeness: ${md(item.provenance.suppliedCompleteness)}.`, '',
      '### Native library metadata', '', '| Field | Value |', '|---|---|');
    for (const [field, value] of Object.entries(library)) lines.push(`| ${md(field)} | ${md(typeof value === 'object' && value !== null ? json(value) : value)} |`);
    for (const fn of selectedFunctions(item)) {
      lines.push('', `### Function ${md(nativeField(fn, 'FunctionID'))}`, '', md(nativeField(fn, 'Description')), '',
        `Native kind: ${md(nativeField(fn, 'Kind'))}. Disabled: ${md(nativeField(fn, 'Disabled'))}.`, '',
        '| Direction | Order | Parameter ID | Name | Native type | Extended type | Description |', '|---|---|---|---|---|---|---|');
      for (const p of signature(item, fn).sort((a, b) => Number(nativeField(a, 'Response')) - Number(nativeField(b, 'Response')) || Number(nativeField(a, 'Order')) - Number(nativeField(b, 'Order')))) {
        const type = describeEfxType(p), response = nativeField(p, 'Response');
        lines.push(`| ${typeof response === 'boolean' ? response ? 'output' : 'input' : 'unknown'} | ${md(nativeField(p, 'Order'))} | ${md(nativeField(p, 'ParameterID'))} | ${md(nativeField(p, 'ArgumentName'))} | ${md(type.nativeType)} | ${md(type.nativeTypeInfo)} | ${md(nativeField(p, 'Description'))} |`);
      }
    }
    lines.push('', '### Declared references', '');
    for (const kind of ['Assembly', 'Service', 'Table', 'Library']) {
      lines.push(`- ${kind}: ${nativeField(item.definition, `EfxRef${kind}`) === undefined ? 'unknown' : md(json(rows(item.definition, `EfxRef${kind}`)))}`);
    }
  }
  return artifact(lines.join('\n') + '\n', 'efx-reference-markdown', 'text/markdown; charset=utf-8', content);
}

// XML byte inputs must be decoded before searching. Matching is against decoded XML text, not rendered XML.
export function decodeXml(bytes) {
  required(bytes instanceof Uint8Array, 'XML bytes required');
  let encoding = bytes[0] === 0xff && bytes[1] === 0xfe ? 'utf-16le' : bytes[0] === 0xfe && bytes[1] === 0xff ? 'utf-16be' :
    bytes[0] === 0 && bytes[1] === 0x3c ? 'utf-16be' : bytes[0] === 0x3c && bytes[1] === 0 ? 'utf-16le' : 'utf-8';
  // The declaration is ASCII-compatible for other XML encodings. Do not decode its payload as UTF-8 first.
  const prefix = new TextDecoder(encoding, { fatal: false }).decode(bytes);
  const declared = /^﻿?<\?xml\s[^?]*encoding\s*=\s*["']([^"']+)["']/i.exec('﻿' + prefix)?.[1]?.toLowerCase();
  if (declared === 'utf-16') required(encoding.startsWith('utf-16'), 'XML UTF-16 declaration disagrees with its byte encoding');
  if (encoding.startsWith('utf-16') && declared && declared !== 'utf-16') required(declared === encoding, 'XML declaration disagrees with UTF-16 byte order');
  if (declared && !/^utf-16$/i.test(declared)) encoding = declared;
  return new TextDecoder(encoding, { fatal: true }).decode(bytes);
}

function contentDocuments(item, fields) {
  const docs = [], outcomes = [];
  const add = (id, representation, field, text) => {
    if (text !== undefined && text !== null) docs.push({ ...id, representation, field, text: String(text), provenance: item.provenance });
  };
  const lib = rows(item.definition, 'EfxLibrary')[0], lid = { libraryId: item.libraryId };
  if (fields.includes('names')) add(lid, 'metadata', 'LibraryID', item.libraryId);
  if (fields.includes('descriptions')) add(lid, 'metadata', 'Description', nativeField(lib, 'Description'));
  for (const fn of selectedFunctions(item)) {
    const id = identity(fn);
    if (fields.includes('names')) add(id, 'metadata', 'FunctionID', id.functionId);
    if (fields.includes('descriptions')) add(id, 'metadata', 'Description', nativeField(fn, 'Description'));
    if (fields.includes('signatures')) for (const row of signature(item, fn)) {
      for (const field of ['ArgumentName', 'Description', 'DataType', 'DataTypeInfo']) add({ ...id, parameterId: nativeField(row, 'ParameterID'), response: nativeField(row, 'Response') }, 'signature', field, nativeField(row, field));
    }
    const kind = Number(nativeField(fn, 'Kind'));
    if (kind === 2 && (fields.includes('source') || fields.includes('usings'))) {
      try {
        const body = nativeField(fn, 'Body');
        const parsed = typeof body === 'string' ? JSON.parse(body) : body;
        for (const [category, field] of [['source', 'Code'], ['usings', 'Usings']]) if (fields.includes(category)) {
          required(typeof parsed?.[field] === 'string', `Native body lacks ${field}`);
          add(id, `${category}.cs`, field, parsed[field]);
        }
      } catch (error) { outcomes.push({ ...id, representation: 'code-body', status: 'failed', error: errorRecord(error) }); }
    } else if (kind !== 2 && fields.includes('workflow')) {
      const body = nativeField(fn, 'Body');
      if (typeof body === 'string' && /^\s*</.test(body)) add(id, 'workflow.native.xml', 'Body', body);
      else if (body instanceof Uint8Array) {
        try { add(id, 'workflow.native.xml', 'Body', decodeXml(body)); }
        catch (error) { outcomes.push({ ...id, representation: 'workflow.native.xml', status: 'unsupported', error: errorRecord(error) }); }
      }
      else outcomes.push({ ...id, representation: 'workflow', status: 'unsupported', reason: 'No recognized native XML body' });
    }
  }
  return { docs, outcomes };
}

export async function searchEfxContent(content, { query, caseSensitive, fields = ['names', 'descriptions', 'signatures', 'source', 'usings', 'workflow'], signal, onResult, onProgress } = {}) {
  required(typeof query === 'string' && query.length > 0 && typeof caseSensitive === 'boolean', 'Literal query and explicit caseSensitive are required');
  required(Array.isArray(fields) && new Set(fields).size === fields.length && fields.every(f => ['names', 'descriptions', 'signatures', 'source', 'usings', 'workflow'].includes(f)), 'Unknown or duplicate search field');
  const report = { schema: 'efx-search/1', selection: content.selection, context: content.context, query,
    options: { caseSensitive, fields, matching: 'literal; ECMAScript Unicode simple case folding when insensitive' },
    startedAt: now(), matches: [], outcomes: [...content.outcomes], complete: content.complete };
  // Escaped literal regex preserves original offsets even where lowercasing would change string length.
  const pattern = new RegExp(query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), caseSensitive ? 'gu' : 'giu');
  for (const item of content.items) {
    const { docs, outcomes } = contentDocuments(item, fields);
    report.outcomes.push(...outcomes);
    if (outcomes.length) report.complete = false;
    for (const doc of docs) {
      if (signal?.aborted) {
        report.complete = false;
        report.outcomes.push({ ...identityForDoc(doc), representation: doc.representation, field: doc.field, status: 'cancelled' });
        continue;
      }
      pattern.lastIndex = 0;
      let match;
      while ((match = pattern.exec(doc.text))) {
        const offset = match.index, before = doc.text.slice(0, offset), matchEnd = offset + match[0].length;
        const lineStart = Math.max(before.lastIndexOf('\n'), before.lastIndexOf('\r')) + 1;
        const end = doc.text.slice(matchEnd).search(/[\r\n]/), lineEnd = end < 0 ? doc.text.length : matchEnd + end;
        const result = { ...identityForDoc(doc), representation: doc.representation, field: doc.field, ...position(doc.text, offset), length: match[0].length,
          excerpt: doc.text.slice(lineStart, lineEnd), provenance: doc.provenance };
        report.matches.push(result);
        emit(onResult, result);
        if (signal?.aborted) break;
      }
      const cancelled = !!signal?.aborted;
      if (cancelled) report.complete = false;
      report.outcomes.push({ ...identityForDoc(doc), representation: doc.representation, field: doc.field, status: cancelled ? 'cancelled' : 'completed', provenance: doc.provenance });
      emit(onProgress, { documentsCompleted: report.outcomes.filter(o => o.field && o.status === 'completed').length, matches: report.matches.length, outcome: report.outcomes.at(-1) });
      // Yield to the caller/event loop between representations so an AbortSignal can be observed.
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  report.completedAt = now();
  return report;
}
function identityForDoc(doc) {
  return { libraryId: doc.libraryId, ...(doc.functionId === undefined ? {} : { functionId: doc.functionId }),
    ...(doc.parameterId === undefined ? {} : { parameterId: doc.parameterId, response: doc.response }) };
}

// A small lexical recognizer, deliberately not a C# parser or semantic call graph.
// Unsupported string syntax marks the representation unsupported instead of scanning inside it.
export function sourceTokens(text) {
  const tokens = [];
  let offset = 0;
  while (offset < text.length) {
    const rest = text.slice(offset), start = offset;
    let match;
    if ((match = /^\s+/.exec(rest))) { offset += match[0].length; continue; }
    if (rest[0] === '#') throw Object.assign(new Error('Preprocessor directives require compilation context'), { code: 'UNSUPPORTED_REPRESENTATION' });
    if (rest.startsWith('//')) { const end = rest.search(/[\r\n]/); offset += end < 0 ? rest.length : end; continue; }
    if (rest.startsWith('/*')) { const end = rest.indexOf('*/', 2); required(end >= 0, 'Unterminated source comment'); offset += end + 2; continue; }
    if (/^(?:\$+@?"|@\$"|""")/.test(rest)) throw Object.assign(new Error('Interpolated/raw strings require a wider C# parser'), { code: 'UNSUPPORTED_REPRESENTATION' });
    if (rest.startsWith('@"')) {
      offset += 2;
      let value = '', closed = false;
      while (offset < text.length) {
        if (text[offset] === '"') {
          if (text[offset + 1] === '"') { value += '"'; offset += 2; continue; }
          offset++;
          closed = true;
          break;
        }
        value += text[offset++];
      }
      required(closed, 'Unterminated verbatim string');
      tokens.push({ kind: 'string', value, offset: start });
      continue;
    }
    if (rest[0] === '"' || rest[0] === "'") {
      const quote = rest[0];
      offset++;
      let value = '', closed = false;
      while (offset < text.length) {
        let char = text[offset++];
        if (char === quote) { closed = true; break; }
        if (char === '\\') {
          char = text[offset++];
          const simple = { '0': '\0', a: '\x07', b: '\b', f: '\f', n: '\n', r: '\r', t: '\t', v: '\x0b', "'": "'", '"': '"', '\\': '\\' };
          if (own(simple, char)) char = simple[char];
          else if (['u', 'U', 'x'].includes(char)) {
            const count = char === 'u' ? 4 : char === 'U' ? 8 : null;
            const digits = count ? text.slice(offset, offset + count) : /^[0-9a-fA-F]{1,4}/.exec(text.slice(offset))?.[0];
            required(digits && /^[0-9a-fA-F]+$/.test(digits) && (!count || digits.length === count), 'Invalid C# string escape');
            offset += digits.length;
            char = String.fromCodePoint(parseInt(digits, 16));
          } else throw new TypeError('Unsupported C# string escape');
        }
        value += char;
      }
      required(closed, 'Unterminated source string');
      tokens.push({ kind: quote === '"' ? 'string' : 'character', value, offset: start });
      continue;
    }
    if ((match = /^@?[A-Za-z_][A-Za-z_0-9]*/.exec(rest))) { tokens.push({ kind: 'identifier', value: match[0].replace(/^@/, ''), offset }); offset += match[0].length; continue; }
    tokens.push({ kind: 'punctuation', value: text[offset], offset });
    offset++;
  }
  return tokens;
}

export async function analyzeEfxRelationships(content, { signal, onResult, onProgress } = {}) {
  const report = { schema: 'efx-relationships/1', selection: content.selection, context: content.context, startedAt: now(), complete: content.complete,
    relationships: [], outcomes: [...content.outcomes], limitations: ['Lexical observations are not semantic bindings or proof of execution.',
      'External callers, REST clients, schedules, dynamic calls and unselected content are outside this observation.'] };
  const add = row => { report.relationships.push(row); emit(onResult, row); };
  for (const item of content.items) {
    if (signal?.aborted) { report.complete = false; report.outcomes.push({ libraryId: item.libraryId, status: 'cancelled' }); continue; }
    const references = nativeField(item.definition, 'EfxRefLibrary');
    if (references === undefined) {
      report.complete = false;
      report.outcomes.push({ libraryId: item.libraryId, representation: 'references/libraries.json', status: 'unsupported' });
    }
    else for (const ref of references) {
      const target = nativeField(ref, 'LibraryRef') ?? nativeField(ref, 'ReferenceID') ?? null;
      add({ kind: 'declared-library-dependency', from: { libraryId: item.libraryId }, to: { libraryId: target },
        nativeReference: structuredClone(ref), method: 'native-declared-reference', provenance: item.provenance });
      if (!target) {
        report.complete = false;
        report.outcomes.push({ libraryId: item.libraryId, representation: 'references/libraries.json', status: 'unsupported', reason: 'Declared reference has no recognized target identity' });
      }
    }
    const { docs, outcomes } = contentDocuments(item, ['source', 'workflow']);
    report.outcomes.push(...outcomes);
    if (outcomes.length) report.complete = false;
    for (const doc of docs) {
      const id = identityForDoc(doc);
      if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...id, representation: doc.representation, status: 'cancelled' }); continue; }
      if (doc.representation !== 'source.cs') {
        report.complete = false;
        report.outcomes.push({ ...id, representation: doc.representation, status: 'unsupported', reason: 'Workflow invocation-node semantics are not qualified by this lexical helper' });
        continue;
      }
      try {
        const tokens = sourceTokens(doc.text);
        for (let i = 0; i < tokens.length; i++) {
          const call = efxLibCall(tokens, i);
          if (!call) continue;
          add({ kind: call.kind, from: id, to: call.to, reason: call.reason, method: 'csharp-lexical-efxlib/1', representation: doc.representation,
            ...position(doc.text, call.offset), provenance: doc.provenance });
          if (signal?.aborted) break;
        }
        const cancelled = !!signal?.aborted;
        if (cancelled) report.complete = false;
        report.outcomes.push({ ...id, representation: doc.representation, status: cancelled ? 'cancelled' : 'completed', method: 'csharp-lexical-efxlib/1', provenance: doc.provenance });
      } catch (error) {
        report.complete = false;
        report.outcomes.push({ ...id, representation: doc.representation, status: statusFor(error), error: errorRecord(error) });
      }
      emit(onProgress, { relationships: report.relationships.length, outcome: report.outcomes.at(-1) });
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  report.completedAt = now();
  return report;
}
