import type { NamedByteSource } from './core.js';
export function createBlobSource(blob: Blob, options?: { fileName?: string; sha256?: string }): NamedByteSource;
