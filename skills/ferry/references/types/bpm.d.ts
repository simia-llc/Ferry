import type { Ferry, Bpm, BpmSource, NativeRecord } from './core.js';
export function createBpm(options: { ferry: Ferry; address?: string }): Bpm;
export const directiveTypes: Bpm['directiveTypes'];
export function directiveTypeName(source: BpmSource, type: number): string | null;
export function compiledLocation(source: BpmSource, methodCode: string): NativeRecord;
