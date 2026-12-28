# JavaScript API reference

This page is the exact reference: every method, option and result shape. The [handbook](HANDBOOK.md) explains the concepts, the [usage guide](USAGE.md) gives recipes, and the [error codes](ERROR-CODES.md) page lists every error code.

This reference describes the public Ferry SDK for Epicor Kinetic, in `src/ferry.mjs` and `src/archives.mjs`. The package is not published to a public registry. Obtain it through your approved package workflow. Node helpers require Node.js 22 or later. The core and Blob source are browser-neutral. They require a modern JavaScript environment with the APIs they use, including `crypto.randomUUID` and `AbortSignal`.

## Construction and results

```javascript
import { createFerry } from '@simia-llc/ferry';
import { createEpicorCall } from '@simia-llc/ferry/epicor';

const call = createEpicorCall({ invoke });
const ferry = createFerry({ call });
```

`invoke({ library, function, parameters }, signal)` is supplied by the application and performs the authenticated Function call. Return native outputs directly, under `parameters`, or as `scalars` plus `datasets`. The adapter defaults to library `Ferry`, function `Dispatch`. The `library` and `functionId` constructor options select another explicitly installed route.

Most applications should use this adapter. A custom `call(operation, args, bytes, signal)` must return `{ result: { ok: true, value }, bytes? }` or `{ result: { ok: false, error } }`. It must preserve publication uncertainty and typed failures.

SDK operations return `{ ok: true, value }` or `{ ok: false, error }`. Error fields are `code`, `message`, `retryable`, `uncertain`, `status`, and `context`. Applicable workflows also include request IDs or retained archive handles. Constructors and source helpers may throw on invalid construction arguments. The typed provider facades also throw or reject with a `TypeError` for malformed arguments, before any call. Check `ok` before using `value`.

`source` below means `{ plugin, location }`, with a complete provider-owned location. A signal is an optional `AbortSignal`. Methods with positional parameters expect the signal in the position shown, not inside the location.

## Settings, discovery and files

| Method | Inputs | Success value |
|---|---|---|
| `settings.effective(options = {}, signal)` | Normally `{}` | Effective protocol, `release` (the installed host's Ferry release, for example `1.0.0`), scope, limits and cleanup policy reported by the host |
| `plugins.list(options = {}, signal)` | Normally `{}` | `plugins` keyed by address, `release`, discovery errors and retained DataSet |
| `plugins.refresh(options = {}, signal)` | Normally `{}` | Same fresh discovery behavior |
| `files.stat(source, signal)` | Exact source | `{ exists, file, dataSet }`; file is absent when not found |
| `files.list(options, signal)` | `plugin`, positive `pageSize`, provider `location` and filters; optional `cursor` | `{ files, nextCursor, dataSet }`, plus `incomplete`, `incompleteReason` and, when countable, `omittedEntries` if the provider left native entries out |
| `files.read(source, offset, length, signal, options = {})` | Nonnegative offset, positive length; provider options such as `snapshotId` or `cacheMinutes` | `{ result, bytes }`; `bytes` is `Uint8Array`, `result` contains verified range facts |
| `files.updateMetadata(source, patch, expectedRevision, signal, options = {})` | Provider-supported patch/revision; optional retained `options.operationId` for Sandbox recovery | Updated `file`, provider receipt and retained native data |
| `files.metadataStatus(source, operationId, signal)` | Same exact Sandbox source and retained GUID | `metadataReceipt` with complete/notCommitted/unknown; `closed` |
| `files.reconcileMetadata(source, operationId, signal)` | Same Sandbox identity; observes and repairs receipts/cleanup without repeating a patch | `metadataReceipt`, `cleanupPending`, `cleanupErrors`, phase timings and `closed` |
| `files.closeMetadata(source, operationId, signal)` | Confirmed complete or notCommitted Sandbox edit | `closed`; owned preparation cleanup is separate from the retained receipt |
| `files.delete(source, expectedRevision, signal)` | Exact source and optional enforceable revision. For a content guard (length and SHA-256), use the I/O helper `files.remove({ requestId, source, condition: { mode: 'ifUnchanged', expectedByteLength, expectedSha256 } })` on a provider that declares the delete `content` condition `supported` | Provider deletion receipt |

Common list filters are `kind: 'file' | 'directory' | 'both'` and `nameContains`. `recursive: true` requires a supporting provider. Keep every filter and location unchanged while following a cursor. Unknown facts are null. Provider-specific filters and metadata are documented in the individual provider guides.

A page with `incomplete: true` is valid and pages normally, but it is not a complete inventory. The provider found native entries it cannot represent and left them out rather than failing the whole directory. `incompleteReason` says why in plain text. `omittedEntries` is present only when the provider can count them. The facts describe the whole traversal and repeat on every page. `files.pages()` and `files.entries()` carry them into their completion record, where `complete` still means every page was read. Callers that need every entry must check `incomplete` and stop or report. Copying or deleting a tree and verifying a backup are examples. FileTransfer and Sandbox report omissions. Other providers do not report them. See the [FileTransfer](FILETRANSFER.md) and [Sandbox](SANDBOX-IO.md) guides.

`files.read` provider options are the **fifth** argument. The SDK prevents them from changing the selected location, offset or length. Snapshot-required providers need a `read.begin` first. Ordinary `download` manages that lifecycle for you.

`files.updateMetadata` retains its original four argument positions. Its **fifth** argument adds `{ operationId }`. Persist that GUID before dispatch when recovery matters. The three metadata recovery helpers route documented provider extensions through `plugin.call`. Currently Sandbox advertises them with `metadataRecoveryVersion: 1`. Other providers retain their own metadata contracts.

An explicit Sandbox edit ID binds the caller, complete location and exact patch. Replay returns the original effect/timestamp and pre-effect file facts even after a later edit or deletion. Use `stat` for current facts. A new ID creates a new metadata event even when the supplied text is identical. Successful recovery helpers expose provider records directly, unlike the generic `pluginCall` wrapper's `{ result, bytes }`. Check every `ok`, preserve `metadataReceipt` and pending cleanup, and keep an unknown operation open.

| Receipt status | Meaning |
|---|---|
| `complete` | A retained completion or the exact published sidecar witness proves this operation committed |
| `notCommitted` | An owned, locked admission has no effect intent; retry the same ID and facts if chosen, or close if abandoned |
| `unknown` | No admission is visible, or an effect intent lacks a verified witness; absence does not prove a delayed request stopped |

Do not repeat a patch or close unresolved work merely because the current note matches. Ferry adds no automatic retries, wait loops or expiry policy. The [C# example](../examples/SandboxMetadata.cs) returns an owned native result copy and preserves typed errors.

## Upload

```javascript
const result = await ferry.upload({
  requestId, source: byteSource, destination: { plugin, location },
  onExists: 'fail', requestedChunkBytes: 65536, signal,
  onProgress: progress => console.log(progress.phase),
  progressPollMs: 1000
});
```

| Option | Requirement/default |
|---|---|
| `requestId` | GUID; generated if omitted. Persist an explicit ID when recovery matters. |
| `source` | `{ fileName, byteLength, read(offset, length, signal), sha256? }` |
| `destination` | `{ plugin, location }`; creation options are provider-owned |
| `onExists` | Defaults to `fail`; `replace` only where supported and guarded; `overwrite` explicitly requests unconditional native FileTransfer writing |
| `requestedChunkBytes` | Required positive safe integer. Host may admit a smaller chunk. |
| `signal` | Optional local cancellation signal |
| `onProgress` | Optional observer; exceptions from it cannot change transfer outcome |
| `progressPollMs` | Defaults to 1000; positive integer when progress polling is used |

The source must return exactly the requested range as `Uint8Array`. Byte length must be a nonnegative safe integer. Supplied SHA-256 must be lowercase 64-character hexadecimal. Otherwise omit it and let Ferry hash through bounded reads. Source bytes must remain stable through hashing, upload and any resume.

Success is a receipt with canonical `destination.location`, `byteLength`, `stagedSha256` and `destinationVerified`. A FileStore destination also reports `revision`, the base64 row revision read back after the write. Other providers leave it absent. Preserve `cleanupPending`/`cleanupError` when returned. Failure includes `error.requestId`. Reuse the same logical request after interrupted transmission. Reconcile uncertain publication before another attempt.

A resumed upload must repeat the same `requestId`, `source.fileName`, `source.byteLength`, source SHA-256, `destination` and `onExists`. The host compares them with the first call and returns `CONFLICT` for any difference. `requestedChunkBytes` is not compared, but it must not be smaller than the chunk size the host admitted first.

## Download and sink interface

`download({ requestId, source, sink, requestedChunkBytes, signal, onProgress })` requires the selected source, a sink, and a positive chunk size. An omitted request ID is generated. The request ID is also the managed snapshot ID for this download.

| Sink member | Contract |
|---|---|
| `prepare({ requestId, source, file }, signal)` | Prepare storage; return `{ acceptedBytes }`, normally zero for a new destination |
| `write(offset, bytes, signal)` | Persist a verified range |
| `finish({ requestId, source, file, byteLength, sha256 }, signal)` | Confirm the sink stored exactly the bytes it was given, then expose the output; return matching `{ byteLength, sha256 }` |
| `read(offset, length, signal)` | Required only for nonzero resume; return retained bytes for revalidation |
| `close()` | Optional failure cleanup of local handles; does not itself prove destination publication |

The SDK verifies every range, and the whole-file SHA-256 when the provider snapshot reports one, before it calls `finish`. `finish` receives the length and SHA-256 of the bytes passed to `write`. An in-memory sink can check its stored length and return those values. A sink that writes to storage should hash what it stored, as the Node file sink does. The SDK refuses a mismatched result.

Success includes `requestId`, canonical `source`, `file`, `byteLength`, `sha256` and the sink's result. It can additionally report pending snapshot cleanup. On failure the SDK attempts sink close and snapshot close, retaining secondary cleanup errors without replacing the primary failure.

No browser file-saving sink is bundled. Choose a sink with suitable memory and persistence behavior for the application. Use `openFerryFileSource(path, options)` and `createFerryFileSink(path)` from `@simia-llc/ferry/node-files` for the current Node SDK contract. Lower-level `openFileSource`/`createFileSink` are exported by that module too, but use the older artifact-shaped interface and are not drop-in SDK inputs.

`createBlobSource(blob, { fileName, sha256 } = {})` from `@simia-llc/ferry/blob-source` uses `blob.name` if available. Supply a filename for a plain Blob. A Node upload source is opened asynchronously and must be closed by the caller in `finally`.

## Transfer control

All methods below take `(options, signal)`. Use the same authenticated user/company that owns the transfer.

| Method | Options | Meaning |
|---|---|---|
| `transfers.status` | `{ requestId }` | Read state/progress/receipt |
| `transfers.advance` | `{ requestId }` | Continue staged verification; ordinary upload handles this |
| `transfers.reconcile` | `{ requestId }` | Establish complete, notCommitted or unknown publication outcome |
| `transfers.cancel` | `{ requestId }` | Cancel a safely cancelable unfinished transfer |
| `transfers.close` | `{ requestId }` | Close a settled complete/canceled transfer |
| `transfers.cleanup` | `{ requestId, dryRun? }` | Inspect/remove one closed transfer; dry-run defaults true |
| `transfers.maintenance` | `{ pageSize, inactiveBeforeUtc, cursor?, dryRun? }` | Page through eligible closed state under the current user/company; dry-run defaults true |

`transfers.status` returns the stored transfer state: `phase`, `acceptedBytes`, `chunkBytes`, `source`, `destination`, `onExists`, `verifiedBytes` while verifying and `receipt` after completion. An unknown ID is `NOT_FOUND`. Stored phases are `transfer`, `verifying`, `ready`, `publishing`, `uncertain`, `complete`, `cancelled`, `closed` and, for an upload reserved by a copy or move, `admissionPending`. The `onProgress` phases (`preparing`, `transferring`, `verifying`, `publishing`, `complete`) describe SDK work, not stored state.

`transfers.reconcile` returns `{ status: 'complete', receipt }`, `{ status: 'notCommitted', cancellable: true }` or `{ status: 'unknown', cancellable: false }`. After `notCommitted`, call `upload` again with the same ID and facts to publish the kept bytes, or `cancel` and then `close` to abandon them. A completed transfer, closed or not, reconciles as `complete` with its saved receipt. A canceled transfer, closed or not, never published, so it reconciles as `{ status: 'notCommitted', cancellable: false }` and keeps its state.

Calling `upload` again with the same ID and facts answers from the kept state before the host checks the destination. Until reconciliation settles the transfer, it returns `PUBLICATION_UNCERTAIN` with `uncertain: true` and the same `requestId`. After completion, closed or not, it returns the saved receipt. A canceled and closed transfer keeps no receipt. For it, the host checks the destination and then returns the closed state. If that check refuses the destination, the answer is `INVALID_REQUEST` instead. The SDK cannot verify a receipt there, so `upload` reports `PUBLICATION_UNCERTAIN`, and `transfers.reconcile` then answers `notCommitted`.

Explicit cleanup may find that a later request already performed lazy cleanup. Inspect the actual state and errors rather than treating every repeated cleanup as a new failure. Cleanup cannot safely cancel or forget an unresolved publication.

## Archive methods

Every archive operation requires an explicit `plugin`, normally `FerryZip/FerryPlugin_Zip`. All options are supplied in a single object. The `signal` belongs in that object. Most methods generate a GUID if `requestId` is omitted, but recovery requires keeping the appropriate IDs and immutable facts.

| Method | Operation-specific inputs |
|---|---|
| `archives.create` | `entries`, optional `fileName`; each entry has `entryName`, `kind`, and a `source` for files |
| `archives.open` | `source`: one ordinary Ferry source |
| `archives.edit` | `archiveId`, `expectedArchiveSha256`, `changes`; use a new operation ID for the new immutable result |
| `archives.save` | `archiveId`, `saveMode: 'SaveAs'` or `'ReplaceOriginal'`, optional `onExists`; SaveAs requires `destination`, save-back uses the captured source; use a separate save request ID |
| `archives.status` | `requestId` of the operation to inspect |
| `archives.reconcile` | Same save request ID and immutable archive/mode/destination facts |
| `archives.cancel` | `requestId`; cooperative cancellation, not proof an in-flight call stopped |
| `archives.close` | `requestId`; close/discard owned resources after a settled outcome |
| `archives.downloadZip` | `entries` for a new archive **or** existing `archive`; optional `fileName`, creation `requestId`, `downloadRequestId`, plus normal download sink/chunk/signal/progress options |

The SDK joins entries/changes to ordinary source records and location tables using scalar keys. Callers normally need not construct those tables themselves. Direct native callers must use explicit collection markers. A reserved `CollectionTables` table holds one `Path:String` row per collection table. This preserves empty and single-row arrays.

An archive handle supplies `archiveId`, `requestId`, `location`, `rootLocation`, length/hash and retention facts. Preserve returned locations. List entries under `rootLocation`. Download the completed ZIP through `location`. Use returned entry locations for entry downloads. Editing changes the new artifact, never the original handle.

`downloadZip` closes only an archive it created, and only after successful download. On failure it retains `error.archive`, `error.creationRequestId` and `error.downloadRequestId`. Preserve those for download recovery. A caller-supplied archive remains the caller's responsibility.

ZIP construction is synchronous and not resumable. A retained, fully verified archive can be downloaded again during its retention period. SaveAs passes through an explicit onExists policy. ReplaceOriginal saves to the captured backing identity, using the captured revision for FileStore replacement or explicit unconditional overwrite where supported. See [ZIP behavior and limits](ZIP.md).

## Calling an advertised provider extension

Use the root `ferry.pluginCall` method for documented provider extensions (`files.pluginCall` does not exist):

```javascript
const response = await ferry.pluginCall(plugin, 'read.close', {
  location: selected.location, snapshotId
});
if (!response.ok) {
  // Retain response.error and the same snapshot identity for recovery.
}
```

The SDK returns `{ ok, value: { result, bytes } }` or its ordinary typed error. The underlying adapter retains its separate lower-level envelope. Use advertised operations only. A method name does not grant a capability.

Archive caller budgets and requestedChunkBytes must be positive JavaScript safe integers. Numeric archive/receipt byteLength values must be nonnegative safe integers. Lossy received lengths produce INVALID_CONTRACT. A lossy save/reconcile receipt instead preserves PUBLICATION_UNCERTAIN and the same recovery ID, since publication may have completed. Sizes and offsets around 4 GiB remain exact numbers. Native-only ZIP64 work uses checked CLR numeric representations independently of the SDK numeric contract.

## Efx and provider extensions

`ferry.pluginCall(plugin, pluginOperation, arguments = {}, signal, bytes)` invokes a documented extension and returns the ordinary result with `{ result, bytes }`. The authenticated descriptor supplies its operation effect. Unknown extension effects are conservative. `ferry.efx` is the typed Functions facade. [Efx](EFX.md) documents edits, native revisions, captures, sealed input, managed preview/apply and wrapper construction. `@simia-llc/ferry/efx-package` exports the versioned wrapper manifest validators and archive-source helper. After admission, `createEfxWrapper` reports a local exception as uncertain. The code is `ABORTED` when its `signal` stopped the call, as for every other SDK stop, and `LOCAL_FAILURE` otherwise.

`efx.apply({libraryId, operationId, expectedDigest, edits}, signal)` and `efx.writeView` use the `changes.apply` operation and the native `ApplyChangesWithDiagnostics` save method. Keep the complete returned receipt, including `nativeResult` diagnostics and verification/uncertainty fields. A successful save can still return compiler warnings. Direct `pluginCall`/`efx.raw` callers use `changes.apply`. `efx.preview` remains a definition-change preview, not a compiler check.

The derived Efx helpers return reports/files directly, rather than `{ok,value}`:

| Method | Arguments and result |
|---|---|
| `efx.content` | `{selection,context,chunkBytes?,signal?,onProgress?}` → `efx-content/1` with items, selection, scope, times, complete and per-library outcomes |
| `efx.callTemplates` | `{content}` or acquisition arguments → templates with exact signature/type metadata, issues, `forms` (native `this.EfxLib` call first, then CallLib; each with available/reason/text/bytes/hash), combined text/bytes/hash/mediaType/formatVersion 2/generatedAt and coverage |
| `efx.referenceMarkdown` | `{content}` or acquisition arguments → Markdown text/bytes/hash/mediaType/formatVersion/generatedAt, source provenance and coverage |
| `efx.search` | `{content,query,caseSensitive,fields?,signal?,onResult?,onProgress?}` or acquisition arguments → literal matches and per-representation coverage |
| `efx.relationships` | `{content,signal?,onResult?,onProgress?}` or acquisition arguments → declared dependencies, inferred/unresolved source-call observations and coverage |

`context` requires caller/environment/company labels. Each selection item is `{libraryId,functionIds?,definition?,captureId?,provenance?}`. Use at most one definition source and one item per exact library. Supplied definitions are possession evidence. Acquisition from the server reads a whole library once. An omitted functionIds selects all returned Functions, and `[]` selects library data only. Capture acquisition uses a verified ordinary download of `definition.json`. It requires `efx-review/2` and explicit positive chunkBytes, and retains its transfer/cleanup receipt. Caller-supplied source observation/completeness may be recorded in provenance. Unknown capture time stays unknown.

The standalone `@simia-llc/ferry/efx-content` module exports `acquireEfxContent`, `generateCallTemplates`, `generateReferenceMarkdown`, `searchEfxContent`, `analyzeEfxRelationships`, `describeEfxType` and `decodeXml`. Acquisition takes the same arguments plus `efx` and `ferry` adapters. Pure generation takes the returned content report. Search and relationships take `(content, options)`. Local argument errors throw. Native read failures remain in outcomes. A false complete value must remain visible with partial results. Callback exceptions reject. Cancellation and cleanup evidence are not converted into successful complete coverage.

Search field categories are names/descriptions/signatures/source/usings/workflow. Matching is literal and nonoverlapping, with explicit case sensitivity. Offsets and length are UTF-16 code units, counted from zero. Lines and columns are one-based. XML is searched as decoded markup. The helper yields between representations, holds definitions/results in memory, and has no hidden result cap. Relationships use a limited lexical recognizer. Workflow nodes, preprocessing and interpolated/raw strings have explicit unsupported outcomes. See [Efx behavior](EFX.md#search-and-relationship-coverage) for the analysis method and external-call exclusions.

Generated hashes describe the derived bytes, not the native definition revision. C# input placeholders throw until replaced. Unresolved type/order/direction prevents emitting a call. Example: [reuse one selected acquisition](../examples/efx-content.mjs).

`efx.wrap` preflights payload sources before staging. Failed results after admission retain inputId/requestId and any archive/snapshot location. A mismatch with failed close carries the primary error plus `cleanupPending`/`cleanupErrors`. Retain exact IDs for reconciliation. A successful wrapper may still have an input cleanup error.

## Bpm

`ferry.bpm` (or `createBpm({ferry})` from `@simia-llc/ferry/bpm`) is the typed BPM directive facade. [Bpm](BPM.md) documents behavior and evidence. Calls return `{ok,value}` like Efx, and mutation errors carry the caller's `operationId`.

| Method | Arguments and result |
|---|---|
| `bpm.methods` / `bpm.methodsAll` | `{source,systemCode?,businessObject?,pageSize,cursor?}` → method list rows and a selection-bound cursor; `methodsAll` follows every page and refuses drift or stalls |
| `bpm.method(source, methodCode)` / `bpm.readObject({source,businessObject})` | One method definition with `sourceDigest`, or one business object's rows with per-method `methodDigests` |
| `bpm.directives`, `bpm.workflow(directiveId)`, `bpm.context(...)` | Directive rows without large fields; live workflow JSON (also parsed as `workflow`); the directive code context |
| `bpm.writeDirective` | `{baseDefinition,directiveId,fields?,workflow?,operationId,validation?,edits?}` → `changes.apply` bound to the definition digest and row revision |
| `bpm.setEnabled`, `bpm.deleteDirective`, `bpm.createDirective` | Enable/disable (enabling defaults to `validation:'require'`), delete one directive, or create one with native defaults |
| `bpm.preview` / `bpm.apply` | `{source,methodCode,operationId?,expectedDigest,edits,validation?}` with Efx-style typed edits |
| `bpm.validateDirective`, `validateCode`, `completeCode`, `validateExpression`, `completeExpression` | Draft checks; require `draftRevision` and `directiveId`; `workflow` is an optional draft |
| `bpm.capture`, `bpm.export`, `bpm.closeCapture` | Retained method read or native export (`scope` group/service/table) |
| `bpm.stageInput`, `inspectImport`, `previewImport`, `import` | Verified staging (shared with Efx), inspection, an immutable plan, and duplicate-safe import |
| `bpm.registerMethods`, `prepareTriggers`, `regenerateUbaq`, `updateGroup`, `deleteGroup` | Named native effects, each with an operation receipt. Method rows cannot be deleted (see [BPM](BPM.md)) |
| `bpm.status`, `reconcile`, `closeOperation` | Same-ID recovery |
| `bpm.location`, `packageLocation`, `compiledLocation`, `directiveTypes`, `directiveTypeName` | Locations, the observed CustomizationStore naming for compiled directives, and directive type numbers |

The derived helpers `bpm.content`, `bpm.search`, `bpm.referenceMarkdown` and `bpm.relationships` return reports directly, like their Efx counterparts. `@simia-llc/ferry/bpm-content` exports `acquireBpmContent`, `searchBpmContent`, `generateBpmReferenceMarkdown`, `analyzeBpmRelationships` and `extractDirectiveCode`. Search fields are names/descriptions/groups/code/workflow. Relationships report lexical Efx calls in custom code and declared `Invoke*` widget fields as observations, never proof of use or non-use.

## Baq

`ferry.baq` (or `createBaq({ferry})` from `@simia-llc/ferry/baq`) is the read-only BAQ facade. [Baq](BAQ.md) documents behavior and evidence. Calls return `{ok,value}`. Capture errors carry the caller's `captureId`.

| Method | Arguments and result |
|---|---|
| `baq.queries` / `baq.queriesAll` | `{pageSize,cursor?,prefix?,authorId?,isShared?,systemFlag?,updatable?,extQuery?}` → list rows and a selection-bound cursor; `queriesAll` needs a positive `pageSize`, follows every page and refuses a repeated cursor |
| `baq.query(queryId)` | One definition (designer tables, camelCase) with `sourceDigest` |
| `baq.exportQueries({captureId,queryIds})` | Native export capture: `export.baq` for one query, `export.zip` with `manifest.json` for several; per-query `outcomes` |
| `baq.captureResults({captureId,queryId,format?,pageSize,parameters?,maxRows?,maxPages?})` | Runs a regular BAQ into `results.csv` (default) or `results.jsonl`; `pageSize` 0 runs once; parameter values are sent as text; optional `maxRows`/`maxPages` stop early and the receipt says `truncated` and `stopReason` |
| `baq.cancelCapture(captureId)` | Asks a running results capture to stop before its next page; it keeps the rows it has |
| `baq.captureStatus`, `baq.closeCapture` | Receipt (or `phase:'incomplete'`) and release |
| `baq.location(queryId, representation)`, `baq.captureLocation(captureId)` | Download sources: `definition.json`, `query.baq`, or a capture's file |
| `baq.compareDefinitions(left, right, {ignoreGeneratedIds?})` | Pure comparison of two `query()` results → `{same,tables:[{table,added,removed,changed}]}`; also exported directly |

## Table

`ferry.table` (or `createTable({ferry})` from `@simia-llc/ferry/table`) is the generic read-only table facade. [Table](TABLE.md) documents behavior, operators and measurements. Calls return `{ok,value}`. Argument errors throw `TypeError` before anything is sent. Capture errors carry the caller's `captureId`.

| Method | Arguments and result |
|---|---|
| `table.tables` / `table.tablesAll` | `{pageSize?,cursor?,prefix?,schema?}` → `{tables:[{table,tableId,schema,description,tableType}],totalTables,nextCursor}`; `tablesAll` follows every page |
| `table.table(name)` | `Schema.Table` → fields (with `filterable`/`sortable`/`selectedByDefault`/`source`), `fieldSource` (`designer` or `execution` for tables registered after the app server started), `keyFields`, `indexes`, `indexFields`, `codes`, restriction flags |
| `table.query({table,fields?,where?,orderBy?,pageSize,cursor?,withTotal?})` | One page: `rows` under exact field names, `columns` with encodings, the full `order`, `nextCursor`, `consistency`; `pageSize` 0 runs once |
| `table.pages(args)` | Async generator over every page of one selection (positive `pageSize`); refuses a repeated cursor |
| `table.capture({captureId,table,fields?,where?,orderBy?,format?,pageSize})` | `results.csv` (default) or `results.jsonl` on the server; receipt with rows, executions, `elapsedMs`, length and SHA-256 |
| `table.captureStatus`, `table.closeCapture`, `table.captureLocation(captureId)` | Receipt (or `phase:'incomplete'`), release, download source |
| `encodeWhere(where)`, `restoreRows(value)` | Pure helpers, also exported directly: where items to flat text records (`in`/`notIn`/`between` take `values`; `Date` refused), and rows under exact names from a decoded page |

## Attachments

`ferry.attachments` (or `createAttachments({ferry})` from `@simia-llc/ferry/attachments`) is the read-only attachment facade. [Attachments](ATTACHMENTS.md) documents behavior and evidence. Calls return `{ok,value}`. Capture errors carry the caller's `captureId`.

| Method | Arguments and result |
|---|---|
| `attachments.docTypes()` | Document types with `storage`, `linkOnly` and size/extension settings; no credential columns |
| `attachments.list` / `attachments.listAll` | `{pageSize,cursor?,relatedToFile?,relatedToSchemaName?,foreignSysRowId?,key1..key6?,xFileRefNum?}` → attachment items and a selection-bound cursor; `listAll` needs a positive `pageSize`, follows every page and refuses a repeated cursor |
| `attachments.check(xFileRefNums)` | One `status` per reference: `exists`, `missingAtSource`, `linkOnly`, `notFound`, `storageNotConfigured`, `accessDenied` or `error` |
| `attachments.capture({captureId,xFileRefNums})` | One reference → `file`; several → `files.zip` with `manifest.json`; per-reference `outcomes` |
| `attachments.captureStatus`, `attachments.closeCapture` | Receipt (or `phase:'incomplete'`) and release |
| `attachments.location(xFileRefNum)`, `captureLocation(captureId)`, `recordLocation({relatedToFile,…})` | Download sources, and a record folder for `files.list` that lists the record's attachments as files |

## SystemMonitor

`ferry.systemMonitor` (or `createSystemMonitor({ferry})` from `@simia-llc/ferry/system-monitor`) is the task, schedule, report-output and BAQ report submission facade. [SystemMonitor](SYSTEM-MONITOR.md) documents behavior and evidence. Calls return `{ok,value}`. Int64 identities and revisions are decimal text. Inputs also accept a safe integer or `bigint`. A *scope* is omitted (the caller), `{userId}` or `{allUsers:true}`. The last two need a security manager.

| Method | Arguments and result |
|---|---|
| `systemMonitor.changes({taskRevision?,reportRevision?,...scope})` | Newest revisions and `tasksChanged`/`reportsChanged`; omit revisions for a baseline. Deletions are not detected |
| `systemMonitor.tasks` / `tasksAll` | `{state:'active'\|'history'\|'all',pageSize,cursor?,from?,to?,status?,taskType?,...scope}` → tasks and a selection-bound cursor; `tasksAll` follows every page and refuses a repeated cursor |
| `systemMonitor.task(sysTaskNum)` | `{task,failure}`; `failure.source` is `errorMessage` or `taskLog` |
| `systemMonitor.log` / `logAll` | `{sysTaskNum,pageSize,afterEntry?,errorsOnly?}` → entries and `nextAfterEntry` (keyset) |
| `systemMonitor.cancel({sysTaskNum,expectedRevision})` | Cancel request for a running task; returns the re-read task. Reconcile an uncertain result with `task()` |
| `systemMonitor.schedules(scope?)`, `removeSchedule({agentId,agentSchedNum,agentTaskNum,expectedRevision,userId?})` | Schedule definitions; guarded removal of one |
| `systemMonitor.reportParameters(reportId)` | A BAQ report's `options` (by `seq`), `styles` and `defaults` |
| `systemMonitor.submitReport({submissionId,reportId,action?,format?,styleNum?,title?,archiveCode?,options?,printer?})` | Runs the report once, now. Persist `submissionId` first; the same ID never submits again. Receipt `state` is `visible`, `queued` or `uncertain`; `task` is null until the agent creates it |
| `systemMonitor.submissionStatus(submissionId)`, `closeSubmission(submissionId)` | The receipt again; release Ferry's record (not the task) |
| `systemMonitor.printers({pageSize,cursor?})` | SSRS server printers for `action:'print'` |
| `systemMonitor.location(reportId)`, `outputsLocation(sysTaskNum?, scope?)` | Download source for one output; `files.list` location for outputs, optionally one task's |
| `isTaskActive(task)` | `task.history === false`; exported from the subpath |

## I/O extension 1

The additive namespaces are `readers.open/reopen`, `io.plan/status/list/advance/reconcile/cancel/close/cleanup`, `directories.create/ensure/remove/rename/move/walk`, and `batches.plan/add/addTree/seal/execute/status/reconcile/cancel/close`. Files add `copy/move/remove/rename/setMetadata/hash/verify/compare/pages/entries`. Existing `delete/updateMetadata/read/list` remain primitive APIs. Archives add `renameEntry/moveEntry/removeEntry/ensureDirectory`. The [I/O workflow examples](../examples/io-workflows.mjs) show the options and lifecycle. New coordinated methods require native I/O extension 1. The public reference Node host does not implement that extension.

## Recovery validation

Upload resume validates completed receipts against the same source length/hash as a fresh publication before closing retained evidence. Upload/download, coordinated I/O, batches, walkers and Efx calls retain their initial source/destination facts before asynchronous work. Callbacks and cancellation signals remain caller capabilities. Downloads validate the returned snapshot ID. Efx `stageInput` binds source length before reading and validates input identity, content facts, accepted bytes and affirmative sealing on native receipts. Failed checks preserve the attempted input identity for explicit recovery.

Node download receipts can include `cleanupPending` and `cleanupErrors` after verified destination publication. Treat these as separate cleanup work. The native table encodings for mixed metadata outcomes and Efx differences are decoded back to their original JavaScript scalar values.

## Route and receipt validation

Provider argument objects cannot contain `plugin` or `pluginOperation`, including case variants. The native adapter rejects these routing collisions as `INVALID_REQUEST` before invoking Epicor. The explicitly selected operation controls both serialization and lost-response handling.

Upload verifies normalized transfer GUID, destination plugin, canonical location and content facts on both fresh and retained receipts before reporting completion or closing evidence. When a provider canonicalizes a selection, the SDK checks that selection through stat. FileStore name creation checks the allocated exact row's filename/type/association tuple, so duplicate names in other associations do not cause a false rejection. `expectedRevision` is a precondition, not a resulting location field. A mismatching or unverifiable receipt leaves `PUBLICATION_UNCERTAIN` and the original request ID. No automatic close follows.

`archives.ensureDirectory` checks the selected entry's directory kind and delegates expected parent archive SHA-256 validation to `archive.edit`, even for an existing directory. An entry revision includes its path and is not the archive hash.

## Optional evidence API

`ferry.evidence` uses the existing transport and owned readers. [Evidence usage](EVIDENCE.md) gives exact scope, representation and failure distinctions. Five optional native providers are available through `.logs`, `.windows`, `.posting`, `.bo`, `.db` or `.provider(address)`. Their installation is not implied by SDK presence.

| Method | Arguments and successful value |
| --- | --- |
| catalog | `(signal)`; installed descriptors, observation time, no read/configuration inference |
| probe | `{source,recursive,pageSize,sampleBytes,snapshotId,signal,onCandidate}`; full identity, candidate count/inventory, status, sampled facts, errors/cleanup and coverage |
| discover | `{candidates,resolveConfiguration,...probeOptions}`; independent outcomes with configuration origins; distinct retained sample IDs required |
| provider query/detail | `(selection,signal)`; source-specific typed records/coverage |
| provider capture | `{captureId,selection,signal}`; immutable artifact rows and exact sources, expected hash revision, coverage and original retained identity |
| provider status/close | `(captureId,signal)`; original-ID status or affirmative closed receipt |
| artifact | `{document,fileName}`; immutable exact JSON byte source with length/hash/read |
| importHar/importEventXml | `(text,options)`; supplied-content records/provenance; no upload, original/derivative distinction |
| normalizeTaskParameters | `(rows)`; original slots and an explicitly labeled declared/inferred/ambiguous interpretation |
| dataset | `(ferry.evidence.dataset/1 model)`; tables/rows/exact typed cells, no numeric/UTC coercion |
| compare | `(a,b)`; exact JSON-value/array-position differences, missing vs null, hashes |
| transform | `(document,{recipe,transform})`; copy with original/derivative hashes and explicit caller recipe |
| csv | `(rows,{columns,spreadsheetSafe})`, `columns` required; `{text,projection}`: the CSV text and the scalar projection and formula-prefix facts |
| prepareBundle | `{entries,outcomes,selection,generatedAt}`; exact manifest, immutable manifestArtifact and ZIP entry selections |
| bundle | `{plugin,requestId,prepared,manifestSource,pageSize,signal}`; created ZIP checked against all declared entry bytes, bundleVerified and caller-declared evidenceComplete |

Source operations use safe `{ok,value}`/`{ok:false,error}` results. Pure content tools throw typed content/structure errors. Bundle errors retain any created archive for explicit recovery, with no automatic publication or erasure. A client signal can interrupt caller work/transport. It does not prove a native source call stopped. Native pure XML scanning uses an in-process typed delegate and cannot cross REST. All source/backend/representation limits remain distinct. No separate log import, file, page or cache policies apply.

The Logs evidence facade additionally exposes nearby(selection, signal) and statistics(selection, signal). Other source providers refuse those extensions unless advertised. CaptureId-only locations are virtual directories. The representation selects a file. Shared list filtering/paging and retained reader replay use existing I/O extension 1 semantics.

## Native report-history provider

Use `ferry.evidence.provider("FerrySsrs/FerryPlugin_Ssrs")` with the existing generic catalog/capture/query/detail/status/close methods. No new SDK shortcut is required. The [adapter example](../examples/report-history.mjs) groups typed dataset child rows by exact record ordinal. The [SSRS guide](SSRS.md) defines selections and source semantics.

## Metadata, native report and copy additions

| Method | Inputs and result |
|---|---|
| `files.aggregate` | `{plugin,prefixes:[{prefixId,prefix}],pageSize,category?,relatedToSchemaName?,relatedToTable?,foreignSysRowID?,cursor?}` → exact decimal `aggregates`, joined `newestFiles`, coverage, read times, cursor |
| CustomizationStore `files.list/pages/entries` | Add `fileNamePrefix?` and `fileNameExact?`; ordinal display predicates intersect before paging |
| `efx/bpm.searchNative` | Explicit identity selection or all-readable mode, literal query, Boolean caseSensitive, unique fields, pageSize, maxCharacters, maxResults; returns owned ManagedReport |
| `efx/bpm.relationshipsNative` | Same report controls, lexical mode; returns observations and explicit unresolved coverage |
| `efx/bpm.reports` | `status(reportId)`, `advance({reportId,advanceId,maxCharacters,maxResults})`, `page({reportId,pageSize,cursor?})`, `pages(args)`, `close(reportId)`, `run('search'|'relationships', options)` (starts a report and advances it until the scan completes; `searchNative` and `relationshipsNative` call it) |
| `efx.exportBundle` | `{selection,exportOptions,profile,chunkBytes,views?,captureId?,captures?,requestId?,inputId?,allowPartial?,onIntent?,onProgress?,signal?}` → archive/source/hash/manifest/coverage/cleanup/close |
| `efx.copyPreview` | `{sourceLibraryId,targetLibraryId,description?,functions?,rewriteSelfReferences?,companyMappings?}` → immutable facts/digest/sites/problems |
| `bpm.copyPreview` | `{source,methodCode?,directiveIds?,directiveGroup?,targetSource?,targetMethodCode?,targetQueryId?,methodMappings?,targetGroup?,enable?:false,rewriteMethodReferences?}` → facts/digest/methods/selections/compatibility/variables/sites/problems/skipped |
| `efx/bpm.copyApply` | `{preview,operationId}`; retain both before dispatch; native receipt, same-ID status/reconcile/close |
| `efx.stamps` | Returns CAPABILITY_UNAVAILABLE on the current installed contract; no implicit definition fallback |
| `validateFerryClientTypes` | `{runtimeDescriptor,typesDescriptor,declarations}`; validates byte length, SHA-256 and source binding; returns the checked declarations |

`FerryClient/GetTypes` is additive. Get keeps its signature. All package routes in `package.json` and the standalone browser declaration artifact have maintained types. Generic typed-provider paging preserves nextCursor, including a final null cursor. Native content `RecordFields` restores absent/null semantics after DataTable padding.

Native search and relationship reports stay on the server. The caller drives each advance with explicit character and result budgets, then reads pages. Those budgets are caller tuning choices, not supported maxima. Acquisition still allocates each complete selected native definition. Nothing closes an interrupted report automatically. Close verifies owned payload removal and preserves unknown files for investigation.

Copy preview reads native state and creates no database rows or owned journal. Copy apply binds a caller-retained operation ID to the immutable facts and digest of the preview. Keep the full preview and operation ID through an interruption. A fresh preview is required after source, target, permission or policy changes. Do not retry a possible native effect with a new operation ID. The same-ID `status` and `reconcile` observe the existing operation.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
