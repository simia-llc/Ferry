import { operationEffect, mayCreateResource, uncertaintyCode } from './effects.mjs';
import { requestDataSet, resultDataSet, errorDataSet } from './datasets.mjs';

function encode(bytes) {
  if (!(bytes instanceof Uint8Array)) throw new TypeError('Ferry bytes must be Uint8Array');
  let binary = '';
  for (let offset = 0; offset < bytes.length; offset += 32768)
    binary += String.fromCharCode(...bytes.subarray(offset, offset + 32768));
  return btoa(binary);
}
function decode(value) {
  if (typeof value !== 'string') throw new TypeError('Invalid Ferry Base64 response');
  const binary = atob(value), bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes;
}
function epicorFailure(error, effect) {
  const detail = error?.error ?? error;
  const message = error?.error?.message ?? error?.message ?? 'Epicor request failed';
  const status = error?.status ?? error?.response?.status ?? null;
  const explicitUncertainty = detail?.uncertain === true || ['PUBLICATION_UNCERTAIN', 'OPERATION_UNCERTAIN'].includes(detail?.code);
  const aborted = detail?.name === 'AbortError' || detail?.code === 'ABORT_ERR' || detail?.code === 'ABORTED';
  if (/^[A-Z][A-Z0-9_]*$/.test(detail?.code ?? '') && typeof detail?.retryable === 'boolean' &&
      typeof detail?.uncertain === 'boolean' && !['EPICOR_FAILURE', 'TRANSPORT_ERROR', 'ABORT_ERR', 'ABORTED'].includes(detail.code)) {
    const cleanupErrors = Array.isArray(detail.context?.cleanupErrors) ? detail.context.cleanupErrors.map(row =>
      Object.fromEntries(['action', 'resource', 'code', 'message'].map(field =>
        [field, typeof row?.[field] === 'string' ? row[field] : '']))) : [];
    return { ok: false, error: { code: explicitUncertainty ? (['PUBLICATION_UNCERTAIN', 'OPERATION_UNCERTAIN'].includes(detail.code) ? detail.code : uncertaintyCode(effect)) : detail.code,
      message: String(message), context: { epicorMessage: typeof detail.context?.epicorMessage === 'string' ? detail.context.epicorMessage : String(message),
        ...(cleanupErrors.length ? { cleanupErrors } : {}), ...(detail.context?.errorData ? { errorData: errorDataSet(detail.context.errorData) } : {}) }, status,
      retryable: !explicitUncertainty && detail.retryable, uncertain: explicitUncertainty } };
  }
  const denied = !explicitUncertainty && (status === 401 || status === 403 || /^You have no rights to call this method\s*$/i.test(message));
  const uncertain = explicitUncertainty || mayCreateResource(effect) && !denied;
  return { ok: false, error: {
    code: uncertain ? uncertaintyCode(effect) : denied ? 'ACCESS_DENIED' : aborted ? 'ABORTED' : 'EPICOR_FAILURE',
    message: denied ? 'You do not have access to this Ferry operation.' : 'Epicor could not complete the Ferry call.',
    context: { epicorMessage: String(message), ...(aborted ? { aborted: true } : {}) }, status, retryable: false, uncertain
  } };
}

// `invoke` is the application's authenticated Epicor Function caller. It accepts
// { library, function, parameters } and returns native scalars and datasets.
export function createEpicorCall({ invoke, library = 'Ferry', functionId = 'Dispatch' }) {
  if (typeof invoke !== 'function') throw new TypeError('Authenticated Epicor invoke function is required');
  const descriptors = new Map();
  const adapter = async (operation, args = {}, bytes, signal) => {
    signal?.throwIfAborted?.();
    if (['plugins.list', 'plugins.refresh'].includes(operation)) descriptors.clear();
    const effect = operationEffect(operation, args, descriptors.get(args.plugin));
    let request, encoded;
    try { request = requestDataSet(operation, args); encoded = bytes === undefined ? '' : encode(bytes); }
    catch (error) { return { result: { ok: false, error: { code: 'INVALID_REQUEST',
      message: error.message, context: null, retryable: false, uncertain: false } } }; }
    let native;
    try {
      native = await invoke({ library, function: functionId, parameters: {
        iOperation: operation, iRequest: request, iBase64: encoded
      } }, signal);
    } catch (error) { return { result: epicorFailure(error, effect) }; }
    const values = native?.scalars ?? native?.parameters ?? native;
    if (native?.ok === false) return { result: epicorFailure(native, effect) };
    const datasets = native?.datasets ?? native?.parameters ?? native;
    if (typeof values?.oSuccess !== 'boolean' || typeof values?.oBase64 !== 'string' ||
        typeof values?.oNextCursor !== 'string' || typeof values?.oErrorCode !== 'string' ||
        typeof values?.oErrorMessage !== 'string' || typeof values?.oEpicorMessage !== 'string' ||
        typeof values?.oRetryable !== 'boolean' || typeof values?.oUncertain !== 'boolean')
      return { result: epicorFailure({ message: 'Epicor returned an invalid Ferry Function response.' }, effect) };
    let typedErrors;
    try { typedErrors = errorDataSet(datasets?.oErrorData ?? {}); }
    catch { return { result: epicorFailure({ message: 'Invalid Ferry error dataset.' }, effect) }; }
    const cleanupErrors = (datasets?.oErrorData?.CleanupErrors ?? []).map(row => ({
      action: String(row.Action ?? ''), resource: String(row.Resource ?? ''),
      code: String(row.Code ?? ''), message: String(row.Message ?? '')
    }));
    if (!values.oSuccess) return { result: { ok: false, error: {
      code: /^[A-Z][A-Z0-9_]*$/.test(values.oErrorCode) ? values.oErrorCode : 'OPERATION_FAILED', message: values.oErrorMessage || 'Ferry request failed.',
      context: values.oEpicorMessage || cleanupErrors.length || Object.keys(typedErrors).length ? {
        errorData: typedErrors,
        ...(values.oEpicorMessage ? { epicorMessage: values.oEpicorMessage } : {}),
        ...(cleanupErrors.length ? { cleanupErrors } : {}) } : null,
      retryable: values.oRetryable, uncertain: values.oUncertain
    } } };
    const byteRead = operation === 'read' || operation === 'plugin.call' && args.pluginOperation === 'read';
    if (!byteRead && values.oBase64 !== '') {
      if (mayCreateResource(effect)) return { result: epicorFailure({ message: 'Ferry returned unexpected file bytes after an operation that can change state.' }, effect) };
      return { result: { ok: false, error: { code: 'INTEGRITY',
        message: 'Ferry returned unexpected file bytes.', context: null, retryable: false, uncertain: false } } };
    }
    let value;
    try { value = resultDataSet(operation, datasets?.oData, values.oNextCursor, datasets?.oErrorData ?? {}); }
    catch { return { result: epicorFailure({ message: 'Epicor returned an invalid Ferry result dataset.' }, effect) }; }
    if (['plugins.list', 'plugins.refresh'].includes(operation)) {
      descriptors.clear();
      if (value.plugins) for (const [id, descriptor] of Object.entries(value.plugins)) descriptors.set(id, descriptor);
    }
    try { return { result: { ok: true, value }, bytes: byteRead ? decode(values.oBase64) : undefined }; }
    catch { return { result: { ok: false, error: { code: 'INTEGRITY',
      message: 'Ferry returned invalid file bytes.', context: null, retryable: false, uncertain: false } } }; }
  };
  adapter.operationEffect = (operation, args) => operationEffect(operation, args, descriptors.get(args?.plugin));
  return adapter;
}
