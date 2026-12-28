// Reports owns native report semantics; this facade supplies typed arguments, recovery IDs and the Epicor
// report-folder hash. Layout reads use ExportSsrsRdl only; writes publish through ExtractAndUploadReportsZip.
import { stageOwnedInput } from './efx.mjs';
import { sha256 } from './sha256.mjs';
const provider = 'FerryReports/FerryPlugin_Reports';
const requireId = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requireInt = (name, value) => { if (!Number.isSafeInteger(value)) throw new TypeError(`An integer ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('An explicit pageSize (0 or more) is required'); return value; };
const defined = values => Object.fromEntries(Object.entries(values).filter(([, value]) => value !== undefined));

// The Epicor report folder hash (GetReportHash): the layouts' bytes concatenated in name order (".rdl" removed),
// SHA-256, lowercase hex. Epicor compares it with the custom report store's ContentHash before it redeploys.
// files: [{ name, bytes: Uint8Array }]. Ordering uses the invariant collation the Epicor default comparer gives
// for ordinary report names; names that differ only by culture-sensitive characters are not qualified.
export function reportFolderHash(files) {
  if (!Array.isArray(files) || files.some(file => typeof file?.name !== 'string' || !(file.bytes instanceof Uint8Array))) throw new TypeError('files are { name, bytes: Uint8Array } records');
  const key = name => name.endsWith('.rdl') ? name.slice(0, -4) : name;
  const ordered = [...files].sort((a, b) => key(a.name).localeCompare(key(b.name), 'en-US-u-co-standard'));
  const total = new Uint8Array(ordered.reduce((sum, file) => sum + file.bytes.length, 0));
  let offset = 0; for (const file of ordered) { total.set(file.bytes, offset); offset += file.bytes.length; }
  return sha256(total);
}

export function createReports({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal, bytes) => {
    args = structuredClone(args);
    if (bytes instanceof Uint8Array) bytes = bytes.slice();
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'Reports is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal, bytes);
    if (!result.ok) return { ...result, error: { ...result.error,
      ...(args.operationId ? { operationId: args.operationId } : {}), ...(args.captureId ? { captureId: args.captureId } : {}) } };
    return { ok: true, value: result.value?.result ?? result.value };
  };
  const paged = (operation, { pageSize, ...rest } = {}, signal) => call(operation, { pageSize: requirePageSize(pageSize), ...defined(rest) }, signal);
  const write = (operation, args, signal) => call(operation, { operationId: requireId('operationId', args?.operationId), ...defined(args) }, signal);
  return Object.freeze({
    address, raw: call, reportFolderHash,
    describe: signal => call('schema.describe', {}, signal),
    styles: (args, signal) => paged('styles.list', args, signal),
    style: (reportId, styleNum, signal) => call('style.get', { reportId: requireId('reportId', reportId), styleNum: requireInt('styleNum', styleNum) }, signal),
    rdds: (args, signal) => paged('rdds.list', args, signal),
    rdd: (rptDefId, signal) => call('rdd.get', { rptDefId: requireId('rptDefId', rptDefId) }, signal),
    rdl: (path, signal) => call('rdl.get', { path: requireId('path', path) }, signal),
    // Main and subreport layouts of a style (or an explicit printProgram), per-path status and folder hashes.
    layouts: (args, signal) => {
      if (args?.printProgram !== undefined) return call('layouts.resolve', { printProgram: requireId('printProgram', args.printProgram) }, signal);
      return call('layouts.resolve', { reportId: requireId('reportId', args?.reportId), styleNum: requireInt('styleNum', args?.styleNum) }, signal);
    },
    history: (printProgram, signal) => call('history.list', { printProgram: requireId('printProgram', printProgram) }, signal),
    // printProgram here is the stored full path a history.list row returns.
    historyVersion: (storedPrintProgram, version, signal) => call('history.get', { printProgram: requireId('storedPrintProgram', storedPrintProgram), version: requireInt('version', version) }, signal),
    structuredOutputs: (args, signal) => paged('structuredOutputs.list', args, signal),
    structuredOutput: (id, signal) => call('structuredOutput.get', { structuredOutputDefId: requireId('structuredOutputDefId', id) }, signal),
    eis: (args, signal) => paged('eis.list', args, signal),
    ei: (eftHeadUid, signal) => call('ei.get', { eftHeadUid: requireInt('eftHeadUid', eftHeadUid) }, signal),
    exportPackage: ({ captureId, styles, rdds, paths, structuredOutputs, eis, includeLayouts, includeRdd, includeImages }, signal) => {
      if (![styles, rdds, paths, structuredOutputs, eis].some(list => Array.isArray(list) && list.length)) throw new TypeError('Select at least one style, rdd, path, structured output or electronic interface');
      return call('export.capture', { captureId: requireId('captureId', captureId), ...defined({
        styles: styles?.map(s => ({ reportId: requireId('reportId', s?.reportId), styleNum: requireInt('styleNum', s?.styleNum) })),
        rdds, paths, structuredOutputs, eis, includeLayouts, includeRdd, includeImages }) }, signal);
    },
    captureStatus: (captureId, signal) => call('capture.status', { captureId: requireId('captureId', captureId) }, signal),
    closeCapture: (captureId, signal) => call('capture.close', { captureId: requireId('captureId', captureId) }, signal),
    // Staging never publishes or imports anything; a write names the sealed inputId.
    stageInput: args => stageOwnedInput(call, args),
    publishLayouts: ({ operationId, inputId, printProgram, path }, signal) => write('rdl.publish', { operationId, inputId: requireId('inputId', inputId), printProgram: requireId('printProgram', printProgram), path }, signal),
    restoreHistory: ({ operationId, printProgram, storedPrintProgram, version }, signal) => write('history.restore', { operationId, printProgram: requireId('printProgram', printProgram), storedPrintProgram: requireId('storedPrintProgram', storedPrintProgram), version: requireInt('version', version) }, signal),
    importRdd: ({ operationId, inputId, targetRptDefId }, signal) => write('rdd.import', { operationId, inputId: requireId('inputId', inputId), targetRptDefId }, signal),
    importStyle: ({ operationId, inputId, allCompanies, targetStyleNum, imagesInputId }, signal) => {
      if (typeof allCompanies !== 'boolean') throw new TypeError('allCompanies must be stated explicitly');
      return write('style.import', { operationId, inputId: requireId('inputId', inputId), allCompanies, targetStyleNum, imagesInputId }, signal);
    },
    copyStyle: ({ operationId, reportId, styleNum, folder, overwrite }, signal) => write('style.copy', { operationId, reportId: requireId('reportId', reportId), styleNum: requireInt('styleNum', styleNum), folder: requireId('folder', folder), overwrite }, signal),
    importStructuredOutput: ({ operationId, inputId }, signal) => write('structuredOutput.import', { operationId, inputId: requireId('inputId', inputId) }, signal),
    importEi: ({ operationId, inputId, formatVersion }, signal) => write('ei.import', { operationId, inputId: requireId('inputId', inputId), formatVersion: requireId('formatVersion', formatVersion) }, signal),
    operationStatus: (operationId, signal) => call('operation.status', { operationId: requireId('operationId', operationId) }, signal),
    reconcile: (operationId, signal) => call('operation.reconcile', { operationId: requireId('operationId', operationId) }, signal),
    closeOperation: (operationId, signal) => call('operation.close', { operationId: requireId('operationId', operationId) }, signal),
    // Download sources for ferry.download / files.
    layoutLocation: path => ({ plugin: address, location: { kind: 'rdl', path: requireId('path', path) } }),
    rddLocation: rptDefId => ({ plugin: address, location: { kind: 'rdd', rptDefId: requireId('rptDefId', rptDefId) } }),
    styleLocation: (reportId, styleNum) => ({ plugin: address, location: { kind: 'style', reportId: requireId('reportId', reportId), styleNum: requireInt('styleNum', styleNum) } }),
    historyLocation: (storedPrintProgram, version) => ({ plugin: address, location: { kind: 'history', printProgram: requireId('storedPrintProgram', storedPrintProgram), version: requireInt('version', version) } }),
    eiLocation: (eftHeadUid) => ({ plugin: address, location: { kind: 'ei', eftHeadUid: requireInt('eftHeadUid', eftHeadUid) } }),
    captureLocation: captureId => ({ plugin: address, location: { captureId: requireId('captureId', captureId) } })
  });
}
