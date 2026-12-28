import type { NamedByteSource, ByteSink, NativeRecord } from './core.js';
export interface NodeFileSource {
  file: { fileName: string; byteLength: number; sha256: string };
  read(offset: number, length: number, signal?: AbortSignal): Promise<Uint8Array>;
  close(): Promise<void>;
}
export interface ArtifactIdentity {
  artifactId: string;
  byteLength: number;
  sha256: string | null;
}
export interface ArtifactFileSink {
  prepare(artifact: ArtifactIdentity, signal?: AbortSignal): Promise<void>;
  read(offset: number, length: number, signal?: AbortSignal): Promise<Uint8Array>;
  write(offset: number, bytes: Uint8Array, signal?: AbortSignal): Promise<void>;
  finish(
    artifact: ArtifactIdentity & { sha256: string },
    signal?: AbortSignal
  ): Promise<{ byteLength: number; sha256: string; cleanupPending?: boolean; cleanupErrors?: NativeRecord[] }>;
  close(): Promise<void>;
}
export function openFileSource(
  path: string,
  options?: { signal?: AbortSignal; onProgress?: (progress: NativeRecord) => void }
): Promise<NodeFileSource>;
export function openFerryFileSource(
  path: string,
  options?: { signal?: AbortSignal; onProgress?: (progress: NativeRecord) => void }
): Promise<NamedByteSource & { close(): Promise<void> }>;
export function createFileSink(path: string): ArtifactFileSink;
export function createFerryFileSink(path: string): ByteSink;
