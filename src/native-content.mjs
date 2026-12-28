// Caller-driven report work and paged consumption never collect all bodies or hits.
export function decodeNativeReportPage(page) {
  if (!Array.isArray(page.recordFields)) return page;
  const output = { ...page }, tables = ['hits', 'edges', 'coverage', 'outcomes'], seen = new Set();
  for (const table of tables) {
    if (!Array.isArray(page[table])) throw new TypeError('Native report table is absent');
    output[table] = page[table].map(() => ({}));
  }
  for (const field of page.recordFields) {
    if (!tables.includes(field.table) || !Number.isSafeInteger(field.rowIndex) || field.rowIndex < 0 || field.rowIndex >= output[field.table].length ||
      typeof field.path !== 'string' || !field.path.startsWith('/') || /~(?:[^01]|$)/.test(field.path) || !['null', 'object', 'scalar'].includes(field.kind))
      throw new TypeError('Invalid report field presence record');
    const identity = JSON.stringify([field.table, field.rowIndex, field.path]);
    if (seen.has(identity)) throw new TypeError('Duplicate report field presence record');
    seen.add(identity);
    const path = field.path.slice(1).split('/').map(part => part.replaceAll('~1', '/').replaceAll('~0', '~'));
    if (path.some(part => !part || ['__proto__', 'prototype', 'constructor'].includes(part))) throw new TypeError('Invalid report field path');
    let actual = page[field.table][field.rowIndex], destination = output[field.table][field.rowIndex];
    for (const name of path.slice(0, -1)) {
      actual = actual?.[name];
      if (!Object.hasOwn(destination, name)) destination[name] = {};
      destination = destination[name];
      if (!destination || typeof destination !== 'object' || Array.isArray(destination)) throw new TypeError('Conflicting report field presence');
    }
    const name = path.at(-1);
    let value;
    if (field.kind === 'null') value = null;
    else if (field.kind === 'object') value = {};
    else {
      value = actual?.[name];
      if (value === undefined || value === null || typeof value === 'object') throw new TypeError('Native report scalar differs from its presence record');
    }
    Object.defineProperty(destination, name, { value, enumerable: true, writable: true, configurable: true });
  }
  return output;
}
export function createNativeReports(call) {
  const raw = (operation, args, signal) => call(`content.${operation}`, args, signal);
  const api = {
    status: (reportId, signal) => raw('status', { reportId }, signal),
    advance: (args, signal) => raw('advance', args, signal),
    page: async (args, signal) => {
      const result = await raw('page', args, signal);
      if (!result.ok) return result;
      try { return { ok: true, value: decodeNativeReportPage(result.value) }; }
      catch (error) { return { ok: false, error: { code: 'INTEGRITY', message: error.message, retryable: false, uncertain: false, reportId: args.reportId } }; }
    },
    close: (reportId, signal) => raw('close', { reportId }, signal),
    pages: async function* ({ reportId, pageSize, cursor, signal }) {
      const seen = new Set();
      if (cursor) seen.add(cursor);
      do {
        if (signal?.aborted) {
          yield { ok: false, error: { code: 'ABORTED', message: 'Report paging stopped; the owned report remains available', retryable: false, uncertain: false, reportId } };
          return;
        }
        const result = await api.page({ reportId, pageSize, ...(cursor == null ? {} : { cursor }) }, signal);
        if (!result.ok) { yield result; return; }
        if (result.value.nextCursor && seen.has(result.value.nextCursor)) {
          yield { ok: false, error: { code: 'INTEGRITY', message: 'Native report cursor did not advance', retryable: false, uncertain: false, reportId } };
          return;
        }
        yield result;
        cursor = result.value.nextCursor;
        if (cursor) seen.add(cursor);
      } while (cursor);
    },
    run: async (operation, { reportId = globalThis.crypto.randomUUID(), maxCharacters, maxResults, signal, onIntent, onProgress, ...args }) => {
      if (!['search', 'relationships'].includes(operation) || !Number.isSafeInteger(maxCharacters) || maxCharacters < 1 ||
        !Number.isSafeInteger(maxResults) || maxResults < 1) throw new TypeError('Explicit positive native advance work controls are required');
      const facts = structuredClone({ ...args, reportId });
      let lastAdvanceId;
      try {
        signal?.throwIfAborted();
        await onIntent?.({ operation: `content.${operation}`, ...facts });
        let result = await raw(operation, facts, signal);
        if (!result.ok) return { ...result, error: { ...result.error, reportId } };
        while (result.value.scanComplete !== true) {
          signal?.throwIfAborted();
          const advance = { reportId, advanceId: globalThis.crypto.randomUUID(), maxCharacters, maxResults };
          lastAdvanceId = advance.advanceId;
          await onIntent?.({ operation: 'content.advance', ...advance });
          result = await api.advance(advance, signal);
          if (!result.ok) return { ...result, error: { ...result.error, reportId, advanceId: advance.advanceId } };
          await onProgress?.(structuredClone(result.value));
        }
        return { ok: true, value: { ...result.value,
          pages: options => api.pages({ reportId, pageSize: facts.pageSize, ...options }),
          close: closeSignal => api.close(reportId, closeSignal) } };
      } catch (error) {
        return { ok: false, error: {
          code: typeof error.code === 'string' && /^[A-Z][A-Z0-9_]*$/.test(error.code) ? error.code
            : error.name === 'AbortError' || signal?.aborted ? 'ABORTED' : 'REPORT_DRIVER_FAILED',
          message: error.message ?? String(error), retryable: false, uncertain: error.uncertain === true,
          reportId, ...(lastAdvanceId ? { advanceId: lastAdvanceId } : {}) } };
      }
    }
  };
  return Object.freeze(api);
}
