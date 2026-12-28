import type { Ferry, ReportStore } from './core.js';
export type { ReportStore, ReportStoreRow, ReportStoreKey } from './core.js';
export function createReportStore(options: { ferry: Ferry; address?: string }): ReportStore;
