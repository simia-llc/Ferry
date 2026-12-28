import type { Ferry, Efx, NativeArguments, NativeRecord, Scalar, ChangeEdit, StageInputOptions } from './core.js';
export function createEfx(options: { ferry: Ferry; address?: string }): Efx;
/** Numbers must be safe integers; pass a bigint for an exact Int64 beyond that range. */
export function typedValue(changeId: string, field: string, value: Scalar | bigint): NativeRecord;
export function changeRows(edits: ChangeEdit[]): NativeRecord;
export function typeRefRows(typeRef: NativeArguments): NativeRecord;
export function stageOwnedInput(call: Efx['raw'], options: StageInputOptions): ReturnType<Efx['stageInput']>;
export function encodeIdentitySegment(identity: string): string;
export function decodeIdentitySegment(segment: string): string;
