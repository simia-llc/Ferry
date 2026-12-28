// Derived BPM tools over one explicit content acquisition. Reports return directly with complete/outcomes;
// they never re-read native state silently and never claim that an absent observation means unused.
import { sourceTokens } from './efx-content.mjs';
import { directiveTypeName } from './bpm.mjs';
import { nativeField as readNativeField, rows, required, now, emit, errorRecord, position, markdownCell as md, efxLibCall } from './content-common.mjs';

export const nativeField = readNativeField;
const same = (a, b) => typeof a === 'string' && typeof b === 'string' && a.toLowerCase() === b.toLowerCase();
// The type name comes from bpm.mjs, so Markdown and bpm.directiveTypeName always agree. The import is circular,
// but the function is only called after both modules have loaded.
const typeName = (source, type) =>
  (['BO', 'DB', 'DQ'].includes(source) && type != null && type !== '' ? directiveTypeName(source, type) : null) ?? type;

// selection: [{ source, methodCode, directiveIds?, definition?, provenance? }]. A supplied definition establishes
// possession, not current native permission. Live workflow JSON is read once per selected directive with a body.
export async function acquireBpmContent({ bpm, selection, context = {}, includeWorkflow = true, signal, onProgress }) {
  required(Array.isArray(selection) && selection.length > 0, 'An explicit nonempty selection is required');
  const keys = new Set();
  for (const item of selection) {
    required(['BO', 'DB', 'DQ'].includes(item?.source) && typeof item.methodCode === 'string' && item.methodCode, 'Each selection names an exact source and methodCode');
    const key = item.source + '\u0000' + item.methodCode; required(!keys.has(key), 'Select each method exactly once'); keys.add(key);
    required(item.directiveIds === undefined || Array.isArray(item.directiveIds), 'directiveIds must be an explicit array when present');
  }
  const report = { schema: 'bpm-content/1', selection: structuredClone(selection.map(({ definition, ...rest }) => rest)), context: structuredClone(context),
    startedAt: now(), items: [], outcomes: [], complete: true };
  for (const item of selection) {
    const id = { source: item.source, methodCode: item.methodCode };
    if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...id, status: 'cancelled' }); continue; }
    let definition = item.definition, provenance = item.provenance ?? null;
    if (!definition) {
      const read = await bpm.method(item.source, item.methodCode, signal);
      if (!read.ok) { report.complete = false; report.outcomes.push({ ...id, status: ['ACCESS_DENIED'].includes(read.error?.code) ? 'denied' : 'failed', error: read.error }); continue; }
      definition = read.value; provenance = { observedAt: now(), nativeSourceView: 'BpMethodSvc.GetRowsEx', sourceDigest: definition.sourceDigest };
    }
    const directives = rows(definition, 'BpDirective').filter(row => item.directiveIds === undefined || item.directiveIds.some(selected => same(selected, nativeField(row, 'DirectiveID'))));
    if (item.directiveIds) for (const selected of item.directiveIds) if (!directives.some(row => same(selected, nativeField(row, 'DirectiveID')))) {
      report.complete = false; report.outcomes.push({ ...id, directiveId: selected, status: 'failed', error: { code: 'NOT_FOUND', message: 'Selected directive is absent from the method' } });
    }
    const workflows = {};
    if (includeWorkflow) for (const row of directives) {
      const directiveId = nativeField(row, 'DirectiveID');
      if (!nativeField(row, 'Body')) continue;
      if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...id, directiveId, representation: 'workflow.json', status: 'cancelled' }); continue; }
      const read = await bpm.workflow(directiveId, signal);
      if (read.ok) workflows[directiveId] = read.value.workflowJson;
      else { report.complete = false; report.outcomes.push({ ...id, directiveId, representation: 'workflow.json', status: 'failed', error: read.error }); }
    }
    report.items.push({ ...id, definition, directives: directives.map(row => nativeField(row, 'DirectiveID')), workflows, provenance });
    report.outcomes.push({ ...id, status: 'completed' });
    emit(onProgress, { methodsCompleted: report.items.length, outcome: report.outcomes.at(-1) });
  }
  report.completedAt = now();
  return report;
}

// Custom code lives in workflow objects whose $type names a CustomCode action or condition, in a Code string.
export function extractDirectiveCode(workflowJson) {
  const snippets = [];
  const walk = (value, path, nodeId) => {
    if (Array.isArray(value)) { value.forEach((item, index) => walk(item, `${path}[${index}]`, nodeId)); return; }
    if (!value || typeof value !== 'object') return;
    const id = typeof value.Id === 'string' ? value.Id : typeof value.NodeId === 'string' ? value.NodeId : nodeId;
    const type = typeof value.$type === 'string' ? value.$type : '';
    if (/CustomCode/.test(type) && typeof value.Code === 'string') snippets.push({ nodeId: id ?? null, widget: type, path: `${path}.Code`, code: value.Code });
    for (const [key, child] of Object.entries(value)) if (key !== 'Code' || !/CustomCode/.test(type)) walk(child, `${path}.${key}`, id);
  };
  walk(typeof workflowJson === 'string' ? JSON.parse(workflowJson) : workflowJson, '$', undefined);
  return snippets;
}

function documents(item, fields) {
  const docs = [], outcomes = [];
  const add = (identity, representation, field, text) => { if (text !== undefined && text !== null && text !== '') docs.push({ ...identity, representation, field, text: String(text), provenance: item.provenance }); };
  const method = { source: item.source, methodCode: item.methodCode };
  if (fields.includes('names')) add(method, 'metadata.json', 'BpMethodCode', item.methodCode);
  for (const row of rows(item.definition, 'BpDirective').filter(r => item.directives.some(id => same(id, nativeField(r, 'DirectiveID'))))) {
    const directiveId = nativeField(row, 'DirectiveID'), id = { ...method, directiveId };
    if (fields.includes('names')) add(id, 'metadata.json', 'Name', nativeField(row, 'Name'));
    if (fields.includes('descriptions')) add(id, 'metadata.json', 'Description', nativeField(row, 'Description'));
    if (fields.includes('groups')) add(id, 'metadata.json', 'DirectiveGroup', nativeField(row, 'DirectiveGroup'));
    const workflow = item.workflows[directiveId];
    if (fields.includes('code')) {
      if (workflow === undefined) { if (nativeField(row, 'Body')) outcomes.push({ ...id, representation: 'code', status: 'unsupported', reason: 'No live workflow JSON was acquired for this directive' }); }
      else try { for (const snippet of extractDirectiveCode(workflow)) add({ ...id, nodeId: snippet.nodeId }, 'code', snippet.path, snippet.code); }
      catch (error) { outcomes.push({ ...id, representation: 'code', status: 'failed', error: errorRecord(error) }); }
    }
    if (fields.includes('workflow')) {
      if (workflow !== undefined) add(id, 'workflow.json', 'workflow', workflow);
      else add(id, 'workflow.native.xml', 'Body', nativeField(row, 'Body'));
    }
  }
  return { docs, outcomes };
}
const identityOf = doc => ({ source: doc.source, methodCode: doc.methodCode, ...(doc.directiveId === undefined ? {} : { directiveId: doc.directiveId }), ...(doc.nodeId === undefined ? {} : { nodeId: doc.nodeId }) });
const searchFields = ['names', 'descriptions', 'groups', 'code', 'workflow'];

export async function searchBpmContent(content, { query, caseSensitive, fields = searchFields, signal, onResult, onProgress } = {}) {
  required(typeof query === 'string' && query.length > 0 && typeof caseSensitive === 'boolean', 'Literal query and explicit caseSensitive are required');
  required(Array.isArray(fields) && new Set(fields).size === fields.length && fields.every(f => searchFields.includes(f)), 'Unknown or duplicate search field');
  const report = { schema: 'bpm-search/1', selection: content.selection, context: content.context, query,
    options: { caseSensitive, fields, matching: 'literal; ECMAScript Unicode simple case folding when insensitive' }, startedAt: now(), matches: [], outcomes: [...content.outcomes], complete: content.complete };
  const pattern = new RegExp(query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), caseSensitive ? 'gu' : 'giu');
  for (const item of content.items) {
    const { docs, outcomes } = documents(item, fields); report.outcomes.push(...outcomes); if (outcomes.length) report.complete = false;
    for (const doc of docs) {
      if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...identityOf(doc), representation: doc.representation, field: doc.field, status: 'cancelled' }); continue; }
      pattern.lastIndex = 0; let match;
      while ((match = pattern.exec(doc.text))) {
        const offset = match.index, matchEnd = offset + match[0].length, before = doc.text.slice(0, offset);
        const lineStart = Math.max(before.lastIndexOf('\n'), before.lastIndexOf('\r')) + 1;
        const end = doc.text.slice(matchEnd).search(/[\r\n]/), lineEnd = end < 0 ? doc.text.length : matchEnd + end;
        const result = { ...identityOf(doc), representation: doc.representation, field: doc.field, ...position(doc.text, offset), length: match[0].length,
          excerpt: doc.text.slice(lineStart, lineEnd), provenance: doc.provenance };
        report.matches.push(result); emit(onResult, result);
        if (signal?.aborted) break;
      }
      const cancelled = !!signal?.aborted; if (cancelled) report.complete = false;
      report.outcomes.push({ ...identityOf(doc), representation: doc.representation, field: doc.field, status: cancelled ? 'cancelled' : 'completed' });
      emit(onProgress, { matches: report.matches.length, outcome: report.outcomes.at(-1) });
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  report.completedAt = now(); return report;
}

export function generateBpmReferenceMarkdown(content) {
  const lines = ['# BPM reference', '', `Generated ${now()} from ${content.items.length} method(s); content ${content.complete ? 'complete' : 'incomplete'} for the selection.`, ''];
  for (const item of content.items) {
    const method = rows(item.definition, 'BpMethod')[0] ?? {};
    lines.push(`## ${md(item.methodCode)}`, '', '| Fact | Value |', '|---|---|',
      `| Source | ${md(item.source)} |`, `| Business object | ${md(nativeField(method, 'BusinessObject'))} |`,
      `| Pre / base / post processing | ${md(nativeField(method, 'HasPreProcessing'))} / ${md(nativeField(method, 'HasBaseProcessing'))} / ${md(nativeField(method, 'HasPostProcessing'))} |`,
      `| Source digest | ${md(item.definition.sourceDigest ?? item.provenance?.sourceDigest)} |`, '');
    const args = rows(item.definition, 'BpArgument');
    if (args.length) { lines.push('### Arguments', '', '| Order | Name | Type | Direction |', '|---|---|---|---|');
      for (const arg of args) lines.push(`| ${md(nativeField(arg, 'Order'))} | ${md(nativeField(arg, 'BpArgumentName'))} | ${md(nativeField(arg, 'Type'))} | ${md(nativeField(arg, 'Direction'))} |`); lines.push(''); }
    const directives = rows(item.definition, 'BpDirective').filter(r => item.directives.some(id => same(id, nativeField(r, 'DirectiveID'))));
    if (directives.length) { lines.push('### Directives', '', '| Name | Type | Enabled | Group | Order | Up to date | Custom code blocks |', '|---|---|---|---|---|---|---|');
      for (const row of directives) {
        const workflow = item.workflows[nativeField(row, 'DirectiveID')];
        let blocks = 'not acquired'; try { if (workflow !== undefined) blocks = String(extractDirectiveCode(workflow).length); } catch { blocks = 'unreadable'; }
        lines.push(`| ${md(nativeField(row, 'Name'))} | ${md(typeName(item.source, nativeField(row, 'DirectiveType')))} | ${md(nativeField(row, 'IsEnabled'))} | ${md(nativeField(row, 'DirectiveGroup'))} | ${md(nativeField(row, 'Order'))} | ${md(nativeField(row, 'IsUpToDate'))} | ${md(blocks)} |`);
      } lines.push(''); }
  }
  if (content.outcomes.some(o => o.status !== 'completed')) {
    lines.push('## Coverage', '', '| Item | Status |', '|---|---|');
    for (const outcome of content.outcomes.filter(o => o.status !== 'completed')) lines.push(`| ${md([outcome.methodCode, outcome.directiveId, outcome.representation].filter(Boolean).join(' / '))} | ${md(outcome.status)} |`);
    lines.push('');
  }
  const text = lines.join('\n'), bytes = new TextEncoder().encode(text);
  return { format: 'bpm-reference-markdown/1', mediaType: 'text/markdown; charset=utf-8', text, bytes, generatedAt: now(), complete: content.complete };
}

// Lexical and declared-widget observations only: not semantic bindings or proof of execution.
export async function analyzeBpmRelationships(content, { signal, onResult, onProgress } = {}) {
  const report = { schema: 'bpm-relationships/1', selection: content.selection, context: content.context, startedAt: now(), complete: content.complete,
    relationships: [], outcomes: [...content.outcomes], limitations: ['Lexical and widget-field observations are not semantic bindings or proof of execution.',
      'Widget field names for Function and service calls are recorded as observed; their meaning is not qualified.',
      'Other directives, external callers, schedules and unselected content are outside this observation.'] };
  const add = row => { report.relationships.push(row); emit(onResult, row); };
  for (const item of content.items) {
    for (const directiveId of item.directives) {
      const id = { source: item.source, methodCode: item.methodCode, directiveId }, workflow = item.workflows[directiveId];
      if (signal?.aborted) { report.complete = false; report.outcomes.push({ ...id, status: 'cancelled' }); continue; }
      if (workflow === undefined) { continue; }
      let parsed;
      try { parsed = JSON.parse(workflow); } catch (error) { report.complete = false; report.outcomes.push({ ...id, representation: 'workflow.json', status: 'failed', error: errorRecord(error) }); continue; }
      // Declared widgets: Function and service invocations carry their targets in widget fields.
      const walk = (value, path) => {
        if (Array.isArray(value)) { value.forEach((child, index) => walk(child, `${path}[${index}]`)); return; }
        if (!value || typeof value !== 'object') return;
        const type = typeof value.$type === 'string' ? value.$type : '';
        if (/InvokeEpicorFunction|InvokeBOMethod|InvokeMethod|InvokeExternalMethod/.test(type)) {
          const fields = Object.fromEntries(Object.entries(value).filter(([key, cell]) => /Library|Function|Service|Method|BO|Assembly/i.test(key) && (typeof cell === 'string' || typeof cell === 'number')));
          add({ kind: /EpicorFunction/.test(type) ? 'declared-widget-function-call' : 'declared-widget-method-call', from: id, widget: type, path, fields, method: 'workflow-widget-fields/1', provenance: item.provenance });
        }
        for (const [key, child] of Object.entries(value)) walk(child, `${path}.${key}`);
      };
      walk(parsed, '$');
      for (const snippet of extractDirectiveCode(parsed)) {
        try {
          const tokens = sourceTokens(snippet.code);
          for (let i = 0; i < tokens.length; i++) {
            const call = efxLibCall(tokens, i);
            if (!call) continue;
            add({ kind: call.kind, from: { ...id, nodeId: snippet.nodeId }, to: call.to, reason: call.reason, method: 'csharp-lexical-efxlib/1', path: snippet.path,
              ...position(snippet.code, call.offset), provenance: item.provenance });
          }
          report.outcomes.push({ ...id, nodeId: snippet.nodeId, representation: 'code', status: 'completed', method: 'csharp-lexical-efxlib/1' });
        } catch (error) { report.complete = false; report.outcomes.push({ ...id, nodeId: snippet.nodeId, representation: 'code', status: error.code === 'UNSUPPORTED_REPRESENTATION' ? 'unsupported' : 'failed', error: errorRecord(error) }); }
      }
      emit(onProgress, { relationships: report.relationships.length, outcome: report.outcomes.at(-1) });
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  report.completedAt = now(); return report;
}
