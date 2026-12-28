import type { Ferry, Reports } from './core.js';
export type {
  Reports,
  ReportsListOptions,
  ReportsStyleKey,
  ReportsOperationReceipt,
  ReportsCaptureReceipt,
  ReportsWrite
} from './core.js';
export function createReports(options: { ferry: Ferry; address?: string }): Reports;
export function reportFolderHash(files: { name: string; bytes: Uint8Array }[]): string;
