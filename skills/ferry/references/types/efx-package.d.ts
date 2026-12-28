import type { Ferry, PackageManifest, Location, NativeRecord, Result } from './core.js';
export function validatePackageManifest(
  manifest: PackageManifest,
  entries?: Iterable<[string, Uint8Array]>
): PackageManifest;
/** Checks the manifest alone, without archive entries. */
export function validateManifestStructure(manifest: PackageManifest): PackageManifest;
export function packageArchiveSources(
  manifest: PackageManifest,
  sources: (Location & { byteLength: number | string; sha256: string })[]
): NativeRecord[];
/** A local exception after admission fails with `ABORTED` when `signal` stopped the call, otherwise `LOCAL_FAILURE`; both are uncertain. */
export function createEfxWrapper(options: {
  ferry: Ferry;
  manifest: PackageManifest;
  payloadSources: (Location & { byteLength: number | string; sha256: string })[];
  archivePlugin: string;
  requestId: string;
  inputId: string;
  fileName?: string;
  chunkBytes: number;
  signal?: AbortSignal;
  onIntent?: (intent: NativeRecord) => void | Promise<void>;
}): Promise<Result<NativeRecord>>;
