import type { Ferry, Evidence } from './core.js';
export const evidenceProviders: Readonly<Record<string, string>>;
export function createEvidence(options: { ferry: Ferry }): Evidence;
