// Existing ferry/2 client; no SQL, environment profile, credentials or app policy.
export function reportHistory(ferry) {
  const provider = ferry.evidence.provider('FerrySsrs/FerryPlugin_Ssrs');
  return Object.freeze({
    provider,
    capture: async ({ captureId, pageSize, filters = {}, signal }) => {
      const discovered = await provider.catalog(signal);
      if (!discovered.ok) return discovered;
      const source = discovered.value.sources.find(row => row.sourceId === 'epicor-own-report-history');
      if (!source) return { ok: false, error: { code: 'SOURCE_UNAVAILABLE', message: 'This caller has no native report-history source.', retryable: false, uncertain: false } };
      return provider.capture({ captureId, signal, selection: { ...filters, profile: 'reportHistory', sourceId: source.sourceId, sourceRevision: source.sourceRevision, pageSize } });
    },
    page: async ({ captureId, startOrdinal, pageSize, signal }) => {
      const result = await provider.query({ profile: 'capturedReports', captureId, startOrdinal, pageSize }, signal);
      if (!result.ok) return result;
      const value = result.value;
      // Dataset row numbers are local to one record. Group by Ordinal first.
      const reports = value.records.map(record => ({ record, dataset: ferry.evidence.dataset({
        schema: 'ferry.evidence.dataset/1', typeAuthority: record.typeAuthority, timeSemantics: record.timeSemantics,
        tables: value.tables.filter(row => row.ordinal === record.ordinal),
        columns: value.columns.filter(row => row.ordinal === record.ordinal),
        cells: value.cells.filter(row => row.ordinal === record.ordinal)
      }) }));
      return { ok: true, value: { ...value, reports } };
    }
  });
}
// The application persists captureId before dispatch and reconciles uncertainty.
// It closes provider.close(captureId) after consumption; separately opened readers
// retain their own snapshotId and must be closed separately.
