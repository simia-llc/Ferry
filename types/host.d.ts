import type { NativeArguments, NativeRecord, Location, ProviderDescriptor } from './core.js';
export const protocol: 'ferry/1';
export const pluginContractMajor: 1;
/** Permanent aliases for renamed providers: earlier address to current address. */
export const pluginAliases: Readonly<Record<string, string>>;
/** The current address for a provider address; an earlier address of a renamed provider maps to its current one. */
export function currentPluginAddress(id: string): string;
export interface HostPluginCandidate {
  libraryId: string;
  functionId: string;
  enabled: boolean;
  callable: boolean;
  published?: boolean;
  [key: string]: unknown;
}
export interface HostOptions {
  catalog: {
    listFunctions(args: {
      context: NativeRecord;
      cursor?: string;
      prefix: string;
    }): Promise<{ functions: HostPluginCandidate[]; nextCursor?: string | null }>;
  };
  invoke(request: {
    libraryId: string;
    functionId: string;
    operation: string;
    arguments: NativeArguments;
    bytes: Uint8Array;
    context: NativeRecord;
  }): Promise<NativeRecord>;
  staging: NativeRecord;
  context(): NativeRecord;
  maxChunkBytes?: number;
}
export interface FerryHost {
  plugins: {
    list(): Promise<{ plugins: Record<string, ProviderDescriptor>; errors: NativeRecord[] }>;
    refresh(): Promise<{ plugins: Record<string, ProviderDescriptor>; errors: NativeRecord[] }>;
  };
  begin(args: {
    requestId: string;
    source: { fileName: string; byteLength: number; sha256: string };
    destination: Location;
    onExists?: 'fail' | 'replace';
    requestedChunkBytes: number;
  }): Promise<NativeRecord>;
  write(args: { requestId: string; offset: number; bytes: Uint8Array; sha256: string }): Promise<NativeRecord>;
  status(requestId: string): Promise<NativeRecord>;
  publish(requestId: string): Promise<NativeRecord>;
  reconcile(requestId: string): Promise<NativeRecord>;
  stat(source: Location): Promise<NativeRecord>;
  list(args: NativeArguments & { plugin: string }): Promise<NativeRecord>;
  updateMetadata(source: Location, patch: NativeArguments, expectedRevision: string): Promise<NativeRecord>;
  deleteFile(source: Location, expectedRevision?: string): Promise<NativeRecord>;
  read(source: Location, offset: number, length: number): Promise<NativeRecord>;
  cancel(requestId: string): Promise<NativeRecord>;
  close(requestId: string): Promise<NativeRecord>;
  cleanup(options: NativeArguments): Promise<NativeRecord>;
  pluginCall(id: string, operation: string, args?: NativeArguments, bytes?: Uint8Array): Promise<NativeRecord>;
}
export function createFerryHost(options: HostOptions): FerryHost;
