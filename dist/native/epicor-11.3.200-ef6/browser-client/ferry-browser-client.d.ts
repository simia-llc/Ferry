/** Public Ferry contracts. Numbers are safe JS integers unless a field explicitly uses DecimalText. */
export type Scalar = string | number | boolean | null;
export type DecimalText = string;
export type NativeRow = Record<string, Scalar>;
export type DataSet = Record<string, NativeRow[]>;
export type NativeRecord = Record<string, unknown>;
export type NativeArguments = Record<string, unknown>;
export interface BrowserTypesDescriptor {
  contract: 'ferry/browser-types/1';
  bytes: number;
  sha256: string;
  sourceSha256: string;
  entryPoint: string;
}
export interface BrowserClientDescriptor {
  contract: 'ferry/browser-client/1';
  sdkVersion: string;
  bytes: number;
  sha256: string;
  exports: string[];
  declarations?: BrowserTypesDescriptor;
}
export interface FerryError extends NativeRecord {
  code: string;
  message: string;
  retryable: boolean;
  uncertain: boolean;
  reportId?: string;
  advanceId?: string;
  requestId?: string;
  cleanupPending?: boolean;
  context?: NativeRecord;
}
export type Result<T> = { ok: true; value: T } | { ok: false; error: FerryError };
export type NativeMethod = <T = NativeRecord>(args: NativeArguments, signal?: AbortSignal) => Promise<Result<T>>;
export type IdMethod = <T = NativeRecord>(id: string, signal?: AbortSignal) => Promise<Result<T>>;
export interface Location {
  plugin: string;
  location: Record<string, Scalar | NativeRecord>;
}
export interface FileMetadata extends NativeRecord {
  location: Location['location'];
  kind: 'file' | 'directory';
  fileName: string;
  byteLength: number | null;
  revision: string | null;
  contentType?: string | null;
  createdAt?: string | null;
  modifiedAt?: string | null;
  provider?: NativeRecord;
}
export interface ListOptions extends NativeArguments {
  plugin: string;
  location?: Location['location'];
  pageSize: number;
  cursor?: string | null;
  kind?: 'both' | 'file' | 'directory';
  recursive?: boolean;
  nameContains?: string;
  fileNamePrefix?: string;
  fileNameExact?: string;
}
/** `incomplete` is present when the provider left native entries out (for example names it cannot address). */
export interface FilePage extends NativeRecord {
  files: FileMetadata[];
  nextCursor: string | null;
  incomplete?: true;
  incompleteReason?: string;
  omittedEntries?: number;
}
export interface Progress extends NativeRecord {
  phase: string;
  requestId?: string;
  verifiedBytes?: number;
  totalBytes?: number;
}
export interface ByteSource {
  fileName?: string;
  byteLength: number;
  sha256?: string;
  read(offset: number, length: number, signal?: AbortSignal): Uint8Array | Promise<Uint8Array>;
}
export interface NamedByteSource extends ByteSource {
  fileName: string;
}
export interface SinkContext {
  requestId: string;
  source: Location;
  file: FileMetadata;
}
export interface SinkReceipt extends NativeRecord {
  byteLength: number;
  sha256: string;
  cleanupPending?: boolean;
  cleanupErrors?: NativeRecord[];
}
export interface ByteSink {
  prepare(context: SinkContext, signal?: AbortSignal): Promise<{ acceptedBytes: number }> | { acceptedBytes: number };
  read?(offset: number, length: number, signal?: AbortSignal): Promise<Uint8Array>;
  write(offset: number, bytes: Uint8Array, signal?: AbortSignal): void | Promise<void>;
  finish(
    context: SinkContext & { byteLength: number; sha256: string },
    signal?: AbortSignal
  ): Promise<SinkReceipt> | SinkReceipt;
  close?(): void | Promise<void>;
}
export interface TransferOptions {
  requestId?: string;
  requestedChunkBytes: number;
  signal?: AbortSignal;
  onProgress?: (progress: Progress) => void;
  progressPollMs?: number;
}
export interface UploadOptions extends TransferOptions {
  source: NamedByteSource;
  destination: Location;
  onExists?: 'fail' | 'replace' | 'overwrite';
}
export interface DownloadOptions extends TransferOptions {
  source: Location;
  sink: ByteSink;
}
/** Upload receipts always carry `stagedSha256` and `destinationVerified: true`; `cleanupError` explains `cleanupPending`. */
/** `revision`: the destination's revision read back after the write, where the provider has one (FileStore); otherwise absent or null. */
export interface TransferReceipt extends NativeRecord {
  sha256: string;
  byteLength: number;
  destination?: Location;
  stagedSha256?: string;
  destinationVerified?: boolean;
  revision?: string | null;
  cleanupPending?: boolean;
  cleanupError?: FerryError;
}
/** Stored phases of one upload transfer. `admissionPending` is an upload reserved by a copy or move. */
export type TransferPhase =
  | 'transfer'
  | 'verifying'
  | 'ready'
  | 'publishing'
  | 'uncertain'
  | 'complete'
  | 'cancelled'
  | 'closed'
  | 'admissionPending';
export interface TransferStatus extends NativeRecord {
  requestId: string;
  phase: TransferPhase;
  acceptedBytes: number;
  chunkBytes: number;
  source: { fileName: string; byteLength: number; sha256: string };
  destination: Location;
  onExists: 'fail' | 'replace' | 'overwrite';
  verifiedBytes?: number;
  receipt?: TransferReceipt;
}
/** `notCommitted` and `unknown` carry `cancellable` (`false` for a canceled transfer, closed or not); `complete` carries the verified receipt. */
export interface ReconcileResult extends NativeRecord {
  status: 'complete' | 'notCommitted' | 'unknown';
  receipt?: TransferReceipt;
  cancellable?: boolean;
}
export interface TransferCleanup extends NativeRecord {
  requestId: string;
  eligible: boolean;
  dryRun: boolean;
  removedFiles: number;
  directoryRemoved: boolean;
}
export interface TransferMaintenance extends NativeRecord {
  dryRun: boolean;
  scanned: number;
  eligible: string[];
  removedFiles: number;
  removedDirectories: number;
  nextCursor: string | null;
}
export interface Transfers {
  status(options: { requestId: string }, signal?: AbortSignal): Promise<Result<TransferStatus>>;
  advance(options: { requestId: string }, signal?: AbortSignal): Promise<Result<TransferStatus>>;
  reconcile(options: { requestId: string }, signal?: AbortSignal): Promise<Result<ReconcileResult>>;
  cancel(options: { requestId: string }, signal?: AbortSignal): Promise<Result<TransferStatus>>;
  close(options: { requestId: string }, signal?: AbortSignal): Promise<Result<TransferStatus>>;
  cleanup(options: { requestId: string; dryRun?: boolean }, signal?: AbortSignal): Promise<Result<TransferCleanup>>;
  maintenance(
    options: { pageSize: number; inactiveBeforeUtc: string; cursor?: string; dryRun?: boolean },
    signal?: AbortSignal
  ): Promise<Result<TransferMaintenance>>;
}
export interface SnapshotFacts extends NativeRecord {
  snapshotId: string;
  byteLength: number;
  contentSha256: string;
  revision?: string | null;
}
export interface Reader {
  facts: SnapshotFacts;
  read(offset: number, length: number, signal?: AbortSignal): Promise<Result<Uint8Array>>;
  asSource(): NamedByteSource;
  close(): Promise<Result<{ closed: boolean; [key: string]: unknown }>>;
}
export interface ReaderOptions {
  source: Location;
  snapshotId: string;
  requestedChunkBytes?: number;
  fileName?: string;
  expectedRevision?: string;
  signal?: AbortSignal;
}
export interface Readers {
  open(args: ReaderOptions): Promise<Result<Reader>>;
  reopen(
    args: ReaderOptions & { expected: Pick<SnapshotFacts, 'byteLength' | 'contentSha256' | 'revision'> }
  ): Promise<Result<Reader>>;
}
/** `complete` means every page was read; `incomplete` means a page still reported omitted native entries. */
export interface IterationCompletion {
  complete: boolean;
  selectionDigest: string;
  checkpoint: NativeRecord;
  errors: FerryError[];
  incomplete?: true;
  incompleteReason?: string | null;
  omittedEntries?: number | null;
}
export interface ResultIterator<T> extends AsyncIterableIterator<Result<T>> {
  completion: Promise<IterationCompletion>;
}
export interface AggregateOptions extends NativeArguments {
  plugin: string;
  prefixes: { prefixId: string; prefix: string }[];
  category?: string;
  relatedToSchemaName?: string;
  relatedToTable?: string;
  foreignSysRowID?: string;
  pageSize: number;
  cursor?: string;
}
export interface AggregateRow {
  prefixId: string;
  prefix: string;
  entryCount: DecimalText;
  totalBytes: DecimalText | null;
  nullPayloadCount: DecimalText;
  unknownLengthCount: DecimalText;
  complete: boolean;
}
export interface AggregateNewestFile {
  prefixId: string;
  location: { id: string };
  fileName: string;
  byteLength: number | null;
  revision: string;
  createdAt: string | null;
  modifiedAt: string | null;
  createdBy: string | null;
  modifiedBy: string | null;
}
export interface AggregatePage {
  aggregates: AggregateRow[];
  newestFiles: AggregateNewestFile[];
  complete: boolean;
  pageComplete: boolean;
  selectionDigest: string;
  nextCursor: string | null;
  consistency: string;
}
export interface IoOptions extends NativeArguments {
  requestId: string;
  source: Location;
  signal?: AbortSignal;
}
export interface CopyOptions extends IoOptions {
  destination: Location;
  requestedChunkBytes: number;
  onExists: 'fail' | 'replace' | 'overwrite';
}
/**
 * A remove's condition. `ifUnchanged` deletes only while the file still has the expected revision and/or the expected
 * length with SHA-256 (given together); a changed file is refused with CONFLICT. Each token needs the source's
 * `ioConditions` delete row for that `tokenKind` ('revision' or 'content') with `support: 'supported'`.
 */
export type RemoveCondition =
  | { mode: 'unguarded' }
  | { mode: 'ifUnchanged'; expectedRevision?: string; expectedByteLength?: number; expectedSha256?: string };
/** A move's source removal. `ifUnchanged` binds the removal to the host's own capture of the source. */
export interface SourceRemoval extends NativeRecord {
  mode: 'unguarded' | 'ifUnchanged';
}
export interface Files {
  stat(
    source: Location,
    signal?: AbortSignal
  ): Promise<Result<{ exists: boolean; file?: FileMetadata; dataSet?: DataSet }>>;
  list(options: ListOptions, signal?: AbortSignal): Promise<Result<FilePage>>;
  aggregate(options: AggregateOptions, signal?: AbortSignal): Promise<Result<AggregatePage>>;
  pages(options: ListOptions & { signal?: AbortSignal; checkpoint?: NativeRecord }): ResultIterator<FilePage>;
  entries(options: ListOptions & { signal?: AbortSignal; checkpoint?: NativeRecord }): ResultIterator<FileMetadata>;
  read(
    source: Location,
    offset: number,
    length: number,
    signal?: AbortSignal,
    options?: NativeArguments
  ): Promise<Result<{ result: NativeRecord; bytes: Uint8Array }>>;
  delete(source: Location, expectedRevision?: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  updateMetadata(
    source: Location,
    patch: NativeArguments,
    expectedRevision?: string,
    signal?: AbortSignal,
    options?: { operationId?: string }
  ): Promise<Result<NativeRecord>>;
  metadataStatus: (source: Location, operationId: string, signal?: AbortSignal) => Promise<Result<NativeRecord>>;
  reconcileMetadata: Files['metadataStatus'];
  closeMetadata: Files['metadataStatus'];
  copy(options: CopyOptions): Promise<Result<NativeRecord>>;
  move(options: CopyOptions & { sourceRemoval: SourceRemoval }): Promise<Result<NativeRecord>>;
  remove(options: IoOptions & { condition: RemoveCondition }): Promise<Result<NativeRecord>>;
  rename(options: IoOptions & { newName: string; namePolicy: string }): Promise<Result<NativeRecord>>;
  setMetadata(options: IoOptions & { patch: NativeArguments; condition: NativeRecord }): Promise<Result<NativeRecord>>;
  hash(
    options: ({ source: Location; snapshotId: string } | { reader: Reader }) & {
      requestedChunkBytes: number;
      signal?: AbortSignal;
    }
  ): Promise<Result<SnapshotFacts & { sha256: string }>>;
  compare(options: {
    left: { source: Location; snapshotId: string } | { reader: Reader };
    right: { source: Location; snapshotId: string } | { reader: Reader };
    requestedChunkBytes: number;
    signal?: AbortSignal;
  }): Promise<
    Result<{ equal: boolean; left: SnapshotFacts & { sha256: string }; right: SnapshotFacts & { sha256: string } }>
  >;
  verify(options: NativeArguments): Promise<Result<NativeRecord>>;
}
export interface Directories {
  create(options: NativeArguments): Promise<Result<NativeRecord>>;
  ensure(options: NativeArguments): Promise<Result<NativeRecord>>;
  remove(options: NativeArguments): Promise<Result<NativeRecord>>;
  rename(options: NativeArguments): Promise<Result<NativeRecord>>;
  move(options: NativeArguments): Promise<Result<NativeRecord>>;
  walk(options: {
    source: Location;
    pageSize: number;
    onError: 'stop' | 'continueIndependent';
    unknownLinks?: 'refuse' | 'walk';
    linkPolicy?: 'doNotFollow';
    kind?: 'both' | 'file' | 'directory';
    nameContains?: string;
    checkpoint?: NativeRecord;
    signal?: AbortSignal;
    [key: string]: unknown;
  }): WalkIterator;
}
export interface WalkCompletion {
  complete: boolean;
  membershipConsistency: 'liveObservation';
  outcomes: NativeRecord[];
  skippedLinks: number;
  remaining: number;
  checkpoint: NativeRecord;
}
export interface WalkIterator
  extends AsyncIterableIterator<Result<FileMetadata & { parent: Location; source: Location }>> {
  completion: Promise<WalkCompletion>;
}
export interface Archive extends NativeRecord {
  archiveId: string;
  sha256: string;
  byteLength: number;
  location: Location['location'];
  rootLocation: Location['location'];
}
export interface ArchiveOptions extends NativeArguments {
  plugin: string;
  requestId?: string;
  signal?: AbortSignal;
}
export interface ArchiveEntry {
  entryName: string;
  kind?: 'file' | 'directory';
  source?: Location & { byteLength?: number | string; sha256?: string };
}
export interface Archives {
  create(options: ArchiveOptions & { entries: ArchiveEntry[]; fileName?: string }): Promise<Result<Archive>>;
  open(options: ArchiveOptions & { source: Location }): Promise<Result<Archive>>;
  edit(options: ArchiveOptions): Promise<Result<Archive>>;
  save(options: ArchiveOptions): Promise<Result<NativeRecord>>;
  status(options: ArchiveOptions): Promise<Result<NativeRecord>>;
  reconcile(options: ArchiveOptions): Promise<Result<NativeRecord>>;
  cancel(options: ArchiveOptions): Promise<Result<NativeRecord>>;
  close(options: ArchiveOptions): Promise<Result<{ closed?: boolean; [key: string]: unknown }>>;
  ensureDirectory(options: ArchiveOptions): Promise<Result<Archive>>;
  renameEntry(options: ArchiveOptions): Promise<Result<Archive>>;
  moveEntry(options: ArchiveOptions): Promise<Result<Archive>>;
  removeEntry(options: ArchiveOptions): Promise<Result<Archive>>;
  downloadZip(options: ArchiveOptions & Partial<DownloadOptions>): Promise<Result<TransferReceipt>>;
}
export interface ProviderDescriptor extends NativeRecord {
  name: string;
  contractVersion: number;
  operations: string[];
  operationEffects?: { operation: string; effect: string }[];
  capabilities: NativeRecord;
}
export type FerryCall = ((
  operation: string,
  args?: NativeArguments,
  bytes?: Uint8Array,
  signal?: AbortSignal
) => Promise<{ result: Result<unknown>; bytes?: Uint8Array }>) & {
  operationEffect?(operation: string, args: NativeArguments): string;
};
export interface NativeInvocation {
  library: string;
  function: string;
  parameters: { iOperation: string; iRequest: DataSet; iBase64: string };
}
export interface NativeResponse extends NativeRecord {
  scalars?: Record<string, Scalar>;
  datasets?: Record<string, DataSet>;
  oSuccess?: boolean;
  oData?: DataSet;
}
export type NativeInvoker = (request: NativeInvocation, signal?: AbortSignal) => Promise<NativeResponse>;
export interface ChangeEdit {
  changeId: string;
  table: string;
  changeKind: 'add' | 'update' | 'delete';
  sysRowId?: string;
  sysRevId?: string;
  fields?: Record<string, Scalar | bigint>;
  [key: string]: unknown;
}
export interface NativeDefinition extends NativeRecord {
  sourceDigest: string;
  efxLibrary?: NativeRow[];
  efxFunction?: NativeRow[];
  efxFunctionSignature?: NativeRow[];
  bpMethod?: NativeRow[];
  bpDirective?: NativeRow[];
  bpArgument?: NativeRow[];
}
export interface EfxSelection {
  libraryId: string;
  functionId?: string;
}
export type BpmSource = 'BO' | 'DB' | 'DQ';
export interface BpmSelection {
  source: BpmSource;
  methodCode: string;
  directiveId?: string;
}
export type EfxSearchField = 'names' | 'descriptions' | 'signatures' | 'source' | 'usings' | 'workflow';
export type BpmSearchField = 'names' | 'descriptions' | 'groups' | 'code' | 'workflow';
export interface SearchHit extends NativeRecord {
  libraryId?: string;
  functionId?: string;
  source?: BpmSource;
  methodCode?: string;
  directiveId?: string;
  representation: string;
  field: string;
  offset: number;
  length: number;
  line: number;
  column: number;
  excerpt: string;
  coordinateUnits: string;
}
export interface Relationship extends NativeRecord {
  kind: string;
  from: EfxSelection | BpmSelection;
  to?: EfxSelection | null;
  method: string;
  offset?: number;
  line?: number;
  column?: number;
}
export interface ReportStatus extends NativeRecord {
  reportId: string;
  phase: 'scanning' | 'ready' | 'closing' | 'closed';
  scanComplete: boolean;
  complete: boolean;
  selectedCount: DecimalText;
  scannedCount: DecimalText;
  eventCount: DecimalText;
}
export interface ReportPage extends ReportStatus {
  hits: SearchHit[];
  edges: Relationship[];
  coverage: NativeRecord[];
  outcomes: NativeRecord[];
  pageComplete: boolean;
  nextCursor: string | null;
  accessChanged?: boolean;
}
export interface ManagedReport extends ReportStatus {
  pages(options?: {
    pageSize?: number;
    cursor?: string;
    signal?: AbortSignal;
  }): AsyncIterableIterator<Result<ReportPage>>;
  close(signal?: AbortSignal): Promise<Result<{ closed: boolean; cleanupPending: boolean }>>;
}
export interface NativeReportOptions<S> {
  reportId?: string;
  selectionMode: 'explicit' | 'all-readable';
  selection: S[];
  sourceScopes?: BpmSource[];
  pageSize: number;
  maxCharacters: number;
  maxResults: number;
  signal?: AbortSignal;
  onIntent?: (intent: NativeRecord) => void | Promise<void>;
  onProgress?: (progress: ReportStatus) => void | Promise<void>;
}
export interface NativeSearchOptions<S, F extends string> extends NativeReportOptions<S> {
  query: string;
  caseSensitive: boolean;
  fields: F[];
  /** Efx only: 'native' (default) narrows the scan with a Function catalog query; 'none' scans every selected library. */ prefilter?:
    | 'native'
    | 'none';
}
export interface NativeReports {
  status(reportId: string, signal?: AbortSignal): Promise<Result<ReportStatus>>;
  advance(
    args: { reportId: string; advanceId: string; maxCharacters: number; maxResults: number },
    signal?: AbortSignal
  ): Promise<Result<ReportStatus>>;
  page(
    args: { reportId: string; pageSize: number; cursor?: string },
    signal?: AbortSignal
  ): Promise<Result<ReportPage>>;
  close(reportId: string, signal?: AbortSignal): Promise<Result<{ closed: boolean; cleanupPending: boolean }>>;
  pages(args: {
    reportId: string;
    pageSize: number;
    cursor?: string;
    signal?: AbortSignal;
  }): AsyncIterableIterator<Result<ReportPage>>;
  /** Starts a report and advances it until the scan completes; searchNative and relationshipsNative call this. */ run(
    operation: 'search' | 'relationships',
    args: NativeReportOptions<EfxSelection | BpmSelection> & NativeArguments
  ): Promise<Result<ManagedReport>>;
}
export interface LibraryStamp {
  libraryId: string;
  revision: number;
  sysRevID: DecimalText;
  modifiedAt: string | null;
  changeStamp: string;
  stampVersion: string;
  stampCoverage: string;
  status: string;
}
export interface StampPage {
  stamps: LibraryStamp[];
  observationId: string;
  inventoryDigest: string;
  selectedCount: DecimalText;
  complete: boolean;
  pageComplete: boolean;
  nextCursor: string | null;
  consistency: string;
  accessScope: string;
}
export interface ContentOptions extends NativeArguments {
  selection: NativeArguments[];
  signal?: AbortSignal;
  onProgress?: (progress: NativeRecord) => void;
}
/** Efx content needs scope labels; chunkBytes is required when a selection item names a captureId. */
export interface EfxContentOptions extends ContentOptions {
  context: { caller: string; environment: string; company: string };
  chunkBytes?: number;
}
export interface BpmContentOptions extends ContentOptions {
  context?: NativeRecord;
  includeWorkflow?: boolean;
}
export interface ContentSearchOptions<F extends string> {
  query: string;
  caseSensitive: boolean;
  fields?: F[];
  signal?: AbortSignal;
  onResult?: (hit: SearchHit) => void;
  onProgress?: (progress: NativeRecord) => void;
}
export interface RelationshipOptions {
  signal?: AbortSignal;
  onResult?: (relationship: Relationship) => void;
  onProgress?: (progress: NativeRecord) => void;
}
export interface ContentReport extends NativeRecord {
  complete: boolean;
  items: NativeRecord[];
  outcomes: NativeRecord[];
  selection: NativeArguments[];
}
export interface SearchReport extends NativeRecord {
  matches: SearchHit[];
  outcomes: NativeRecord[];
  complete: boolean;
}
export interface RelationshipReport extends NativeRecord {
  relationships: Relationship[];
  outcomes: NativeRecord[];
  complete: boolean;
}
export interface Artifact extends NativeRecord {
  text: string;
  bytes: Uint8Array;
  byteLength?: number;
  sha256?: string;
}
export interface StageInputOptions {
  inputId: string;
  source: ByteSource;
  chunkBytes: number;
  signal?: AbortSignal;
}
export interface PackageItem {
  libraryId: string;
  captureId: string;
  status: 'captured' | 'failed' | 'notInvoked';
  nativeSourceView: string;
  options: NativeRecord;
}
export interface PackagePayload {
  path: string;
  libraryId: string;
  captureId: string;
  role: 'native' | 'derived';
  nativeFormat: 'efxj' | 'efxb';
  nativeMode: 0 | 1;
  provenance: string;
  byteLength: DecimalText;
  sha256: string;
}
export interface PackageManifest {
  schema: 'efx-package/1';
  profile: string;
  selectionDigest: string;
  complete: boolean;
  items: PackageItem[];
  payloads: PackagePayload[];
  dependencies: { from: string; to: string }[];
  requiredFeatures?: string[];
}
export interface ExportBundleOptions {
  selection: NativeArguments;
  selectionDigest?: string;
  exportOptions: NativeArguments;
  profile: string;
  views?: { libraryId: string; functionId?: string; representation: string }[];
  captureId?: string;
  captures?: { libraryId: string; captureId: string }[];
  requestId?: string;
  inputId?: string;
  archivePlugin?: string;
  fileName?: string;
  chunkBytes: number;
  allowPartial?: boolean;
  signal?: AbortSignal;
  onIntent?: (intent: NativeRecord) => void | Promise<void>;
  onProgress?: (progress: NativeRecord) => void | Promise<void>;
}
export interface ExportBundle extends NativeRecord {
  archive: Archive;
  source: Location;
  sha256: string;
  manifest: PackageManifest;
  complete: boolean;
  payloadsVerified: boolean;
  cleanupPending: boolean;
  cleanupErrors: NativeRecord[];
  close(signal?: AbortSignal): Promise<Result<NativeRecord>>;
}
export interface EfxCopyOptions {
  sourceLibraryId: string;
  targetLibraryId: string;
  description?: string | null;
  functions?: string[];
  rewriteSelfReferences?: 'none' | 'rewrite';
  companyMappings?: 'current' | 'same-as-source';
}
export interface BpmCopyOptions {
  source: BpmSource;
  methodCode?: string;
  directiveIds?: string[];
  directiveGroup?: string;
  targetSource?: BpmSource;
  targetMethodCode?: string;
  targetQueryId?: string;
  methodMappings?: { methodCode: string; targetMethodCode: string }[];
  targetGroup?: string;
  enable?: false;
  rewriteMethodReferences?: 'none' | 'rewrite';
}
export interface CopyPreview extends NativeRecord {
  schema: 'efx-copy/1' | 'bpm-copy/1';
  facts: NativeArguments;
  planDigest: string;
  canApply: boolean;
  sites: NativeRecord[];
  problems: NativeRecord[];
  rewriteCoverageComplete: boolean;
}
export interface CopyApplyOptions {
  preview: CopyPreview;
  operationId: string;
}
export interface Efx {
  copyPreview(args: EfxCopyOptions, signal?: AbortSignal): Promise<Result<CopyPreview>>;
  copyApply(args: CopyApplyOptions, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  readonly address: string;
  raw<T = NativeRecord>(
    operation: string,
    args?: NativeArguments,
    signal?: AbortSignal,
    bytes?: Uint8Array
  ): Promise<Result<T>>;
  readonly reports: NativeReports;
  stamps(
    args: { selectionMode: 'explicit' | 'all-readable'; libraryIds?: string[]; pageSize: number; cursor?: string },
    signal?: AbortSignal
  ): Promise<Result<StampPage>>;
  searchNative(args: NativeSearchOptions<EfxSelection, EfxSearchField>): Promise<Result<ManagedReport>>;
  relationshipsNative(args: NativeReportOptions<EfxSelection> & { mode?: 'lexical' }): Promise<Result<ManagedReport>>;
  exportBundle(args: ExportBundleOptions): Promise<Result<ExportBundle>>;
  describe(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  defaults(signal?: AbortSignal): Promise<Result<NativeDefinition>>;
  definition(libraryId: string, signal?: AbortSignal): Promise<Result<NativeDefinition>>;
  definitions(libraryIds: string[], signal?: AbortSignal): Promise<Result<NativeDefinition>>;
  libraries(options: NativeArguments, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  functions(options: NativeArguments, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  select: NativeMethod;
  selectAll(
    args: NativeArguments,
    signal?: AbortSignal
  ): Promise<Result<NativeRecord & { items: NativeRow[]; selectionDigest: string; complete: boolean }>>;
  capture: NativeMethod;
  export: NativeMethod;
  exportSelection: NativeMethod;
  closeCapture: IdMethod;
  closeOperation: IdMethod;
  stageInput(options: StageInputOptions): Promise<Result<NativeRecord>>;
  preview: NativeMethod;
  apply: NativeMethod;
  create: NativeMethod;
  validateCode: NativeMethod;
  completeCode: NativeMethod;
  validateWorkflow: NativeMethod;
  validateExpression: NativeMethod;
  completeExpression: NativeMethod;
  writeView: NativeMethod;
  status: IdMethod;
  reconcile: IdMethod;
  lifecycle(action: string, args: NativeArguments, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  inspectImport: NativeMethod;
  previewImport: NativeMethod;
  applyImportPlan: NativeMethod;
  import: NativeMethod;
  install: NativeMethod;
  content(args: EfxContentOptions): Promise<ContentReport>;
  search(
    args: ContentSearchOptions<EfxSearchField> & { content?: ContentReport; [key: string]: unknown }
  ): Promise<SearchReport>;
  relationships(args?: { content?: ContentReport; [key: string]: unknown }): Promise<RelationshipReport>;
  callTemplates(args: { content?: ContentReport; [key: string]: unknown }): Promise<NativeRecord>;
  referenceMarkdown(args: { content?: ContentReport; [key: string]: unknown }): Promise<Artifact>;
  wrap(args: NativeArguments): Promise<Result<NativeRecord>>;
  location(libraryId: string, representation: string, functionId?: string, captureId?: string): Location;
}
export interface Bpm {
  copyPreview(args: BpmCopyOptions, signal?: AbortSignal): Promise<Result<CopyPreview>>;
  copyApply(args: CopyApplyOptions, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  readonly address: string;
  raw: Efx['raw'];
  readonly reports: NativeReports;
  searchNative(args: NativeSearchOptions<BpmSelection, BpmSearchField>): Promise<Result<ManagedReport>>;
  relationshipsNative(args: NativeReportOptions<BpmSelection> & { mode?: 'lexical' }): Promise<Result<ManagedReport>>;
  describe(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  method(source: BpmSource, methodCode: string, signal?: AbortSignal): Promise<Result<NativeDefinition>>;
  methods: NativeMethod;
  methodsAll: NativeMethod;
  directives: NativeMethod;
  readObject: NativeMethod;
  context: NativeMethod;
  workflow(directiveId: string, signal?: AbortSignal): Promise<Result<NativeRecord & { workflow: unknown }>>;
  preview: NativeMethod;
  apply: NativeMethod;
  writeDirective: NativeMethod;
  createDirective: NativeMethod;
  deleteDirective: NativeMethod;
  setEnabled: NativeMethod;
  validateDirective: NativeMethod;
  validateCode: NativeMethod;
  completeCode: NativeMethod;
  validateExpression: NativeMethod;
  completeExpression: NativeMethod;
  authoring(name: string, args?: NativeArguments, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  capture: NativeMethod;
  export: NativeMethod;
  closeCapture: IdMethod;
  stageInput: Efx['stageInput'];
  inspectImport: NativeMethod;
  previewImport: NativeMethod;
  import: NativeMethod;
  registerMethods: NativeMethod;
  prepareTriggers: NativeMethod;
  regenerateUbaq: NativeMethod;
  updateGroup: NativeMethod;
  deleteGroup: NativeMethod;
  status: IdMethod;
  reconcile: IdMethod;
  closeOperation: IdMethod;
  content(args: BpmContentOptions): Promise<ContentReport>;
  search(
    args: ContentSearchOptions<BpmSearchField> & { content?: ContentReport; [key: string]: unknown }
  ): Promise<SearchReport>;
  relationships: Efx['relationships'];
  referenceMarkdown: Efx['referenceMarkdown'];
  location(
    source: BpmSource,
    methodCode: string,
    representation: string,
    directiveId?: string,
    captureId?: string
  ): Location;
  packageLocation(captureId: string): Location;
  directiveTypes: Record<BpmSource, Readonly<Record<string, number>>>;
  directiveTypeName(source: BpmSource, type: number): string | null;
  compiledLocation(source: BpmSource, methodCode: string): NativeRecord;
}
export interface EvidenceProvider {
  address: string;
  catalog(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  query: NativeMethod;
  detail: NativeMethod;
  nearby: NativeMethod;
  statistics: NativeMethod;
  capture(args: { captureId: string; selection: NativeArguments; signal?: AbortSignal }): Promise<Result<NativeRecord>>;
  status: IdMethod;
  close: IdMethod;
}
/** Canonical JSON evidence as an upload source: pass it to `ferry.upload` as `source`. */
export interface EvidenceArtifact extends NamedByteSource {
  sha256: string;
  representation: string;
}
/** Signals travel inside the options object; a second argument is ignored. */
export type EvidenceMethod = (args: NativeArguments & { signal?: AbortSignal }) => Promise<Result<NativeRecord>>;
export interface MaterializedEvidenceDataset extends NativeRecord {
  schema: 'ferry.evidence.materialized-dataset/1';
  tables: NativeRecord[];
}
export interface EvidenceCsv {
  text: string;
  projection: NativeRecord;
}
export interface Evidence {
  providers: Readonly<Record<string, string>>;
  provider(plugin: string): EvidenceProvider;
  logs: EvidenceProvider;
  windows: EvidenceProvider;
  posting: EvidenceProvider;
  bo: EvidenceProvider;
  db: EvidenceProvider;
  catalog(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  probe: EvidenceMethod;
  discover: EvidenceMethod;
  bundle: EvidenceMethod;
  artifact(options: { document: unknown; fileName?: string }): EvidenceArtifact;
  importHar(text: string, options?: NativeArguments): NativeRecord;
  importEventXml(xml: string, options?: NativeArguments): NativeRecord;
  normalizeTaskParameters(rows: NativeRow[]): NativeRecord[];
  dataset(model: NativeArguments): MaterializedEvidenceDataset;
  compare(left: NativeRecord, right: NativeRecord): NativeRecord;
  transform(document: NativeRecord, options: NativeArguments): NativeRecord;
  csv(rows: NativeRow[], options: { columns: string[]; spreadsheetSafe?: boolean }): EvidenceCsv;
  prepareBundle(args: NativeArguments): NativeRecord;
}
export interface Operations {
  [method: string]: (args: NativeArguments, signal?: AbortSignal) => Promise<Result<NativeRecord>>;
}
export interface BundleBeginOptions {
  requestId: string;
  selection: NativeRecord;
  exportOptions: NativeRecord;
  profile: string;
  fileName?: string;
  archivePlugin?: string;
  allowPartial?: boolean;
  selectionDigest?: string;
  views?: Array<{ libraryId: string; representation: string; functionId?: string }>;
}
export interface BundleState {
  requestId: string;
  phase: string;
  [key: string]: unknown;
}
export interface Bundles {
  begin(options: BundleBeginOptions, signal?: AbortSignal): Promise<Result<BundleState>>;
  advance(options: { requestId: string }, signal?: AbortSignal): Promise<Result<BundleState>>;
  status(options: { requestId: string }, signal?: AbortSignal): Promise<Result<BundleState>>;
  close(options: { requestId: string }, signal?: AbortSignal): Promise<Result<BundleState>>;
  run(
    options: BundleBeginOptions & { onStep?: (state: BundleState) => void },
    signal?: AbortSignal
  ): Promise<Result<BundleState & { calls: number }>>;
}
export interface Ferry {
  settings: { effective(options?: NativeArguments, signal?: AbortSignal): Promise<Result<NativeRecord>> };
  plugins: {
    list(
      options?: NativeArguments,
      signal?: AbortSignal
    ): Promise<Result<{ plugins: Record<string, ProviderDescriptor>; [key: string]: unknown }>>;
    refresh(options?: NativeArguments, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  };
  files: Files;
  directories: Directories;
  readers: Readers;
  archives: Archives;
  efx: Efx;
  bpm: Bpm;
  baq: Baq;
  reports: Reports;
  reportStore: ReportStore;
  table: Table;
  attachments: Attachments;
  systemMonitor: SystemMonitor;
  evidence: Evidence;
  transfers: Transfers;
  bundles: Bundles;
  io: Operations;
  batches: Operations;
  pluginCall<T = NativeRecord>(
    plugin: string,
    pluginOperation: string,
    args?: NativeArguments,
    signal?: AbortSignal,
    bytes?: Uint8Array
  ): Promise<Result<{ result: T; bytes?: Uint8Array }>>;
  upload(options: UploadOptions): Promise<Result<TransferReceipt>>;
  download(options: DownloadOptions): Promise<Result<TransferReceipt>>;
}
export type BaqRepresentation = 'definition.json' | 'query.baq';
export type BaqResultFormat = 'csv' | 'jsonl';
export interface BaqListOptions {
  pageSize: number;
  cursor?: string;
  prefix?: string;
  authorId?: string;
  isShared?: boolean;
  systemFlag?: boolean;
  updatable?: boolean;
  extQuery?: boolean;
}
export interface BaqCaptureReceipt extends NativeRecord {
  captureId: string;
  representation: 'export.baq' | 'export.zip' | 'results.csv' | 'results.jsonl';
  byteLength: number;
  sha256: string;
  consistency: string;
  sourceDigest?: string | null;
  rowCount?: number | null;
  reportedTotalRows?: number | null;
  executions?: number | null;
  totalsChanged?: boolean | null;
  updatable?: boolean | null;
  truncated?: boolean | null;
  stopReason?: 'complete' | 'maxRows' | 'maxPages' | 'cancelled' | null;
  columns: { name: string; type: string }[];
  outcomes: NativeRecord[];
  closed: boolean;
}
export interface BaqCancelReply extends NativeRecord {
  captureId: string;
  cancelRequested: boolean;
  phase: 'running' | 'complete' | 'closed' | 'incomplete' | 'not-admitted';
}
export interface BaqFieldDifference {
  field: string;
  left: unknown;
  right: unknown;
}
export interface BaqTableDifference {
  table: string;
  added: string[];
  removed: string[];
  changed: { key: string; fields: BaqFieldDifference[] }[];
}
export interface BaqComparison {
  same: boolean;
  tables: BaqTableDifference[];
}
export interface Baq {
  readonly address: string;
  raw<T = NativeRecord>(operation: string, args?: NativeRecord, signal?: AbortSignal): Promise<Result<T>>;
  compareDefinitions(
    left: NativeRecord,
    right: NativeRecord,
    options?: { ignoreGeneratedIds?: boolean }
  ): BaqComparison;
  describe(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  queries(
    args: BaqListOptions,
    signal?: AbortSignal
  ): Promise<
    Result<{
      items: NativeRecord[];
      morePages: boolean;
      selectionDigest: string;
      nextCursor: string | null;
      consistency: string;
    }>
  >;
  queriesAll(
    args: BaqListOptions,
    signal?: AbortSignal
  ): Promise<Result<{ items: NativeRecord[]; complete: true; consistency: string }>>;
  query(
    queryId: string,
    signal?: AbortSignal
  ): Promise<Result<NativeRecord & { sourceDigest: string; nativeSourceView: string }>>;
  exportQueries(
    args: { captureId: string; queryIds: string[] },
    signal?: AbortSignal
  ): Promise<Result<BaqCaptureReceipt>>;
  captureResults(
    args: {
      captureId: string;
      queryId: string;
      format?: BaqResultFormat;
      pageSize: number;
      parameters?: Record<string, string | number | boolean | null>;
      maxRows?: number;
      maxPages?: number;
    },
    signal?: AbortSignal
  ): Promise<Result<BaqCaptureReceipt>>;
  cancelCapture(captureId: string, signal?: AbortSignal): Promise<Result<BaqCancelReply>>;
  captureStatus(captureId: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  closeCapture(captureId: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  location(queryId: string, representation?: BaqRepresentation): Location;
  captureLocation(captureId: string): Location;
}
export interface ReportsListOptions {
  pageSize: number;
  cursor?: string;
  [filter: string]: unknown;
}
export interface ReportsStyleKey {
  reportId: string;
  styleNum: number;
}
export interface ReportsOperationReceipt extends NativeRecord {
  operationId: string;
  operation: string;
  phase: 'applied' | 'uncertain';
  verification: 'verified' | 'store-unconfirmed' | 'differs' | 'missing' | 'ambiguous' | 'not-observed' | null;
  nativeResult: string | null;
  error: string | null;
  note: string | null;
  observations: NativeRecord[];
  closed: boolean;
}
export interface ReportsCaptureReceipt extends NativeRecord {
  captureId: string;
  representation: 'package.zip';
  byteLength: number;
  sha256: string;
  consistency: string;
  exportedAt: string;
  items: NativeRecord[];
  closed: boolean;
}
export interface ReportsWrite {
  operationId: string;
}
export interface Reports {
  readonly address: string;
  raw<T = NativeRecord>(
    operation: string,
    args?: NativeRecord,
    signal?: AbortSignal,
    bytes?: Uint8Array
  ): Promise<Result<T>>;
  reportFolderHash(files: { name: string; bytes: Uint8Array }[]): string;
  describe(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  styles(
    args: ReportsListOptions & { reportIdPrefix?: string; rptTypeId?: string; customOnly?: boolean },
    signal?: AbortSignal
  ): Promise<
    Result<{
      styles: NativeRecord[];
      paths: NativeRecord[];
      total: number;
      nextCursor: string | null;
      selectionDigest: string;
      consistency: string;
    }>
  >;
  style(
    reportId: string,
    styleNum: number,
    signal?: AbortSignal
  ): Promise<Result<NativeRecord & { sourceDigest: string }>>;
  rdds(
    args: ReportsListOptions & { prefix?: string; customOnly?: boolean },
    signal?: AbortSignal
  ): Promise<Result<{ items: NativeRecord[]; morePages: boolean; nextCursor: string | null }>>;
  rdd(
    rptDefId: string,
    signal?: AbortSignal
  ): Promise<
    Result<{
      rptDefId: string;
      xml: string;
      byteLength: number;
      sha256: string;
      systemRdd: boolean;
      containsSystemRows: boolean;
      systemRowCount: number;
      tables: NativeRecord[];
    }>
  >;
  rdl(
    path: string,
    signal?: AbortSignal
  ): Promise<Result<{ path: string; byteLength: number; sha256: string; utf8Bom: boolean; custom: boolean }>>;
  layouts(
    args: ReportsStyleKey | { printProgram: string },
    signal?: AbortSignal
  ): Promise<Result<{ layouts: NativeRecord[]; folders: NativeRecord[]; complete: boolean }>>;
  history(printProgram: string, signal?: AbortSignal): Promise<Result<{ versions: NativeRecord[] }>>;
  historyVersion(
    storedPrintProgram: string,
    version: number,
    signal?: AbortSignal
  ): Promise<Result<NativeRecord & { layout: 'tree' | 'flat' | 'invalid-zip' }>>;
  structuredOutputs(
    args: ReportsListOptions & { prefix?: string },
    signal?: AbortSignal
  ): Promise<Result<{ items: NativeRecord[]; morePages: boolean; nextCursor: string | null }>>;
  structuredOutput(id: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  eis(
    args: ReportsListOptions & { namePrefix?: string },
    signal?: AbortSignal
  ): Promise<Result<{ items: NativeRecord[]; morePages: boolean; nextCursor: string | null }>>;
  /** Summary only; read the XML through eiLocation (it can exceed hundreds of megabytes). */
  ei(
    eftHeadUid: number,
    signal?: AbortSignal
  ): Promise<
    Result<{
      eftHeadUid: number;
      name: string | null;
      tables: { table: string; rows: number; binaryBytes: number }[];
      format: string;
      content: string;
    }>
  >;
  exportPackage(
    args: {
      captureId: string;
      styles?: ReportsStyleKey[];
      rdds?: string[];
      paths?: string[];
      structuredOutputs?: string[];
      eis?: number[];
      includeLayouts?: boolean;
      includeRdd?: boolean;
      includeImages?: boolean;
    },
    signal?: AbortSignal
  ): Promise<Result<ReportsCaptureReceipt>>;
  captureStatus(captureId: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  closeCapture(captureId: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  stageInput(args: {
    inputId: string;
    source: {
      byteLength: number;
      sha256?: string;
      read(offset: number, length: number, signal?: AbortSignal): Promise<Uint8Array>;
    };
    chunkBytes: number;
    signal?: AbortSignal;
  }): Promise<Result<NativeRecord>>;
  publishLayouts(
    args: ReportsWrite & { inputId: string; printProgram: string; path?: string },
    signal?: AbortSignal
  ): Promise<Result<ReportsOperationReceipt>>;
  restoreHistory(
    args: ReportsWrite & { printProgram: string; storedPrintProgram: string; version: number },
    signal?: AbortSignal
  ): Promise<Result<ReportsOperationReceipt>>;
  importRdd(
    args: ReportsWrite & { inputId: string; targetRptDefId?: string },
    signal?: AbortSignal
  ): Promise<Result<ReportsOperationReceipt>>;
  importStyle(
    args: ReportsWrite & { inputId: string; allCompanies: boolean; targetStyleNum?: number; imagesInputId?: string },
    signal?: AbortSignal
  ): Promise<Result<ReportsOperationReceipt>>;
  copyStyle(
    args: ReportsWrite & ReportsStyleKey & { folder: string; overwrite?: boolean },
    signal?: AbortSignal
  ): Promise<
    Result<ReportsOperationReceipt | { refused: true; code: 'STYLE_COPY_CONFLICT'; conflicts: NativeRecord[] }>
  >;
  importStructuredOutput(
    args: ReportsWrite & { inputId: string },
    signal?: AbortSignal
  ): Promise<Result<ReportsOperationReceipt>>;
  importEi(
    args: ReportsWrite & { inputId: string; formatVersion: string },
    signal?: AbortSignal
  ): Promise<Result<ReportsOperationReceipt>>;
  operationStatus(operationId: string, signal?: AbortSignal): Promise<Result<ReportsOperationReceipt>>;
  reconcile(operationId: string, signal?: AbortSignal): Promise<Result<ReportsOperationReceipt>>;
  closeOperation(operationId: string, signal?: AbortSignal): Promise<Result<ReportsOperationReceipt>>;
  layoutLocation(path: string): Location;
  rddLocation(rptDefId: string): Location;
  styleLocation(reportId: string, styleNum: number): Location;
  historyLocation(storedPrintProgram: string, version: number): Location;
  eiLocation(eftHeadUid: number): Location;
  captureLocation(captureId: string): Location;
}
/** One current custom report store row; the bundle bytes are read through Reports history. */
export interface ReportStoreRow extends NativeRecord {
  printProgram: string;
  storedPrintProgram: string;
  contentHash: string | null;
  hashFormat: 'hex-sha256' | 'base64-sha256' | 'other' | 'none';
  contentLength: number;
  createdBy: string | null;
  createdOn: string | null;
  modifiedBy: string | null;
  modifiedOn: string | null;
}
/** A display path, or the exact stored path when a tenant has rows under several report roots. */
export type ReportStoreKey = { printProgram: string } | { storedPrintProgram: string };
export interface ReportStore {
  readonly address: string;
  raw<T = NativeRecord>(operation: string, args?: NativeRecord, signal?: AbortSignal): Promise<Result<T>>;
  describe(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  list(
    args?: { pageSize?: number; prefix?: string; cursor?: string },
    signal?: AbortSignal
  ): Promise<Result<{ items: ReportStoreRow[]; nextCursor: string | null; tenant: string; consistency: string }>>;
  get(key: ReportStoreKey, signal?: AbortSignal): Promise<Result<ReportStoreRow>>;
  driftCheck(
    args: ReportStoreKey & { reportHash: string },
    signal?: AbortSignal
  ): Promise<
    Result<{
      printProgram: string;
      storedPrintProgram: string;
      storedContentHash: string;
      hashFormat: string;
      reportHash: string;
      inSync: boolean;
      meaning: string;
    }>
  >;
  drift(
    args: { reports: Reports; printProgram: string; storedPrintProgram?: string; folder?: string },
    signal?: AbortSignal
  ): Promise<
    Result<{
      printProgram: string;
      storedPrintProgram: string;
      storedContentHash: string;
      hashFormat: string;
      reportHash: string;
      inSync: boolean;
      meaning: string;
    }>
  >;
}
export type TableOperator =
  | 'eq'
  | 'ne'
  | 'lt'
  | 'le'
  | 'gt'
  | 'ge'
  | 'between'
  | 'startsWith'
  | 'contains'
  | 'endsWith'
  | 'like'
  | 'in'
  | 'notIn'
  | 'isNull'
  | 'notNull';
export type TableValue = string | number | bigint | boolean;
/** One where condition; conditions are ANDed. in/notIn/between take values; isNull/notNull take none. */
export type TableWhere =
  | {
      field: string;
      op: 'eq' | 'ne' | 'lt' | 'le' | 'gt' | 'ge' | 'startsWith' | 'contains' | 'endsWith' | 'like';
      value: TableValue;
    }
  | { field: string; op: 'in' | 'notIn' | 'between'; values: TableValue[] }
  | { field: string; op: 'isNull' | 'notNull' };
export interface TableSelection {
  table: string;
  fields?: string[];
  where?: TableWhere[];
  orderBy?: (string | { field: string; direction?: 'asc' | 'desc' })[];
}
/** decimal-string and int64-string cells are exact strings; base64 cells are binary; iso-string cells are date-time text without a zone. */
export interface TableColumn {
  name: string;
  ordinal: number;
  dataType: string;
  nativeType: string;
  encoding: 'native' | 'decimal-string' | 'int64-string' | 'base64' | 'guid-string' | 'iso-string';
}
export interface TableOrder {
  field: string;
  direction: 'asc' | 'desc';
  source: string;
}
export type TableRow = Record<string, string | number | boolean | null>;
export interface TablePage {
  table: string;
  page: number;
  pageSize: number;
  rowCount: number;
  totalRows: number | null;
  executionMs: number | null;
  selectionDigest: string;
  nextCursor: string | null;
  orderKey: string | null;
  consistency: string;
  columns: TableColumn[];
  order: TableOrder[];
  rows: TableRow[];
  dataSet?: NativeRecord;
}
export interface TableCaptureReceipt extends NativeRecord {
  captureId: string;
  representation: 'results.csv' | 'results.jsonl';
  table: string;
  format: 'csv' | 'jsonl';
  pageSize: number;
  byteLength: number;
  sha256: string;
  consistency: string;
  rowCount: number;
  executions: number;
  orderKey: string | null;
  elapsedMs: number | null;
  capturedAt: string | null;
  fields: string[];
  where: NativeRecord[];
  order: TableOrder[];
  columns: TableColumn[];
  closed: boolean;
}
export interface TableDescription extends NativeRecord {
  table: string;
  tableId: string;
  schema: string;
  description: string | null;
  tableType: string;
  restrictedByPlant: boolean | null;
  restrictedByTer: boolean | null;
  orderKeyIndex: string | null;
  orderKeySource: string | null;
  dictionaryNote: string | null;
  /** designer: BAQ designer field list. execution: inferred from one no-field query (table registered after the app server started). */
  fieldSource: 'designer' | 'execution';
  fields: (NativeRecord & {
    name: string;
    dataType: string;
    family: string;
    source: 'designer' | 'execution';
    filterable: boolean;
    sortable: boolean;
    selectedByDefault: boolean;
  })[];
  keyFields: { field: string; ordinal: number }[];
  indexes: { index: string; primaryKey: boolean; unique: boolean; clustered: boolean }[];
  indexFields: { index: string; ordinal: number; field: string }[];
  codes: { field: string; code: string; description: string }[];
}
export interface Table {
  readonly address: string;
  raw<T = NativeRecord>(operation: string, args?: NativeRecord, signal?: AbortSignal): Promise<Result<T>>;
  encodeWhere(where?: TableWhere[]): { field: string; op: TableOperator; value?: string; set?: string }[];
  restoreRows(value: NativeRecord): TableRow[];
  describe(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  tables(
    args?: { pageSize?: number; cursor?: string; prefix?: string; schema?: string },
    signal?: AbortSignal
  ): Promise<
    Result<{
      tables: { table: string; tableId: string; schema: string; description: string; tableType: string }[];
      totalTables: number;
      selectionDigest: string;
      nextCursor: string | null;
      consistency: string;
    }>
  >;
  tablesAll(
    args?: { pageSize?: number; prefix?: string; schema?: string },
    signal?: AbortSignal
  ): Promise<Result<{ tables: NativeRecord[]; complete: true }>>;
  table(table: string, signal?: AbortSignal): Promise<Result<TableDescription>>;
  query(
    args: TableSelection & { pageSize: number; cursor?: string; withTotal?: boolean },
    signal?: AbortSignal
  ): Promise<Result<TablePage>>;
  pages(
    args: TableSelection & { pageSize: number; cursor?: string; withTotal?: boolean },
    signal?: AbortSignal
  ): AsyncGenerator<Result<TablePage>>;
  capture(
    args: TableSelection & { captureId: string; format?: 'csv' | 'jsonl'; pageSize: number },
    signal?: AbortSignal
  ): Promise<Result<TableCaptureReceipt>>;
  captureStatus(captureId: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  closeCapture(captureId: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  captureLocation(captureId: string): Location;
}
export type AttachmentStorage =
  | 'sharePoint'
  | 'fileSystem'
  | 'attachmentLink'
  | 'collaborationLink'
  | 'ecm'
  | 'dropbox'
  | 'googleDrive'
  | 'companyDefault'
  | 'undefinedDocType'
  | 'noReference'
  | 'unknown';
export type AttachmentFileStatus =
  | 'exists'
  | 'missingAtSource'
  | 'linkOnly'
  | 'notFound'
  | 'storageNotConfigured'
  | 'accessDenied'
  | 'error';
export interface AttachmentRecord {
  relatedToSchemaName?: string;
  relatedToFile: string;
  foreignSysRowId?: string;
  key1?: string;
  key2?: string;
  key3?: string;
  key4?: string;
  key5?: string;
  key6?: string;
}
export interface AttachmentListOptions extends Partial<AttachmentRecord> {
  pageSize: number;
  cursor?: string;
  xFileRefNum?: number;
}
export interface AttachmentItem extends NativeRecord {
  relatedToSchemaName: string;
  relatedToFile: string;
  foreignSysRowId: string;
  key1: string;
  key2: string;
  key3: string;
  key4: string;
  key5: string;
  key6: string;
  attachNum: number;
  xFileRefNum: number;
  docTypeId: string;
  fileName: string;
  description: string;
  locator: string;
  reference: 'present' | 'missing';
  attachmentRevision: string;
  storageType: number | null;
  storage: AttachmentStorage;
  linkOnly: boolean;
}
/** One row of `attachments.records`: a record's full keys and its attachment count. It can be passed to `recordLocation`. */
export interface AttachmentRecordSummary extends AttachmentRecord {
  relatedToSchemaName: string;
  relatedToFile: string;
  key1: string;
  key2: string;
  key3: string;
  key4: string;
  key5: string;
  key6: string;
  foreignSysRowId: string;
  attachments: number;
}
export interface AttachmentCaptureReceipt extends NativeRecord {
  captureId: string;
  representation: 'file' | 'files.zip';
  fileName: string | null;
  contentType: string | null;
  byteLength: number;
  sha256: string;
  consistency: string;
  outcomes: NativeRecord[];
  closed: boolean;
}
export interface Attachments {
  readonly address: string;
  raw<T = NativeRecord>(operation: string, args?: NativeRecord, signal?: AbortSignal): Promise<Result<T>>;
  describe(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  docTypes(
    signal?: AbortSignal
  ): Promise<Result<{ items: NativeRecord[]; nativeSourceView: string; excludedFields: string }>>;
  list(
    args: AttachmentListOptions,
    signal?: AbortSignal
  ): Promise<
    Result<{
      items: AttachmentItem[];
      morePages: boolean;
      selectionDigest: string;
      nextCursor: string | null;
      consistency: string;
    }>
  >;
  listAll(
    args: AttachmentListOptions,
    signal?: AbortSignal
  ): Promise<Result<{ items: AttachmentItem[]; complete: true; consistency: string }>>;
  tables(
    signal?: AbortSignal
  ): Promise<
    Result<{
      tables: { relatedToFile: string; relatedToSchemaName: string }[];
      nativeCalls: number;
      nativeSourceView: string;
      consistency: string;
    }>
  >;
  records(
    args: { relatedToFile: string; relatedToSchemaName?: string; pageSize: number; cursor?: string },
    signal?: AbortSignal
  ): Promise<
    Result<{
      records: AttachmentRecordSummary[];
      nextCursor: string | null;
      nativeReads: number;
      ordering: string;
      consistency: string;
    }>
  >;
  check(
    xFileRefNums: number[],
    signal?: AbortSignal
  ): Promise<
    Result<{
      outcomes: (NativeRecord & {
        xFileRefNum: number;
        status: AttachmentFileStatus;
        nativeExists?: boolean | null;
        confirmedBy?: 'FileExistsOnDocumentStorage' | 'DownloadFileFromDocumentStorage' | null;
        byteLength?: number | null;
      })[];
      nativeSourceView: string;
      consistency: string;
    }>
  >;
  capture(
    args: { captureId: string; xFileRefNums: number[] },
    signal?: AbortSignal
  ): Promise<Result<AttachmentCaptureReceipt>>;
  captureStatus(captureId: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  closeCapture(captureId: string, signal?: AbortSignal): Promise<Result<NativeRecord>>;
  location(xFileRefNum: number): Location;
  captureLocation(captureId: string): Location;
  recordLocation(record: AttachmentRecord): Location;
}
export type SystemMonitorTaskState = 'active' | 'history' | 'all';
export type SystemMonitorOutcome =
  | 'running'
  | 'pending'
  | 'completed'
  | 'completedWithErrors'
  | 'failed'
  | 'cancelled'
  | 'unknown';
/** Int64 identities and revisions are decimal text; timestamps are recorded calendar text without a zone. */
export interface SystemMonitorTask {
  sysTaskNum: string;
  submitUser: string;
  description: string;
  taskType: string;
  status: string;
  outcome: SystemMonitorOutcome;
  history: boolean;
  progressPercent: number;
  activity: string | null;
  startedOn: string | null;
  endedOn: string | null;
  lastActivityOn: string | null;
  recordedDurationMs: number | null;
  note: string | null;
  runProcedure: string;
  initiatorSource: string;
  agentId: string;
  agentSchedNum: string;
  agentTaskNum: number;
  processId: string | null;
  hostServerId: string | null;
  isSystemTask: boolean;
  errorMessage: string | null;
  revision: string;
  sysRowId: string;
}
export interface SystemMonitorFailure {
  source: 'errorMessage' | 'taskLog';
  message: string;
  entryNum: number | null;
}
export interface SystemMonitorLogEntry {
  entryNum: number;
  enteredOn: string | null;
  isError: boolean;
  messageType: string;
  message: string;
  revision: string;
}
export interface SystemMonitorSchedule {
  agentId: string;
  agentSchedNum: string;
  agentTaskNum: number;
  submitUser: string;
  description: string;
  taskType: string;
  runProcedure: string;
  scheduleDescription: string;
  nextRunOn: string | null;
  submittedOn: string | null;
  parameterProgram: string | null;
  note: string | null;
  processId: string | null;
  isSystemTask: boolean;
  revision: string;
  sysRowId: string;
}
/** Omit for the caller's own rows. Another userId or allUsers needs a security manager. */
export type SystemMonitorScope = { userId?: string; allUsers?: false } | { userId?: undefined; allUsers: true };
export type SystemMonitorTaskOptions = {
  state: SystemMonitorTaskState;
  pageSize: number;
  cursor?: string;
  from?: string;
  to?: string;
  status?: string;
  taskType?: string;
} & SystemMonitorScope;
export type Int64Input = string | number | bigint;
export type SystemMonitorReportFormat = 'PDF' | 'Excel' | 'Word' | 'CSV' | 'XML';
export interface SystemMonitorReportOption {
  seq: number;
  label: string;
  table: string;
  field: string;
  compareOp: string;
  dataType: string;
  format: string;
  defaultValue: string | null;
  value: string | null;
  displayOrder: number;
  visible: boolean;
}
export interface SystemMonitorSubmission {
  submissionId: string;
  reportId: string;
  action?: 'generate' | 'print';
  format?: SystemMonitorReportFormat;
  styleNum?: number;
  title?: string;
  archiveCode?: number;
  /** Option values by seq from reportParameters; values travel as text. */
  options?: Record<number, string | number | boolean | Date | null>;
  printer?: { printerId: string; copies?: number };
}
/** state: visible (the task exists), queued (accepted; the agent has not created it yet) or uncertain (the reply was lost). */
export interface SystemMonitorSubmissionReceipt {
  submissionId: string;
  replayed: boolean;
  note: string;
  phase: 'submitting' | 'submitted';
  state: 'visible' | 'queued' | 'uncertain';
  facts: NativeRecord | null;
  task: SystemMonitorTask | null;
  meaning: string;
}
export interface SystemMonitor {
  readonly address: string;
  readonly states: readonly SystemMonitorTaskState[];
  readonly formats: readonly SystemMonitorReportFormat[];
  raw<T = NativeRecord>(operation: string, args?: NativeRecord, signal?: AbortSignal): Promise<Result<T>>;
  describe(signal?: AbortSignal): Promise<Result<NativeRecord>>;
  changes(
    args?: { taskRevision?: Int64Input | null; reportRevision?: Int64Input | null } & SystemMonitorScope,
    signal?: AbortSignal
  ): Promise<
    Result<{
      taskRevision: string;
      reportRevision: string;
      tasksChanged: boolean;
      reportsChanged: boolean;
      scope: string;
      detects: string;
    }>
  >;
  tasks(
    args: SystemMonitorTaskOptions,
    signal?: AbortSignal
  ): Promise<
    Result<{
      tasks: SystemMonitorTask[];
      morePages: boolean;
      nextCursor: string | null;
      selectionDigest: string;
      scope: string;
      consistency: string;
    }>
  >;
  tasksAll(
    args: SystemMonitorTaskOptions,
    signal?: AbortSignal
  ): Promise<Result<{ tasks: SystemMonitorTask[]; complete: true; consistency: string }>>;
  task(
    sysTaskNum: Int64Input,
    signal?: AbortSignal
  ): Promise<Result<{ task: SystemMonitorTask; failure: SystemMonitorFailure | null }>>;
  log(
    args: { sysTaskNum: Int64Input; pageSize: number; afterEntry?: number; errorsOnly?: boolean },
    signal?: AbortSignal
  ): Promise<
    Result<{
      sysTaskNum: string;
      entries: SystemMonitorLogEntry[];
      morePages: boolean;
      nextAfterEntry: number | null;
      consistency: string;
    }>
  >;
  logAll(
    args: { sysTaskNum: Int64Input; pageSize: number; afterEntry?: number; errorsOnly?: boolean },
    signal?: AbortSignal
  ): Promise<Result<{ entries: SystemMonitorLogEntry[]; complete: true; consistency: string }>>;
  cancel(
    args: { sysTaskNum: Int64Input; expectedRevision: string },
    signal?: AbortSignal
  ): Promise<Result<{ requested: true; task: SystemMonitorTask; meaning: string }>>;
  schedules(
    scope?: SystemMonitorScope,
    signal?: AbortSignal
  ): Promise<Result<{ schedules: SystemMonitorSchedule[]; scope: string; nextRunBasis: string }>>;
  removeSchedule(
    args: {
      agentId: string;
      agentSchedNum: Int64Input;
      agentTaskNum: number;
      expectedRevision: string;
      userId?: string;
    },
    signal?: AbortSignal
  ): Promise<Result<{ removed: true; agentId: string; agentSchedNum: string; agentTaskNum: number; userId: string }>>;
  reportParameters(
    reportId: string,
    signal?: AbortSignal
  ): Promise<
    Result<{
      report: NativeRecord & { reportId: string; queryId: string; crystal: boolean };
      options: SystemMonitorReportOption[];
      styles: {
        styleNum: number;
        description: string;
        reportTypeId: string;
        outputLocation: string | null;
        requireSubmissionId: boolean;
      }[];
      defaults: NativeRecord;
      actions: string[];
      formats: string[];
    }>
  >;
  submitReport(args: SystemMonitorSubmission, signal?: AbortSignal): Promise<Result<SystemMonitorSubmissionReceipt>>;
  submissionStatus(submissionId: string, signal?: AbortSignal): Promise<Result<SystemMonitorSubmissionReceipt>>;
  closeSubmission(submissionId: string, signal?: AbortSignal): Promise<Result<{ submissionId: string; closed: true }>>;
  printers(
    args: { pageSize: number; cursor?: string },
    signal?: AbortSignal
  ): Promise<
    Result<{
      printers: {
        printerId: string;
        description: string;
        networkPath: string;
        landscape: boolean;
        paperSize: string;
      }[];
      nextCursor: string | null;
      selectionDigest: string;
      basis: string;
    }>
  >;
  location(reportId: string): Location;
  outputsLocation(sysTaskNum?: Int64Input, scope?: SystemMonitorScope): Location;
}

export function createFerry(options: { call: FerryCall }): Ferry;
export function validateFerryClientTypes(pair: {
  runtimeDescriptor: BrowserClientDescriptor;
  typesDescriptor: BrowserTypesDescriptor;
  declarations: string;
}): { declarations: string; descriptor: BrowserTypesDescriptor };

export function createEpicorCall(options: { invoke: NativeInvoker; library?: string; functionId?: string }): FerryCall;

export function createBlobSource(blob: Blob, options?: { fileName?: string; sha256?: string }): NamedByteSource;
