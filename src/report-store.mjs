// ReportStore reads the current custom report store (Ice.CustomReportStore) read-only. Its drift check takes the
// report-server folder hash from Reports layouts.resolve, so this facade composes the two when given a Reports SDK.
const provider = 'FerryReportStore/FerryPlugin_ReportStore';
const requireId = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const defined = values => Object.fromEntries(Object.entries(values).filter(([, value]) => value !== undefined));
// A row is named by its display path (reports/CustomReports/...). When a tenant has rows under several report
// roots, it is named by the exact stored path a list row returns.
const rowKey = args => {
  if (args?.storedPrintProgram !== undefined) return { storedPrintProgram: requireId('storedPrintProgram', args.storedPrintProgram) };
  return { printProgram: requireId('printProgram', args?.printProgram) };
};

export function createReportStore({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'ReportStore is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    return result.ok ? { ok: true, value: result.value?.result ?? result.value } : result;
  };
  return Object.freeze({
    address, raw: call,
    describe: signal => call('describe', {}, signal),
    // pageSize 0 (or omitted) returns every row in one native query.
    list: ({ pageSize, prefix, cursor } = {}, signal) => {
      if (pageSize !== undefined && (!Number.isSafeInteger(pageSize) || pageSize < 0)) throw new TypeError('pageSize is 0 or a positive integer');
      return call('store.list', defined({ pageSize, prefix, cursor }), signal);
    },
    get: (args, signal) => call('store.get', rowKey(args), signal),
    driftCheck: (args, signal) => call('drift.check', { ...rowKey(args), reportHash: requireId('reportHash', args?.reportHash) }, signal),
    // Resolves the layouts through Reports, then checks one folder's hash against the stored row. folder defaults to
    // the only folder resolved; a print program spanning several folders needs it named.
    async drift({ reports, printProgram, storedPrintProgram, folder }, signal) {
      if (typeof reports?.layouts !== 'function') throw new TypeError('A Reports SDK is required');
      const resolved = await reports.layouts({ printProgram: requireId('printProgram', printProgram) }, signal);
      if (!resolved.ok) return resolved;
      const folders = resolved.value.folders ?? [];
      const chosen = folder === undefined ? (folders.length === 1 ? folders[0] : undefined) : folders.find(f => f.folder === folder);
      if (!chosen) return { ok: false, error: { code: 'INVALID_REQUEST', message: `Name one folder of: ${folders.map(f => f.folder).join(', ')}`, retryable: false, uncertain: false } };
      if (!resolved.value.complete) return { ok: false, error: { code: 'LAYOUT_UNAVAILABLE', message: 'Not every layout of this print program could be read, so its folder hash is incomplete.', retryable: false, uncertain: false, context: { layouts: resolved.value.layouts } } };
      return call('drift.check', { ...rowKey({ printProgram, storedPrintProgram }), reportHash: chosen.reportHash }, signal);
    }
  });
}
