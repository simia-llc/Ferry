import type { DataSet, NativeArguments, NativeRecord, NativeRow } from './core.js';
export function requestDataSet(operation: string, args?: NativeArguments): DataSet;
export function dataRow(row: NativeRow): NativeRecord;
export function resultDataSet(
  operation: string,
  dataset: DataSet,
  nextCursor?: string,
  errorData?: DataSet
): NativeRecord;
export function errorDataSet(dataset: DataSet): NativeRecord;
