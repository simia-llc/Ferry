import type { Ferry, NativeRecord, Baq, BaqComparison } from './core.js';
export type {
  Baq,
  BaqComparison,
  BaqCaptureReceipt,
  BaqListOptions,
  BaqRepresentation,
  BaqResultFormat,
  BaqTableDifference,
  BaqFieldDifference
} from './core.js';
export function createBaq(options: { ferry: Ferry; address?: string }): Baq;
export function compareDefinitions(
  left: NativeRecord,
  right: NativeRecord,
  options?: { ignoreGeneratedIds?: boolean }
): BaqComparison;
