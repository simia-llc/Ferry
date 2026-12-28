# Ferry usage and API

This page gives short recipes for the common SDK calls. Start with the [handbook](HANDBOOK.md) for the plain-English concepts. The [complete SDK reference](SDK-REFERENCE.md) lists every public method and option. The [error codes](ERROR-CODES.md) page gives the next step for each error. [Executable Node recipes](../examples/transfer-recipes.mjs) demonstrate paging and file transfers with preserved request IDs and errors.

## Connect an authenticated caller

```js
import { createFerry } from '@simia-llc/ferry';
import { createEpicorCall } from '@simia-llc/ferry/epicor';

// invoke({ library, function, parameters }, signal) returns Function outputs
// directly or under `scalars` or `parameters`.
const ferry = createFerry({ call: createEpicorCall({ invoke }) });
```

The application supplies `invoke` through its authenticated Epicor Kinetic Function route. Ferry calls `Ferry/Dispatch` with `iOperation` (String), `iRequest` (DataSet), and `iBase64` (String). The adapter handles native DataSets, typed status fields, and the Base64 byte channel. No Function output contains JSON serialized into a string. See the [SDK reference](SDK-REFERENCE.md#construction-and-results) for tables and parameters. A custom `call(operation, arguments, bytes, signal)` can instead return `{ result: { ok, value | error }, bytes?: Uint8Array }`.

Every SDK method returns `{ ok: true, value }` or `{ ok: false, error }`. Errors have a stable `code`, readable `message`, `retryable`, `uncertain`, `status`, and `context` when available. `context.epicorMessage` preserves relevant Epicor text. Upload and download failures also include `requestId`. Function denials become `ACCESS_DENIED` results. The [error codes](ERROR-CODES.md) page lists every code.

## Discover storage plugins

```js
const settings = await ferry.settings.effective();
const discovered = await ferry.plugins.list();
if (!discovered.ok) return showError(discovered.error);

const plugin = 'FerryStorage/FerryPlugin_FileStore';
const descriptor = discovered.value.plugins[plugin];
if (!descriptor) return showError({ message: 'FileStore is unavailable' });
```

`plugins.list()` queries the current company's enabled, public `FerryPlugin_*` Functions, including unpublished libraries. It runs that query through an in-memory Epicor BAQ. It then invokes each candidate's `describe` under the current user. It does not require a saved catalog BAQ or Function Designer access. `plugins.refresh()` performs the same fresh discovery for compatibility. Ferry keeps no server-side discovery cache. Descriptors report implemented operations, location fields, extended metadata fields, and capabilities. Check the descriptor before presenting an optional feature.

## List, inspect, and read

```js
const page = await ferry.files.list({ plugin, pageSize: 25, nameContains: 'report', kind: 'file' });
if (!page.ok) return showError(page.error);
for (const file of page.value.files) renderFile(file);

const selected = page.value.files[0];
const details = await ferry.files.stat({ plugin, location: selected.location });
const range = await ferry.files.read({ plugin, location: selected.location }, 0, 4096);
if (range.ok) consumeBytes(range.value.bytes);
```

`list` returns `{ files, nextCursor, dataSet }`. `dataSet.Files` retains the native file and folder records for dataset consumers. Pass `nextCursor` to another `files.list` call for the next page. Omit it on the first page. `stat` returns `{ exists, file }`. A common `file` contains `location`, `kind`, `fileName`, `contentType`, `byteLength`, `revision`, `createdAt`, `modifiedAt`, `createdBy`, `modifiedBy`, and `provider`. Unknown facts are `null`. `provider` contains plugin-owned metadata. `descriptor.metadataFields` describes display, edit, and filter capabilities. `read` returns `{ result, bytes }` and verifies the range SHA-256. Its length must be positive.

Folder plugins advertise `capabilities.recursiveListing: true`. Pass `{ recursive: true }` to `files.list` to include descendants. An omitted or `false` value lists immediate children. Results include both files and directories, including empty directories. Continue with `nextCursor` and the same plugin, folder, path, and all filter values. A cursor is an offset into a fresh name-ordered walk. Changes during paging can shift entries. Ferry passes the common option through without interpreting the plugin's folder or path. FileStore is flat and advertises `recursiveListing: false`.

```js
const tree = await ferry.files.list({
  plugin: 'FerrySandbox/FerryPlugin_SandboxFolder',
  folder: 'CompanyData', path: 'reports', recursive: true, pageSize: 25
});
```

For FileStore, independent reads by exact `location.id` reuse a revision-checked UserData copy. The default idle lifetime is five minutes. Pass `{ cacheMinutes: 0 }` as the fifth argument to `files.read` to bypass the cache, or another nonnegative number of minutes to choose a different idle lifetime. A later FileStore request removes expired cached bytes. Managed `download` snapshots are separate and are closed explicitly.

FileStore accepts `fileNamePrefix`, `category`, `relatedToSchemaName`, `relatedToTable`, and `foreignSysRowID` list filters. `pageSize` is a positive caller-selected row count. Its cursor is an offset into ID-ordered results, so refresh after inserts or deletes. Stable file actions use the exact `location.id`.

## Upload and resume

```js
import { createBlobSource } from '@simia-llc/ferry/blob-source';

const requestId = crypto.randomUUID(); // Keep until the outcome is settled.
const uploaded = await ferry.upload({
  requestId,
  source: createBlobSource(file),
  destination: { plugin, location: { fileName: file.name } },
  onExists: 'fail',
  requestedChunkBytes: 256 * 1024,
  onProgress: progress => renderProgress(progress)
});
if (!uploaded.ok) {
  showError(uploaded.error);
  savePendingRequestId(uploaded.error.requestId);
} else {
  useLocation(uploaded.value.destination.location);
}
```

A source has `{ fileName, byteLength, read(offset, length, signal), sha256? }`. `read` returns the exact requested `Uint8Array` range. If `sha256` is omitted, Ferry computes it with bounded reads. `requestedChunkBytes` must be positive. The host reports its admitted size. Progress reports phase, total bytes, accepted bytes, verified bytes, and published bytes as they become known.

Resume an interrupted upload by calling `upload` again with the same `requestId`, `fileName`, byte length, source bytes, destination, and `onExists` policy. Any changed fact returns `CONFLICT`. Use the same `requestedChunkBytes` or a larger value, because the host keeps the chunk size it admitted first. Ferry reuses acknowledged bytes. A browser `File` does not survive a reload, so store these facts and ask the user to select the same file again. For replacement, obtain `files.stat` first, then use `destination.location = { id, fileName, expectedRevision: file.revision }` and `onExists: 'replace'`. A changed revision returns `CONFLICT`. Fetch current metadata before deciding what to do.

That replacement example is **FileStore-specific**. Sandbox and CustomizationStore accept explicit unconditional overwrite. ZIP SaveAs and ReplaceOriginal honor the destination policy. Do not infer replacement support from the common upload method.

The receipt contains the canonical `destination.location`, `byteLength`, `stagedSha256`, and `destinationVerified`. If closing the finished transfer fails, it also contains `cleanupPending` and `cleanupError`.

## Download

```js
import { createFerryFileSink } from '@simia-llc/ferry/node-files';

const downloaded = await ferry.download({
  source: { plugin, location: selected.location },
  sink: createFerryFileSink(outputPath),
  requestedChunkBytes: 256 * 1024,
  onProgress: progress => renderProgress(progress)
});
if (!downloaded.ok) showError(downloaded.error);
```

A custom sink implements `prepare({ requestId, source, file }, signal)`, `write(offset, bytes, signal)`, and `finish({ requestId, source, file, byteLength, sha256 }, signal)`. `prepare` returns `{ acceptedBytes }`. A nonzero resume requires `read(offset, length, signal)` to recheck retained bytes. Optional `close()` releases resources after failure. `finish` verifies published bytes and returns `{ byteLength, sha256 }`. The Node sink uses a partial file and checkpoint, verifies the final hash, and refuses to replace an existing destination. `openFerryFileSource(path)` is the Node upload source helper. Call `close()` after use.

The SDK verifies every returned range and final content hash. FileStore creates a stable read snapshot and removes it after download. Snapshot creation loads the stored object once. Later ranges use the snapshot.

For Node resume, keep an explicit download `requestId` with the partial file/checkpoint. For browser downloads, supply a sink appropriate to the application. The core does not provide a universal browser save dialog or a memory-free Blob sink.

The [server reference provider](SERVER-REFERENCES.md) also uses this managed lifecycle. Select `FerryServerReferences/FerryPlugin_ServerReferences` with `{ assemblyId: '<exact catalog Name>' }`. Its metadata-only stat leaves length unknown. The current SDK learns the length from the location-bound snapshot before preparing the sink. Explicit range callers must begin and close a snapshot and pass `{ snapshotId }` as the fifth argument to `files.read`.

## Update metadata and delete

```js
const changed = await ferry.files.updateMetadata(
  { plugin, location: { id: selected.location.id } },
  { fileName: 'renamed.bin', provider: { category: 'manuals' } },
  selected.revision
);
if (!changed.ok) return showError(changed.error);

const deleted = await ferry.files.delete(
  { plugin, location: changed.value.file.location },
  changed.value.file.revision
);
```

FileStore metadata changes require exact ID and current revision. Delete targets the exact ID and may check a supplied revision. Extended fields are `category`, `fileType`, `relatedToSchemaName`, `relatedToTable`, and `foreignSysRowID`. `contentType` is `null` because `fileType` is not guaranteed to be a MIME type. A newly published FileStore row uses its category as a recovery marker. Set the desired category after confirmed publication.

## Transfer status and cleanup

```js
const status = await ferry.transfers.status({ requestId });
if (!status.ok) return showError(status.error);
const outcome = await ferry.transfers.reconcile({ requestId });
if (!outcome.ok) return showError(outcome.error);
if (outcome.value.status !== 'complete') {
  return showPendingDecision({ requestId, outcome: outcome.value });
}
const closed = await ferry.transfers.close({ requestId });
if (!closed.ok) return showError(closed.error);
const cleaned = await ferry.transfers.cleanup({ requestId, dryRun: false });
if (!cleaned.ok) showError(cleaned.error);
```

Use `reconcile` after `PUBLICATION_UNCERTAIN`. Read `outcome.value.status`. `complete` gives a verified receipt in `outcome.value.receipt`. `notCommitted` means nothing was published: call `upload` again with the same ID and facts to finish, or `cancel` and then `close` to abandon. A canceled transfer, closed or not, reconciles as `notCommitted` with `cancellable: false`. `unknown` remains unresolved until the destination can be established. `cancel` applies to unfinished transfers that can safely be canceled. `advance` continues pending verification. `close` marks a settled transfer for cleanup. `cleanup` removes one named closed transfer. The next different Ferry request lazily cleans one closed transfer. Incomplete transfers remain available for resume until canceled or closed.

`transfers.maintenance({ pageSize, inactiveBeforeUtc, dryRun })` scans eligible closed transfers with a caller-supplied cutoff. Choose that cutoff for your operational needs. Ferry imposes no guessed retention period.

## Native results

Direct Function callers receive `oData` and `oErrorData` as native DataSets. Success, error code/message, Epicor context, retryability, uncertainty and paging are separate typed output fields. Check `oSuccess` before reading records. Listings use `oData.Files`. Other operation facts use `oData.Result` and collection tables. File bytes are Base64 in `oBase64` only for a `read` response. `upload.write` sends bytes in `iBase64`. The SDK adapter handles native DataSets and the byte channel. See the native results in the [SDK reference](SDK-REFERENCE.md#construction-and-results).

## Common list filters

Every included plugin accepts `kind: 'file' | 'directory' | 'both'` (default `both`) and `nameContains` (case-insensitive substring of the file or folder name). Filters apply before paging. `recursive: true` traverses descendants where supported, even through directory names that do not match. FileStore is flat: directory-only returns no records. Provider metadata filters remain plugin-specific. Keep every option identical when continuing a cursor. Start without a cursor when changing the search.

SDK 1.x requires the `ferry/2` native signature. Upgrade the SDK caller together with the native host and plugins. Older JSON-string callers are not supported, and the adapter rejects `oResult` JSON-string responses.

## Optional archive and compiled-content workflows

- [ZIP creation, entry browsing, batch edits and Save As](ZIP.md) use `ferry.archives` and ordinary file operations on returned locations. ZIP construction is not resumable. Downloads of retained ready archives are resumable.
- [CustomizationStore](CUSTOMIZATIONSTORE.md) uses ordinary download/upload with exact Folder/Assembly/Version identities and separate Data/Symbols payload selections. Upload creates a new record, or replaces one only with an explicit unconditional overwrite.
- [ServerReferences](SERVER-REFERENCES.md) is read-only and requires snapshots for byte ranges.

These providers must be installed and discovered before use. The shared SDK does not install them.

FileTransfer destinations support `onExists: "overwrite"`: create or overwrite according to the native service, followed by destination readback. This is explicitly unconditional. See [FileTransfer uploads](FILETRANSFER.md).

## I/O extension 1

Use the I/O extension 1 helpers for durable copy/move, readers, verification, checkpointed iteration, mutations and sealed batches. Persist request/capture IDs before dispatch, select explicit provider policies, inspect safe results, and retain unknown outcomes. Archive convenience edits still require a separate save. The [I/O workflow examples](../examples/io-workflows.mjs) show these patterns.

## Recoverable Sandbox metadata edits

For Sandbox, persist a caller GUID and pass it as the fifth argument to files.updateMetadata: {operationId}. Existing source/patch/revision/signal positions remain unchanged. A received pre-effect writer conflict is definite. A lost or possible-effect reply requires same-ID metadataStatus/reconcileMetadata. These helpers preserve original edit attribution and never repeat the patch. Close only confirmed complete/notCommitted work and preserve pending cleanup.

Calls that omit the ID still work and return a generated ID in their receipt. If that entire response is lost, the caller cannot discover the generated ID. Persisting a caller ID is the recovery path. Ferry adds no automatic retries, wait loops or expiry policy. The application owns its retry and retention policy.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
