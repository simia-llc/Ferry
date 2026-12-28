import type { FerryCall, NativeInvoker } from './core.js';
export function createEpicorCall(options: { invoke: NativeInvoker; library?: string; functionId?: string }): FerryCall;
