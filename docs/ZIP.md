# Managed ZIP archives

## What it is for

The ZIP provider creates, reads and edits managed ZIP archives for Ferry applications on Epicor Kinetic.
It turns selected Ferry files into a downloadable archive.
It also opens an existing ZIP so that an application can browse and download its entries.
It prepares edited copies too: add a file, replace an entry, rename it or remove it from the new archive.

Each created or edited ZIP is finished and checked in temporary storage before the caller can use it.
The original archive stays unchanged.
Saving means choosing Save As, or explicitly saving back to the captured source.
A half-built ZIP cannot continue after an interruption.

| You want to | Use |
|---|---|
| Create from selected files | `archives.create` |
| Create and download in one workflow | `archives.downloadZip` |
| Browse an existing ZIP | `archives.open`, then `files.list` on its returned root location |
| Download an entry | `download` with the returned location of that entry |
| Change the entry set | `archives.edit` to obtain a new immutable archive |
| Save a complete archive | `archives.save` with `SaveAs` or `ReplaceOriginal` |
| Resolve a lost save reply | `archives.reconcile` with the same save ID and facts |
| Release a settled temporary archive | `archives.close` with its owning request ID |

Archives use ZIP32 or ZIP64 and are bounded by actual storage and runtime capacity.
The descriptor does not certify every size.
The supported format and the optional caller budgets are described below.
The SDK `archives` member is listed in the [SDK guide](SDK.md).

`FerryZip/FerryPlugin_Zip` is an optional Ferry provider.
It builds every new or edited output in owned UserData storage.
It finalizes and closes the output, reopens it and checks it against its entry manifest.
It then assigns the exact length and SHA-256 before the archive becomes ready.
Opening an existing archive captures the complete source and validates its structure.
It verifies the bytes of every entry before it exposes the archive.
Download and edit extraction also verify entry integrity.

Install Silica and Ferry first.
The builder generates this optional package unpublished, in all maintained native targets.
It depends on Ferry, Silica and the native compression library.
Verify native compilation, references, company mapping and the permissions of the intended caller before enabling discovery.
An empty `describe` request returns the static descriptor without acquiring Silica capabilities.

```mermaid
flowchart LR
    Sources[Selected Ferry files] --> Build[Build in managed temporary storage]
    Existing[Existing ZIP] --> Capture[Capture complete ZIP and validate structure]
    Capture --> Ready
    Build --> Verify[Close, reopen and verify output entries]
    Verify --> Ready[Immutable ready archive]
    Ready --> Browse[Browse or download entries]
    Ready --> Download[Download complete ZIP]
    Ready --> Edit[Apply batch changes to a new build]
    Edit --> Build
    Ready --> Save[Save through normal Ferry upload]
```

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Reports fields, operations and capabilities. |
| `stat` | read | Returns the metadata of an archive or an entry. |
| `list` | read | Returns one page of entries from a ready archive. |
| `read` | read | Returns a bounded byte range from a download snapshot. |
| `read.status` | read | Reports the state of a download snapshot. |
| `read.acquire` | read | Native callers only. Returns a copy capability for an open snapshot. |
| `read.session.acquire` | ownedState | Native callers only. Binds a request-scoped snapshot session to one archive. |
| `read.entries.acquire` | ownedState | Native callers only. Reads entries of a retained archive without separate entry snapshots. |
| `read.begin` | ownedState | Creates a download snapshot of an archive or an entry. |
| `read.close` | ownedState | Releases a download snapshot. |
| `archive.read.acquire` | ownedState | Native callers only. Verifies an archive and reads it within the current request, with no stored state. |
| `archive.create` | ownedState | Builds a new archive from selected files and verifies it. |
| `archive.open` | ownedState | Captures an existing ZIP and verifies every entry. |
| `archive.edit` | ownedState | Builds a new archive from an original and a batch of changes. |
| `archive.save` | publication | Saves a ready archive through a normal Ferry upload. |
| `archive.status` | read | Reports the state of an archive or a save. |
| `archive.reconcile` | publication | Settles the outcome of an uncertain save. |
| `archive.cancel` | ownedState | Asks an archive operation to stop. Cancellation is cooperative. |
| `archive.close` | ownedState | Releases a settled archive and keeps a small recovery receipt. |

Ordinary `files.delete` and `files.updateMetadata` are not archive operations.
Entry delete, rename and replace are `archive.edit` changes.

## Identity

An archive location is `{ archiveId, view: 'archive' }`.
An entry location is `{ archiveId, view: 'entry', path }`.
The archive view refuses a `path` property, and the entry root uses an empty path.
Use the returned `location` and `rootLocation` instead of building them yourself.

## SDK usage

```javascript
const plugin = 'FerryZip/FerryPlugin_Zip';
const prepared = await ferry.archives.create({
  plugin, requestId: crypto.randomUUID(), fileName: 'reports.zip',
  entries: [
    { entryName: 'reports/daily.csv', kind: 'file', source: dailySource },
    { entryName: 'notes.txt', kind: 'file', source: notesSource },
    { entryName: 'old/', kind: 'directory' }
  ]
});
if (!prepared.ok) throw prepared.error;
const archive = prepared.value;

const listing = await ferry.files.list({
  plugin, location: archive.rootLocation, recursive: true, pageSize: 100
});
if (!listing.ok) throw { ...listing.error, archive };
const downloadRequestId = crypto.randomUUID();
// Persist archive and downloadRequestId in application state for recovery.
const downloaded = await ferry.download({
  requestId: downloadRequestId,
  source: { plugin, location: archive.location }, sink,
  requestedChunkBytes: 65536
});
if (!downloaded.ok) throw { ...downloaded.error, archive, downloadRequestId };
// The verified download succeeded. Close the completed archive now.
const closed = await ferry.archives.close({ plugin, requestId: archive.requestId });
if (!closed.ok) throw { ...closed.error, archive, downloaded: downloaded.value };
```

`archives.create` takes explicit entries, each with an `entryName` and a `kind`.
File entries carry an ordinary Ferry source, and directory entries have no source.
Source directories are never expanded into entries implicitly.

`ferry.archives.downloadZip` combines creation and download.
It closes its own handle after a verified success.
On interruption it preserves `error.archive`, the creation and download request IDs, and the retention deadline.
Resume the normal download from that completed artifact.
An archive that the caller supplies belongs to the caller and is never closed automatically.

Open an existing archive with `archives.open({ plugin, requestId, source })`.
The source must provide the required snapshot capabilities.
Whole managed ZIPs and selected ZIP entries are valid sources.
Opening a selected nested ZIP is an explicit operation.
Adding a ZIP as an entry copies its opaque bytes without implicit recursive decompression.

## Listing and inventory

Listing cursors are bound to the archive hash, path, recursion, kind and name filter.
Keep these unchanged while you follow a cursor.

File listings expose the verified content SHA-256 as `provider.contentSha256`, with `provider.verified=true`.
For the whole archive it is the archive hash, and for an entry it is the entry hash from the retained index.
A consumer can compare all package files against its manifest without creating a snapshot for unused files.
The hash describes the retained archive inventory.
A snapshot created later must still match the expected content, and each actual copy verifies its bytes.
Directory rows have no content hash.
Older providers may omit this metadata.

## Batch changes and publication

Keep the original archive handle open for editing.
The following is an alternative continuation after creation, before the download and close steps above.
The sample original contains `reports/daily.csv`, `notes.txt` and `old/`, and the changes refer to those exact entries.

```javascript
const edited = await ferry.archives.edit({
  plugin, requestId: crypto.randomUUID(),
  archiveId: archive.archiveId, expectedArchiveSha256: archive.sha256,
  changes: [
    { action: 'rename', entryName: 'reports/daily.csv', newEntryName: 'daily.csv' },
    { action: 'replace', entryName: 'notes.txt', source: replacementSource },
    { action: 'add', entryName: 'extra.txt', kind: 'file', source: extraSource },
    { action: 'delete', entryName: 'old/', recursive: true }
  ]
});
if (!edited.ok) throw edited.error;
const saved = await ferry.archives.save({
  plugin, requestId: crypto.randomUUID(), archiveId: edited.value.archiveId,
  saveMode: 'SaveAs',
  destination: {
    plugin: 'FerryStorage/FerryPlugin_FileStore',
    location: { fileName: 'reports-edited.zip' }
  }
});
```

An edit needs the original `archiveId`, its exact `expectedArchiveSha256` and a new request ID.
Changes refer to the immutable original, not to sequential intermediate versions.
The engine checks the final name set before construction.
An original entry that one change consumes cannot take part in an overlapping change.
Explicit swaps and additions to names that the batch vacates are supported.
A rename or delete of a nonempty directory requires `recursive: true`.
A change without `entryName` is refused with `INVALID_REQUEST` and names the change ID.

Directory replacement clears the original subtree and adds the replacement entries that you supply.
The SDK accepts `{ action: 'replace', entryName: 'docs/', recursive: true, entries: [...] }`.
Each replacement entry looks like `{ entryName: 'new.txt', kind: 'file', source }`.
Replacement entry names are relative to that directory.
Native callers send a directory replace and separate additions in the same batch.
Sources may be entries from the original archive.
Their snapshots are captured before the parent is locked for extraction.

The helpers `archives.renameEntry`, `moveEntry`, `removeEntry` and `ensureDirectory` delegate to `archive.edit`.
Each returns a new artifact.
Each requires a retained edit ID, the archive ID and the expected archive SHA-256.
They never replace or close the parent.
Saving and closing stay explicit.
ZIP entries can be captured as copy sources.
Ordinary file rename, file remove and directory operations do not replace archive editing.

Preparation leaves the original unchanged.
Save As uses the actual Ferry upload lifecycle, which covers admission, chunk acknowledgement, verification, publication and receipt.
It never manufactures staging files or transfer journals.
Save As defaults to `onExists: 'fail'` and passes explicit `fail`, `replace` or `overwrite` policies to the destination.

`ReplaceOriginal` resolves the captured backing location and preserves its identity.
FileStore uses its replace contract with the captured revision, so a changed revision conflicts.
Providers that support overwrite use an explicit unconditional overwrite, with no invented revision guarantee.
A supplied destination must keep the backing identity.
Archives created without a backing source use Save As.
This reuses provider guarantees.
ZIP adds no cross-node or external-writer atomicity.
After saving back, start from a fresh open for another edit.

A lost save response is `PUBLICATION_UNCERTAIN`.
Preserve its request ID and call `archives.reconcile` with the same archive, mode and destination facts.
Do not retry publication or switch IDs blindly.
A missing transfer that was admitted earlier fails closed.
Parent archives are kept while a linked save is unresolved.
The same save ID returns its own receipt.
Durable facts bind the original caller inputs separately from the resolved destination.
So minimal requests replay after the parent is closed.

Not every failed save is uncertain.
When publication fails, the provider asks the host for the phase of the linked transfer.
A host phase of `transfer`, `verifying` or `ready` means no destination write started.
The save then goes back to staging, and the original error is returned unchanged.
The same save ID can then be retried, canceled or closed.
Only a host phase of `publishing` or `uncertain`, or a status that cannot be read, makes the save uncertain.
`archives.reconcile` makes the same check first.
So it returns `notCommitted` for a transfer that is back at ready.

Closing a save that never published also releases its host transfer.
The provider cancels the transfer and then closes it, which removes the staged bytes.
It then deletes its own files.
A host transfer that is already gone counts as released.
If the host transfer may be publishing or has published, close refuses with `PUBLICATION_UNCERTAIN`.
Reconcile first.

## Supported profile and limits

The profile is single-volume ZIP32 or ZIP64, with regular files and directories that use Stored or Deflate.
Names are relative paths with forward slashes, and directories end with `/`.
Rooted, drive, UNC, backslash, control-character, empty-segment and dot-segment names are refused.
One unsafe entry refuses the whole archive and is never skipped.
Open returns `INVALID_ARCHIVE`, and create returns `INVALID_REQUEST`.
The message names the entry, its position and the rule it broke.
Match on the code, not the text.

The default `namePolicy: 'exact'` uses ordinal names and keeps case and Unicode normalization distinctions.
The optional `namePolicy: 'portable'` uses NFC and case-insensitive collision checks, including file and directory prefixes.
Explicit empty directories and generated parent directories are preserved.
Encryption, split volumes, symbolic links, special files and other compression methods are refused.
An archive with two central-directory entries of exactly the same name is refused with `INVALID_ARCHIVE`.
That message names the repeated entry.

Retained and renamed entries keep supported ZIP timestamps.
New entries use `2000-01-01T00:00:00Z`.
Rebuilding may recompress files.
It does not keep arbitrary extra fields, comments, signatures or application package semantics.

Input names support UTF-8 flags, validated Info-ZIP Unicode path fields and the legacy CP437 fallback.
Unicode extra fields need the documented version and the CRC of the original name.
A mismatched CRC or an unknown version falls back to the standard name.
Valid Unicode comment metadata is accepted.
Deflate compression option flags are accepted.
These rules follow the PKWARE APPNOTE format specification.
Entry content lookup uses the central-directory order, so native decoder differences cannot select a different entry.

Open verifies every entry before it exposes the archive, including CRC-32 and actual length.
Entry snapshots and retained edit contents also verify their bytes.
Extraction never exceeds the declared entry length.
ZIP entries are materialized before bounded ranges.
Cheap random access to compressed data is not promised.

The native writer selects ZIP64 automatically when required.
Small rebuilt outputs stay ZIP32, so a small edit can turn a ZIP64 archive into ZIP32.
The parser normalizes ZIP32 and ZIP64 footer and entry fields into one manifest.
It validates local headers and optional data descriptors, and it refuses overlapping entry ranges.
Names, extras and comments keep their UInt16 field widths.
Native stream offsets use signed Int64, and metadata collections use signed Int32.
These numeric domains are not promised backend capacity.
Unknown archive, entry and count backend maxima are advertised as null.
The SDK keeps numeric fields and refuses values outside JavaScript safe integers.

Error codes follow the cause:

- `INVALID_ARCHIVE` means a duplicate or missing required ZIP64 field, or an ambiguous footer candidate.
- `UNSUPPORTED_ARCHIVE_FEATURE` means a value that the runtime cannot represent, or a refused native reader feature.
- `INTEGRITY` means that bytes disagree with the recorded facts.
- `ARCHIVE_LIMIT` means that a caller budget was exceeded.

Some native ZIP readers, including the .NET 8 reader, refuse a valid archive whose comment contains footer-like bytes.
That happens even after the parser identifies the real footer.
This reader limitation returns `UNSUPPORTED_ARCHIVE_FEATURE`, and it is not a ZIP64 size limit.
Runtimes that can parse those bytes continue.
This adds no comment size or workload ceiling.

Ferry sets no fixed content ceiling, source count, entry count or temporary storage quota.
It sets no record admission cap, page size cap or construction deadline either.
Ready artifacts use explicit close instead of an automatic expiry.
Recovery receipts and stable lock files remain.
Existing records with an expiry keep their recorded expiry.

Callers can supply positive `maxArchiveBytes`, `maxEntryBytes`, `maxTotalBytes`, `maxEntries` and `maxSources` budgets.
These apply on create, open and edit.
They restrict a request below the representation bounds, and they are not global deployment quotas.
`compression` accepts `Optimal` (the default), `Fastest` or `NoCompression`.
These inputs are part of the replay identity of a request.
Budgets and chunk sizes must be positive safe integers, and archive lengths nonnegative safe integers.
Temporary storage must hold source snapshots, captured inputs, the output and verification or publication copies.
Disk capacity is not unlimited.

Native capture retrieves a typed snapshot copy delegate once and reuses bounded stream I/O.
Native save retrieves a staging delegate, verifies the persisted stage and then uses normal publication and reconciliation.
These native copy loops use no per-buffer Function dispatch or Base64.
The 64 KiB stream buffer is a working buffer, not a file limit.
Ordinary client downloads still use ranges that the caller selects.

## Recovery and cleanup

Construction and replacement builds are synchronous and never resumable.
Recover an already verified artifact by the same request ID.
An incomplete attempt needs a close and a new ID.
No partial output is readable or publishable.
Never resume a partial ZIP because a footer or a temporary file is present.
Downloads of a completed artifact stay resumable while it is retained.

`archive.cancel` is cooperative and cannot prove that a native call in progress stopped.
Explicit close discards completed artifacts, and cancellation does not.
`archive.close` removes only recorded owned resources and keeps a recovery receipt.
Unknown files, unprovable ownership and unresolved publication fail closed.
Stable per-artifact locks are provider infrastructure and are not removed during requests.
Independent archives do not share a work lock.
A closed archive reports its phase, so check `cleanupPending` separately.
Cleanup is explicit, and no worker, timer, scheduler or background cleanup service is added.

Native directory listings may use `/`, `\` or mixed separators.
Cleanup and linked-save discovery extract the final name with either separator.
They keep exact case, ownership and resource allowlists.
Unknown child directories also refuse cleanup.
An earlier build could fail cleanup on a separator.
After such a failure, keep the archive and save IDs and reconcile unresolved saves.
Then retry close with a corrected provider, and do not discard recovery journals.
Local tests cover both EF source profiles, not the path format of every receiving server.
These path rules never apply to ZIP entry names.

Save recovery reads the existing save journal before it applies idle archive expiry.
Reconciliation stays available for unresolved saves after the parent deadline.
Saved receipts replay after the parent is closed.
Every completed recovery attempts to close the host transfer.
A failed close is reported as `cleanupPending` and retried by an explicit archive close.

New archives record their save-operation identities before they start a save.
So cleanup can check unfinished saves without walking all earlier operations.
A linked save directory with corrupt or missing state is refused.
Archive journals from earlier builds keep their established check, so old recovery records stay usable.

Snapshot admission validates the canonical location, retained snapshot ID, hash and length of the source.
Ready entry snapshots can be reopened after their parent archive closes.
Save completion validates the authoritative transfer ID, the canonical destination and both content hashes.
Cleanup requires confirmed snapshot and transfer closure.
An unsuccessful close stays `cleanupPending` and can be retried through the retained identity.

Archive opening persists its attempted state, output filename, owned archive file and source snapshot identity in one checkpoint before capture.
Completed verification still has a separate durable receipt.
Incomplete attempts still need exact cleanup and a fresh request ID.

## Keep the three lifetimes separate

| Identity | Keep it for | What ends it |
|---|---|---|
| Creation, open or edit request and archive handle | Browsing, downloads and preparing later edits | Explicit archive close or eligible retention cleanup |
| Download request and snapshot ID | Downloading the archive or one selected entry | Snapshot close. A failed download may still keep its local partial file |
| Save request ID | Publication and reconciliation of the same operation | Settled outcome and the retained receipt and cleanup rules |

A successful local download is not a saved server destination.
A successful Save As does not mean that every archive or snapshot was discarded.
Closing the original handle while a linked save is unresolved cannot erase the uncertainty.

For a failed construction attempt, keep the identity of the failed operation.
Close its owned resources when settled, and rebuild from the beginning with a new ID.
For a failed download of a ready archive, keep the ready handle and the download ID instead.
Retry the ordinary download within retention.
Rebuilding the ZIP would needlessly create a second artifact.

## Native callers

Native Function callers can acquire an archive snapshot session once with `read.session.acquire`.
It reuses provider setup across entries.
File identity, ownership, verification and recovery remain per snapshot.
The session is not a handle that REST can serialize, and it is not a cross-request cache.

Native callers that own a retained parent archive can use `read.entries.acquire`.
It reads entries without duplicate child snapshot files.
Each actual copy verifies its bytes.
The reader is fenced by owner, parent readiness, view closure and release.
These archive-bound views are not public independent snapshots.

### Verified reading without a persistent archive

`archive.read.acquire` reads an already registered immutable package within one Function request.
It accepts an ordinary source that advertises `read.request.acquire`.
It also takes a fresh request GUID and the expected archive length and lowercase SHA-256.
Those exact facts are mandatory.
The ZIP32 and ZIP64 engine checks names, collisions, archive structure and the length and CRC of every entry.
The returned inventory includes verified SHA-256 values.
The source reader is released immediately after capture.
No archive directory, persistent snapshot, lease or recovery journal is created.

The output is an `ArchiveEntryReader` and a `Files` table.
`Files` carries `Kind`, `Location__ArchiveId`, `Location__View`, `Location__Path`, `Provider__ContentSha256`, `ByteLength` and `Provider__Verified`.
Synthesized directories have no content hash.
The reader opens entry copy capabilities and exposes close and release actions.
Open returns the byte length, the SHA-256 and a copy function.
Close invalidates its matching view, and release invalidates all views.
The caller, company and tenant are fenced.

Keep the reader within its owning request and release it in a `finally` block.
Do not use the durable `archive.close` for it, because no persistent artifact exists.
This path holds the compressed archive in a CLR byte array and has that representation boundary.
It does not promise streaming or remove the memory costs of the application.
Durable create, open, edit and save, and their reconciliation, are unchanged.
This native operation is not a JavaScript SDK method.

## Verification

Installed tests cover immutable archive creation, entry rename, directory entry creation, reopening and copying out a resulting entry.
They also cover the format, boundary and recovery cases above.
The provider is installed on Kinetic 2024.2, 2025.2 and 2026.100.
Administrator runtime results do not establish ordinary user access or backend capacity.
Arbitrary ZIP compatibility is not promised.

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.
See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
