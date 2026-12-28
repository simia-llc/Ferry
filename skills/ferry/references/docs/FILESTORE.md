# FileStore

## What it is for

FileStore keeps files as database file records in Epicor Kinetic.
Use it when an application saves a file and finds it again by its returned row ID.
The application may also replace that record later.
A revision is the change token of a row.
Ferry uses it to refuse an update when the row changed after you inspected it.

Files form a flat collection, not a folder tree.
A category or a related-record field can help the application organize them.
A filename is a label and may not be unique.
FileStore is a good choice for guarded replacement.
Its native content operations load a whole file into memory.

| You can | You cannot assume |
|---|---|
| List, inspect and download files | A filename uniquely identifies a row |
| Create a row and receive its exact location | A filename is unique across all related-record associations |
| Replace a row using its current revision | A preliminary stat alone prevents a later conflict |
| Edit supported metadata and delete an exact row | A security code can be changed through Ferry (it is read-only) |

The native address is `FerryStorage/FerryPlugin_FileStore`.
The provider exposes native FileStore rows through the common Ferry file contract.

## Build targets

Use the build target that matches the receiving release.
The Kinetic 2024.2 and 2025.2 targets use EF6.
They project the four metadata lengths (stat, list, cache validation and aggregate) with the native `SqlFunctions.DataLength` mapping.
These targets reference `EntityFramework.SqlServer.dll`.
The Kinetic 2026.100 target uses the matching EF Core query expression.
Custom builds can select EF6 explicitly with `--file-store-ef ef6`, and their default is EF Core.
This keeps list, stat and cache metadata queries from loading file content.
The provider uses no runtime reflection, raw SQL or catch-and-load fallback.

The provider is included in all three maintained targets.
It needs an updatable `ICE.FileStore` table reference with `DirectDBAccess:2` and the `ICE:Lib:FileStore` service reference.
The EF6 targets also need `EntityFramework.SqlServer`.
Native access and runtime behavior depend on the caller and the target.
See [installation](INSTALL.md).

## Architecture

```mermaid
flowchart LR
    H[Ferry host] --> P[FileStore plugin]
    P --> R[Tenant and company scoped rows]
    P --> C[UserData range cache]
    P --> S[Managed read snapshots]
    H --> T[Verified upload stage]
    T --> P
    P --> V[Destination content readback]
```

The provider owns row lookup, native metadata and revision checks.
Ferry owns upload admission and staging.
Neither the caller nor the host needs to know the table layout to use the canonical location of a discovered file.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Reports fields, operations and capabilities. |
| `stat` | read | Reports whether an exact row exists and returns common and native metadata. Admission can use it to validate a publication location. |
| `list` | read | Returns one flat, ordered page of file records. Filters apply before paging. |
| `list.aggregate` | read | Counts rows and totals their bytes for name prefixes, without loading content. |
| `read` | read | Returns a verified byte range. Independent reads can reuse a short-lived cached copy. |
| `read.status` | read | Reports the state of a download snapshot. |
| `read.begin` | ownedState | Captures a stable download snapshot that the caller owns. |
| `read.close` | ownedState | Releases a download snapshot. |
| `read.acquire` | ownedState | Native callers only. Returns a copy capability for an open snapshot. |
| `read.request.acquire` | ownedState | Native callers only. Holds an in-memory copy for the current request. |
| `publish` | publication | Creates a row, or replaces an exact row after a revision check. |
| `reconcile` | ownedState | Settles the outcome of an uncertain publication from operation evidence and content. |
| `updateMetadata` | nativeMutation | Changes supported metadata after a revision check. |
| `rename` | nativeMutation | Changes the filename of an exact row after a revision check. |
| `delete` | nativeMutation | Deletes one exact row, with an optional expected revision and an optional expected length and SHA-256. |

The public Function response is native DataSets plus typed status fields.
`Files` rows carry `Location__Id` and provider columns.
See the native wire format in the [SDK guide](SDK.md).

## Identity and access

The preferred location is the exact row ID, for example `{ id: '<native-guid>' }`.
A lookup by filename and association is supported when the ID is unknown.
An ambiguous match fails instead of selecting an arbitrary row.
Actions on an existing record should use its exact ID.

Queries are scoped to the authenticated tenant and company.
Function access rights still apply.
Ferry calls the native services as the signed-in user.

### Security codes

Each row keeps its security code (`SecCode`), and Ferry respects it.

- A blank code or `SEC000` is open to every caller. These rows need no extra check, so ordinary performance is unchanged.
- Any other code is decided by the native FileStore service itself.
- Ferry asks `Ice.Lib.FileStoreSvc.ReadAllBytes` to read one row with that code, as the caller. The service applies the native security-code rules.
- If the service refuses, the caller may not use rows with that code. Ferry treats any refusal as a denial and fails closed.
- Ferry makes one such decision per distinct code per Function call and reuses it.
- A refused row is left out of `list` and `list.aggregate` results without any sign that it exists.
- The list cursor still counts refused rows, so pages neither repeat nor skip rows. A page can therefore hold fewer rows than `pageSize`. Keep following `nextCursor`.
- `stat`, `read`, `read.begin`, `read.request.acquire`, `updateMetadata`, `rename`, `delete` and a replacing `publish` of a refused row return `ACCESS_DENIED`.
- The native refusal message is kept in the Epicor message field of the error.
- Rows that Ferry creates keep a blank code.

### Changes to an existing row

Any signed-in user can call the provider Function directly, so these changes never rely on the database context alone.

- `delete` and a replacing `publish` go through the native FileStore service as the caller (`Ice.Lib.FileStoreSvc.Delete` and `WriteAllBytes`). They run after the security-code check and the revision and content prechecks.
- The service applies the native rules. If it refuses, Ferry returns `ACCESS_DENIED` with the native message, after re-reading the row to confirm that nothing changed.
- A replacement changes only the bytes, so the row keeps its security code.
- `rename` and `updateMetadata` have no service equivalent. Any caller whom the row's security code admits may make them, whoever created the row.
- Creating a row refuses when the name and association are already taken, so it never touches another row.
- A snapshot that is already open stays readable by the caller who opened it.

The FileStore service is the most native check present in all three build targets.
The native FileStore consumers already pass through it.
The Security business object only maintains codes.
`SecRightsSvc` checks service tokens, not FileStore row codes.
Ferry does not evaluate entry or exclusion lists itself.
Ferry adds no owner rules of its own and does not bypass or grant any right.

Not tested: whether the service refuses exactly the callers that the security setup excludes, in each release.
The exception type that a refusal raises is also not tested.
The Kinetic 2024.2 signature of `ReadAllBytes(Guid, out string)` is not inspected. Only the Kinetic 2025.2 contract was.
The probe reads the whole row through the service once per code.
That costs memory for a large restricted row.

## Listing and metadata

`pageSize` must be positive.
`kind` defaults to `both`.
`file` returns files, and `directory` returns an empty page.
FileStore has no folder tree, so recursive listing is not advertised.

`nameContains` is case-insensitive.
Additional filters are `fileNamePrefix`, `category`, `relatedToSchemaName`, `relatedToTable` and `foreignSysRowID`.
Filters run before ordering, skip and page selection.
The cursor is an offset over matching rows in ID order.
Keep the filters fixed across cursor calls.
External row changes can shift offset pages.

Common metadata includes size, revision, native timestamps and users when available.
Unknown values stay null.
Extended metadata includes category, file type, security code and association fields.
The descriptor identifies which fields are editable and which can filter a list.
A displayed field is not automatically writable.

## Metadata you may edit

| Provider field | Editable | List filter |
|---|---|---|
| `fileName` (common field) | Yes, through rename or a metadata patch | Yes |
| `category` | Yes | Yes |
| `fileType` | Yes | No |
| `secCode` | No | No |
| `relatedToSchemaName`, `relatedToTable`, `foreignSysRowID` | Yes | Yes |

Rename uses the common `fileName` patch field.
Metadata updates require the exact row and its current revision.
`fileType` is not guaranteed to be a MIME type, so the common `contentType` stays unknown.
A new row first carries publication recovery information in its category.
Set an application category after the publication is verified.

Metadata patches validate every field, type and GUID before they touch a tracked entity.
Names and notes that look like ISO dates remain strings.

## Partial-read cache

The first independent read can load the whole native object into a UserData copy.
Later ranges can use that copy after Ferry checks the row revision and length.

The cache key includes the user and company context, the row ID and the native revision.
The copy expires after five idle minutes by default.
The `cacheMinutes` option changes this, and zero bypasses caching.
Pass the cache options as the fifth argument of `files.read`.
Later independent range reads clean expired content lazily.
Snapshot operations and metadata reads do not scan this cache.
A changed revision cannot reuse the copy of an earlier revision as current data.

Range reads of a current cache share its lock, so parallel reads of the same row by one user run together.
Building or replacing the cache takes the lock exclusively, so no reader sees a partly written copy.
A reader refreshes the idle time by atomic replacement.
If another reader blocks that refresh, retention is only slightly shorter.

Managed snapshots are separate.
They provide an explicit stable view and survive later source changes until closed.
Closing a snapshot does not close the independent read cache.

## Upload and replacement

The host supplies a verified stage and the expected content facts.
The provider records publication evidence and creates or replaces the native object.
It then reads the destination content back before it issues a complete receipt.
Publish and reconcile receipts include `revision`, the base64 revision of the destination row, read back after the write.
The SDK passes it on as the upload `receipt.revision` and, for copy and move, as `state.destination.revision`.
Keep it if you plan to replace or delete that row later with a revision guard.
Content that does not read back as the staged bytes returns `INTEGRITY` when the call wrote nothing, and `OPERATION_UNCERTAIN` when it saved the row.

Use an explicit replacement policy.
`onExists: 'fail'` creates a new row and never replaces one.
Before it inserts, the provider checks for a row with the same filename and the same schema, table and foreign row.
A publication with `fail` onto an occupied name returns `CONFLICT` ("FileStore target exists").
Nothing is written, and the result is not uncertain.
A name can occur under different associations, so always retain the returned exact row ID.

`onExists: 'replace'` needs the exact row ID and the expected revision from a fresh `stat`.
Replacement keeps the row identity and its filename.
A different upload filename does not rename the row.
Use a separate metadata update or rename for that.
Replacement checks the expected revision even when the row already holds identical bytes.
A changed revision returns `CONFLICT`.
Read the current row and decide again.

If a response is lost, reconcile the same transfer ID.
Do not create a second request ID only to make an uncertain write disappear.

**The Category marker.**
A `fail` upload creates its row with Category `Ferry.<transfer ID without dashes>`, so it shows in the FileStore records in Kinetic.
After a lost reply, a retry or reconcile finds its row through this marker.
A cleanup also uses it to prove the row is its own upload.
Do not edit or clear it while a retry, reconcile or cleanup may still run.
After that, you may set Category to anything.
Without the marker, reconcile can only answer `unknown` for that row.
Epicor does not let custom code choose a row's `SysRowID` (error CS0272), so the marker cannot move to the row ID.

For a `fail` upload, reconcile answers as follows:

| What reconcile finds | Answer |
|---|---|
| The row that carries the recovery category of this transfer, with the staged length and SHA-256 | `complete` with that row |
| No such row, and exactly one row with the same name and association whose bytes differ from the staged bytes | `notCommitted`, because fail never replaces, so this create did not land |
| Anything else: no row, several rows, or an unmarked row that holds the staged bytes | `unknown` |

Creation reconciliation binds the filename, the file type and the complete schema, table and foreign key tuple.
A missing operation marker yields `unknown` unless backend evidence proves that nothing was committed.
A matching replacement without an attributable marker reports `observedEquivalentState`.

The `notCommitted` rule has one blind spot.
The own row of a transfer could be created, then deleted, and a different row could take its name.
Reconcile cannot tell, because FileStore keeps no history of deleted rows.

## Rename

`rename` changes only the name.
It requires the exact ID, `newName`, `namePolicy: "provider"` and `expectedRevision`.
It preserves identity, content and association fields.
It permits duplicate names, as the native store does.
A rename to the same name reports a no-op.
The revision check is a precheck before the native save, not an atomic database guard.

## Copy and composed operations

The descriptor adds the observational `read.status` and the name-only `rename`.
The provider stays flat.
Copy publication supports `fail` and `replace`.
Neither a filename precheck nor a caller GUID proves that two providers address physically distinct storage.
These are source capabilities, so verify the installed descriptor before use.

Guarded removal is available, by revision, by content or both.
Native `delete` accepts `expectedRevision` (the base64 row revision) and `expectedByteLength` with `expectedSha256`.
Always give the last two together.
The provider compares the row revision and content just before the delete.
If either changed, it refuses with a definite `CONFLICT` and deletes nothing.
A length without a hash, or a malformed hash, is `INVALID_REQUEST`.
A missing row answers `{ deleted: false }`.
The check runs in the same provider call as the delete, but not in one database step with it.
A write that lands in that short window is not caught.
The descriptor therefore declares both tokens `observedPrecheck` with `atomic: false`.
Use `files.remove` with `{ mode: 'ifUnchanged' }`, or a move with `sourceRemoval: { mode: 'ifUnchanged' }`.
Atomic revision-guarded removal is still unavailable.

## History summaries without downloading content

`ferry.files.aggregate` sends prefix groups to `list.aggregate`.

```javascript
ferry.files.aggregate({
  plugin, prefixes, pageSize,
  category, relatedToSchemaName, relatedToTable, foreignSysRowID, cursor
});
```

- Each prefix is a row with a `prefixId` and a `prefix`. IDs must be unique. Prefix strings may repeat, overlap or be empty.
- `pageSize` is a positive group page size, with no arbitrary maximum.
- One metadata scan serves each requested group page. Association filters run natively, and prefix checks are ordinal.
- Counts and totals are exact decimal strings, checked as Int64. Do not convert large counts to an imprecise JavaScript number.
- Null content counts as a known zero. An unknown length sets the total to null and marks it incomplete.
- An Int64 overflow returns `NUMERIC_OVERFLOW` instead of a partial result.
- Newest files join by `prefixId`. They are ordered by `CreatedOn` descending, nulls last, then by native ID ascending.
- The result includes `selectionDigest`, `pageComplete`, `nextCursor`, `readStartedAt`, `readCompletedAt` and a live consistency statement.
- Pages are separate live observations, with no snapshot across pages.

## Native repeated I/O

Native callers can use `read.acquire` after `read.begin`.
It returns a typed snapshot copy delegate for bounded copying without a Function call per buffer.
The snapshot identity and ownership checks remain in force.
Ordinary REST read and download behavior is unchanged.

## Native read held only for the current request

Native Function callers can discover `read.request.acquire`.
Call it with a normal complete FileStore location.
It captures immutable bytes in memory and returns a copy capability and an explicit release action.
It creates no disk snapshot or recovery journal.

The result holds `SnapshotCopy` and a one-row `RequestSnapshot` table.
`RequestSnapshot` has `SourceId` (the resolved GUID), `Revision` (the Base64 row revision) and `Release`.
Compare GUID values, not GUID formatting.
Check the source identity, revision, length and SHA-256 against the facts that your application expects.
Release the capability in a `finally` block.
Copy and release refuse a changed caller, company or tenant.
Do not call `read.close` for this capability.

FileStore already loads a whole byte array.
This operation keeps a private copy and is not a streaming backend.
Use the durable `read.begin`, `read.acquire` and `read.close` workflow when work must outlive the request.

## Snapshot failure recovery

The provider saves immutable caller, company and source ownership in an owner record before it allocates captured bytes.
An interrupted begin can be closed with the same snapshot ID and source location.
This works even when the original source is unavailable.
A ready capture is kept separate from ownership.
Unjournaled content from older builds is kept for inspection, never silently adopted.

Begin and close share a stable exclusive writer lock.
Close checks the complete child inventory before it deletes payload or ready state.
Unknown files or directories, or a busy writer, leave those bytes intact.
Close writes a closing record first.
After a deletion or checkpoint failure, remove only the known obstacle and retry the same close.

A successful close releases content and ready state.
It keeps small ownership and closing records and the coordination lock.
Reusing that closed ID for a new capture is refused while they remain.
The sweep before each `publish` removes those closed receipts under the exclusive lock.
No other operation runs that sweep.
After the sweep, a closed ID is unknown and close answers closed.
A `read.begin` for a missing row creates nothing.
A close of a directory that holds only the lock, or only a closing record, settles it and removes the directory.

A snapshot opened by filename records the resolved row ID and the filename identity.
Later status, read and close calls may use either form.
A retried begin must still resolve to the recorded row.
Snapshot GUID aliases use the canonical identity for status, read and close.

These rules have local composed fault tests.
Native installation, permissions, process crashes and multiple server nodes are not tested.

## Times

Created and modified times carry no zone and are recorded in UTC.
The native FileStore service stamps UTC, and current Ferry builds do too.
The `describe` capabilities carry `recordedClockOffsetMinutes: 0`, like the [SystemMonitor](SYSTEM-MONITOR.md) provider.
A consumer adds that offset for display.

Rows written by earlier Ferry builds hold server local time.
Nothing on a row tells the two kinds apart.
On a server that is not on UTC, those older rows read early by the server offset once converted.

The service stamp is UTC in Kinetic 2024.2, 2025.2 and 2026.100, because the native code calls `DateTime.UtcNow`.
Rows written through the service while the server clock was on a non-UTC zone came back in UTC in all three releases.
No Windows server was measured, but the code does not depend on the operating system.

## Practical limits

- Metadata queries do not load file content.
- Native content loading and publication can allocate the whole object in server memory.
- A small transfer chunk does not reduce that server allocation.
- No total file size limit is measured or advertised.
- Revisions protect supported native changes. They are prechecks before the native save, not atomic database guards.
- Each list page is a fresh query, not a snapshot of the whole listing.
- A managed snapshot keeps its captured bytes until it is closed, even if the row changes.

## Working examples

List a page, let the application select a returned record, and preserve its exact location:

```javascript
const must = result => {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
};
const plugin = 'FerryStorage/FerryPlugin_FileStore';
const page = must(await ferry.files.list({
  plugin, pageSize: 25, nameContains: 'report'
}));
// selected is a file chosen by the application from page.files.
const source = { plugin, location: selected.location };
const detail = must(await ferry.files.stat(source));
if (!detail.exists) throw new Error('The selected row no longer exists.');
const downloaded = must(await ferry.download({
  requestId: downloadRequestId, source, sink, requestedChunkBytes: 65536
}));
```

To replace that row, keep its ID and pass the revision from the inspected record.
The application supplies `byteSource`, `uploadRequestId` and `downloadRequestId`.
Persist the IDs for recovery.

```javascript
const replaced = must(await ferry.upload({
  requestId: uploadRequestId, source: byteSource,
  destination: { plugin, location: {
    id: detail.file.location.id, fileName: detail.file.fileName,
    expectedRevision: detail.file.revision
  } },
  onExists: 'replace', requestedChunkBytes: 65536
}));
```

To create a new row, use `onExists: 'fail'` and a creation location such as `{ fileName: byteSource.fileName }`.
Add `fileType` and the association fields when the row belongs to a record.
Always retain the returned exact row ID.

## Recovery and cleanup

An existing row, an ambiguous lookup or a stale revision needs an explicit decision from current facts.
An uncertain publication needs reconciliation of the same request.
Do not delete a row only because a response was lost.

Managed downloads close their snapshots.
Independent read caches expire lazily.
The host owns upload staging, which becomes eligible for cleanup after close.
Deleting a destination row is a separate action.
Preserve `cleanupPending` even when the file was saved.

Check access with the intended caller before relying on a deployment.
No arbitrary file size, every user or every native patch level is qualified.

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.
See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
