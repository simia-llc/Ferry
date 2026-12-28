// A consumer uses typed Efx edits and retains full failure/recovery information.
export function requireEfxSuccess(result) {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
}
export async function saveCode({ ferry, libraryId, functionId, source, operationId, draftRevision }) {
  const current = requireEfxSuccess(await ferry.efx.definition(libraryId));
  const row = current.efxFunction.find(value => value.functionID === functionId);
  if (!row) throw new Error('The selected Function is absent.');
  const edit = { changeId: 'code', table: 'EfxFunction', changeKind: 'update',
    sysRowId: row.sysRowID, sysRevId: row.sysRevID, fields: { 'Body.Code': source } };
  const validation = requireEfxSuccess(await ferry.efx.validateCode({ libraryId, functionId, expectedDigest: current.sourceDigest,
    draftRevision, source, edits: [edit] }));
  if (!validation.valid) return { valid: false, validation, source, draftRevision };
  // apply uses changes.apply / ApplyChangesWithDiagnostics. A successful receipt can contain compiler warnings in nativeResult.
  const result = await ferry.efx.apply({ libraryId, operationId, expectedDigest: current.sourceDigest, edits: [edit] });
  // Retain the full receipt, diagnostics, ID and draft even on an uncertain outcome. No automatic retry/close.
  return { result, operationId, source, draftRevision };
}
