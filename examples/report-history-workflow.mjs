import { reportHistory } from './report-history.mjs';

const fail = (code, message, context) => { throw Object.assign(new Error(message), {code, context}); };
const unwrap = result => {
  if (!result?.ok) throw Object.assign(new Error(result?.error?.message ?? 'Ferry operation failed'), result?.error);
  return result.value;
};

// invoke is the application's authenticated Function caller, not a URL or login.
// The descriptor protects response integrity; the authenticated installation is
// the trust boundary. This is not an independently signed JavaScript artifact.
export async function acquireReportHistoryClient({invoke, signal}) {
  const native = await invoke({library:'FerryClient', function:'Get', parameters:{}}, signal);
  if (native?.ok === false) unwrap(native);
  const values = native?.scalars ?? native?.parameters ?? native;
  if (typeof values?.oSource !== 'string' || typeof values?.oDescriptor !== 'string')
    fail('INVALID_CONTRACT', 'The installed Ferry client response is incomplete.');
  let descriptor;
  try { descriptor = JSON.parse(values.oDescriptor); }
  catch { fail('INVALID_CONTRACT', 'The installed Ferry client descriptor is not JSON.'); }
  const required = ['createFerry', 'createEpicorCall', 'createBlobSource'];
  if (descriptor?.contract !== 'ferry/browser-client/1' || !Array.isArray(descriptor.exports) ||
      !required.every(name => descriptor.exports.includes(name)) ||
      !Number.isSafeInteger(descriptor.bytes) || descriptor.bytes < 0 ||
      !/^[a-f0-9]{64}$/.test(descriptor.sha256 ?? ''))
    fail('INVALID_CONTRACT', 'The installed Ferry client has an incompatible descriptor.');
  const bytes = Uint8Array.from(new TextEncoder().encode(values.oSource));
  if (bytes.byteLength !== descriptor.bytes)
    fail('INTEGRITY', 'The installed Ferry client source length does not match its descriptor.');
  const digest = Array.from(new Uint8Array(await globalThis.crypto.subtle.digest('SHA-256', bytes)),
    value => value.toString(16).padStart(2, '0')).join('');
  if (digest !== descriptor.sha256)
    fail('INTEGRITY', 'The installed Ferry client source hash does not match its descriptor.');
  // Initialization follows validation. The consuming host must permit this
  // installed-client contract; do not bypass a browser's code execution policy.
  const factories = Function('"use strict"; return (' + values.oSource + '\n);')();
  if (!required.every(name => typeof factories?.[name] === 'function'))
    fail('INVALID_CONTRACT', 'The installed Ferry client is missing required factories.');
  const ferry = factories.createFerry({call:factories.createEpicorCall({invoke})});
  return {ferry, descriptor};
}

// One new logical acquisition. Persist IDs before calling. On failure, reconcile
// these identities with provider.status/read.status; do not rerun with fresh IDs.
// Page consumption is incremental. The application supplies its verified sink,
// page/chunk allocations, private persistence and authenticated invocation.
export async function runReportHistory({invoke, captureId, downloadRequestId,
  pageSize, requestedChunkBytes, filters = {}, persist, onPage, sink, detailOrdinal, signal}) {
  const recovery = {captureId, downloadRequestId};
  let phase = 'intent';
  try {
    if (typeof persist !== 'function' || typeof onPage !== 'function')
      fail('INVALID_REQUEST', 'Supply private persistence and a page consumer.');
    const guid = value => typeof value === 'string' && /^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(value) && !/^0+$/.test(value.replaceAll('-', ''));
    if (!guid(captureId) || !guid(downloadRequestId) ||
        !Number.isSafeInteger(pageSize) || pageSize < 1 ||
        !Number.isSafeInteger(requestedChunkBytes) || requestedChunkBytes < 1 ||
        !['prepare','write','finish'].every(name => typeof sink?.[name] === 'function'))
      fail('INVALID_REQUEST', 'Supply retained GUIDs, positive page/chunk allocations and a verified download sink.');
    await persist({phase, ...recovery});
    phase = 'client';
    const {ferry, descriptor} = await acquireReportHistoryClient({invoke, signal});
    await persist({phase, ...recovery, descriptor});
    const reports = reportHistory(ferry);
    phase = 'capture';
    const capture = unwrap(await reports.capture({captureId, pageSize, filters, signal}));
    await persist({phase, ...recovery, capture});
    phase = 'pages';
    let startOrdinal = '1';
    do {
      const page = unwrap(await reports.page({captureId, startOrdinal, pageSize, signal}));
      await onPage(page);
      const next = page.nextOrdinal;
      if (next !== null && (typeof next !== 'string' || !/^[1-9][0-9]*$/.test(next) || BigInt(next) <= BigInt(startOrdinal)))
        fail('INVALID_CONTRACT', 'Report-history continuation did not advance.');
      startOrdinal = next;
    } while (startOrdinal !== null);
    if (detailOrdinal !== undefined) {
      phase = 'detail';
      const detail = unwrap(await reports.provider.detail({profile:'capturedReport', captureId, ordinal:detailOrdinal}, signal));
      await persist({phase, ...recovery, detail});
    }
    phase = 'download';
    const artifact = capture.artifacts.find(row => row.representation === 'dataset-jsonl');
    if (!artifact) fail('INVALID_CONTRACT', 'Report-history capture has no dataset artifact.');
    // Guard the sink before it exposes output, as well as checking the final
    // receipt. Ferry's download owns its separate reader and verifies all bytes.
    const guardedSink = {
      prepare:(...args) => sink.prepare(...args), write:(...args) => sink.write(...args),
      ...(sink.read ? {read:(...args) => sink.read(...args)} : {}),
      ...(sink.close ? {close:() => sink.close()} : {}),
      finish:(facts, downloadSignal) => {
        if (facts.byteLength !== artifact.byteLength || facts.sha256 !== artifact.sha256)
          fail('INTEGRITY', 'Downloaded bytes differ from the retained report-history artifact.');
        return sink.finish(facts, downloadSignal);
      }
    };
    const download = unwrap(await ferry.download({requestId:downloadRequestId, source:artifact.source,
      sink:guardedSink, requestedChunkBytes, signal}));
    if (download.byteLength !== artifact.byteLength || download.sha256 !== artifact.sha256)
      fail('INTEGRITY', 'The download receipt differs from the retained artifact.');
    await persist({phase, ...recovery, download});
    phase = 'cleanup';
    // Do not pass an aborted signal to owned cleanup. A lost capture response
    // never reaches this branch; its ID remains available for reconciliation.
    const captureClose = await reports.provider.close(captureId);
    const result = {ok:true, value:{...recovery, descriptor, capture, download, captureClose,
      cleanupPending:download.cleanupPending === true || !captureClose.ok}};
    await persist({phase:'complete', ...recovery, result});
    return result;
  } catch (error) {
    const result = {ok:false, error:{code:error.code ?? 'WORKFLOW_FAILED', message:error.message,
      retryable:error.retryable === true, uncertain:error.uncertain === true,
      context:{...error.context, ...recovery, phase}}};
    // Persisting a failure must not replace the primary typed error or IDs.
    try { await persist?.({phase:'failed', ...recovery, result}); }
    catch (saveError) { result.error.context.receiptPersistenceError = saveError.message; }
    return result;
  }
}
