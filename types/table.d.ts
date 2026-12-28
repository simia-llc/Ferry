import type { Ferry, Table, TableWhere, TableOperator, NativeRecord, TableRow } from './core.js';
export type {
  Table,
  TableWhere,
  TableOperator,
  TableValue,
  TableSelection,
  TableColumn,
  TableOrder,
  TableRow,
  TablePage,
  TableCaptureReceipt,
  TableDescription
} from './core.js';
export function createTable(options: { ferry: Ferry; address?: string }): Table;
export function encodeWhere(where?: TableWhere[]): { field: string; op: TableOperator; value?: string; set?: string }[];
export function restoreRows(value: NativeRecord): TableRow[];
